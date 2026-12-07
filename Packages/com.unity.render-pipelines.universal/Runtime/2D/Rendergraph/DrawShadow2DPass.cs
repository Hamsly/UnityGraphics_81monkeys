using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal.U2D.Profiler;
using CommonResourceData = UnityEngine.Rendering.Universal.UniversalResourceData;

namespace UnityEngine.Rendering.Universal
{
    internal class DrawShadow2DPass : ScriptableRenderPass
    {

        private static void ExecuteShadowPass(UnsafeCommandBuffer cmd, PassData passData, Light2D light, int batchIndex)
        {
            // The custom shadow renderer is written against plain CommandBuffers.
            var nativeCmd = CommandBufferHelpers.GetNativeCommandBuffer(cmd);
            RenderTargetIdentifier target = (RTHandle)passData.shadowTextures[batchIndex];

            if (!ShadowRendering.PrerenderShadows(passData.rendererData, passData.cameraDescriptor, nativeCmd, passData.layerBatch.startLayerID, light, target))
            {
                // Nothing casts a shadow for this light. The texture is still sampled so it must be cleared to "no shadow".
                nativeCmd.SetRenderTarget(target);
                nativeCmd.ClearRenderTarget(false, true, Color.black);
            }
        }

        internal class PassData
        {
            internal LayerBatch layerBatch;
            internal Renderer2DData rendererData;
            internal TextureHandle[] shadowTextures;
            internal TextureHandle shadowDepth;
            internal bool isVolumetric;
            internal RenderTextureDescriptor cameraDescriptor;
            internal bool ownerTexture;
        }

        public void Render(RenderGraph graph, ContextContainer frameData, int batchIndex, bool isVolumetric = false)
        {
            Universal2DResourceData universal2DResourceData = frameData.Get<Universal2DResourceData>();
            CommonResourceData commonResourceData = frameData.Get<CommonResourceData>();
            Renderer2DData rendererData = frameData.Get<Universal2DRenderingData>().renderingData;
            var layerBatch = frameData.Get<Universal2DRenderingData>().layerBatches[batchIndex];

            if (!layerBatch.lightStats.useShadows ||
                isVolumetric && !layerBatch.lightStats.useVolumetricShadowLights)
                return;

            var passName = !isVolumetric ? ProfilerMarkers.s_ShadowPass : ProfilerMarkers.s_ShadowVolumetricPass;
            var profilingSampler = !isVolumetric ? ProfilerMarkers.s_ProfilingSamplerShadowPass : ProfilerMarkers.s_ProfilingSamplerShadowVolumetricPass;
            LayerDebug.FormatPassName(layerBatch, ref passName);

            using (var builder = graph.AddUnsafePass<PassData>(passName, out var passData, LayerDebug.GetProfilingSampler(passName, profilingSampler)))
            {
                passData.isVolumetric = isVolumetric;
                passData.cameraDescriptor = frameData.Get<UniversalCameraData>().cameraTargetDescriptor;
                passData.layerBatch = layerBatch;
                passData.rendererData = rendererData;
                passData.shadowTextures = universal2DResourceData.shadowTextures[batchIndex];
                passData.shadowDepth = universal2DResourceData.shadowDepth;

                for (var i = 0; i < passData.shadowTextures.Length; i++)
                    builder.UseTexture(passData.shadowTextures[i], AccessFlags.Write);

                builder.UseTexture(passData.shadowDepth, AccessFlags.Write);

                // Anterra fork: the sprite data pre-pass's silhouette owners (global _SpriteDataOwnerTexture), see ShadowRendering.
                passData.ownerTexture = false;
                if (frameData.Contains<SpriteDataFrameData>())
                {
                    var owners = frameData.Get<SpriteDataFrameData>().owners;
                    if (owners.IsValid())
                    {
                        builder.UseTexture(owners);
                        passData.ownerTexture = true;
                    }
                }

                builder.AllowGlobalStateModification(true);

                builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) =>
                {
                    ShadowRendering.s_OwnerTextureBound = data.ownerTexture;
                    for (int i = 0; i < data.layerBatch.shadowIndices.Count; ++i)
                    {
                        var cmd = context.cmd;
                        var index = data.layerBatch.shadowIndices[i];
                        var light = data.layerBatch.lights[index];

                        if (data.isVolumetric && !RendererLighting.CanCastVolumetricShadows(light, data.layerBatch.endLayerValue))
                            continue;

                        // Shadow Pass
                        ExecuteShadowPass(cmd, data, light, i);
                    }

                    ShadowRendering.ReleaseWorkingTexture(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd));
                    ShadowRendering.s_OwnerTextureBound = false;
                });
            }
        }
    }
}
