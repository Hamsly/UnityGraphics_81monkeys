// Anterra fork: ambient occlusion from the sprite data texture (SpriteDeferredLighting.ambientOcclusion).
//
// Each screen pixel is a 3D point: its lighting point on the ground raised by its height (SpriteDataSurfacePoint).
// A pixel is occluded where geometry around it on both sides rises above it: the base of a wall or rock, the ground
// next to it, the gaps between grass blades. Sample pairs on opposite sides of the pixel cancel out on a plane or a
// slope (one side rises as much as the other falls), so flat walls and the ground stay unshaded.
//
// Pass 0 computes the occlusion at full resolution, pass 1 blurs it keeping edges between surfaces, and pass 2
// multiplies it into a light texture. The sample pattern is rotated per world pixel, not per screen pixel, so it stays
// fixed to the scene while the camera moves (a screen space pattern, or a half resolution texture whose texels shift
// against the world with every camera step, made the occlusion flicker). All are drawn as a world space quad covering the camera, like the remap pass,
// so they use the same screen uv convention as the sprites.
Shader "Hidden/Anterra/SpriteDataAO"
{
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/SpriteData.hlsl"

    float _SpriteDataAOStrength;
    float _SpriteDataAORadius;

    // xy = 1 / size of the AO texture being read.
    float4 _SpriteDataAOTexelSize;

    TEXTURE2D(_SpriteDataAOSource);
    SAMPLER(sampler_SpriteDataAO_point_clamp);
    SAMPLER(sampler_SpriteDataAO_linear_clamp);

    struct Attributes
    {
        float3 positionOS : POSITION;
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
    };

    Varyings Vert(Attributes input)
    {
        Varyings output;
        output.positionWS = TransformObjectToWorld(input.positionOS);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        return output;
    }

    // World units per unit of screen uv (orthographic camera).
    float2 WorldPerUV()
    {
        return 2.0 / abs(float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11));
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }

        ZTest Always
        ZWrite Off
        Cull Off

        // Pass 0: occlusion amount (0 = none, 1 = full).
        Pass
        {
            Name "Occlusion"
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #define AO_PAIRS 6

            half4 Frag(Varyings input) : SV_Target
            {
                const float3 c = SpriteDataSurfacePoint(input.positionWS.xy, input.positionWS.z);
                const float radius = max(_SpriteDataAORadius, 1e-3);

                // Rotates the sample pattern per world pixel (fixed to the scene); the blur pass removes the noise.
                const float2 worldPixel = floor(input.positionWS.xy * PIXELS_PER_UNIT);
                const float noise = frac(52.9829189 * frac(dot(worldPixel, float2(0.06711056, 0.00583715))));

                float occlusion = 0;
                UNITY_UNROLL
                for (int k = 0; k < AO_PAIRS; k++)
                {
                    const float angle = (k + noise) * (PI / AO_PAIRS);
                    const float distance = radius * sqrt((k + 0.5) / AO_PAIRS);
                    const float2 offset = float2(cos(angle), sin(angle)) * distance;

                    const float3 a = SpriteDataSurfacePoint(input.positionWS.xy + offset, input.positionWS.z) - c;
                    const float3 b = SpriteDataSurfacePoint(input.positionWS.xy - offset, input.positionWS.z) - c;

                    // Geometry whose ground point is far away (a tree drawn over this spot from further back) doesn't
                    // count.
                    const float wa = saturate(1 - length(a.xy) / (2 * radius));
                    const float wb = saturate(1 - length(b.xy) / (2 * radius));

                    // Small bumps (leaves in a canopy, the pixel steps of an offset map) are noise, not occlusion.
                    occlusion += saturate((a.z * wa + b.z * wb) / radius - 0.15);
                }

                // Occlusion is a contact effect: fade it out with the pixel's own height, so the inside of a tree
                // canopy or a bush isn't darkened by its own uneven heights.
                const float lowness = saturate(1 - c.z / (3 * radius));
                return saturate(occlusion / AO_PAIRS * 1.5) * lowness;
            }
            ENDHLSL
        }

        // Pass 1: 5x5 blur that only mixes texels of nearby 3D points, so occlusion doesn't bleed across sprite edges.
        Pass
        {
            Name "Blur"
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag(Varyings input) : SV_Target
            {
                const float2 uv = SpriteDataScreenUV(input.positionWS);
                const float3 c = SpriteDataSurfacePoint(input.positionWS.xy, input.positionWS.z);
                const float2 worldPerUV = WorldPerUV();
                const float sigma = 0.5 * max(_SpriteDataAORadius, 1e-3);

                float sum = 0;
                float weightSum = 0;
                UNITY_UNROLL
                for (int y = -2; y <= 2; y++)
                {
                    UNITY_UNROLL
                    for (int x = -2; x <= 2; x++)
                    {
                        const float2 offsetUV = float2(x, y) * _SpriteDataAOTexelSize.xy;
                        const float3 q = SpriteDataSurfacePoint(input.positionWS.xy + offsetUV * worldPerUV, input.positionWS.z);
                        const float3 d = q - c;
                        const float w = exp(-dot(d, d) / (sigma * sigma));
                        sum += w * SAMPLE_TEXTURE2D_LOD(_SpriteDataAOSource, sampler_SpriteDataAO_point_clamp, uv + offsetUV, 0).r;
                        weightSum += w;
                    }
                }

                return sum / max(weightSum, 1e-5);
            }
            ENDHLSL
        }

        // Pass 2: multiplies the occlusion into a light texture. Alpha is kept.
        Pass
        {
            Name "Apply"
            Blend DstColor Zero, Zero One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag(Varyings input) : SV_Target
            {
                const float occlusion = SAMPLE_TEXTURE2D_LOD(_SpriteDataAOSource, sampler_SpriteDataAO_linear_clamp, SpriteDataScreenUV(input.positionWS), 0).r;
                const half ao = saturate(1 - _SpriteDataAOStrength * occlusion);
                return half4(ao, ao, ao, 1);
            }
            ENDHLSL
        }
    }
}
