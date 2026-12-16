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
        nointerpolation float4 caster : TEXCOORD3; // xy = center, z = topZ, w = casterID
        nointerpolation float4 uvRect : TEXCOORD4; // x = uMin, y = vMin, z = uMax, w = vMax
    };

    TEXTURE2D(_MainTex);
    SAMPLER(sampler_MainTex);
    float4 _MainTex_ST;

    TEXTURE2D(_ShadowTexture);
    SAMPLER(sampler_point_clamp);

    uniform float3 _LightPos;
    uniform float3 _ShadowCenter;
    uniform float4 _ShadowInfo;   // x = width, y = height, z = direction (rad), w = basePoint
    uniform float4 _ShadowUVRect; // x = uMin, y = vMin, z = uMax, w = vMax

    float InvLerp(float a, float b, float v)
    {
        float denom = b - a;
        return abs(denom) > 1e-6 ? (v - a) / denom : 0.0;
    }

    // Projects a single world-space point onto Z = 0 from _LightPos (with Steam Deck guard-band clamping)
    float3 ProjectShadowPoint(float3 vertexWS)
    {
        float3 lightDir;
        lightDir.xy = _LightPos.xy - vertexWS.xy;
        lightDir.z = 0.0;

        float clampedZ = min(vertexWS.z, _LightPos.z - 0.05);
        float baseOffset = min(ProjectionDistance(float3(vertexWS.xy, clampedZ), _LightPos) * clampedZ, 100.0);

        float lenSq = dot(lightDir.xy, lightDir.xy);
        float3 lightDirection = lenSq > 1e-8 ? lightDir * rsqrt(lenSq) : float3(0.0, 1.0, 0.0);

        float3 position = vertexWS + (baseOffset * -lightDirection);
        position.z = 0.0;
        return position;
    }

    // Shared vertex builder for both Pass 0 (dynamic) and Pass 1 (batched)
    // corner: xy = (-1/+1 horizontal sign, 0=bottom / 1=top), z = isStanding (1.0 = Standing, 0.0 = Flat)
    Varyings BuildShadowVaryings(float3 posOS, float2 mainUV, float3 corner, float4 info, float4 uvRect, float casterID)
    {
        Varyings o;
        o.uv = TRANSFORM_TEX(mainUV, _MainTex);
        o.uvRect = uvRect;

        if (corner.z > 0.5)
        {
            // --- STANDING SPRITE CASTER ---
            // posOS is the caster's world-space shadowCenter
            float3 centerWS = posOS;
            float aa = clamp(ceil(_LightPos.z - centerWS.z), 0.0, 1.0);

            float3 halfWidthOffset = float3(cos(info.z) * info.x * 0.5, sin(info.z) * info.x * 0.5, 0.0);
            float shadowTop = info.y + centerWS.z;
            float lightZDiff = clamp(InvLerp(centerWS.z, shadowTop, _LightPos.z), 0.0, 1.0);

            // Reconstruct the 4 unprojected world corners to compute exact trapezoid projective weights
            float3 w0 = ProjectShadowPoint(centerWS + halfWidthOffset);                        // Bottom-Right (+1, 0)
            float3 w1 = ProjectShadowPoint(centerWS + halfWidthOffset + float3(0, 0, info.y)); // Top-Right    (+1, 1)
            float3 w2 = ProjectShadowPoint(centerWS - halfWidthOffset + float3(0, 0, info.y)); // Top-Left     (-1, 1)
            float3 w3 = ProjectShadowPoint(centerWS - halfWidthOffset);                        // Bottom-Left  (-1, 0)

            // Select this vertex's projected world position
            float3 posWS = (corner.y < 0.5)
                ? ((corner.x > 0.0) ? w0 : w3)
                : ((corner.x > 0.0) ? w1 : w2);

            // Trapezoid projective UV weights (replaces geometry shader lineIntersection)
            float baseWidth = max(distance(w0.xy, w3.xy), 1e-4);
            float topWidth  = max(distance(w1.xy, w2.xy), 1e-4);
            float qBottom   = (baseWidth + topWidth) / topWidth;
            float qTop      = (baseWidth + topWidth) / baseWidth;

            float u = (corner.x > 0.0) ? uvRect.z : uvRect.x;
            float v = (corner.y < 0.5) ? lerp(uvRect.y, uvRect.w, info.w) : lerp(uvRect.y, uvRect.w, lightZDiff);
            float q = (corner.y < 0.5) ? qBottom : qTop;

            o.vertex = TransformWorldToHClip(posWS);
            o.positionWS = posWS;
            o.uv_tex = float3(u, v, 1.0) * q;
            o.color = float4(aa, 0.5, 0.0, 1.0);
            o.caster = float4(centerWS.xy, info.y + max(0.0, centerWS.z), casterID);
        }
        else
        {
            // --- FLAT SPRITE CASTER ---
            // In Pass 0, posOS is object-space and centerWS is _ShadowCenter.
            // In Pass 1 (batched), posOS is already transformed to world-space and info.xyz holds centerWS.
            float3 centerWS = (info.w > 0.5) ? info.xyz : _ShadowCenter;
            float3 vertexWS = (info.w > 0.5) ? posOS : TransformObjectToWorld(posOS);
            vertexWS.z = centerWS.z + ((info.w > 0.5) ? 0.0 : posOS.z);

            float aa = clamp(ceil(_LightPos.z - centerWS.z), 0.0, 1.0);
            float3 posWS = ProjectShadowPoint(vertexWS);

            float2 atlasUV = lerp(uvRect.xy, uvRect.zw, corner.xy);

            o.vertex = TransformWorldToHClip(posWS);
            o.positionWS = posWS;
            o.uv_tex = float3(atlasUV, 1.0);
            o.color = float4(aa, 0.5, 0.0, EncodeShadowHeight(max(0.0, vertexWS.z)));
            o.caster = float4(centerWS.xy, max(0.0, vertexWS.z), casterID);
        }

        return o;
    }

    float4 frag(Varyings i, out float4 casterID : SV_Target1) : SV_Target0
    {
        if (isnan(i.color.r) || i.color.r < 1.0)
            discard;

        float4 main = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
        float4 col = i.color;

        float2 shadowUV = i.uv_tex.xy / max(i.uv_tex.z, 1e-5);
        shadowUV = clamp(shadowUV, i.uvRect.xy, i.uvRect.zw);

        const float aa = SAMPLE_TEXTURE2D(_ShadowTexture, sampler_point_clamp, shadowUV).a;
        if (isnan(aa) || aa < 0.1)
            discard;

        col.r = aa;
        col.g = main.a * col.g * aa;

        // For Standing shadows (col.a == 1.0 sentinel), compute ray height; Flat shadows keep vertex-encoded height
        if (col.a > 0.999)
        {
            col.a = EncodeShadowHeight(ShadowRayHeight(
                distance(i.positionWS.xy, _LightPos.xy),
                distance(i.caster.xy, _LightPos.xy),
                i.caster.z,
                _LightPos.z
            ));
        }

        casterID = EncodeShadowCasterID(i.caster.w);
        return col;
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType"="Opaque" }

        Cull Off
        BlendOp Max
        Blend One One
        ZWrite Off

        // Pass 0: Unbatched dynamic caster (Standing uses shared unit quad; Flat uses local quad mesh)
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            struct Attributes
            {
                float3 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float3 corner : TEXCOORD1; // Standing: (-1/+1, 0/1, 1.0); Flat: (u01, v01, 0.0)
            };

            Varyings vert(Attributes v)
            {
                float3 pos = (v.corner.z > 0.5) ? _ShadowCenter : v.vertex;
                float4 info = (v.corner.z > 0.5) ? _ShadowInfo : float4(_ShadowCenter, 0.0);
                return BuildShadowVaryings(pos, v.uv, v.corner, info, _ShadowUVRect, _ShadowCasterID);
            }
            ENDHLSL
        }

        // Pass 1: Unified Static Batch (combines both Standing and Flat casters sharing a Sprite Atlas)
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            struct Attributes
            {
                float3 vertex : POSITION;
                float3 corner : TEXCOORD0;   // Standing: (-1/+1, 0/1, 1.0); Flat: (u01, v01, 0.0)
                float4 info : TEXCOORD1;     // Standing: (w, h, dir, basePt); Flat: (centerX, centerY, centerZ, 1.0)
                float4 uvRect : TEXCOORD2;   // Atlas rect (uMin, vMin, uMax, vMax)
                float casterID : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                return BuildShadowVaryings(v.vertex, float2(0.0, 0.0), v.corner, v.info, v.uvRect, v.casterID);
            }
            ENDHLSL
        }
    }
}
