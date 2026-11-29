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

        private static readonly int k_ShadowStencilGroupID = Shader.PropertyToID("_ShadowStencilGroup");

        // Anterra fork: every custom caster keeps one stencil value from the range ShadowRendering reserves for
        // custom casters. The old code wrote the group index into the shared material before each draw, but
        // command buffers read material values when they run, so every custom draw used the last value written.
        // Writing it on every draw was also the slowest part of these casters.
        private static int s_NextStencilSlot;
        private int m_StencilValue;

        private int stencilValue
        {
            get
            {
                if (m_StencilValue == 0)
                    m_StencilValue = 255 - (s_NextStencilSlot++ % ShadowRendering.k_CustomCasterStencilValues);
                return m_StencilValue;
            }
        }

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

        // Writes the caster's stencil value only when the material holds a different one.
        private void ApplyStencilValue(Material material)
        {
            var value = stencilValue;
            if (material.GetFloat(k_ShadowStencilGroupID) != value)
                material.SetFloat(k_ShadowStencilGroupID, value);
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

            ApplyStencilValue(renderMaterial);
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

                ApplyStencilValue(targetMaterial);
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
