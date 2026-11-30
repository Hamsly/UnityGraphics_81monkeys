using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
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
            SpriteHeightDebug.light = null;
            RepaintViews();
        }

        // The light views follow the selected light, while this is on.
        bool m_FollowSelection = true;
        Vector2 m_CasterScroll;
        bool m_SceneViewCapture;

        void OnSelectionChange()
        {
            if (!m_FollowSelection || !SpriteHeightDebug.UsesLight(SpriteHeightDebug.mode))
                return;

            var selected = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponent<Light2D>() : null;
            if (selected != null && selected != SpriteHeightDebug.light)
            {
                SpriteHeightDebug.light = selected;
                Repaint();
                RepaintViews();
            }
        }

        // The legend lists what the light rendered last.
        void OnInspectorUpdate()
        {
            if (SpriteHeightDebug.UsesLight(SpriteHeightDebug.mode))
                Repaint();
        }

        void LightGUI()
        {
            EditorGUILayout.Space();
            m_FollowSelection = EditorGUILayout.Toggle(new GUIContent("Follow Selection", "Show the selected Light 2D."), m_FollowSelection);
            if (m_FollowSelection && SpriteHeightDebug.light == null && Selection.activeGameObject != null)
                SpriteHeightDebug.light = Selection.activeGameObject.GetComponent<Light2D>();
            SpriteHeightDebug.light = (Light2D)EditorGUILayout.ObjectField("Light", SpriteHeightDebug.light, typeof(Light2D), true);

            // A light renders its shadows once per layer batch.
            var layers = SortingLayer.layers;
            var names = new string[layers.Length + 1];
            names[0] = "Last Rendered";
            var index = 0;
            for (var i = 0; i < layers.Length; i++)
            {
                names[i + 1] = layers[i].name;
                if (layers[i].id == SpriteHeightDebug.lightSortingLayer)
                    index = i + 1;
            }
            index = EditorGUILayout.Popup(new GUIContent("Sorting Layer", "The layer batch whose shadows are shown."), index, names);
            SpriteHeightDebug.lightSortingLayer = index == 0 ? int.MinValue : layers[index - 1].id;

            if (SpriteHeightDebug.light == null)
                EditorGUILayout.HelpBox("Pick a Light 2D, or select one in the hierarchy.", MessageType.Info);
            else if (!SpriteHeightDebug.light.shadowsEnabled)
                EditorGUILayout.HelpBox("This light has shadows turned off.", MessageType.Warning);
        }

        static void Swatch(Color color, float size = 14)
        {
            var rect = GUILayoutUtility.GetRect(size, size, GUILayout.Width(size), GUILayout.Height(size));
            rect.y += 2;
            EditorGUI.DrawRect(rect, QualitySettings.activeColorSpace == ColorSpace.Linear ? color.gamma : color);
        }

        // The casters the light drew in its last render, with the colors the Caster IDs view gives them.
        void CasterLegendGUI()
        {
            m_SceneViewCapture = EditorGUILayout.Toggle(new GUIContent("Scene View Casters", "List the casters of the scene view's render instead of the game view's."), m_SceneViewCapture);

            ShadowRendering.DebugCapture capture = null;
            foreach (var pair in ShadowRendering.s_DebugCaptures)
            {
                var camera = pair.Key;
                if (camera != null && (camera.cameraType == CameraType.SceneView) == m_SceneViewCapture)
                {
                    capture = SpriteHeightDebug.GetCapture(camera);
                    if (capture != null)
                        break;
                }
            }

            if (capture == null)
            {
                EditorGUILayout.HelpBox("The light hasn't rendered shadows in this view yet (no casters in range on the chosen layer, or the view isn't repainting).", MessageType.None);
                return;
            }

            var layerName = SortingLayer.IDToName(capture.layer);
            EditorGUILayout.LabelField($"{capture.casters.Count} casters, layer batch '{layerName}'{(capture.areaOnly ? ", light square only" : "")}", EditorStyles.miniBoldLabel);

            m_CasterScroll = EditorGUILayout.BeginScrollView(m_CasterScroll, GUILayout.MaxHeight(220));
            var seen = new HashSet<int>();
            foreach (var caster in capture.casters)
            {
                if (caster == null)
                    continue;

                var id = SpriteHeightDebug.CasterIDNumber(caster);
                var shared = !seen.Add(id);
                using (new EditorGUILayout.HorizontalScope())
                {
                    Swatch(SpriteHeightDebug.IDColor(id));
                    var label = $"{id,5}  {caster.name}" + (shared ? "  (shares the ID)" : "") + (caster.useRendererSilhouette ? "" : "  (no silhouette)");
                    if (GUILayout.Button(label, EditorStyles.label))
                    {
                        Selection.activeObject = caster;
                        EditorGUIUtility.PingObject(caster);
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        static void StencilLegendGUI()
        {
            const int columns = 8;
            for (var row = 0; row < 2; row++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (var c = 0; c < columns; c++)
                    {
                        var value = 1 + row * columns + c;
                        Swatch(SpriteHeightDebug.IDColor(value));
                        GUILayout.Label(value.ToString(), GUILayout.Width(22));
                    }
                }
            }
        }

        void OnGUI()
        {
            EditorGUI.BeginChangeCheck();

            var mode = (SpriteHeightDebugMode)EditorGUILayout.EnumPopup("Mode", SpriteHeightDebug.mode);
            SpriteHeightDebug.opacity = EditorGUILayout.Slider("Opacity", SpriteHeightDebug.opacity, 0f, 1f);

            using (new EditorGUI.DisabledScope(mode != SpriteHeightDebugMode.Height && mode != SpriteHeightDebugMode.Offset && mode != SpriteHeightDebugMode.LightShadow))
                SpriteHeightDebug.maxHeight = EditorGUILayout.Slider("Max Height (px)", SpriteHeightDebug.maxHeight, 8f, 256f);
            using (new EditorGUI.DisabledScope(mode != SpriteHeightDebugMode.Height && mode != SpriteHeightDebugMode.LightShadow))
                SpriteHeightDebug.contourStep = EditorGUILayout.IntSlider("Contour Step (px)", (int)SpriteHeightDebug.contourStep, 0, 32);
            using (new EditorGUI.DisabledScope(mode != SpriteHeightDebugMode.LightingPoint))
                SpriteHeightDebug.cellSize = EditorGUILayout.Slider("Cell Size (units)", SpriteHeightDebug.cellSize, 0.125f, 4f);

            SpriteHeightDebug.gameView = EditorGUILayout.Toggle("Game View", SpriteHeightDebug.gameView);
            SpriteHeightDebug.sceneView = EditorGUILayout.Toggle("Scene View", SpriteHeightDebug.sceneView);

            if (SpriteHeightDebug.UsesLight(mode))
                LightGUI();

            if (EditorGUI.EndChangeCheck())
            {
                SpriteHeightDebug.mode = mode;
                RepaintViews();
            }

            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(Legend(mode), MessageType.None);
            if (SpriteHeightDebug.UsesLight(mode))
                CasterLegendGUI();
            else if (mode == SpriteHeightDebugMode.Stencil)
                StencilLegendGUI();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Deferred Lighting", EditorStyles.boldLabel);
            DeferredLightingGUI();
            if (SpriteHeightDebug.shader == null)
                EditorGUILayout.HelpBox($"Shader not found at {k_ShaderPath}.", MessageType.Error);
        }

        SerializedObject m_FeatureObject;

        // The settings of the Sprite Deferred Lighting features on the renderers of the current pipeline asset, edited in
        // place so they are saved with the renderer asset and can be undone.
        void DeferredLightingGUI()
        {
            var features = new List<(ScriptableRendererData data, SpriteDeferredLightingFeature feature)>();
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset)
            {
                foreach (var data in asset.rendererDataList)
                {
                    if (data is not Renderer2DData)
                        continue;
                    foreach (var feature in data.rendererFeatures)
                        if (feature is SpriteDeferredLightingFeature deferred)
                            features.Add((data, deferred));
                }
            }

            if (features.Count == 0)
            {
                EditorGUILayout.HelpBox("No 2D renderer of the current pipeline asset has a Sprite Deferred Lighting feature. " +
                                        "Add it to the 2D Renderer Data with Add Renderer Feature.", MessageType.Info);
                return;
            }

            foreach (var (data, feature) in features)
            {
                if (m_FeatureObject == null || m_FeatureObject.targetObject != feature)
                    m_FeatureObject = new SerializedObject(feature);

                m_FeatureObject.Update();
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(data.name, EditorStyles.miniBoldLabel);
                    if (GUILayout.Button("Select Renderer", EditorStyles.miniButton, GUILayout.Width(100)))
                        Selection.activeObject = data;
                }

                EditorGUI.BeginChangeCheck();
                var active = m_FeatureObject.FindProperty("m_Active");
                if (active != null)
                    EditorGUILayout.PropertyField(active, new GUIContent("Feature Active"));
                var settings = m_FeatureObject.FindProperty(nameof(SpriteDeferredLightingFeature.settings));
                var child = settings.Copy();
                var end = settings.GetEndProperty();
                if (child.NextVisible(true))
                {
                    do
                    {
                        if (SerializedProperty.EqualContents(child, end))
                            break;
                        EditorGUILayout.PropertyField(child, true);
                    }
                    while (child.NextVisible(false));
                }
                if (EditorGUI.EndChangeCheck())
                {
                    m_FeatureObject.ApplyModifiedProperties();
                    RepaintViews();
                }
            }

            if (!SpriteDeferredLighting.enabled)
                EditorGUILayout.HelpBox("SpriteDeferredLighting.enabled is false, which turns it off for every renderer.", MessageType.Warning);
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
                case SpriteHeightDebugMode.Stencil:
                    return "Stencil value each pixel ends the frame with, one color per value (legend below). Transparent: 0. " +
                           "Rebuilt by redrawing the sprites in order with their own _StencilRef/_StencilComp/_StencilPass/_zFail " +
                           "and depth state, so stencil written by other shaders (sprite masks, UI) is missing.";
                case SpriteHeightDebugMode.SilhouetteOwners:
                    return "Shadow caster whose silhouette each pixel is (_SpriteDataOwnerTexture, the topmost silhouette sprite), " +
                           "colored like the Light Caster IDs view. A light removes a caster's own shadow only here. " +
                           "Transparent: no silhouette. Casters missing here draw their silhouettes themselves " +
                           "(custom casters, materials without a SpriteData pass, renderers shared by several casters).";
                case SpriteHeightDebugMode.LightCasterIDs:
                    return "The light's shadows colored by caster ID (list below). Stripes: several casters' shadows overlap, " +
                           "so none of their silhouettes removes the shadow there. White checks: removed by the silhouette on top " +
                           "(needs the pre-pass). White outline: the square the light reads.";
                case SpriteHeightDebugMode.LightShadow:
                    return "The light's blurred shadow texture. Brightness: shadow strength. Color: the height the shadow reaches, " +
                           "blue (0) to red (Max Height), with Contour Step lines. White: every height (overhead shadows). " +
                           "White outline: the square the light reads.";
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
