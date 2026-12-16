using UnityEngine.Rendering;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Class <c>ShadowCaster2D</c> contains properties used for shadow casting
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/2D/Shadow Custom Caster 2D")]
    public class ShadowCustomCaster2D : ShadowCaster2D
    {
        public ShadowPipelineRendererReference m_RenderRef;

        public ShadowPipelineRendererReference[] m_SilhouettedRendererRefs;
        public override bool HasSilhouettedRenderer => (m_SilhouettedRendererRefs?.Length ?? 0) > 0;

        public bool m_IsOverheadShadow = false;

        internal override bool isOverheadShadow => m_IsOverheadShadow;

        protected override int silhouetteRendererCount => m_SilhouettedRendererRefs?.Length ?? 0;
        protected override Renderer GetSilhouetteRenderer(int index) => m_SilhouettedRendererRefs[index]?.TargetRenderer;


        protected override bool UseRenderersForSilhouettes()
        {
            if (m_SilhouettedRendererRefs == null)
                return false;

            foreach (var reference in m_SilhouettedRendererRefs)
            {
                if (reference != null && reference.TargetRenderer != null && !reference.UsesRendererMaterial)
                    return false;
            }

            return true;
        }

        // Anterra fork: the old code wrote the group index into the shared material's stencil value before each draw,
        // but command buffers read material values when they run, so every custom draw used the last value written.
        // Casters are now told apart by the global _ShadowCasterID that ShadowRendering sets before each draw
        // (ShadowCasterID.hlsl), so the materials are left alone.

        private new void Awake()
        {
            materialType = Renderer2DData.ShadowMaterialTypes.Custom;

            base.Awake();
        }

        protected new void OnEnable()
        {
            base.OnEnable();

            m_RenderRef ??= new ShadowPipelineRendererReference();

            if (m_InstanceId != GetInstanceID())
            {
                m_InstanceId = GetInstanceID();
            }
        }


        private static void Draw(CommandBuffer cmdBuffer, Renderer renderer, Material material, int[] passes)
        {
            if (passes is { Length: > 0 })
            {
                foreach (var passIndex in passes)
                {
                    cmdBuffer.DrawRenderer(renderer, material, 0, passIndex);
                }
            }
            else
            {
                cmdBuffer.DrawRenderer(renderer, material, 0, -1);
            }
        }

        public override void CastShadows(CommandBuffer cmdBuffer, int layerToRender,Light2D light, Material material,int groupIndex)
        {
            if (!CastsShadows || m_RenderRef == null || !IsShadowedLayer(layerToRender)) return;

            var renderMaterial = m_RenderRef.Material;
            if (renderMaterial == null) return;

            Draw(cmdBuffer, m_RenderRef.TargetRenderer, renderMaterial, m_RenderRef.Passes);
        }

        public override void ExcludeSilhouettes(CommandBuffer cmdBuffer,int layerToRender,Material material,int groupIndex)
        {

            if (!useRendererSilhouette || !IsShadowedLayer(layerToRender)) return;

            if (m_SilhouettedRendererRefs == null) return;

            foreach (var currentRenderer in m_SilhouettedRendererRefs)
            {
                if (currentRenderer == null || currentRenderer.TargetRenderer == null) continue;

                var targetMaterial = currentRenderer.Material;
                if (targetMaterial == null) continue;

                Draw(cmdBuffer, currentRenderer.TargetRenderer, targetMaterial, currentRenderer.Passes);
            }
        }


#if UNITY_EDITOR
        void Reset()
        {
            Awake();
            OnEnable();
        }

#endif
    }
}
