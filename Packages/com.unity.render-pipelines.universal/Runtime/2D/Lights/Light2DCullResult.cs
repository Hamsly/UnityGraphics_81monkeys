using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine.Profiling;

namespace UnityEngine.Rendering.Universal
{
    internal struct LightStats
    {
        public int totalLights;
        public int totalShadowLights;
        public int totalShadows;
        public int totalNormalMapUsage;
        public int totalVolumetricUsage;
        public int totalVolumetricShadowUsage;
        public uint blendStylesUsed;
        public uint blendStylesWithLights;

        public bool useLights { get { return totalLights > 0; } }
        public bool useShadows { get { return totalShadows > 0; } }
        public bool useVolumetricLights { get { return totalVolumetricUsage > 0; } }
        public bool useVolumetricShadowLights { get { return totalVolumetricShadowUsage > 0; } }
        public bool useNormalMap { get { return totalNormalMapUsage > 0; } }
    }

    internal interface ILight2DCullResult
    {
        List<Light2D> visibleLights { get; }
        LightStats GetLightStatsByLayer(int layerID, ref LayerBatch layer);
        bool IsSceneLit();

#if UNITY_EDITOR
        // Determine if culling result is based of game camera
        bool IsGameView();
#endif
    }

    internal class Light2DCullResult : ILight2DCullResult
    {
        private List<Light2D> m_VisibleLights = new List<Light2D>();
        public List<Light2D> visibleLights => m_VisibleLights;
        bool m_IsSceneLit;

#if UNITY_EDITOR
        bool m_IsGameView;
#endif

        // Checks if the scene has any lights, even if they are culled
        public bool IsSceneLit()
        {
            return m_IsSceneLit;
        }

#if UNITY_EDITOR
        public bool IsGameView()
        {
            return m_IsGameView;
        }
#endif

        public LightStats GetLightStatsByLayer(int layerID, ref LayerBatch layer)
        {
            layer.lights.Clear();
            layer.shadowIndices.Clear();
            var returnStats = new LightStats();

            foreach (var light in visibleLights)
            {
                if (!light.IsLitLayer(layerID))
                    continue;

                if (light.normalMapQuality != Light2D.NormalMapQuality.Disabled)
                    returnStats.totalNormalMapUsage++;
                if (light.volumeIntensity > 0 && light.volumetricEnabled)
                    returnStats.totalVolumetricUsage++;
                if (RendererLighting.CanCastVolumetricShadows(light, layer.endLayerValue))
                    returnStats.totalVolumetricShadowUsage++;

                returnStats.blendStylesUsed |= (uint)(1 << light.blendStyleIndex);
                if (light.lightType != Light2D.LightType.Global)
                    returnStats.blendStylesWithLights |= (uint)(1 << light.blendStyleIndex);

                // Check if layer has shadows. Per-light overlap is resolved when the shadow texture is rendered.
                var isShadowed = RendererLighting.CanCastShadows(light, layerID) && ShadowCasterGroup2DManager.HasShadowCastersForLayer(layerID);
                if (isShadowed)
                    returnStats.totalShadows++;

                if (isShadowed)
                {
                    returnStats.totalShadowLights++;
                    layer.shadowIndices.Add(layer.lights.Count);
                }

                returnStats.totalLights++;
                layer.lights.Add(light);
            }

            return returnStats;
        }

        public void SetupCulling(ref ScriptableCullingParameters cullingParameters, Camera camera)
        {
#if UNITY_EDITOR
            m_IsGameView = UniversalRenderPipeline.IsGameCamera(camera);
#endif

            Profiler.BeginSample("Cull 2D Lights and Shadow Casters");
            m_VisibleLights.Clear();
            m_IsSceneLit = false;

            if (Light2DManager.TryGetLights(camera.gameObject, out var lights))
            {
                m_IsSceneLit = lights.Count > 0;

                foreach (var light in lights)
                {
                    if ((camera.cullingMask & (1 << light.gameObject.layer)) == 0)
                        continue;

#if UNITY_EDITOR
                    if (!UnityEditor.SceneManagement.StageUtility.IsGameObjectRenderedByCamera(light.gameObject, camera) && !light.lightIsPersistent)
                        continue;
#endif

                    // Anterra fork: persistent lights (sun, moon) sit far away on Z, so they are never plane culled.
                    if (light.lightType == Light2D.LightType.Global || light.lightIsPersistent)
                    {
                        m_VisibleLights.Add(light);
                        continue;
                    }

                    Profiler.BeginSample("Test Planes");
                    var position = light.boundingSphere.position;
                    var culled = false;
                    for (var i = 0; i < cullingParameters.cullingPlaneCount; ++i)
                    {
                        var plane = cullingParameters.GetCullingPlane(i);
                        // most of the time is spent getting world position
                        var distance = math.dot(position, plane.normal) + plane.distance;
                        if (distance < -light.boundingSphere.radius)
                        {
                            culled = true;
                            break;
                        }
                    }
                    Profiler.EndSample();
                    if (culled)
                        continue;

                    m_VisibleLights.Add(light);
                }
            }
            // must be sorted here because light order could change
            m_VisibleLights.Sort((l1, l2) => l1.lightOrder - l2.lightOrder);

            Profiler.EndSample();
        }
    }
}
