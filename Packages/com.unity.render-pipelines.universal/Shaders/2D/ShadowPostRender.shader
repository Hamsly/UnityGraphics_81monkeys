Shader "Hidden/Universal Render Pipeline/ShadowPostRender"
{
    Properties
    {
        _MainTex("Texture", 2D) = "white"
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline"
        }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        struct Attributes
        {
            float4 positionOS : POSITION;
            float2 uv : TEXCOORD0;
        };

        struct Varyings
        {
            float4 positionHCS : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        TEXTURE2D(_MainTex);
        float4 _MainTex_TexelSize;
        float4 _MainTex_ST;

        // Anterra fork: source of the light area passes and its texel size. Not in the Properties block, so they can
        // be set globally (Unity derives _MainTex_TexelSize from the material's own _MainTex).
        TEXTURE2D(_ShadowWorkingTex);
        float4 _ShadowAreaTexelSize;

        // Bilinear sampling lets 9 taps produce the 25 tap 1-4-6-4-1 kernel.
        SAMPLER(sampler_ShadowBlur_linear_clamp);

        int _BlurStrength;

        // Anterra fork: 1 while deferred sprite lighting reads the shadow heights (see SpriteData.hlsl).
        float _SpriteDataLighting;

        Varyings vert(Attributes IN)
        {
            Varyings OUT;
            OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
            OUT.uv = TRANSFORM_TEX(IN.uv, _MainTex);
            return OUT;
        }

        // Lowest alpha of the shadowed texels among the 5x5 Blur reads (r > 0), for the soft fringe outside every
        // shadow. The fringe's strength comes from those texels, so their height applies to it, and where a low and a
        // tall shadow meet, the fringe is the low one's. 0 (every height) when an overhead shadow is among them.
        // Samples at texel centers, so the bilinear sampler returns the texel itself.
        half FringeShadowHeight(TEXTURE2D_PARAM(tex, samplerTex), float2 uv, float2 texel)
        {
            half height = 1;
            UNITY_UNROLL
            for (int y = -2; y <= 2; y++)
            {
                UNITY_UNROLL
                for (int x = -2; x <= 2; x++)
                {
                    const half2 s = SAMPLE_TEXTURE2D_LOD(tex, samplerTex, uv + texel * float2(x, y), 0).ra;
                    if (s.x > 0)
                        height = min(height, s.y);
                }
            }
            return height;
        }

        // 5x5 binomial blur (1 4 6 4 1 per axis, sum 256). Each axis pairs taps -2,-1 and +1,+2 into one bilinear
        // sample at -1.2 / +1.2 texels with weight 5, so the 25 point samples become 9 bilinear ones.
        half4 Blur(TEXTURE2D_PARAM(tex, samplerTex), float2 uv, float2 texel)
        {
            const float o = 1.2;
            half4 sum = 0;

            sum += SAMPLE_TEXTURE2D(tex, samplerTex, uv + texel * float2(-o, -o)) * 25;
            sum += SAMPLE_TEXTURE2D(tex, samplerTex, uv + texel * float2( 0, -o)) * 30;
            sum += SAMPLE_TEXTURE2D(tex, samplerTex, uv + texel * float2(+o, -o)) * 25;

            sum += SAMPLE_TEXTURE2D(tex, samplerTex, uv + texel * float2(-o,  0)) * 30;
            sum += SAMPLE_TEXTURE2D(tex, samplerTex, uv)                          * 36;
            sum += SAMPLE_TEXTURE2D(tex, samplerTex, uv + texel * float2(+o,  0)) * 30;

            sum += SAMPLE_TEXTURE2D(tex, samplerTex, uv + texel * float2(-o, +o)) * 25;
            sum += SAMPLE_TEXTURE2D(tex, samplerTex, uv + texel * float2( 0, +o)) * 30;
            sum += SAMPLE_TEXTURE2D(tex, samplerTex, uv + texel * float2(+o, +o)) * 25;

            sum /= 256.0;

            // Alpha is the shadow height (ShadowHeight.hlsl), where 0 means every height. Averaged, the edge of a low
            // shadow (near its tip) mixes with the cleared texels around it and rounds to 0, so its soft edge would
            // darken sprites at every height. Inside a shadow keep the texel's own height; the soft fringe outside
            // every shadow takes the height of the shadowed texels around it (FringeShadowHeight). The highest height
            // around gave a low shadow the height of a tall one two texels away, so the player's shadow touching a
            // wall's foot next to the wall's own shadow darkened the whole wall.
            if (_SpriteDataLighting > 0.5)
            {
                const half4 center = SAMPLE_TEXTURE2D_LOD(tex, samplerTex, uv, 0);
                sum.a = center.r > 0 ? center.a : FringeShadowHeight(TEXTURE2D_ARGS(tex, samplerTex), uv, texel);
            }

            return sum;
        }

        // Copy of the working texture for the overhead resolve (passes 3 and 4).
        TEXTURE2D(_ShadowResolveSource);

        ENDHLSL

        // Pass 0: full screen blur, drawn with Blit.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings IN) : SV_TARGET
            {
                return Blur(TEXTURE2D_ARGS(_MainTex, sampler_ShadowBlur_linear_clamp), IN.uv, _MainTex_TexelSize.xy);
            }
            ENDHLSL
        }

        // Pass 1: blur of a light's area only. Drawn as a world space quad with the camera matrices, so it covers the
        // same pixels the light reads. A pixel reads the working texture texel it covers.
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings IN) : SV_TARGET
            {
                float2 uv = IN.positionHCS.xy * _ShadowAreaTexelSize.xy;
                return Blur(TEXTURE2D_ARGS(_ShadowWorkingTex, sampler_ShadowBlur_linear_clamp), uv, _ShadowAreaTexelSize.xy);
            }
            ENDHLSL
        }

        // Pass 2: clears a light's area in the working texture and its caster ID target (ShadowCasterID.hlsl).
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings IN, out float4 casterIDs : SV_Target1) : SV_Target0
            {
                casterIDs = 0;
                return 0;
            }
            ENDHLSL
        }


        // Pass 3: Overhead shadows
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Varyings vert(uint vertexID : SV_VertexID)
            {
                Varyings OUT;
                OUT.positionHCS = GetFullScreenTriangleVertexPosition(vertexID);
                OUT.uv = 0;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                const half4 s = LOAD_TEXTURE2D(_ShadowResolveSource, uint2(IN.positionHCS.xy));
                const half g = saturate(s.g - 0.5 * s.b);
                return g > 0 ? half4(s.r, g, 0, s.a) : 0;
            }
            ENDHLSL
        }
    }
}
