// Anterra fork: debug view of the sprite offset maps, drawn by SpriteHeightDebug.
// Pass 0 replaces each sprite's shader (DrawingSettings.overrideShader), so the properties below are read from the
// sprite's own material and renderer where the names match. Sprites without them get the defaults here.
// Pass 2 shows the sprite data pre-pass texture with the same colors.
// Pass 3 and passes 4 to 11 rebuild the stencil buffer from the sprites' stencil properties and read it back bit by bit.
// Pass 12 shows one light's shadow caster IDs or shadow texture, pass 13 the pre-pass silhouette owners.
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

    // x = mode (SpriteHeightDebugMode: 1 Height, 2 Lighting point, 3 Offset, 4 Coverage, 7 Stencil, 8 Owners,
    // 9 Light caster IDs, 10 Light shadow), y = max height (pixels), z = contour step (pixels), w = lighting point cell
    // size (world units).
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

    // Color of a shadow caster ID (n, 1..65534) or stencil value, the same in every view and in the window's legend
    // (SpriteHeightDebug.IDColor).
    float3 IDColor(float n)
    {
        return HashColor(float2(n, 3));
    }

    // ---- Sprites (passes 0 and 3) ----

    struct SpriteAttributes
    {
        float3 positionOS : POSITION;
        float4 color : COLOR;
        float2 uv : TEXCOORD0;
    };

    struct SpriteVaryings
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

    SpriteVaryings SpriteVert(SpriteAttributes input)
    {
        SpriteVaryings output;
        output.positionWS = TransformObjectToWorld(input.positionOS);

        // The depth sprite shaders move a sprite up by its z.
        if (HasOffsetMap())
            output.positionWS.y -= output.positionWS.z;

        output.positionCS = TransformWorldToHClip(output.positionWS);
        output.uv = TRANSFORM_TEX(input.uv, _MainTex);
        output.color = input.color;
        return output;
    }

    // Same decode as Sprite-Lit-Depth-Overwrite. Returns the offset in pixels and writes the depth that shader writes.
    float2 SpriteOffset(SpriteVaryings input, out float depth)
    {
        float2 offset = 0;
        if (HasOffsetMap())
        {
            offset = SpriteLightingOffset(SAMPLE_TEXTURE2D(_OffsetMap, sampler_OffsetMap, input.uv), _DepthScale, _ObjectOffset.xy * PIXELS_PER_UNIT, input.positionWS.z);
            depth = SpriteOffsetDepth(offset);
        }
        else
        {
            depth = input.positionCS.z;
        }
        return offset;
    }

    float4 SpriteFrag(SpriteVaryings input, out float depth : SV_Depth) : SV_Target
    {
        const float4 main = input.color * SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
        // Like the data passes: transparent pixels write no depth, so they don't cut sprites drawn after them.
        clip(main.a - SPRITE_DATA_COVERAGE_ALPHA);
        const bool hasMap = HasOffsetMap();
        const float2 offset = SpriteOffset(input, depth);

        const float2 lightingPoint = input.positionWS.xy + SpriteLightingDelta(offset, SPRITE_LIGHTING_AXIS_WORLD);
        float3 color = DebugColor(hasMap, offset.y, offset, lightingPoint, input.positionCS.xy);

        // Keep a little of the sprite's own shading so shapes stay readable.
        const float luminance = dot(main.rgb, float3(0.299, 0.587, 0.114));
        color = lerp(color, color * (0.6 + 0.8 * luminance), 0.25);
        return float4(color, main.a);
    }

    // Like the sprites' lit passes: no alpha clip, so depth and stencil are written over the whole quad.
    float4 SpriteStencilFrag(SpriteVaryings input, out float depth : SV_Depth) : SV_Target
    {
        SpriteOffset(input, depth);
        return 0;
    }

    // ---- Full screen views (passes 2, 4 to 13): a world space quad covering the camera ----

    struct QuadAttributes
    {
        float3 positionOS : POSITION;
    };

    struct QuadVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
    };

    QuadVaryings QuadVert(QuadAttributes input)
    {
        QuadVaryings output;
        output.positionWS = TransformObjectToWorld(input.positionOS);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        return output;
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
            #pragma vertex SpriteVert
            #pragma fragment SpriteFrag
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

                // Stencil view: red holds the stencil value / 255 (passes 4 to 11). 0 stays transparent.
                if (abs(_SpriteHeightDebugParams.x - 7) < 0.5)
                {
                    const float value = round(debug.r * 255.0);
                    return value < 0.5 ? 0 : half4(IDColor(value), 1) * _SpriteHeightDebugOpacity;
                }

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

        // Pass 3: one sprite with its own depth and stencil state, writing only depth and stencil (Stencil view).
        Pass
        {
            Name "SpriteStencil"

            ColorMask 0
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
            #pragma vertex SpriteVert
            #pragma fragment SpriteStencilFrag
            ENDHLSL
        }

        // Passes 4 to 11: add stencil bit 0 to 7 where the stencil has it (Stencil view).
        Pass
        {
            Name "StencilBit0"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One

            Stencil
            {
                Ref 1
                ReadMask 1
                Comp Equal
            }

            HLSLPROGRAM
            #pragma vertex QuadVert
            #pragma fragment Frag

            float4 Frag(QuadVaryings input) : SV_Target
            {
                return float4(1.0 / 255.0, 0, 0, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "StencilBit1"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One

            Stencil
            {
                Ref 2
                ReadMask 2
                Comp Equal
            }

            HLSLPROGRAM
            #pragma vertex QuadVert
            #pragma fragment Frag

            float4 Frag(QuadVaryings input) : SV_Target
            {
                return float4(2.0 / 255.0, 0, 0, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "StencilBit2"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One

            Stencil
            {
                Ref 4
                ReadMask 4
                Comp Equal
            }

            HLSLPROGRAM
            #pragma vertex QuadVert
            #pragma fragment Frag

            float4 Frag(QuadVaryings input) : SV_Target
            {
                return float4(4.0 / 255.0, 0, 0, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "StencilBit3"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One

            Stencil
            {
                Ref 8
                ReadMask 8
                Comp Equal
            }

            HLSLPROGRAM
            #pragma vertex QuadVert
            #pragma fragment Frag

            float4 Frag(QuadVaryings input) : SV_Target
            {
                return float4(8.0 / 255.0, 0, 0, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "StencilBit4"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One

            Stencil
            {
                Ref 16
                ReadMask 16
                Comp Equal
            }

            HLSLPROGRAM
            #pragma vertex QuadVert
            #pragma fragment Frag

            float4 Frag(QuadVaryings input) : SV_Target
            {
                return float4(16.0 / 255.0, 0, 0, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "StencilBit5"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One

            Stencil
            {
                Ref 32
                ReadMask 32
                Comp Equal
            }

            HLSLPROGRAM
            #pragma vertex QuadVert
            #pragma fragment Frag

            float4 Frag(QuadVaryings input) : SV_Target
            {
                return float4(32.0 / 255.0, 0, 0, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "StencilBit6"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One

            Stencil
            {
                Ref 64
                ReadMask 64
                Comp Equal
            }

            HLSLPROGRAM
            #pragma vertex QuadVert
            #pragma fragment Frag

            float4 Frag(QuadVaryings input) : SV_Target
            {
                return float4(64.0 / 255.0, 0, 0, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "StencilBit7"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One

            Stencil
            {
                Ref 128
                ReadMask 128
                Comp Equal
            }

            HLSLPROGRAM
            #pragma vertex QuadVert
            #pragma fragment Frag

            float4 Frag(QuadVaryings input) : SV_Target
            {
                return float4(128.0 / 255.0, 0, 0, 0);
            }
            ENDHLSL
        }
        // Pass 12: one light's shadow caster IDs or shadow texture, copied by ShadowRendering while it rendered them.
        Pass
        {
            Name "LightView"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma vertex QuadVert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/ShadowHeight.hlsl"

            TEXTURE2D(_ShadowDebugCasterIDs);
            TEXTURE2D(_ShadowDebugShadowTex);
            TEXTURE2D(_SpriteDataOwnerTexture);

            // x = copy texels per screen pixel, y = 1 if _SpriteDataOwnerTexture is this frame's, z = 1 if only the light's
            // square was cleared.
            float4 _ShadowDebugParams;
            // World space square the light reads: x min, y min, x max, y max.
            float4 _ShadowDebugLightRect;

            float4 Frag(QuadVaryings input) : SV_Target
            {
                const float2 p = input.positionWS.xy;
                const float2 world = fwidth(p);
                const bool inside = all(p >= _ShadowDebugLightRect.xy) && all(p <= _ShadowDebugLightRect.zw);

                // The light's square, as a white outline.
                const float2 toEdge = min(abs(p - _ShadowDebugLightRect.xy), abs(p - _ShadowDebugLightRect.zw)) / max(world, 1e-6);
                if (inside && min(toEdge.x, toEdge.y) < 1)
                    return 1;

                // Outside the square the copies hold older lights' shadows when only the square was cleared.
                if (!inside && _ShadowDebugParams.z > 0.5)
                    return 0;

                const uint2 texel = uint2(input.positionCS.xy * _ShadowDebugParams.x);

                if (_SpriteHeightDebugParams.x < 9.5)
                {
                    // Caster IDs: the highest ID's color, striped with the lowest's where several casters overlap.
                    const float2 ids = LOAD_TEXTURE2D(_ShadowDebugCasterIDs, texel).rg;
                    const float lowest = round((1 - ids.r) * 65535.0);
                    const float highest = round(ids.g * 65535.0);
                    if (highest < 0.5)
                        return 0;

                    const bool stripe = frac((input.positionCS.x + input.positionCS.y) / 8.0) < 0.5;
                    float3 color = IDColor(lowest != highest && stripe ? lowest : highest);

                    // Where a silhouette removes the shadow (its owner is the only caster there): checkered with white.
                    if (_ShadowDebugParams.y > 0.5)
                    {
                        const float owner = round(LOAD_TEXTURE2D(_SpriteDataOwnerTexture, uint2(input.positionCS.xy)).r * 65535.0);
                        const uint2 cell = uint2(input.positionCS.xy) / 2;
                        if (owner > 0.5 && owner == lowest && owner == highest && ((cell.x + cell.y) & 1) == 0)
                            color = 1;
                    }
                    return float4(color, 1);
                }

                // Shadow texture: strength as coverage, the height it reaches as color (white = every height).
                const float4 s = saturate(LOAD_TEXTURE2D(_ShadowDebugShadowTex, texel));
                const float shadow = s.r * saturate(2 * (s.g - 0.5 * s.b));
                if (shadow < 1.0 / 255.0)
                    return 0;

                float3 color = 1;
                if (s.a >= 0.5 / 255.0)
                {
                    const float heightPixels = DecodeShadowHeight(s.a) * PIXELS_PER_UNIT;
                    color = Turbo(heightPixels / _SpriteHeightDebugParams.y);
                    const float contour = _SpriteHeightDebugParams.z;
                    if (contour > 0 && fmod(heightPixels, contour) < 1)
                        color *= 0.35;
                }
                return float4(color * shadow, shadow);
            }
            ENDHLSL
        }

        // Pass 13: the silhouette owner of each pixel from the sprite data pre-pass (_SpriteDataOwnerTexture).
        Pass
        {
            Name "OwnerView"

            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma vertex QuadVert
            #pragma fragment Frag

            TEXTURE2D(_SpriteDataOwnerTexture);

            float4 Frag(QuadVaryings input) : SV_Target
            {
                const float owner = round(LOAD_TEXTURE2D(_SpriteDataOwnerTexture, uint2(input.positionCS.xy)).r * 65535.0);
                return owner < 0.5 ? 0 : float4(IDColor(owner), 1);
            }
            ENDHLSL
        }    }
}
