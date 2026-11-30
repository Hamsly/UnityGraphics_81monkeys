#ifndef ANTERRA_SHADOW_CASTER_ID_INCLUDED
#define ANTERRA_SHADOW_CASTER_ID_INCLUDED

// Anterra fork: shadow caster IDs, which replace the stencil shadow groups.
//
// While a light's shadows are drawn, a second render target (_ShadowCasterIDs, two 16 bit channels cleared to 0 and
// blended with Max like the shadow texture) collects for each pixel the lowest and highest ID of the shadows covering
// it: r = 1 - lowest, g = highest. A caster's silhouette then removes the shadow from its own sprite only where every
// shadow there is its own (lowest == highest == its ID), so other casters' shadows stay on it. Unlike the stencil
// groups this doesn't depend on draw order, so casters of different groups can share a draw. The members of a
// CompositeShadowCaster2D share its ID.
//
// Shadow shaders write the shadow texture with "BlendOp Max" and output EncodeShadowCasterID to SV_Target1.

// ID of the caster being drawn, set by ShadowRendering before each draw of a single caster. Not a material property.
float _ShadowCasterID;

float4 EncodeShadowCasterID(float id)
{
    return float4(1 - id, id, 0, 0);
}

// The lowest and highest IDs of the shadows on the working texture, while silhouettes are drawn.
TEXTURE2D(_ShadowCasterIDs);

// True if this working texture pixel has shadows and all of them are cast by the caster with this ID.
bool OnlyShadowOfCaster(float4 positionCS, float id)
{
    const float2 ids = LOAD_TEXTURE2D(_ShadowCasterIDs, uint2(positionCS.xy)).rg;
    const float n = round(id * 65535.0);
    return round((1 - ids.r) * 65535.0) == n && round(ids.g * 65535.0) == n;
}

#endif
