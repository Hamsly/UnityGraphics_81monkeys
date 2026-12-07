Shader "Hidden/Shadow2DRemoveSelf"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }

        Cull Off
        // Anterra fork: drawn after all shadows of the light, with the same Max blending.
        BlendOp Max
        Blend One One
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/ShadowCasterID.hlsl"

            struct Attributes
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float2 uv : TEXCOORD0;
                float4 vertex : SV_POSITION;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float  _ReceivesShadows;

            Varyings vert (Attributes v)
            {
                Varyings o;
                o.vertex = TransformObjectToHClip(v.vertex.xyz);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                // Anterra fork: removes the shadow only where every shadow is the caster's own (ShadowCasterID.hlsl).
                if (!OnlyShadowOfCaster(i.vertex, _ShadowCasterID))
                    discard;

                half4 main = tex2D(_MainTex, i.uv);

                half4 col;
                col.r = 0;
                col.g = 0;
                col.b = main.a;
                col.a = 0;
                return col;
            }
            ENDHLSL
        }

        // Anterra fork: pass 1, every caster's silhouette at once from the sprite data pre-pass. Drawn as a world space
        // quad covering the camera. Removes the shadow where the topmost silhouette (_SpriteDataOwnerTexture, see
        // SpriteDataOwner) is the only caster of the shadow there, as pass 0 does for one caster's renderers.
        Pass
        {
            Name "Owners"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/SpriteData.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/ShadowCasterID.hlsl"

            TEXTURE2D(_SpriteDataOwnerTexture);

            struct Attributes
            {
                float3 vertex : POSITION;
            };

            struct Varyings
            {
                float4 vertex : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings vert (Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.vertex);
                o.vertex = TransformWorldToHClip(o.positionWS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                const float owner = SAMPLE_TEXTURE2D_LOD(_SpriteDataOwnerTexture, sampler_SpriteData_point_clamp, SpriteDataScreenUV(i.positionWS), 0).r;
                if (owner <= 0 || !OnlyShadowOfCaster(i.vertex, owner))
                    discard;

                return half4(0, 0, 1, 0);
            }
            ENDHLSL
        }
    }
}
