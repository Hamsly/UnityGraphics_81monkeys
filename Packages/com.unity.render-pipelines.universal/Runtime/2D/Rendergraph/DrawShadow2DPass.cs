using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using CommonResourceData = UnityEngine.Rendering.Universal.UniversalResourceData;

namespace UnityEngine.Rendering.Universal
{
    internal class DrawShadow2DPass : ScriptableRenderPass
    {
        static readonly string k_ShadowPass = "Shadow2D UnsafePass";
        static readonly string k_ShadowVolumetricPass = "Shadow2D Volumetric UnsafePass";

        private static readonly ProfilingSampler m_ProfilingSampler = new ProfilingSampler(k_ShadowPass);
        private static readonly ProfilingSampler m_ProfilingSamplerVolume = new ProfilingSampler(k_ShadowVolumetricPass);

#if URP_COMPATIBILITY_MODE
        [Obsolete(DeprecationMessage.CompatibilityScriptingAPIObsoleteFrom2023_3)]
        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            throw new NotImplementedException();
        }
#endif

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

        public void Render(RenderGraph graph, ContextContainer frameData, Renderer2DData rendererData, ref LayerBatch layerBatch, int batchIndex, bool isVolumetric = false)
        {
            Universal2DResourceData universal2DResourceData = frameData.Get<Universal2DResourceData>();
            CommonResourceData commonResourceData = frameData.Get<CommonResourceData>();

            if (!layerBatch.lightStats.useShadows ||
                isVolumetric && !layerBatch.lightStats.useVolumetricShadowLights)
                return;

            using (var builder = graph.AddUnsafePass<PassData>(!isVolumetric ? k_ShadowPass : k_ShadowVolumetricPass, out var passData, !isVolumetric ? m_ProfilingSampler : m_ProfilingSamplerVolume))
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

                builder.SetRenderFunc((PassData data, UnsafeGraphContext context) =>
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
