using System;

namespace UnityEngine.Rendering.Universal
{
    [Serializable]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [Categorization.CategoryInfo(Name = "R: 2D Renderer", Order = 1000), HideInInspector]
    class Renderer2DResources : IRenderPipelineResources
    {
        [SerializeField][HideInInspector] private int m_Version = 0;

        /// <summary>Version of the resource. </summary>
        public int version => m_Version;
        bool IRenderPipelineGraphicsSettings.isAvailableInPlayerBuild => true;

        [SerializeField, ResourcePath("Shaders/2D/Light2D.shader")]
        Shader m_LightShader;

        internal Shader lightShader
        {
            get => m_LightShader;
            set => this.SetValueAndNotify(ref m_LightShader, value, nameof(m_LightShader));
        }

        [SerializeField, ResourcePath("Shaders/2D/Shadow2D-Projected.shader")]
        Shader m_ProjectedShadowShader;
        internal Shader projectedShadowShader
        {
            get => m_ProjectedShadowShader;
            set => this.SetValueAndNotify(ref m_ProjectedShadowShader, value, nameof(m_ProjectedShadowShader));
        }

        [SerializeField, ResourcePath("Shaders/2D/Shadow2D-Shadow-Sprite.shader")]
        Shader m_SpriteShadowShader;

        internal Shader spriteShadowShader
        {
            get => m_SpriteShadowShader;
            set => this.SetValueAndNotify(ref m_SpriteShadowShader, value, nameof(m_SpriteShadowShader));
        }

        [SerializeField, ResourcePath("Shaders/2D/Shadow2D-Unshadow-Sprite.shader")]
        Shader m_SpriteUnshadowShader;

        internal Shader spriteUnshadowShader
        {
            get => m_SpriteUnshadowShader;
            set => this.SetValueAndNotify(ref m_SpriteUnshadowShader, value, nameof(m_SpriteUnshadowShader));
        }

        [SerializeField, ResourcePath("Shaders/2D/Shadow2D-Shadow-Geometry.shader")]
        Shader m_GeometryShadowShader;
        internal Shader geometryShadowShader
        {
            get => m_GeometryShadowShader;
            set => this.SetValueAndNotify(ref m_GeometryShadowShader, value, nameof(m_GeometryShadowShader));
        }

        [SerializeField, ResourcePath("Shaders/2D/Shadow2D-Unshadow-Geometry.shader")]
        Shader m_GeometryUnshadowShader;

        internal Shader geometryUnshadowShader
        {
            get => m_GeometryUnshadowShader;
            set => this.SetValueAndNotify(ref m_GeometryUnshadowShader, value, nameof(m_GeometryUnshadowShader));
        }

        // ---- Custom shadow system (Anterra fork) ----
        [SerializeField, ResourcePath("Shaders/2D/ShadowMeshGroup2D.shader")]
        Shader m_ShadowMeshGroupShader;
        internal Shader shadowMeshGroupShader
        {
            get => m_ShadowMeshGroupShader;
            set => this.SetValueAndNotify(ref m_ShadowMeshGroupShader, value, nameof(m_ShadowMeshGroupShader));
        }

        [SerializeField, ResourcePath("Shaders/2D/ShadowSpriteGroup2D.shader")]
        Shader m_ShadowSpriteGroupShader;
        internal Shader shadowSpriteGroupShader
        {
            get => m_ShadowSpriteGroupShader;
            set => this.SetValueAndNotify(ref m_ShadowSpriteGroupShader, value, nameof(m_ShadowSpriteGroupShader));
        }

        [SerializeField, ResourcePath("Shaders/2D/ShadowSpriteBasicGroup2D.shader")]
        Shader m_ShadowSpriteSimpleGroupShader;
        internal Shader shadowSpriteSimpleGroupShader
        {
            get => m_ShadowSpriteSimpleGroupShader;
            set => this.SetValueAndNotify(ref m_ShadowSpriteSimpleGroupShader, value, nameof(m_ShadowSpriteSimpleGroupShader));
        }

        [SerializeField, ResourcePath("Shaders/2D/Shadow2DRemoveSelf.shader")]
        Shader m_RemoveSelfShadowShader;
        internal Shader removeSelfShadowShader
        {
            get => m_RemoveSelfShadowShader;
            set => this.SetValueAndNotify(ref m_RemoveSelfShadowShader, value, nameof(m_RemoveSelfShadowShader));
        }

        [SerializeField, ResourcePath("Shaders/2D/ShadowPostRender.shader")]
        Shader m_PostRenderShadowShader;
        internal Shader postRenderShadowShader
        {
            get => m_PostRenderShadowShader;
            set => this.SetValueAndNotify(ref m_PostRenderShadowShader, value, nameof(m_PostRenderShadowShader));
        }
#if URP_COMPATIBILITY_MODE
        [SerializeField, ResourcePath("Runtime/2D/Data/Textures/FalloffLookupTexture.png")]
        [HideInInspector]
        private Texture2D m_FallOffLookup;

        internal Texture2D fallOffLookup
        {
            get => m_FallOffLookup;
            set => this.SetValueAndNotify(ref m_FallOffLookup, value, nameof(m_FallOffLookup));
        }
#endif

        [SerializeField,ResourcePath("Shaders/Utils/CopyDepth.shader")]
        private Shader m_CopyDepthPS;

        /// <summary>
        /// Copy Depth shader.
        /// </summary>
        internal Shader copyDepthPS
        {
            get => m_CopyDepthPS;
            set => this.SetValueAndNotify(ref m_CopyDepthPS, value, nameof(m_CopyDepthPS));
        }

#if UNITY_EDITOR
        [SerializeField, ResourcePath("Runtime/Materials/Sprite-Lit-Default.mat")]
        Material m_DefaultLitMaterial = null;
        internal Material defaultLitMaterial
        {
            get => m_DefaultLitMaterial;
            set => this.SetValueAndNotify(ref m_DefaultLitMaterial, value, nameof(m_DefaultLitMaterial));
        }

        [SerializeField, ResourcePath("Runtime/Materials/Sprite-Unlit-Default.mat")]
        Material m_DefaultUnlitMaterial = null;
        internal Material defaultUnlitMaterial
        {
            get => m_DefaultUnlitMaterial;
            set => this.SetValueAndNotify(ref m_DefaultUnlitMaterial, value, nameof(m_DefaultUnlitMaterial));
        }

        [SerializeField, ResourcePath("Runtime/Materials/SpriteMask-Default.mat")]
        Material m_DefaultMaskMaterial = null;
        internal Material defaultMaskMaterial
        {
            get => m_DefaultMaskMaterial;
            set => this.SetValueAndNotify(ref m_DefaultMaskMaterial, value, nameof(m_DefaultMaskMaterial));
        }



        [SerializeField, ResourcePath("Runtime/Materials/Mesh2D-Lit-Default.mat")]
        Material m_DefaultMesh2DLitMaterial = null;
        internal Material defaultMesh2DLitMaterial
        {
            get => m_DefaultMesh2DLitMaterial;
            set => this.SetValueAndNotify(ref m_DefaultMesh2DLitMaterial, value, nameof(m_DefaultMesh2DLitMaterial));
        }
#endif
    }
}
