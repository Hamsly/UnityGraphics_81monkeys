// Anterra fork: deferred sprite lighting (SpriteDeferredLighting). Rewrites a light texture so each pixel holds the
// light at its lighting point (from _SpriteDataTexture). Used for the lights evaluated on the ground as before (shape,
// sprite and parametric lights), before the point lights are added per pixel.
// Drawn as a world space quad covering the camera, so it uses the same screen uv convention as the sprites.
Shader "Hidden/Anterra/SpriteDataLightRemap"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "Remap"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/SpriteData.hlsl"

            // Copy of the light texture being rewritten. Sampled bilinearly, as the sprites sample the light textures.
            TEXTURE2D(_SpriteDataLightSource);
            SAMPLER(sampler_SpriteDataLightSource_linear_clamp);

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

            half4 Frag(Varyings input) : SV_Target
            {
                const SpriteDataSample spriteData = SampleSpriteData(SpriteDataScreenUV(input.positionWS));
                const float3 lightingPointWS = float3(input.positionWS.xy + spriteData.deltaWS, input.positionWS.z);
                return SAMPLE_TEXTURE2D_LOD(_SpriteDataLightSource, sampler_SpriteDataLightSource_linear_clamp, SpriteDataScreenUV(lightingPointWS), 0);
            }
            ENDHLSL
        }
    }
}
