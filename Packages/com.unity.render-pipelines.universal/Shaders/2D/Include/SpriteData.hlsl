#ifndef ANTERRA_SPRITE_DATA_INCLUDED
#define ANTERRA_SPRITE_DATA_INCLUDED

// Anterra fork: offset map decoding shared by the depth sprite shaders' lit passes and their sprite data passes, so
// both place a pixel's lighting the same way.
//
// The decoded offset is in pixels. A sprite pixel takes its lighting from the point offset.x pixels to the side and
// offset.y pixels below it, so offset.y is also its height above that point.

#include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/OffsetMapUtility.hlsl"

// Offset from a sprite pixel to the point it takes lighting from, in pixels.
// objectOffsetPixels: the renderer's _ObjectOffset in pixels. positionWSz: the sprite's world z, which raises it.
float2 SpriteLightingOffset(float4 offsetSample, float depthScale, float2 objectOffsetPixels, float positionWSz)
{
    float2 offset = depthScale * DecodeOffset(offsetSample);
    offset.x += objectOffsetPixels.x;
    offset.y += objectOffsetPixels.y - positionWSz * PIXELS_PER_UNIT;
    return offset;
}

// The depth the depth sprite shaders write for a pixel with this offset.
float SpriteOffsetDepth(float2 offset)
{
    return (offset.y + 128) / 2048.0;
}

// Screen space shift of the lighting lookup. lightingScale is the lit pass's per vertex scale (screen size of one
// pixel step along the lighting axis). With deferred lighting the light textures already hold each pixel's light at
// its lighting point, so there is no shift.
float _SpriteDataLighting;
float2 SpriteLightingUVOffset(float2 offset, float2 lightingScale)
{
    return _SpriteDataLighting > 0.5 ? 0 : offset * lightingScale;
}

// World space axis an offset is measured along. Most shaders measure it in world space (x right, y down). The ones
// using GetScale measure it in the sprite's object space; pass mul((float3x3)UNITY_MATRIX_M, float3(1, -1, 0)).xy.
#define SPRITE_LIGHTING_AXIS_WORLD float2(1, -1)

// World space vector from a sprite pixel to its lighting point.
float2 SpriteLightingDelta(float2 offset, float2 axis)
{
    return offset * axis / PIXELS_PER_UNIT;
}

// ---------------------------------------------------------------------------------------------------------------
// Sprite data texture (written by the "AnterraSpriteData" passes, read as _SpriteDataTexture)
//
// One value per screen pixel, for the topmost sprite drawn there (same sort order and depth test as the lit passes):
//   rg = world space vector from the pixel to the point it takes lighting from
//   b  = the pixel's height above that point, in world units
//   a  = 1 where a sprite covers the pixel, 0 where none does
//
// A sprite covers a pixel where its alpha is at least SPRITE_DATA_COVERAGE_ALPHA. EncodeSpriteData discards the other
// pixels, so they write neither data nor depth. The lit passes do write depth there, but in the normal frame those
// pixels never hide what is drawn after them, while in the pre-pass a fully transparent part of a sprite drawn before
// another (for example the player's quad under a tree's upper leaves) would cut a box out of it. The data passes
// still blend with "Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha" and output the 0/1 coverage as alpha, so
// a covered pixel replaces the value below it exactly.
// ---------------------------------------------------------------------------------------------------------------

#define SPRITE_DATA_COVERAGE_ALPHA 0.5

float4 EncodeSpriteData(float2 deltaWS, float alpha)
{
    clip(alpha - SPRITE_DATA_COVERAGE_ALPHA);
    return float4(deltaWS, -deltaWS.y, 1);
}

// Second target of the data passes (_SpriteDataOwnerTexture): the shadow caster ID (ShadowCasterID.hlsl) of the
// caster whose silhouette this sprite is, set on the renderer with Renderer.SetShaderUserValue by ShadowCaster2D. 0 for
// sprites that aren't a silhouette. Sprites that aren't a silhouette output alpha 0, so with the data passes' blending
// they leave the owner of the sprite behind them; a silhouette in front replaces it. The shadow pass then removes each
// caster's own shadow where its silhouette is the topmost one, instead of drawing every silhouette for every light.
float4 SpriteDataOwner()
{
    const uint owner = unity_RendererUserValue & 0xFFFF;
    return float4(owner / 65535.0, 0, 0, owner > 0 ? 1 : 0);
}

float4 SpriteDataOwner(float owner)
{
    uint id = (uint)round(owner);
    if (id == 0u)
    {
        // Fall back to unity_RendererUserValue for dynamic/tint-animated sprites
        id = unity_RendererUserValue & 0xFFFFu;
    }
    return float4((float)id / 65535.0, 0, 0, id > 0u ? 1 : 0);
}

float UnpackSpriteCasterID(inout float4 vertexColor)
{
    uint4 bytes = (uint4)round(saturate(vertexColor) * 255.0);
    uint4 lowNibbles = bytes & 15u;
    uint id = (lowNibbles.r | (lowNibbles.g << 4) | (lowNibbles.b << 8) | (lowNibbles.a << 12)) ^ 65535u;

    // Strip low 4 bits and replicate high 4 bits into low 4 bits so 0xF0 -> 0xFF (pure white = 1.0!)
    uint4 highNibbles = bytes & 240u;
    vertexColor = float4(highNibbles | (highNibbles >> 4)) / 255.0;

    return (float)id;
}

// ---------------------------------------------------------------------------------------------------------------
// Deferred sprite lighting (SpriteDeferredLighting)
//
// When _SpriteDataLighting is 1, the light textures hold, at each screen pixel, the light at that pixel's lighting
// point (read from _SpriteDataTexture) instead of the light at the pixel itself. The depth sprite shaders then sample
// the light textures at their own pixel, so SpriteLightingUVOffset returns 0.
// ---------------------------------------------------------------------------------------------------------------

// World units the point light quads extend upwards, so pixels above a light's area whose lighting point is inside it
// are drawn.
float _SpriteDataMaxHeight;

TEXTURE2D(_SpriteDataTexture);
SAMPLER(sampler_SpriteData_point_clamp);

struct SpriteDataSample
{
    float2 deltaWS;     // world space vector to the lighting point
    float height;       // height above the lighting point, world units
    bool covered;
};

// Screen uv of a world position, in the convention the sprites use to sample the light textures.
float2 SpriteDataScreenUV(float3 positionWS)
{
    const float4 positionCS = TransformWorldToHClip(positionWS);
    const float4 screenPos = ComputeScreenPos(positionCS);
    return screenPos.xy / screenPos.w;
}

SpriteDataSample SampleSpriteData(float2 screenUV)
{
    const float4 data = SAMPLE_TEXTURE2D_LOD(_SpriteDataTexture, sampler_SpriteData_point_clamp, screenUV, 0);
    SpriteDataSample s;
    s.covered = data.a > 0.5;
    s.deltaWS = s.covered ? data.rg : 0;
    s.height = s.covered ? data.b : 0;
    return s;
}

// ---------------------------------------------------------------------------------------------------------------
// Optional deferred lighting effects (SpriteDeferredLighting.heightFalloff and surfaceShading)
// ---------------------------------------------------------------------------------------------------------------

// 1 to fade point lights with the 3D distance to each pixel (its height included) instead of the ground distance.
float _SpriteDataLightHeight;

// Strength of the shading from the surface direction the sprite data implies. 0 is off.
float _SpriteDataSurfaceShading;

// World units one screen pixel covers. Orthographic cameras only, like the rest of deferred lighting.
float2 SpriteDataWorldPerPixel()
{
    return 2.0 / (abs(float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11)) * _ScreenParams.xy);
}

// The 3D point a screen pixel shows: its lighting point on the ground, raised by its height.
float3 SpriteDataSurfacePoint(float2 positionWS, float z)
{
    const SpriteDataSample s = SampleSpriteData(SpriteDataScreenUV(float3(positionWS, z)));
    return float3(positionWS + s.deltaWS, s.height);
}

// Surface direction at a pixel, from the 3D points of it and its neighbours. Ground faces up (0, 0, 1), a wall drawn
// upright faces the viewer (0, -1, 0). Each axis uses the neighbour on the side with the smaller step, so a pixel at
// the edge of a sprite doesn't take the step to whatever is drawn next to it.
float3 SpriteDataSurfaceNormalAt(float3 positionWS, float3 c, float2 step)
{
    const float3 l = SpriteDataSurfacePoint(positionWS.xy - float2(step.x, 0), positionWS.z);
    const float3 r = SpriteDataSurfacePoint(positionWS.xy + float2(step.x, 0), positionWS.z);
    const float3 d = SpriteDataSurfacePoint(positionWS.xy - float2(0, step.y), positionWS.z);
    const float3 u = SpriteDataSurfacePoint(positionWS.xy + float2(0, step.y), positionWS.z);

    const float3 dx = dot(c - l, c - l) < dot(r - c, r - c) ? c - l : r - c;
    const float3 dy = dot(c - d, c - d) < dot(u - c, u - c) ? c - d : u - c;
    const float3 n = cross(dx, dy);
    return dot(n, n) > 1e-12 ? normalize(n) : float3(0, 0, 1);
}

// Pixels the surface direction is averaged over (SpriteDeferredLighting.surfaceSmoothing). 1 is no smoothing.
float _SpriteDataSurfaceSmoothing;

// The surface direction, averaged over neighbours 1 pixel and _SpriteDataSurfaceSmoothing pixels away, so the
// pixel to pixel noise of grass blades and stepped offset maps doesn't decide it alone.
float3 SpriteDataSurfaceNormal(float3 positionWS)
{
    const float2 step = SpriteDataWorldPerPixel();
    const float3 c = SpriteDataSurfacePoint(positionWS.xy, positionWS.z);
    float3 n = SpriteDataSurfaceNormalAt(positionWS, c, step);

    const float wide = max(1, _SpriteDataSurfaceSmoothing);
    if (wide > 1.5)
        n += 2 * SpriteDataSurfaceNormalAt(positionWS, c, step * wide);

    return normalize(n);
}

// Brightness factor for a pixel lit from lightPositionWS (x, y and height). Lambert relative to the direction the
// pixel has when nothing is shaped: the ground faces up, upright sprites face the viewer. So the ground and flat walls
// keep their look (as the art was drawn), and only shaped parts change: the side of a rock facing the light gets
// brighter, the side facing away darker.
float SpriteDataSurfaceShading(float3 positionWS, float3 lightPositionWS)
{
    const float3 surface = SpriteDataSurfacePoint(positionWS.xy, positionWS.z);
    const float3 toLight = lightPositionWS - surface;
    if (dot(toLight, toLight) < 1e-8)
        return 1;

    const float3 l = normalize(toLight);
    const float3 n = SpriteDataSurfaceNormal(positionWS);

    // Faded in over the first few pixels of height: ground detail (grass, flowers) is only a pixel or two high, and the
    // direction its pixels imply is mostly noise.
    const float fade = saturate(surface.z / (4.0 * SpriteDataWorldPerPixel().y));
    const float3 unshaped = normalize(float3(0, -fade, 1 - fade));
    return max(0, 1 + _SpriteDataSurfaceShading * fade * (dot(n, l) - dot(unshaped, l)));
}

#endif
