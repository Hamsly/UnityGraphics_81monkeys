Shader "Hidden/ShadowMeshGroup2D"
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
        // the second target (ShadowCasterID.hlsl), and stops overlapping parts of one shadow from adding up.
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
                float4 tangent: TANGENT;
                float2 uv : TEXCOORD0;
                float2 uv_tex : TEXCOORD1;
                float4 extrusion : COLOR;
            };

            struct Varyings
            {
                float4 vertex : SV_POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                // Anterra fork: xy = ground position, z = distance from the light to the caster point, w = caster top.
                float4 heightInfo : TEXCOORD1;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;


            //uniform sampler2D _ShadowImage;
            uniform float3 _LightPos;
            uniform float _ShadowHeight;
            uniform float3 _ShadowCenter;
            uniform float _FalloffRate;

            Varyings vert (Attributes v)
            {
                Varyings o;
                float3 vertexWS = TransformObjectToWorld(v.vertex);  // This should be in world space

                float3 lightDir;
                lightDir.xy = _LightPos.xy - vertexWS.xy;
                lightDir.z = 0;

                const float shadowHeightTest = clamp(ceil(_LightPos.z - _ShadowCenter.z), 0, 1);

                /// Calculate the projection distance of the bottom of the shadow
                float3 botVert = vertexWS;
                botVert.z = _ShadowCenter.z;
                const float _BaseOffset = ProjectionDistance(botVert, _LightPos) * botVert.z;

                /// Calculate the projection distance of the top of the shadow
                float3 topVert = botVert;
                topVert.z += _ShadowHeight;
                const float _ProjectionOffset = ProjectionDistance(topVert, _LightPos) * topVert.z;

                // Start of code to see if this point should be extruded
                const float3 lightDirection = normalize(lightDir);

                const float3 worldTangent = TransformObjectToWorldDir(v.tangent.xyz);
                const float sharedShadowTest = saturate(ceil(-dot(lightDirection, worldTangent)));

                const float3 o1 = (sharedShadowTest * (_ProjectionOffset * -lightDirection));
                const float3 o2 = ((1 - sharedShadowTest) * (_BaseOffset * -lightDirection));

                const float3 position = vertexWS + o1 + o2;

                o.vertex = TransformWorldToHClip(position);

                // RGB - R is shadow value (to support soft shadows), G is Self Shadow Mask, B is No Shadow Mask
                o.color.r = shadowHeightTest;//(1 - (length(position - vertexWS.xy) / max(_ProjectionOffset, _FalloffRate))) * shadowHeightTest;  // v.color;
                o.color.g = 0.5;
                o.color.b = 0;
                o.color.a = 0; // per pixel in frag
                o.heightInfo = float4(position.xy, distance(vertexWS.xy, _LightPos.xy), max(0, _ShadowCenter.z) + _ShadowHeight);

                o.uv = TRANSFORM_TEX(v.uv, _MainTex);

                return o;
            }

            float4 frag (Varyings i, out float4 casterID : SV_Target1) : SV_Target0
            {
                clip(i.color.r - 1);

                float4 main = tex2D(_MainTex, i.uv);
                float4 col = i.color;
                col.g = main.a * col.g;

                // Height the shadow reaches on a sprite standing here (ShadowHeight.hlsl).
                col.a = EncodeShadowHeight(ShadowRayHeight(distance(i.heightInfo.xy, _LightPos.xy), i.heightInfo.z, i.heightInfo.w, _LightPos.z));

                casterID = EncodeShadowCasterID(_ShadowCasterID);
                return col;
            }
            ENDHLSL
        }

        // Anterra fork: pass 1 draws a StaticShadowMeshBatch, several casters merged in world space. Same as pass 0,
        // but each vertex carries its caster's _ShadowCenter (xyz) and _ShadowHeight (w) in TEXCOORD2 and its
        // _ShadowCasterID in TEXCOORD3.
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
                float4 tangent: TANGENT;
                float2 uv : TEXCOORD0;
                float4 shadowInfo : TEXCOORD2;
                float casterID : TEXCOORD3;
            };

            struct Varyings
            {
                float4 vertex : SV_POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                // Anterra fork: xy = ground position, z = distance from the light to the caster point, w = caster top.
                float4 heightInfo : TEXCOORD1;
                nointerpolation float casterID : TEXCOORD2;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;

            uniform float3 _LightPos;

            Varyings vert (Attributes v)
            {
                Varyings o;
                float3 vertexWS = TransformObjectToWorld(v.vertex);
                const float3 shadowCenter = v.shadowInfo.xyz;
                const float shadowHeight = v.shadowInfo.w;

                float3 lightDir;
                lightDir.xy = _LightPos.xy - vertexWS.xy;
                lightDir.z = 0;

                const float shadowHeightTest = clamp(ceil(_LightPos.z - shadowCenter.z), 0, 1);

                float3 botVert = vertexWS;
                botVert.z = shadowCenter.z;
                const float _BaseOffset = ProjectionDistance(botVert, _LightPos) * botVert.z;

                float3 topVert = botVert;
                topVert.z += shadowHeight;
                const float _ProjectionOffset = ProjectionDistance(topVert, _LightPos) * topVert.z;

                const float3 lightDirection = normalize(lightDir);

                const float3 worldTangent = TransformObjectToWorldDir(v.tangent.xyz);
                const float sharedShadowTest = saturate(ceil(-dot(lightDirection, worldTangent)));

                const float3 o1 = (sharedShadowTest * (_ProjectionOffset * -lightDirection));
                const float3 o2 = ((1 - sharedShadowTest) * (_BaseOffset * -lightDirection));

                const float3 position = vertexWS + o1 + o2;

                o.vertex = TransformWorldToHClip(position);

                o.color.r = shadowHeightTest;
                o.color.g = 0.5;
                o.color.b = 0;
                o.color.a = 0; // per pixel in frag
                o.heightInfo = float4(position.xy, distance(vertexWS.xy, _LightPos.xy), max(0, shadowCenter.z) + shadowHeight);
                o.casterID = v.casterID;

                o.uv = TRANSFORM_TEX(v.uv, _MainTex);

                return o;
            }

            float4 frag (Varyings i, out float4 casterID : SV_Target1) : SV_Target0
            {
                clip(i.color.r - 1);

                float4 main = tex2D(_MainTex, i.uv);
                float4 col = i.color;
                col.g = main.a * col.g;

                // Height the shadow reaches on a sprite standing here (ShadowHeight.hlsl).
                col.a = EncodeShadowHeight(ShadowRayHeight(distance(i.heightInfo.xy, _LightPos.xy), i.heightInfo.z, i.heightInfo.w, _LightPos.z));

                casterID = EncodeShadowCasterID(i.casterID);
                return col;
            }
            ENDHLSL
        }
        /*
        Pass
        {
            Stencil
            {
                Ref [_ShadowStencilGroup]
                Comp NotEqual
                Pass Replace
                Fail Keep
            }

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
                // Anterra fork: xy = ground position, z = distance from the light to the caster point, w = caster top.
                float4 heightInfo : TEXCOORD1;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;

            Varyings vert (Attributes v)
            {
                Varyings o;
                o.vertex = TransformObjectToHClip(v.vertex);

                // RGB - R is shadow value (to support soft shadows), G is Self Shadow Mask, B is No Shadow Mask
                o.color = 0;// 1;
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
