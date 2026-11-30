// Anterra fork: debug view of the sprite offset maps, drawn by SpriteHeightDebug.
// Pass 0 replaces each sprite's shader (DrawingSettings.overrideShader), so the properties below are read from the
// sprite's own material and renderer where the names match. Sprites without them get the defaults here.
// Pass 2 shows the sprite data pre-pass texture with the same colors.
Shader "Hidden/Anterra/SpriteHeightDebug"
{
    Properties
    {
        _MainTex("Diffuse", 2D) = "white" {}
        _OffsetMap("Offset Map", 2D) = "black" {}
        _DepthScale("Depth Scale", Float) = 1
        _ObjectOffset("Object Offset", Vector) = (0,0,0,0)

        // Same state properties as the depth sprite shaders. Defaults match a plain sprite: no stencil, no depth write.
        _StencilRef("_StencilRef", Int) = 0
        _StencilComp("_StencilComp", Int) = 0
        _StencilPass("_StencilPass", Int) = 0
        _zFail("_zFail", Int) = 0
        _Culling("Cull Mode", Int) = 0
        _ZWrite("ZWrite", Int) = 0
        _ZTest("ZTest", Int) = 4
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/SpriteData.hlsl"

    // x = mode (1 Height, 2 Lighting point, 3 Offset, 4 Coverage), y = max height (pixels),
    // z = contour step (pixels), w = lighting point cell size (world units).
    float4 _SpriteHeightDebugParams;

    // Turbo color map (Google, Apache 2.0), polynomial fit.
    float3 Turbo(float x)
    {
        const float4 kRed = float4(0.13572138, 4.61539260, -42.66032258, 132.13108234);
        const float4 kGreen = float4(0.09140261, 2.19418839, 4.84296658, -14.18503333);
        const float4 kBlue = float4(0.10667330, 12.64194608, -60.58204836, 110.36276771);
        const float2 kRed2 = float2(-152.94239396, 59.28637943);
        const float2 kGreen2 = float2(4.27729857, 2.82956604);
        const float2 kBlue2 = float2(-89.90310912, 27.34824973);

        x = saturate(x);
        const float4 v4 = float4(1.0, x, x * x, x * x * x);
        const float2 v2 = v4.zw * v4.z;
        return saturate(float3(dot(v4, kRed) + dot(v2, kRed2), dot(v4, kGreen) + dot(v2, kGreen2), dot(v4, kBlue) + dot(v2, kBlue2)));
    }

    float3 HashColor(float2 cell)
    {
        float3 p = frac(cell.xyx * float3(0.1031, 0.1030, 0.0973));
        p += dot(p, p.yxz + 33.33);
        return 0.3 + 0.7 * frac((p.xxy + p.yzz) * p.zyx);
    }

    // heightPixels: height above the lighting point. offset: decoded offset in pixels (Offset mode only).
    float3 DebugColor(bool hasMap, float heightPixels, float2 offset, float2 lightingPoint, float2 pixel)
    {
        const float mode = _SpriteHeightDebugParams.x;

        if (mode < 1.5)
        {
            if (!hasMap)
            {
                // Plain sprites: grey, hatched.
                const float hatch = step(0.5, frac((pixel.x + pixel.y) / 8.0));
                return lerp(0.25, 0.4, hatch).xxx;
            }

            // Below its lighting point.
            if (heightPixels < -0.5)
                return float3(1, 0, 1);

            float3 color = Turbo(heightPixels / _SpriteHeightDebugParams.y);
            const float contour = _SpriteHeightDebugParams.z;
            if (contour > 0 && heightPixels > 0.5 && fmod(heightPixels, contour) < 1)
                color *= 0.35;
            return color;
        }

        if (mode < 2.5)
        {
            float3 color = HashColor(floor(lightingPoint / _SpriteHeightDebugParams.w));

            // A line every world unit.
            const float2 toLine = abs(frac(lightingPoint + 0.5) - 0.5) * PIXELS_PER_UNIT;
            if (min(toLine.x, toLine.y) < 0.5)
                color *= 0.3;

            // Flat sprites (mostly ground) dimmed, so a sprite's column can be matched to the cell it reads.
            if (!hasMap)
                color *= 0.35;
            return color;
        }

        if (mode < 3.5)
            return float3(0.5 + 0.5 * offset / _SpriteHeightDebugParams.y, hasMap ? 0.5 : 0);

        return hasMap ? float3(0.1, 0.8, 0.2) : float3(0.85, 0.1, 0.1);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        // Pass 0: one sprite, colored by the active mode.
        Pass
        {
            Name "SpriteHeight"

            // Color accumulates premultiplied by sprite alpha, so transparent pixels leave it untouched, while depth
            // is written for them as the depth sprite shaders do.
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            Cull [_Culling]
            ZWrite [_ZWrite]
            ZTest [_ZTest]

            Stencil
            {
                Ref [_StencilRef]
                Comp [_StencilComp]
                Pass [_StencilPass]
                ZFail [_zFail]
            }

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            struct Attributes
            {
                float3 positionOS : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_ST;
            TEXTURE2D(_OffsetMap);
            SAMPLER(sampler_OffsetMap);
            float4 _OffsetMap_TexelSize;
            float _DepthScale;
            float4 _ObjectOffset;

            // A sprite without an offset map gets the 4x4 default texture.
            bool HasOffsetMap()
            {
                return _OffsetMap_TexelSize.z > 8;
            }

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS);

                // The depth sprite shaders move a sprite up by its z.
                if (HasOffsetMap())
                    output.positionWS.y -= output.positionWS.z;

                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.color = input.color;
                return output;
            }

            float4 Frag(Varyings input, out float depth : SV_Depth) : SV_Target
            {
                const float4 main = input.color * SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
                // Like the data passes: transparent pixels write no depth, so they don't cut sprites drawn after them.
                clip(main.a - SPRITE_DATA_COVERAGE_ALPHA);
                const bool hasMap = HasOffsetMap();

                // Same decode as Sprite-Lit-Depth-Overwrite.
                float2 offset = 0;
                if (hasMap)
                {
                    offset = SpriteLightingOffset(SAMPLE_TEXTURE2D(_OffsetMap, sampler_OffsetMap, input.uv), _DepthScale, _ObjectOffset.xy * PIXELS_PER_UNIT, input.positionWS.z);
                    depth = SpriteOffsetDepth(offset);
                }
                else
                {
                    depth = input.positionCS.z;
                }

                const float2 lightingPoint = input.positionWS.xy + SpriteLightingDelta(offset, SPRITE_LIGHTING_AXIS_WORLD);
                float3 color = DebugColor(hasMap, offset.y, offset, lightingPoint, input.positionCS.xy);

                // Keep a little of the sprite's own shading so shapes stay readable.
                const float luminance = dot(main.rgb, float3(0.299, 0.587, 0.114));
                color = lerp(color, color * (0.6 + 0.8 * luminance), 0.25);
                return float4(color, main.a);
            }
            ENDHLSL
        }

        // Pass 1: blends the debug texture (premultiplied) over the frame.
        Pass
        {
            Name "Composite"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragComposite

            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float _SpriteHeightDebugOpacity;

            half4 FragComposite(Varyings input) : SV_Target
            {
                const half4 debug = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, input.texcoord);
                return debug * _SpriteHeightDebugOpacity;
            }
            ENDHLSL
        }

        // Pass 2: the sprite data pre-pass texture, drawn as a world space quad covering the camera so each pixel knows
        // its world position. Pixels no sprite covered stay transparent.
        Pass
        {
            Name "PrepassView"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            // _SpriteDataTexture is declared by SpriteData.hlsl.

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

            float4 Frag(Varyings input) : SV_Target
            {
                const float4 data = LOAD_TEXTURE2D(_SpriteDataTexture, uint2(input.positionCS.xy));
                if (data.a < 0.5)
                    return 0;

                const float heightPixels = data.b * PIXELS_PER_UNIT;
                const float2 lightingPoint = input.positionWS.xy + data.rg;
                const float2 offset = float2(data.r, -data.g) * PIXELS_PER_UNIT;
                return float4(DebugColor(true, heightPixels, offset, lightingPoint, input.positionCS.xy), 1);
            }
            ENDHLSL
        }
    }
}
