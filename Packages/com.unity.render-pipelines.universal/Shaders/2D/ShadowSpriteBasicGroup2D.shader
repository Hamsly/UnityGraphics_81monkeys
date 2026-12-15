Shader "Hidden/ShadowSpriteBasicGroup2D"
{
    Properties
    {
        _MainTex("Texture", 2D) = "white" {}
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" }

        Cull Off
        // Anterra fork: Max keeps the highest shadow height in alpha (ShadowHeight.hlsl) and the caster ID range in
        // the second target (ShadowCasterID.hlsl), and stops overlapping shadows from adding up.
        BlendOp Max
        Blend One One
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ShadowsShared.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/ShadowHeight.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/ShadowCasterID.hlsl"

            struct Attributes
            {
                float3 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float2 uv_tex : TEXCOORD1;
            };

            struct Varyings
            {
                float4 vertex : SV_POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                float2 uv_tex : TEXCOORD1;
            };


            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_ST;

            TEXTURE2D(_ShadowTexture);
            SAMPLER(sampler_point_clamp);
            float4 _ShadowTexture_ST;

            uniform float3 _LightPos;
            uniform float3 _ShadowCenter;
            uniform float4 _ShadowUVRect; // x = uMin, y = vMin, z = uMax, w = vMax

            Varyings vert (Attributes v)
            {
                float3 vertexWS = TransformObjectToWorld(v.vertex);  // This should be in world space
                vertexWS.z = _ShadowCenter.z + v.vertex.z;

                float3 lightDir;
                lightDir.xy = _LightPos.xy - vertexWS.xy;
                lightDir.z = 0;

                const float shadowHeightTest = clamp(ceil(_LightPos.z - _ShadowCenter.z), 0, 1);

                // Prevent tall flat casters from reaching _LightPos.z
                float clampedZ = min(vertexWS.z, _LightPos.z - 0.04);
                const float _BaseOffset = min(ProjectionDistance(float3(vertexWS.xy, clampedZ), _LightPos) * clampedZ, 100.0);

                // Start of code to see if this point should be extruded
                const float3 lightDirection = normalize(lightDir);

                const float3 offset =  (_BaseOffset * -lightDirection);

                const float3 position = vertexWS + offset;

                Varyings o;
                o.vertex = TransformWorldToHClip(position);

                // RGB - R is shadow value (to support soft shadows), G is Self Shadow Mask, B is No Shadow Mask
                o.color.r = shadowHeightTest;  // v.color;
                o.color.g = 0.5;
                o.color.b = 0;
                // A flat sprite shades what stands below it up to its own height.
                o.color.a = EncodeShadowHeight(max(0, vertexWS.z));

                float2 atlasUV = lerp(_ShadowUVRect.xy, _ShadowUVRect.zw, v.uv_tex);
                o.uv_tex = TRANSFORM_TEX(atlasUV, _ShadowTexture);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);

                return o;
            }

            float4 frag (Varyings i, out float4 casterID : SV_Target1) : SV_Target0
            {
                clip(i.color.r - 1);
                float4 main = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                float4 col = i.color;

                float2 shadowUV = clamp(i.uv_tex.xy, _ShadowUVRect.xy, _ShadowUVRect.zw);
                const float aa = SAMPLE_TEXTURE2D(_ShadowTexture, sampler_point_clamp, shadowUV).a;

                clip(aa - 0.1);
                col.g = main.a * col.g * aa;
                col.r = aa;
                casterID = EncodeShadowCasterID(_ShadowCasterID);
                return col;
            }
            ENDHLSL
        }
        /*
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float3 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 vertex : SV_POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;

            Varyings vert (Attributes v)
            {
                Varyings o;
                o.vertex = TransformObjectToHClip(v.vertex);

                // RGB - R is shadow value (to support soft shadows), G is Self Shadow Mask, B is No Shadow Mask
                o.color.r = 0;
                o.color.g = 0.5;
                o.color.b = 1;

                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                half4 main = tex2D(_MainTex, i.uv);
                half4 color = i.color;
                color.b = 1 - main.a;

                return color;
            }
            ENDHLSL
        }
        */
    }
}
