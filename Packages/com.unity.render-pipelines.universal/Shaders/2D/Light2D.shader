Shader "Hidden/Light2D"
{
    Properties
    {
        [HideInInspector] _SrcBlend("__src", Float) = 1.0
        [HideInInspector] _DstBlend("__dst", Float) = 0.0
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Blend [_SrcBlend][_DstBlend]
            ZWrite Off
            ZTest Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local USE_NORMAL_MAP __
            #pragma multi_compile_local USE_SHADOW_MAP __
            #pragma multi_compile_local USE_ADDITIVE_BLENDING __
            #pragma multi_compile_local USE_VOLUMETRIC __
            #pragma multi_compile_local USE_POINT_LIGHT_COOKIES __
            #pragma multi_compile_local LIGHT_QUALITY_FAST __
            #pragma multi_compile_fragment _LIGHT_LAYERS __

            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/ShapeLightShared.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/LightingUtility.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonLighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/SpriteData.hlsl"

            struct Attributes
            {
                float3 positionOS   : POSITION;
                float4 color        : COLOR;
                float2 uv           : TEXCOORD0;
            };

            struct Varyings
            {
                float4  positionCS  : SV_POSITION;
                half4   color       : COLOR;
                half2   uv          : TEXCOORD0;
                half2   lookupUV    : TEXCOORD1;  // This is used for light relative direction

                SHADOW_COORDS(TEXCOORD2)
                NORMALS_LIGHTING_COORDS(TEXCOORD3, TEXCOORD4)
                LIGHT_OFFSET(TEXCOORD5)
                float3  positionWS  : TEXCOORD6;  // Anterra fork: deferred point lights
            };

            TEXTURE2D(_CookieTex);          // This can either be a sprite texture uv or a falloff texture
            SAMPLER(sampler_CookieTex);

            TEXTURE2D(_FalloffLookup);
            SAMPLER(sampler_FalloffLookup);

            TEXTURE2D(_LightLookup);
            SAMPLER(sampler_LightLookup);
            half4 _LightLookup_TexelSize;

            TYPED_TEXTURE2D_X(uint, _CameraRenderingLayersTexture);

#if USE_POINT_LIGHT_COOKIES
            TEXTURE2D(_PointLightCookieTex);
            SAMPLER(sampler_PointLightCookieTex);
#endif

            NORMALS_LIGHTING_VARIABLES
            SHADOW_VARIABLES
            UNITY_LIGHT2D_DATA

            half _InverseHDREmulationScale;

            Varyings vert_shape_shared(float3 position, Attributes a, PerLight2D light)
            {
                Varyings o = (Varyings)0;

                o.positionCS = TransformObjectToHClip(position);
                o.color = _L2D_COLOR * _InverseHDREmulationScale;
                o.color.a = a.color.a;
#if USE_VOLUMETRIC
                o.color.a = _L2D_COLOR.a * _L2D_VOLUME_OPACITY;
#endif
                // If Sprite use UV.
                o.uv = (_L2D_LIGHT_TYPE == 2) ? a.uv : float2(a.color.a, _L2D_FALLOFF_INTENSITY);

                float4 worldSpacePos;
                worldSpacePos.xyz = TransformObjectToWorld(position);
                worldSpacePos.w = 1;
                TRANSFER_NORMALS_LIGHTING(o, worldSpacePos, _L2D_POSITION.xyz, _L2D_POSITION.w)
                TRANSFER_SHADOWS(o)

                return o;
            }


            Varyings vert_provider(Attributes a, PerLight2D light)
            {
                return vert_shape_shared(a.positionOS, a, light);
            }


            Varyings vert_shape(Attributes a, PerLight2D light)
            {
                Varyings o = (Varyings)0;
                float3 positionOS = a.positionOS;

                positionOS.x = positionOS.x + _L2D_FALLOFF_DISTANCE * a.color.r;
                positionOS.y = positionOS.y + _L2D_FALLOFF_DISTANCE * a.color.g;

                return vert_shape_shared(positionOS, a, light);
            }

            Varyings vert_point(Attributes a, PerLight2D light)
            {
                Varyings output = (Varyings)0;
                output.uv = a.uv;

                float4 worldSpacePos;
                worldSpacePos.xyz = TransformObjectToWorld(a.positionOS);
                worldSpacePos.w = 1;

#if !USE_VOLUMETRIC
                // Anterra fork: with deferred sprite lighting the light covers every pixel whose lighting point is in
                // its range, so its square is drawn axis aligned and stretched upwards by the tallest sprite height.
                // The mesh is a fan around the center with its corners at (+-1, +-1).
                if (_SpriteDataLighting > 0.5)
                {
                    const float3 center = TransformObjectToWorld(float3(0, 0, 0));
                    const float radius = length(float3(UNITY_MATRIX_M._m00, UNITY_MATRIX_M._m10, UNITY_MATRIX_M._m20));
                    const float2 corner = sign(a.positionOS.xy);
                    worldSpacePos.xyz = float3(center.xy + corner * radius, center.z);
                    if (corner.y > 0)
                        worldSpacePos.y += _SpriteDataMaxHeight;
                }
#endif

                output.positionCS = TransformWorldToHClip(worldSpacePos.xyz);
                output.positionWS = worldSpacePos.xyz;

                float4 lightSpacePos = mul(_L2D_INVMATRIX, worldSpacePos);
                float halfTexelOffset = 0.5 * _LightLookup_TexelSize.x;
                output.lookupUV = 0.5 * (lightSpacePos.xy + 1) + halfTexelOffset;

                TRANSFER_NORMALS_LIGHTING(output, worldSpacePos, _L2D_POSITION.xyz, _L2D_POSITION.w)
                TRANSFER_SHADOWS(output)
                return output;
            }

            Varyings vert(Attributes attributes)
            {
                PerLight2D light;
#if USE_STRUCTURED_BUFFER_FOR_LIGHT2D_DATA
                light = GetPerLight2D(attributes.color);
#endif

                switch (_L2D_LIGHT_TYPE)
                {
                    case 0:
                    case 1:
                    case 2:
                    {
                        Varyings v = vert_shape(attributes, light);
                        v.lightOffset = attributes.color;
                        return v;
                    }
                    break;
                    case 3:
                    {
                        Varyings v = vert_point(attributes, light);
                        v.lightOffset = attributes.color;
                        return v;
                    }
                    break;
                    case 5:
                    {
                        Varyings v = vert_provider(attributes, light);
                        v.lightOffset = attributes.color;
                        return v;
                    }

                }

                Varyings v = (Varyings)0;
                return v;
            }

            FragmentOutput frag_shape(Varyings i, PerLight2D light)
            {
                half4 lightColor = i.color;
                if (_L2D_LIGHT_TYPE == 2)
                {
                    half4 cookie = SAMPLE_TEXTURE2D(_CookieTex, sampler_CookieTex, i.uv);
#if USE_ADDITIVE_BLENDING
                    lightColor *= cookie * cookie.a;
#else
                    lightColor *= cookie;          
#endif
                }
                else
                {  
#if USE_ADDITIVE_BLENDING
                    lightColor *= SAMPLE_TEXTURE2D(_FalloffLookup, sampler_FalloffLookup, i.uv).r;
#elif USE_VOLUMETRIC
                    lightColor.a = i.color.a * SAMPLE_TEXTURE2D(_FalloffLookup, sampler_FalloffLookup, i.uv).r;
#else
                    lightColor.a = SAMPLE_TEXTURE2D(_FalloffLookup, sampler_FalloffLookup, i.uv).r;
#endif
                }

#if !USE_VOLUMETRIC
                APPLY_NORMALS_LIGHTING(i, lightColor, _L2D_POSITION.xyz, _L2D_POSITION.w);
#endif

#if USE_SHADOW_MAP
                APPLY_SHADOWS(i, lightColor, _L2D_SHADOW_INTENSITY);
#endif

                return ToFragmentOutput(lightColor);
            }

            FragmentOutput frag_point(Varyings i, PerLight2D light)
            {
                // Height of this pixel above the point it is lit at (see ShadowHeight.hlsl).
                float spriteHeight = 0;
                // Anterra fork: surface shading factor (SpriteDataSurfaceShading).
                half surfaceShading = 1;

#if !USE_VOLUMETRIC
                // Anterra fork: deferred sprite lighting evaluates the light, and its shadow, at the point this pixel
                // takes its lighting from.
                if (_SpriteDataLighting > 0.5)
                {
                    const SpriteDataSample spriteData = SampleSpriteData(SpriteDataScreenUV(i.positionWS));
                    const float4 lightingPointWS = float4(i.positionWS.xy + spriteData.deltaWS, i.positionWS.z, 1);

                    float4 lightSpacePos = mul(_L2D_INVMATRIX, lightingPointWS);

                    // _L2D_POSITION is where the light really is. Persistent lights (sun, moon) are drawn at the
                    // origin with a huge radius instead, so their own lookup is left alone.
                    const float3 lightPositionWS = float3(_L2D_POSITION.xy, -_L2D_POSITION.z);
                    const bool drawnAtPosition = length(mul(_L2D_INVMATRIX, float4(_L2D_POSITION.xyz, 1)).xyz) < 1e-3;

                    // Fade with the distance in 3D, relative to the ground at the same spot so the ground keeps its
                    // look: d'^2 = d^2 + (h - L)^2 - L^2. Pixels at the light's height get closer, higher ones further.
                    // The lookup is radial, so the light space position is scaled by d' / d (units of the radius).
                    if (_SpriteDataLightHeight > 0.5 && drawnAtPosition)
                    {
                        const float invRadius = length(_L2D_INVMATRIX[0].xyz);
                        const float lz = max(0, lightPositionWS.z) * invRadius;
                        const float dz = (spriteData.height - max(0, lightPositionWS.z)) * invRadius;
                        const float d = length(lightSpacePos.xy);
                        const float d3 = sqrt(max(0, d * d + dz * dz - lz * lz));
                        lightSpacePos.xy = d > 1e-5 ? lightSpacePos.xy * (d3 / d) : float2(d3, 0);
                    }

                    i.lookupUV = 0.5 * (lightSpacePos.xy + 1) + 0.5 * _LightLookup_TexelSize.x;

                    const float4 lightingPointCS = TransformWorldToHClip(lightingPointWS.xyz);
                    i.shadowUV = ComputeNormalizedDeviceCoordinates(lightingPointCS.xyz / lightingPointCS.w);
                    spriteHeight = spriteData.height;

                    if (_SpriteDataSurfaceShading > 0)
                        surfaceShading = SpriteDataSurfaceShading(i.positionWS, lightPositionWS);
                }
#endif

                half4 lookupValue = SAMPLE_TEXTURE2D(_LightLookup, sampler_LightLookup, i.lookupUV);  // r = distance, g = angle, b = x direction, a = y direction

                // Inner Radius
                half attenuation = saturate(_L2D_INNER_RADIUS_MULT * lookupValue.r);   // This is the code to take care of our inner radius

                // Spotlight
                half isFullSpotlight = _L2D_INNER_ANGLE == 1.0f;
                half spotAttenuation = saturate((_L2D_OUTER_ANGLE - lookupValue.g + isFullSpotlight) * (1.0f / (_L2D_OUTER_ANGLE - _L2D_INNER_ANGLE)));
                attenuation = attenuation * spotAttenuation;

                half2 mappedUV;
                mappedUV.x = attenuation;
                mappedUV.y = _L2D_FALLOFF_INTENSITY;
                attenuation = SAMPLE_TEXTURE2D(_FalloffLookup, sampler_FalloffLookup, mappedUV).r;

                // Anterra fork: surface shading (1 unless deferred lighting enables it).
                attenuation *= surfaceShading;
#if !USE_ADDITIVE_BLENDING && !USE_VOLUMETRIC
                attenuation = saturate(attenuation);
#endif

                half4 lightColor = _L2D_COLOR;
#if USE_POINT_LIGHT_COOKIES
                half4 cookieColor = SAMPLE_TEXTURE2D(_PointLightCookieTex, sampler_PointLightCookieTex, i.lookupUV);
                lightColor = cookieColor * _L2D_COLOR;
#endif

#if USE_ADDITIVE_BLENDING || USE_VOLUMETRIC
                lightColor *= attenuation;
#else
                lightColor.a = attenuation;
#endif

#if !USE_VOLUMETRIC
                APPLY_NORMALS_LIGHTING(i, lightColor, _L2D_POSITION.xyz, _L2D_POSITION.w);
#endif

#if USE_SHADOW_MAP
                APPLY_SHADOWS_AT_HEIGHT(i.shadowUV, spriteHeight, lightColor, _L2D_SHADOW_INTENSITY);
#endif

#if USE_VOLUMETRIC
                lightColor *= _L2D_VOLUME_OPACITY;
#endif

                return ToFragmentOutput(lightColor * _InverseHDREmulationScale);
            }

            FragmentOutput frag(Varyings i)
            {
#if _LIGHT_LAYERS && !USE_VOLUMETRIC
                uint2 pixelCoords = i.positionCS.xy;
                uint lightLayers = _L2D_LIGHT_RENDERING_LAYER;
    
                uint meshRenderingLayers = LOAD_TEXTURE2D_X(_CameraRenderingLayersTexture, pixelCoords);
                if (!IsMatchingLightLayer(lightLayers, meshRenderingLayers))
                    discard;
#endif

                PerLight2D light;
#if USE_STRUCTURED_BUFFER_FOR_LIGHT2D_DATA
                light = GetPerLight2D(i.lightOffset);
#endif

                switch (_L2D_LIGHT_TYPE)
                {
                    case 3:
                    {
                        FragmentOutput output = frag_point(i, light);
                        return output;
                    }
                    break;
                    default:
                    {
                        FragmentOutput output = frag_shape(i, light);
                        return output;
                    }
                }
            }
            ENDHLSL
        }
    }
}
