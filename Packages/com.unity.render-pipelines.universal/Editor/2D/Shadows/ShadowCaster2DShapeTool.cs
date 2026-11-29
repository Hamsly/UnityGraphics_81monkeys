#if USING_2DCOMMON
using System.Collections;
using System.Collections.Generic;
using UnityEditor.U2D.Common.Path;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    class ShadowCaster2DShapeTool : PathEditorTool<ShadowCasterPath>
    {
        const string k_ShapePath = "m_ShapePath";

        protected override IShape GetShape(Object target)
        {
            return (target as ShadowMeshCaster2D).shapePath.ToPolygon(false);
        }

        protected override void SetShape(ShadowCasterPath shapeEditor, SerializedObject serializedObject)
        {
            serializedObject.Update();

            var pointsProperty = serializedObject.FindProperty(k_ShapePath);
            pointsProperty.arraySize = shapeEditor.pointCount;

            for (var i = 0; i < shapeEditor.pointCount; ++i)
                pointsProperty.GetArrayElementAtIndex(i).vector3Value = shapeEditor.GetPoint(i).position;

            // This is untracked right now...
            serializedObject.ApplyModifiedProperties();

            ShadowMeshCaster2D shadowMeshCaster = target as ShadowMeshCaster2D;
            if (shadowMeshCaster != null)
            {
                int hash = LightUtility.GetShapePathHash(shadowMeshCaster.shapePath);
                shadowMeshCaster.shapePathHash = hash;
            }
        }
    }
}
#endif
