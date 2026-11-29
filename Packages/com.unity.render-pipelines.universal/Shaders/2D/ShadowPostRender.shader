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

        Varyings vert(Attributes IN)
        {
            Varyings OUT;
            OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
            OUT.uv = TRANSFORM_TEX(IN.uv, _MainTex);
            return OUT;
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

            return sum / 256.0;
        }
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

        // Pass 2: clears color and stencil of a light's area in the working texture.
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            Blend Off

            Stencil
            {
                Ref 0
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings IN) : SV_TARGET
            {
                return 0;
            }
            ENDHLSL
        }
    }
}
