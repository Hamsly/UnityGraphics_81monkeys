using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal.U2D.Profiler;
using UnityEngine.Rendering.RenderGraphModule.Util;
using CommonResourceData = UnityEngine.Rendering.Universal.UniversalResourceData;

namespace UnityEngine.Rendering.Universal
{
    internal class DrawLight2DPass : ScriptableRenderPass
    {
        internal static readonly int k_InverseHDREmulationScaleID = Shader.PropertyToID("_InverseHDREmulationScale");
        internal static readonly string k_NormalMapID = "_NormalMap";
        internal static readonly string k_ShadowMapID = "_ShadowTex";
        TextureHandle[] intermediateTexture = new TextureHandle[1];

        internal static MaterialPropertyBlock s_PropertyBlock = new MaterialPropertyBlock();

#if UNITY_EDITOR
        [RuntimeInitializeOnLoadMethod]
        static void ResetStaticsOnLoad()
        {
            s_PropertyBlock = new MaterialPropertyBlock();
        }
#endif

        internal void Setup(RenderGraph renderGraph, ContextContainer frameData)
        {
            var renderingData = frameData.Get<Universal2DRenderingData>().renderingData;

            foreach (var light in renderingData.lightCullResult.visibleLights)
            {
                if (light.useCookieSprite && light.m_CookieSpriteTexture != null)
                    light.m_CookieSpriteTextureHandle = renderGraph.ImportTexture(light.m_CookieSpriteTexture);

#if ENABLE_PROFILER && PROFILER_INSTALLED
                if (Renderer2D.canProfilerCapture)
                    ProfilerMarkers.s_LightMeshFrameData.Capture(light.gameObject, light.lightMesh);
#endif
            }
        }

        static bool TryGetShadowIndex(ref LayerBatch layerBatch, int lightIndex, out int shadowIndex)
        {
            shadowIndex = 0;

            for (int i = 0; i < layerBatch.shadowIndices.Count; ++i)
            {
                if (layerBatch.shadowIndices[i] == lightIndex)
                {
                    shadowIndex = i;
                    return true;
                }
            }

            return false;
        }

        private static void Execute(RasterCommandBuffer cmd, PassData passData, LayerBatch layerBatch, int lightTextureIndex)
        {
            cmd.SetGlobalFloat(k_InverseHDREmulationScaleID, 1.0f / passData.rendererData.hdrEmulationScale);

            var blendStyleIndex = layerBatch.activeBlendStylesIndices[lightTextureIndex];
            var blendOpName = passData.rendererData.lightBlendStyles[blendStyleIndex].name;
            cmd.BeginSample(blendOpName);

            var indicesIndex = Renderer2D.supportsMRT ? lightTextureIndex : 0;
            if (!passData.isVolumetric)
                RendererLighting.EnableBlendStyle(cmd, indicesIndex, true);

            // Enable Rendering Layers
            if (passData.useRenderingLayers)
                cmd.EnableKeyword(ShaderGlobalKeywords.LightLayers);

            var lights = passData.layerBatch.lights;

            for (int j = 0; j < lights.Count; ++j)
            {
                var light = lights[j];

                // Check if light is valid
                if (light == null ||
                    light.lightType == Light2D.LightType.Global ||
                    light.blendStyleIndex != blendStyleIndex)
                    continue;

                // Anterra fork: deferred sprite lighting draws the remapped lights and the point lights separately.
                if (passData.filter == LightFilter.Remapped && !SpriteDeferredLighting.IsRemappedLight(light) ||
                    passData.filter == LightFilter.Point && SpriteDeferredLighting.IsRemappedLight(light))
                    continue;

                // Check if light is volumetric
                if (passData.isVolumetric &&
                    (light.volumeIntensity <= 0.0f ||
                    !light.volumetricEnabled ||
                    layerBatch.endLayerValue != light.GetTopMostLitLayer()))
                    continue;

                var useShadows = (!passData.isVolumetric && passData.layerBatch.lightStats.useShadows) || (passData.isVolumetric && passData.layerBatch.lightStats.useVolumetricShadowLights);
                useShadows &= layerBatch.shadowIndices.Contains(j);
                var lightMaterial = passData.rendererData.GetLightMaterial(light, passData.isVolumetric, useShadows);
                var lightMesh = light.lightMesh;

                // For Batching.
                var index = light.batchSlotIndex;
                var slotIndex = RendererLighting.lightBatch.SlotIndex(index);
                bool canBatch = RendererLighting.lightBatch.CanBatch(light, lightMaterial, index, out int lightHash);

                bool breakBatch = !canBatch;
                if (breakBatch && LightBatch.isBatchingSupported)
                    RendererLighting.lightBatch.Flush(cmd);

                if (passData.layerBatch.lightStats.useNormalMap)
                    s_PropertyBlock.SetTexture(k_NormalMapID, passData.normalMap);

                if (useShadows && TryGetShadowIndex(ref layerBatch, j, out var shadowIndex))
                    s_PropertyBlock.SetTexture(k_ShadowMapID, passData.shadowTextures[shadowIndex]);

                if (!passData.isVolumetric || (passData.isVolumetric && light.volumetricEnabled))
                    RendererLighting.SetCookieShaderProperties(light, s_PropertyBlock);

                // Set shader global properties
                RendererLighting.SetPerLightShaderGlobals(cmd, light, slotIndex, passData.isVolumetric, useShadows, LightBatch.isBatchingSupported);

                if (light.normalMapQuality != Light2D.NormalMapQuality.Disabled || light.lightType == Light2D.LightType.Point)
                    RendererLighting.SetPerPointLightShaderGlobals(cmd, light, slotIndex, LightBatch.isBatchingSupported);

                if (LightBatch.isBatchingSupported)
                {
                    RendererLighting.lightBatch.AddBatch(light, lightMaterial, light.GetMatrix(), lightMesh, 0, lightHash, index);
                    RendererLighting.lightBatch.Flush(cmd);
                }
                else
                {
#if ENABLE_PROFILER && PROFILER_INSTALLED
                    if (Renderer2D.canProfilerCapture)
                        ProfilerMarkers.s_U2DLightBatchCounterValue.Value++;
#endif
                    cmd.DrawMesh(lightMesh, light.GetMatrix(), lightMaterial, 0, 0, s_PropertyBlock);
                }
#if ENABLE_PROFILER && PROFILER_INSTALLED
                if (Renderer2D.canProfilerCapture)
                    ProfilerMarkers.s_LightRenderFrameData.Capture(light.gameObject.GetEntityId());
#endif
            }
            RendererLighting.EnableBlendStyle(cmd, indicesIndex, false);

            // Disable Rendering Layers
            if (passData.useRenderingLayers)
                cmd.DisableKeyword(ShaderGlobalKeywords.LightLayers);

            cmd.EndSample(blendOpName);
        }

        internal class PassData
        {
            internal LayerBatch layerBatch;
            internal Renderer2DData rendererData;
            internal bool isVolumetric;

            internal TextureHandle normalMap;
            internal TextureHandle[] shadowTextures;

            internal int lightTextureIndex;
            internal bool useRenderingLayers;
            internal RenderingLayerUtils.MaskSize maskSize;
            internal LightFilter filter;
        }

        // Anterra fork: which lights a pass draws.
        internal enum LightFilter
        {
            All,
            Remapped,   // lights evaluated on the ground and moved by the remap pass
            Point,      // point lights, evaluated per pixel
        }

        private class RemapPassData
        {
            internal TextureHandle source;
            internal Material material;
            internal Mesh quad;
            internal Matrix4x4 matrix;
        }

        private static readonly ProfilingSampler k_RemapSampler = new ProfilingSampler("Light2D Deferred Remap");
        private static readonly MaterialPropertyBlock s_RemapProperties = new MaterialPropertyBlock();
        private static readonly ProfilingSampler k_AOSampler = new ProfilingSampler("Light2D Deferred AO");
        private static readonly MaterialPropertyBlock s_AOProperties = new MaterialPropertyBlock();

        void InitializeRenderPass(IRasterRenderGraphBuilder builder, ContextContainer frameData, PassData passData, int batchIndex, bool isVolumetric = false)
        {
            Universal2DResourceData universal2DResourceData = frameData.Get<Universal2DResourceData>();
            CommonResourceData commonResourceData = frameData.Get<CommonResourceData>();
            Renderer2DData rendererData = frameData.Get<Universal2DRenderingData>().renderingData;
            var layerBatch = frameData.Get<Universal2DRenderingData>().layerBatches[batchIndex];

            intermediateTexture[0] = commonResourceData.activeColorTexture;

            if (layerBatch.lightStats.useNormalMap)
                builder.UseTexture(universal2DResourceData.normalsTexture[batchIndex]);

            if (layerBatch.lightStats.useShadows)
            {
                passData.shadowTextures = universal2DResourceData.shadowTextures[batchIndex];
                for (var i = 0; i < passData.shadowTextures.Length; i++)
                    builder.UseTexture(passData.shadowTextures[i]);
            }

            foreach (var light in layerBatch.lights)
            {
                if (light == null || !light.m_CookieSpriteTextureHandle.IsValid())
                    continue;

                if (!isVolumetric || (isVolumetric && light.volumetricEnabled))
                    builder.UseTexture(light.m_CookieSpriteTextureHandle);
            }

            if (rendererData.useRenderingLayers)
                builder.UseTexture(universal2DResourceData.renderingLayersTexture);

            passData.useRenderingLayers = rendererData.useRenderingLayers;
            passData.maskSize = rendererData.renderingLayersMaskSize;
            passData.layerBatch = layerBatch;
            passData.rendererData = rendererData;
            passData.isVolumetric = isVolumetric;
            passData.normalMap = layerBatch.lightStats.useNormalMap ? universal2DResourceData.normalsTexture[batchIndex] : TextureHandle.nullHandle;

            builder.AllowGlobalStateModification(true);
        }

        internal void Render(RenderGraph graph, ContextContainer frameData, int batchIndex, bool isVolumetric = false)
        {
            Universal2DResourceData universal2DResourceData = frameData.Get<Universal2DResourceData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            var layerBatch = frameData.Get<Universal2DRenderingData>().layerBatches[batchIndex];

            // Check for lighting in scene/prefab/preview camera 
            var isLightingActive = Renderer2D.IsSceneViewOrPreviewLightingActive(cameraData);

            if (!layerBatch.lightStats.useLights ||
                isVolumetric && !layerBatch.lightStats.useVolumetricLights ||
                !isLightingActive)
                return;

            if (!isVolumetric && SpriteDeferredLighting.IsActive(frameData, out var spriteData))
            {
                RenderDeferred(graph, frameData, layerBatch, batchIndex, spriteData);
                return;
            }

            AddLightPasses(graph, frameData, layerBatch, batchIndex, isVolumetric, LightFilter.All, TextureHandle.nullHandle);
        }

        // Anterra fork: deferred sprite lighting (see SpriteDeferredLighting).
        private void RenderDeferred(RenderGraph graph, ContextContainer frameData, LayerBatch layerBatch, int batchIndex, TextureHandle spriteData)
        {
            var universal2DResourceData = frameData.Get<Universal2DResourceData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            var lightTextures = universal2DResourceData.lightTextures[batchIndex];

            var anyRemapped = false;
            for (var i = 0; i < layerBatch.activeBlendStylesIndices.Length; ++i)
                anyRemapped |= HasRemappedLights(layerBatch, layerBatch.activeBlendStylesIndices[i]);

            if (anyRemapped)
            {
                AddLightPasses(graph, frameData, layerBatch, batchIndex, false, LightFilter.Remapped, spriteData);

                var material = SpriteDeferredLighting.GetRemapMaterial();
                for (var i = 0; i < lightTextures.Length; ++i)
                {
                    if (!HasRemappedLights(layerBatch, layerBatch.activeBlendStylesIndices[i]))
                        continue;

                    var desc = graph.GetTextureDesc(lightTextures[i]);
                    desc.name = "_SpriteDataLightSource";
                    desc.clearBuffer = false;
                    var copy = graph.CreateTexture(desc);
                    graph.AddCopyPass(lightTextures[i], copy, "Light2D Deferred Copy");

                    using (var builder = graph.AddRasterRenderPass<RemapPassData>("Light2D Deferred Remap", out var passData, k_RemapSampler))
                    {
                        passData.source = copy;
                        passData.material = material;
                        passData.quad = SpriteDataPrepass.GetCameraQuad(cameraData.camera, out passData.matrix);

                        builder.UseTexture(copy);
                        builder.UseTexture(spriteData);
                        builder.SetRenderAttachment(lightTextures[i], 0);
                        builder.SetRenderFunc((RemapPassData data, RasterGraphContext context) =>
                        {
                            s_RemapProperties.SetTexture(SpriteDeferredLighting.k_RemapSourceID, data.source);
                            context.cmd.DrawMesh(data.quad, data.matrix, data.material, 0, 0, s_RemapProperties);
                        });
                    }
                }
            }

            AddLightPasses(graph, frameData, layerBatch, batchIndex, false, LightFilter.Point, spriteData);

            // Ambient occlusion (SpriteDeferredLightingSettings.ambientOcclusion) darkens all of the light.
            var ambientOcclusion = frameData.Get<SpriteDataFrameData>().ambientOcclusion;
            if (ambientOcclusion.IsValid())
            {
                var material = SpriteDeferredLighting.GetAOMaterial();
                for (var i = 0; i < lightTextures.Length; ++i)
                {
                    using (var builder = graph.AddRasterRenderPass<RemapPassData>("Light2D Deferred AO", out var passData, k_AOSampler))
                    {
                        passData.source = ambientOcclusion;
                        passData.material = material;
                        passData.quad = SpriteDataPrepass.GetCameraQuad(cameraData.camera, out passData.matrix);

                        builder.UseTexture(ambientOcclusion);
                        builder.SetRenderAttachment(lightTextures[i], 0);
                        builder.SetRenderFunc((RemapPassData data, RasterGraphContext context) =>
                        {
                            s_AOProperties.SetTexture(SpriteDeferredLighting.k_AOSourceID, data.source);
                            context.cmd.DrawMesh(data.quad, data.matrix, data.material, 0, SpriteDeferredLighting.k_AOPassApply, s_AOProperties);
                        });
                    }
                }
            }
        }

        private static bool HasRemappedLights(LayerBatch layerBatch, int blendStyleIndex)
        {
            foreach (var light in layerBatch.lights)
            {
                if (light != null && light.blendStyleIndex == blendStyleIndex && SpriteDeferredLighting.IsRemappedLight(light))
                    return true;
            }
            return false;
        }

        private void AddLightPasses(RenderGraph graph, ContextContainer frameData, LayerBatch layerBatch, int batchIndex, bool isVolumetric, LightFilter filter, TextureHandle spriteData)
        {
            Universal2DResourceData universal2DResourceData = frameData.Get<Universal2DResourceData>();

            // Render single RTs by for apis that don't support MRTs
            if (!isVolumetric && !Renderer2D.supportsMRT)
            {
                var passName = ProfilerMarkers.s_LightSRTPass;
                LayerDebug.FormatPassName(layerBatch, ref passName);

                for (var i = 0; i < layerBatch.activeBlendStylesIndices.Length; ++i)
                {
                    using (var builder = graph.AddRasterRenderPass<PassData>(passName, out var passData, LayerDebug.GetProfilingSampler(passName, ProfilerMarkers.s_ProfilingSampleSRT)))
                    {
                        InitializeRenderPass(builder, frameData, passData, batchIndex, isVolumetric);
                        passData.filter = filter;
                        if (spriteData.IsValid())
                            builder.UseTexture(spriteData);

                        var lightTextures = universal2DResourceData.lightTextures[batchIndex];

                        builder.SetRenderAttachment(lightTextures[i], 0);

                        passData.lightTextureIndex = i;

                        builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                        {
                            RenderingLayerUtils.SetupProperties(context.cmd, data.maskSize);

                            Execute(context.cmd, data, data.layerBatch, data.lightTextureIndex);
                        });
                    }
                }
            }
            else
            {
                var passName = !isVolumetric ? ProfilerMarkers.s_LightPass : ProfilerMarkers.s_LightVolumetricPass;
                var profilingSampler = !isVolumetric ? ProfilerMarkers.s_ProfilingSampler : ProfilerMarkers.s_ProfilingSamplerVolume;
                LayerDebug.FormatPassName(layerBatch, ref passName);

                // Default Raster Pass with MRTs
                using (var builder = graph.AddRasterRenderPass<PassData>(passName, out var passData, LayerDebug.GetProfilingSampler(passName, profilingSampler)))
                {
                    InitializeRenderPass(builder, frameData, passData, batchIndex, isVolumetric);
                    passData.filter = filter;
                    if (spriteData.IsValid())
                        builder.UseTexture(spriteData);

                    var lightTextures = !isVolumetric ? universal2DResourceData.lightTextures[batchIndex] : intermediateTexture;

                    for (var i = 0; i < lightTextures.Length; i++)
                        builder.SetRenderAttachment(lightTextures[i], i);

                    builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                    {
                        RenderingLayerUtils.SetupProperties(context.cmd, data.maskSize);

                        for (var i = 0; i < data.layerBatch.activeBlendStylesIndices.Length; ++i)
                            Execute(context.cmd, data, data.layerBatch, i);
                    });
                }
            }
        }
    }
}
