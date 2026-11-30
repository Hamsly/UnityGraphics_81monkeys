#ifndef ANTERRA_SHADOW_HEIGHT_INCLUDED
#define ANTERRA_SHADOW_HEIGHT_INCLUDED

// Anterra fork: height aware 2D shadows.
//
// The shadow textures store in alpha how high a shadow reaches above each ground point, in world units: the height a
// pixel standing on that point can have and still be in the shadow. Shadow shaders write it with "BlendOp Add, Max",
// so overlapping shadows keep the highest.
//
// Alpha 0 means every height. It is what the cleared texture holds and what overhead shadows (clouds, tree canopies)
// and shaders that don't know about heights write, which gives the shadow behaviour from before heights existed.
// Because the blend keeps the maximum, a caster's height wins where it overlaps an overhead shadow, so there the
// overhead shadow is height tested too.
//
// Deferred sprite lighting tests each pixel's height above its lighting point against it, so a short caster's shadow
// no longer darkens the full height of a tall sprite behind it. Without deferred lighting every pixel has height 0 and
// the test always passes.

// World units alpha 1 stands for (one step is about a pixel at 32 pixels per unit).
#define SHADOW_HEIGHT_RANGE 8.0

// World units over which a shadow fades out, centered on the height it reaches.
#define SHADOW_HEIGHT_SOFTNESS 0.125

float EncodeShadowHeight(float heightWS)
{
    // At least one step, so a height never reads as "every height".
    return clamp(heightWS / SHADOW_HEIGHT_RANGE, 1.0 / 255.0, 1.0);
}

float DecodeShadowHeight(float encoded)
{
    return encoded < 0.5 / 255.0 ? 1e6 : encoded * SHADOW_HEIGHT_RANGE;
}

// Height a shadow reaches above a ground point: where the ray from the light past the caster's top meets a wall
// standing there. groundDistance and casterDistance are the horizontal distances from the light to the ground point
// and to the caster's base below that top. For a light above the caster this falls from the top's height at the
// caster to 0 at the shadow's tip. For a light below the top (a torch held low) it rises with distance, so walls
// further away are shadowed higher.
float ShadowRayHeight(float groundDistance, float casterDistance, float topHeight, float lightHeight)
{
    return max(0, lightHeight + (topHeight - lightHeight) * groundDistance / max(casterDistance, 1e-4));
}

// 1 where a pixel this high above its lighting point is in the shadow, fading to 0 around the shadow's height.
// Ground pixels (height 0, and every pixel without deferred lighting) are always in it, as before heights existed.
float ShadowHeightFactor(float encoded, float heightWS)
{
    if (heightWS <= 0)
        return 1;
    return saturate((DecodeShadowHeight(encoded) - heightWS) / SHADOW_HEIGHT_SOFTNESS + 0.5);
}

#endif
