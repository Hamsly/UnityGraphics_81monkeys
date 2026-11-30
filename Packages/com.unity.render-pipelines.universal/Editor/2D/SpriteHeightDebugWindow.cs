using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>
    /// Anterra fork: controls for <see cref="SpriteHeightDebug"/>. Closing the window turns the view off.
    /// </summary>
    class SpriteHeightDebugWindow : EditorWindow
    {
        const string k_ShaderPath = "Packages/com.unity.render-pipelines.universal/Shaders/2D/SpriteHeightDebug.shader";

        [MenuItem("Window/Anterra/Sprite Height Debug")]
        static void Open()
        {
            GetWindow<SpriteHeightDebugWindow>(false, "Sprite Height Debug");
        }

        void OnEnable()
        {
            if (SpriteHeightDebug.shader == null)
                SpriteHeightDebug.shader = AssetDatabase.LoadAssetAtPath<Shader>(k_ShaderPath);
        }

        void OnDestroy()
        {
            SpriteHeightDebug.mode = SpriteHeightDebugMode.Off;
            RepaintViews();
        }

        void OnGUI()
        {
            EditorGUI.BeginChangeCheck();

            var mode = (SpriteHeightDebugMode)EditorGUILayout.EnumPopup("Mode", SpriteHeightDebug.mode);
            SpriteHeightDebug.opacity = EditorGUILayout.Slider("Opacity", SpriteHeightDebug.opacity, 0f, 1f);

            using (new EditorGUI.DisabledScope(mode != SpriteHeightDebugMode.Height && mode != SpriteHeightDebugMode.Offset))
                SpriteHeightDebug.maxHeight = EditorGUILayout.Slider("Max Height (px)", SpriteHeightDebug.maxHeight, 8f, 256f);
            using (new EditorGUI.DisabledScope(mode != SpriteHeightDebugMode.Height))
                SpriteHeightDebug.contourStep = EditorGUILayout.IntSlider("Contour Step (px)", (int)SpriteHeightDebug.contourStep, 0, 32);
            using (new EditorGUI.DisabledScope(mode != SpriteHeightDebugMode.LightingPoint))
                SpriteHeightDebug.cellSize = EditorGUILayout.Slider("Cell Size (units)", SpriteHeightDebug.cellSize, 0.125f, 4f);

            SpriteHeightDebug.gameView = EditorGUILayout.Toggle("Game View", SpriteHeightDebug.gameView);
            SpriteHeightDebug.sceneView = EditorGUILayout.Toggle("Scene View", SpriteHeightDebug.sceneView);

            if (EditorGUI.EndChangeCheck())
            {
                SpriteHeightDebug.mode = mode;
                RepaintViews();
            }

            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(Legend(mode), MessageType.None);

            // Not turned off when the window closes, so it can be compared with the debug view closed.
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Deferred Lighting", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            var deferred = EditorGUILayout.Toggle("Enabled", SpriteDeferredLighting.enabled);
            var maxSpriteHeight = EditorGUILayout.Slider("Max Sprite Height (units)", SpriteDeferredLighting.maxSpriteHeight, 0f, 16f);
            if (EditorGUI.EndChangeCheck())
            {
                SpriteDeferredLighting.enabled = deferred;
                SpriteDeferredLighting.maxSpriteHeight = maxSpriteHeight;
                RepaintViews();
            }
            EditorGUILayout.HelpBox("Lights each pixel at the point it takes its lighting from and tests its height against " +
                                    "the shadow's, so short casters no longer darken tall sprites in vertical bars. " +
                                    "Max Sprite Height is how far above their area point lights reach.", MessageType.None);

            if (SpriteHeightDebug.shader == null)
                EditorGUILayout.HelpBox($"Shader not found at {k_ShaderPath}.", MessageType.Error);
        }

        static string Legend(SpriteHeightDebugMode mode)
        {
            switch (mode)
            {
                case SpriteHeightDebugMode.Height:
                    return "Height of each pixel above the point it takes its lighting from, blue (0) to red (Max Height). " +
                           "Dark lines every Contour Step pixels. Magenta: below its lighting point. Grey hatching: sprite has no offset map.";
                case SpriteHeightDebugMode.LightingPoint:
                    return "Each color is one cell of the world position a pixel takes its lighting (and shadow) from. " +
                           "Pixels with the same color read the same light value, so a column of one color darkens together. " +
                           "Dark lines every world unit. Sprites without an offset map (mostly ground) are dimmed.";
                case SpriteHeightDebugMode.Offset:
                    return "Decoded offset: red = x, green = y (0.5 = none), scaled by Max Height. Blue: sprite has an offset map.";
                case SpriteHeightDebugMode.Coverage:
                    return "Green: sprite has an offset map. Red: no offset map, lit at its own position.";
                case SpriteHeightDebugMode.PrepassHeight:
                    return "Height from the sprite data pre-pass texture, the data deferred lighting reads. " +
                           "Should match Height, except where a sprite's shader decodes differently. " +
                           "Transparent: no sprite with a data pass covers the pixel (particles, UI, shaders without one).";
                case SpriteHeightDebugMode.PrepassLightingPoint:
                    return "Lighting point from the sprite data pre-pass texture. Should match Lighting Point. " +
                           "Transparent: no sprite with a data pass covers the pixel.";
                default:
                    return "Pick a mode to draw it over every sprite in the Game and Scene views. " +
                           "Uses the same decoding as Sprite-Lit-Depth-Overwrite.";
            }
        }

        static void RepaintViews()
        {
            SceneView.RepaintAll();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }
    }
}
