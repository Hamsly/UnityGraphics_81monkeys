using System.Collections;
using System.Collections.Generic;
using UnityEngine;


namespace UnityEngine.Rendering.Universal
{
    // Anterra fork: the members share the composite's shadow group, and so its shadow caster ID
    // (ShadowCasterID.hlsl). Static members are batched by StaticShadowBatches like any other static caster.
    [AddComponentMenu("Rendering/2D/Composite Shadow Caster 2D (Experimental)")]
    public class CompositeShadowCaster2D : ShadowCasterGroup2D
    {
        protected void OnEnable()
        {
            ShadowCasterGroup2DManager.AddGroup(this);
        }

        protected void OnDisable()
        {
            ShadowCasterGroup2DManager.RemoveGroup(this);
        }
    }
}
