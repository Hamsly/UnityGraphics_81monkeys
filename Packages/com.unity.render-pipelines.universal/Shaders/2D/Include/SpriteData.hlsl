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

#endif
