#if USING_2DCOMMON
using UnityEditor.U2D.Common.Path;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    class ShadowTile2DShapeTool : ShadowCaster2DShapeTool
    {
        protected override IShape GetShape(Object target)
        {
            return (target as ShadowTile2D).shapePath.ToPolygon(false);
        }
    }
}
#endif
