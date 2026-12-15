Shader "Hidden/ShadowSpriteGroup2D"
{
    Properties
    {
        _MainTex("Texture", 2D) = "white" {}
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ShadowsShared.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/ShadowHeight.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/ShadowCasterID.hlsl"

    struct Varyings
    {
        float4 vertex : SV_POSITION;
        float4 color : COLOR;
        float2 uv : TEXCOORD0;
        float3 uv_tex : TEXCOORD1;
        float3 positionWS : TEXCOORD2;
        // Anterra fork: xy = the caster's shadow center, z = its top, w = its shadow caster ID.
        nointerpolation float4 caster : TEXCOORD3;
        nointerpolation float4 uvRect : TEXCOORD4;
    };

    // One point per caster: its shadow center, _ShadowInfo (x = width, y = height, z = direction, w = base point) and ID.
    struct GeomData
    {
        float4 vertex : POSITION;
        float2 uv : TEXCOORD0;
        float4 info : TEXCOORD1;
        float casterID : TEXCOORD2;
        float4 uvRect : TEXCOORD3;
    };

    SAMPLER(sampler_MainTex);
    TEXTURE2D(_MainTex);
    float4 _MainTex_ST;

    SAMPLER(sampler_point_clamp);
    TEXTURE2D(_ShadowTexture);
    float4 _ShadowTexture_ST;

    uniform float3 _LightPos;
    uniform float4 _ShadowInfo;
    uniform float3 _ShadowCenter;
    uniform float4 _ShadowUVRect;

    Varyings newShadowVertex(float alpha, float3 vertexPos,float2 uv)
    {
        // Already in world space
        float3 vertexWS = vertexPos;

        float3 lightDir;
        lightDir.xy = _LightPos.xy - vertexWS.xy;
        lightDir.z = 0;

        // Prevent tall casters (like trees) from reaching _LightPos.z and exploding ProjectionDistance
        float maxZ = _LightPos.z - 0.04;
        float clampedZ = min(vertexWS.z, maxZ);
        const float _BaseOffset = min(ProjectionDistance(float3(vertexWS.xy, clampedZ), _LightPos) * clampedZ, 100.0);

        // Start of code to see if this point should be extruded
        const float3 lightDirection = normalize(lightDir);

        float3 offset =  (_BaseOffset * -lightDirection);

        float3 position = vertexWS + offset;
        position.z = 0;

        Varyings v;
        v.vertex = TransformWorldToHClip(position);
        v.positionWS = position;

        v.uv = TRANSFORM_TEX(uv, _MainTex);
        v.uv_tex = float3(0,0,0);
        v.uvRect = float4(0, 0, 1, 1);
        // RGB - R is shadow value (to support soft shadows), G is Self Shadow Mask, B is No Shadow Mask
        v.color = alpha;
        v.color.g = 0.5;
        v.color.b = 0;
        v.caster = 0;

        return v;
    }

    float2 lineIntersection(float2 s1, float2 e1, float2 s2, float2 e2)
    {
        const float a1 = e1.y - s1.y;
        const float b1 = s1.x - e1.x;
        const float c1 = a1 * s1.x + b1 * s1.y;

        const float a2 = e2.y - s2.y;
        const float b2 = s2.x - e2.x;
        const float c2 = a2 * s2.x + b2 * s2.y;

        const float delta = a1 * b2 - a2 * b1;
        if (abs(delta) < 1e-6)
            return (s1 + e1 + s2 + e2) * 0.25;

        return float2((b2 * c1 - b1 * c2) / delta, (a1 * c2 - a2 * c1) / delta);
    }

    float InvLerp(float a, float b, float v)
    {
        return (v - a) / (b - a);
    }

    [maxvertexcount(4)]
    void geom(point GeomData input[1], inout TriangleStream<Varyings> triStream)
    {
        const float4 info = input[0].info;

        //Shadow Height Test
        const float aa = clamp(ceil(_LightPos.z - input[0].vertex.z), 0, 1);

        const float3 offset = float3(cos(info.z) * info.x * 0.5,sin(info.z) * info.x * 0.5,0);


        const float shadowTop = info.y + input[0].vertex.z;
        float lightZDiff =  clamp(InvLerp(input[0].vertex.z,shadowTop,_LightPos.z),0,1);

        Varyings v0 = newShadowVertex(aa,(input[0].vertex.xyz + offset),input[0].uv);
        Varyings v1 = newShadowVertex(aa,(input[0].vertex.xyz + offset) + float3(0,0,info.y),input[0].uv);
        Varyings v2 = newShadowVertex(aa,(input[0].vertex.xyz - offset) + float3(0,0,info.y),input[0].uv);
        Varyings v3 = newShadowVertex(aa,(input[0].vertex.xyz - offset),input[0].uv);


        const float2 intersect = lineIntersection(v0.vertex.xy,v2.vertex.xy,v1.vertex.xy,v3.vertex.xy);

        const float d0 = max(distance(v0.vertex.xy,intersect), 0.0001);
        const float d1 = max(distance(v1.vertex.xy,intersect), 0.0001);
        const float d2 = max(distance(v2.vertex.xy,intersect), 0.0001);
        const float d3 = max(distance(v3.vertex.xy,intersect), 0.0001);

        const float4 uvRect = input[0].uvRect;

        // Remap horizontal [0, 1] -> [r.x, r.z]
        // and vertical [info.w, lightZDiff] -> [r.y, r.w]
        float uLeft  = uvRect.x;
        float uRight = uvRect.z;
        float vBase  = lerp(uvRect.y, uvRect.w, info.w);
        float vTop   = lerp(uvRect.y, uvRect.w, lightZDiff);

        const float3 uvq0 = float3(uRight, vBase, 1) * ((d0 + d2) / d2);
        const float3 uvq1 = float3(uRight, vTop,  1) * ((d1 + d3) / d3);
        const float3 uvq2 = float3(uLeft,  vTop,  1) * ((d2 + d0) / d0);
        const float3 uvq3 = float3(uLeft,  vBase, 1) * ((d3 + d1) / d1);

        v0.uv_tex = uvq0;
        v1.uv_tex = uvq1;
        v2.uv_tex = uvq2;
        v3.uv_tex = uvq3;

        const float4 caster = float4(input[0].vertex.xy, info.y + max(0, input[0].vertex.z), input[0].casterID);
        v0.caster = caster;
        v1.caster = caster;
        v2.caster = caster;
        v3.caster = caster;

        v0.uvRect = uvRect;
        v1.uvRect = uvRect;
        v2.uvRect = uvRect;
        v3.uvRect = uvRect;

        /// Triangle Strip 0-1-3-2
        triStream.Append(v0);
        triStream.Append(v1);
        triStream.Append(v3);
        triStream.Append(v2);
    }

    float4 frag (Varyings i, out float4 casterID : SV_Target1) : SV_Target0
    {
        if (isnan(i.color.r) || i.color.r < 1.0) discard;

        float4 main = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
        float4 col = i.color;

        //float2 shadowUV = i.uv_tex.xy / max(i.uv_tex.z, 1e-5);
        //shadowUV = clamp(shadowUV, i.uvRect.xy, i.uvRect.zw);
        float2 shadowUV = saturate(i.uv_tex.xy / max(i.uv_tex.z, 1e-5));
        const float aa = SAMPLE_TEXTURE2D(_ShadowTexture, sampler_point_clamp, shadowUV).a;
        if (isnan(aa) || aa < 0.1) discard;

        col.r = aa;
        col.g = main.a * col.g * aa;

        // Height the shadow reaches on a sprite standing here (ShadowHeight.hlsl), from the sprite's top.
        col.a = EncodeShadowHeight(ShadowRayHeight(distance(i.positionWS.xy, _LightPos.xy), distance(i.caster.xy, _LightPos.xy), i.caster.z, _LightPos.z));

        casterID = EncodeShadowCasterID(i.caster.w);

        return col;
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType"="Opaque" }

        Cull Off
        // Anterra fork: Max keeps the highest shadow height in alpha (ShadowHeight.hlsl) and the caster ID range in
        // the second target (ShadowCasterID.hlsl), and stops overlapping shadows from adding up.
        BlendOp Max
        Blend One One
        ZWrite Off

        // Pass 0: one caster, drawn as a single procedural point with its values in globals.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma geometry geom

            GeomData vert (uint vertexID : SV_VertexID)
            {
                GeomData o;
                o.vertex = float4(_ShadowCenter, 0);
                o.uv = float2(0, 0);
                o.info = _ShadowInfo;
                o.casterID = _ShadowCasterID;
                return o;
            }
            ENDHLSL
        }

        // Anterra fork: pass 1 draws a StaticShadowSpriteBatch, a point mesh with one vertex per caster: the shadow
        // center as its position, _ShadowInfo in TEXCOORD1 and the caster ID in TEXCOORD2.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma geometry geom

            struct Attributes
            {
                float3 vertex : POSITION;
                float4 info : TEXCOORD1;
                float casterID : TEXCOORD2;
                float4 uvRect : TEXCOORD3;
            };

            GeomData vert (Attributes v)
            {
                GeomData o;
                o.vertex = float4(v.vertex, 0);
                o.uv = 0;
                o.info = v.info;
                o.casterID = v.casterID;
                o.uvRect = v.uvRect;
                return o;
            }
            ENDHLSL
        }
    }
}
