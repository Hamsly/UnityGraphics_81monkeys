using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Anterra fork: settings of deferred sprite lighting (see <see cref="SpriteDeferredLighting"/>), stored on a
    /// <see cref="SpriteDeferredLightingFeature"/> of the 2D renderer.
    /// </summary>
    [Serializable]
    public class SpriteDeferredLightingSettings
    {
        [Tooltip("Lights each sprite pixel at the point it takes its lighting from and tests its height against the " +
                 "shadow's, so short casters no longer darken tall sprites in vertical bars. Turned off at runtime " +
                 "for every renderer by SpriteDeferredLighting.enabled.")]
        public bool enabled = true;

        [Tooltip("World units point lights reach above their area, for the tallest sprites.")]
        [Range(0f, 16f)]
        public float maxSpriteHeight = 8f;

        [Header("Point Lights")]
        [Tooltip("Point lights fade with the 3D distance to each pixel, its height included, instead of the ground " +
                 "distance. A low torch then lights the bottom of a tall sprite more than its top.")]
        public bool heightFalloff = true;

        [Tooltip("Sides facing a point light get brighter, sides facing away darker, flat ground and walls are " +
                 "unchanged. 0 is off.")]
        [Range(0f, 1f)]
        public float surfaceShading = 0f;

        [Tooltip("Pixels the surface direction for Surface Shading is averaged over. 1 is no smoothing.")]
        [Range(1f, 8f)]
        public float surfaceSmoothing = 3f;

        [Header("Ambient Occlusion")]
        [Tooltip("Darkens the base of walls and rocks, the ground next to them and the gaps between grass. " +
                 "Multiplies all of a pixel's light. 0 is off.")]
        [Range(0f, 1f)]
        public float ambientOcclusion = 0f;

        [Tooltip("World units around a pixel that are searched for occluders.")]
        [Range(0.1f, 2f)]
        public float ambientOcclusionRadius = 0.5f;
    }

    /// <summary>
    /// Anterra fork: turns on deferred sprite lighting (<see cref="SpriteDeferredLighting"/>) for the cameras of the 2D
    /// renderer it is added to, with its settings. Adds the sprite data pre-pass (and the ambient occlusion passes);
    /// the 2D light pass then evaluates its lights per pixel.
    /// </summary>
    [DisallowMultipleRendererFeature("Sprite Deferred Lighting")]
    [Tooltip("Deferred sprite lighting: height aware lights and shadows, light height falloff, surface shading and " +
             "ambient occlusion from the sprites' offset maps. 2D renderer only.")]
    public class SpriteDeferredLightingFeature : ScriptableRendererFeature
    {
        internal const string k_RemapShaderPath = "Packages/com.unity.render-pipelines.universal/Shaders/2D/SpriteDataLightRemap.shader";
        internal const string k_AOShaderPath = "Packages/com.unity.render-pipelines.universal/Shaders/2D/SpriteDataAO.shader";

        /// <summary>The settings, editable at runtime.</summary>
        public SpriteDeferredLightingSettings settings = new SpriteDeferredLightingSettings();

        // Referenced here so builds include them.
        [SerializeField, HideInInspector] private Shader m_RemapShader;
        [SerializeField, HideInInspector] private Shader m_AOShader;

        /// <inheritdoc/>
        public override void Create()
        {
#if UNITY_EDITOR
            LoadShaders();
#endif
            SpriteDeferredLighting.SetShaders(m_RemapShader, m_AOShader);
        }

        /// <inheritdoc/>
        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (settings == null || !settings.enabled || !SpriteDeferredLighting.enabled || renderer is not Renderer2D)
                return;

            var camera = renderingData.cameraData.camera;
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)
                return;

            SpriteDeferredLighting.SetShaders(m_RemapShader, m_AOShader);
            SpriteDataPrepass.Enqueue(renderer, camera, settings);
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            SpriteDataPrepass.DisposePass();
        }

#if UNITY_EDITOR
        private void LoadShaders()
        {
            if (m_RemapShader == null)
                m_RemapShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(k_RemapShaderPath);
            if (m_AOShader == null)
                m_AOShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(k_AOShaderPath);
        }

        private void OnValidate()
        {
            LoadShaders();
        }
#endif
    }
}
