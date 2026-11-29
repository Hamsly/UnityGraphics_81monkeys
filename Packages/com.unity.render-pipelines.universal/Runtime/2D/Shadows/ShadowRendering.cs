using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Renders the per light shadow textures for the custom (height based) 2D shadow system.
    /// All work is expressed with plain CommandBuffers so that it can be driven by both the
    /// Compatibility Mode passes and by Render Graph unsafe passes.
    /// </summary>
    internal static class ShadowRendering
    {
        private static readonly int k_LightPosID = Shader.PropertyToID("_LightPos");
        private static readonly int k_ShadowStencilGroupID = Shader.PropertyToID("_ShadowStencilGroup");
        private static readonly int k_ShadowTexID = Shader.PropertyToID("_ShadowTex");

        private static readonly int k_MainTex_TexelSize = Shader.PropertyToID("_MainTex_TexelSize");
        private static readonly int k_BlurStrength = Shader.PropertyToID("_BlurStrength");

        private const float k_BlurStrength_Value = 2;

        private static int m_WorkingTextureId;
        private static int[] m_RenderTargetIds = null;

        // The working texture is shared by every light of a frame. It is allocated on first use
        // and released by ReleaseWorkingTexture, instead of once per light.
        private static bool m_WorkingTextureAllocated = false;
        private static Vector2Int m_WorkingTextureSize;

        private static readonly List<ShadowCaster2D> s_LightCasters = new List<ShadowCaster2D>(128);
        private static readonly List<ShadowCaster2D> s_Silhouettes = new List<ShadowCaster2D>(128);

        public static uint maxTextureCount { get; private set; }

        public static void InitializeBudget(uint maxTextureCount)
        {
            if (m_RenderTargetIds == null || m_RenderTargetIds.Length != maxTextureCount)
            {
                m_RenderTargetIds = new int[maxTextureCount];
                ShadowRendering.maxTextureCount = maxTextureCount;

                m_WorkingTextureId = Shader.PropertyToID("_WorkingTexture");

                for (int i = 0; i < maxTextureCount; i++)
                    m_RenderTargetIds[i] = Shader.PropertyToID($"ShadowTex_{i}");
            }
        }

        /// <summary>
        /// Culls the shadow casters against the camera. Must run before light batches are calculated.
        /// </summary>
        public static void PrepareShadows(Camera camera)
        {
            var cameraRect = camera.OrthographicBounds();

            var shadowCamera = ShadowRealm2D.Instance != null ? ShadowRealm2D.Instance.ShadowCamera : null;
            if (shadowCamera != null)
                cameraRect = shadowCamera.OrthographicBounds();

            ShadowCasterGroup2DManager.OptimizeShadows(cameraRect);
        }

#if URP_COMPATIBILITY_MODE
        /// <summary>
        /// Renders the shadows of a light into a shadow texture.
        /// </summary>
        /// <returns>False if nothing casts a shadow for this light, in which case no texture is bound and the light needs no shadow sampling.</returns>
        public static bool PrerenderShadows(this IRenderPass2D pass, RenderingData renderingData, CommandBuffer cmdBuffer, ref LayerBatch layer, Light2D light, int shadowIndex, float shadowIntensity)
        {
            return PrerenderShadows(pass.rendererData, renderingData.cameraData.cameraTargetDescriptor, cmdBuffer, layer.startLayerID, light, shadowIndex);
        }
#endif

        public static bool PrerenderShadows(Renderer2DData rendererData, RenderTextureDescriptor cameraDescriptor, CommandBuffer cmdBuffer, int layerToRender, Light2D light, int shadowIndex)
        {
            if (!GatherCasters(light, layerToRender, out var lightRect))
                return false;

            CreateShadowRenderTexture(rendererData, cameraDescriptor, cmdBuffer, m_RenderTargetIds[shadowIndex], false);
            RenderShadows(rendererData, cameraDescriptor, cmdBuffer, layerToRender, light, lightRect, new RenderTargetIdentifier(m_RenderTargetIds[shadowIndex]));
            return true;
        }

        /// <summary>
        /// Renders the shadows of a light into an existing render target (used by Render Graph, which owns the shadow textures).
        /// </summary>
        public static bool PrerenderShadows(Renderer2DData rendererData, RenderTextureDescriptor cameraDescriptor, CommandBuffer cmdBuffer, int layerToRender, Light2D light, RenderTargetIdentifier target)
        {
            if (!GatherCasters(light, layerToRender, out var lightRect))
                return false;

            RenderShadows(rendererData, cameraDescriptor, cmdBuffer, layerToRender, light, lightRect, target);
            return true;
        }

        public static void SetGlobalShadowTexture(CommandBuffer cmdBuffer, Light2D light, int shadowIndex)
        {
            cmdBuffer.SetGlobalTexture(k_ShadowTexID, new RenderTargetIdentifier(m_RenderTargetIds[shadowIndex]));
        }

        public static void ReleaseShadowRenderTexture(CommandBuffer cmdBuffer, int shadowIndex)
        {
            cmdBuffer.ReleaseTemporaryRT(m_RenderTargetIds[shadowIndex]);
        }

        /// <summary>
        /// Releases the working texture shared by all lights. Call once after all lights have been rendered.
        /// </summary>
        public static void ReleaseWorkingTexture(CommandBuffer cmdBuffer)
        {
            if (!m_WorkingTextureAllocated)
                return;

            cmdBuffer.ReleaseTemporaryRT(m_WorkingTextureId);
            m_WorkingTextureAllocated = false;
        }

        private static void CreateShadowRenderTexture(Renderer2DData rendererData, RenderTextureDescriptor cameraDescriptor, CommandBuffer cmdBuffer, int rtId, bool withStencil)
        {
            var renderTextureScale = Mathf.Clamp(rendererData.lightRenderTextureScale, 0.01f, 1.0f);
            var width = (int)(cameraDescriptor.width * renderTextureScale);
            var height = (int)(cameraDescriptor.height * renderTextureScale);

            var descriptor = new RenderTextureDescriptor(width, height);
            descriptor.useMipMap = false;
            descriptor.autoGenerateMips = false;
            // Only the working texture needs the stencil buffer used to group shadow casters.
            descriptor.depthBufferBits = withStencil ? 24 : 0;
            descriptor.graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm;
            descriptor.msaaSamples = 1;
            descriptor.dimension = TextureDimension.Tex2D;

            cmdBuffer.GetTemporaryRT(rtId, descriptor, FilterMode.Point);
        }

        private static Material GetShadowMaterial(this Renderer2DData rendererData, Renderer2DData.ShadowMaterialTypes shadowMaterialType, int index)
        {
            if (shadowMaterialType == Renderer2DData.ShadowMaterialTypes.Custom)
                return null;

            if (rendererData.shadowMaterials == null)
                rendererData.RebuildMaterials();

            var shadowMaterialIndex = index % 255;
            ref var material = ref rendererData.shadowMaterials[(int)shadowMaterialType, shadowMaterialIndex];
            if (material == null)
            {
                var shader = rendererData.GetShaderType(shadowMaterialType);
                if (shader == null)
                    return null;

                material = CoreUtils.CreateEngineMaterial(shader);
                material.SetFloat(k_ShadowStencilGroupID, shadowMaterialIndex + 1);
            }

            return material;
        }

        private static Material GetRemoveSelfShadowMaterial(this Renderer2DData rendererData, int index)
        {
            if (rendererData.removeSelfShadowMaterials == null)
                rendererData.RebuildMaterials();

            var shadowMaterialIndex = index % 255;
            ref var material = ref rendererData.removeSelfShadowMaterials[shadowMaterialIndex];
            if (material == null)
            {
                var shader = rendererData.removeSelfShadowShader;
                if (shader == null)
                    return null;

                material = CoreUtils.CreateEngineMaterial(shader);
                material.SetFloat(k_ShadowStencilGroupID, shadowMaterialIndex + 1);
            }

            return material;
        }

        /// <summary>
        /// Collects the shadow casters that can affect the light on a layer.
        /// </summary>
        private static bool GatherCasters(Light2D light, int layerToRender, out Vector4 lightRect)
        {
            s_LightCasters.Clear();

            var p = light.transform.position;
            var lightRange = light.pointLightOuterRadius;
            var lightXMin = p.x - lightRange;
            var lightYMin = p.y - lightRange;
            var lightXMax = p.x + lightRange;
            var lightYMax = p.y + lightRange;
            lightRect = new Vector4(lightXMin, lightYMin, lightXMax, lightYMax);

            var shadowCasters = ShadowCasterGroup2DManager.ShadowCastersCulled;
            if (shadowCasters == null)
                return false;

            for (var i = 0; i < shadowCasters.Count; i++)
            {
                var shadowCaster = shadowCasters[i];

                if (!shadowCaster.CastsShadows || !shadowCaster.IsShadowedLayer(layerToRender))
                    continue;

                switch (shadowCaster.m_FilterMode)
                {
                    default:
                    case ShadowCaster2D.ShadowFilterMode.None: break;
                    case ShadowCaster2D.ShadowFilterMode.BlackList when shadowCaster.m_FilterLights.Contains(light):
                    case ShadowCaster2D.ShadowFilterMode.WhiteList when !shadowCaster.m_FilterLights.Contains(light):
                        continue;
                }

                if (!shadowCaster.Overlaps(lightXMin, lightYMin, lightXMax, lightYMax))
                    continue;

                s_LightCasters.Add(shadowCaster);
            }

            return s_LightCasters.Count > 0;
        }

        private static void RenderShadows(Renderer2DData rendererData, RenderTextureDescriptor cameraDescriptor, CommandBuffer cmdBuffer, int layerToRender, Light2D light, Vector4 lightRect, RenderTargetIdentifier renderTexture)
        {
            // The working texture accumulates the shadows (with stencil groups) before they are blurred into the light's shadow texture.
            var width = cameraDescriptor.width;
            var height = cameraDescriptor.height;
            if (!m_WorkingTextureAllocated || m_WorkingTextureSize.x != width || m_WorkingTextureSize.y != height)
            {
                if (m_WorkingTextureAllocated)
                    cmdBuffer.ReleaseTemporaryRT(m_WorkingTextureId);

                CreateShadowRenderTexture(rendererData, cameraDescriptor, cmdBuffer, m_WorkingTextureId, true);
                m_WorkingTextureAllocated = true;
                m_WorkingTextureSize = new Vector2Int(width, height);
            }

            var workingTexture = new RenderTargetIdentifier(m_WorkingTextureId);
            cmdBuffer.SetRenderTarget(
                workingTexture,
                RenderBufferLoadAction.DontCare,
                RenderBufferStoreAction.Store,
                RenderBufferLoadAction.DontCare,
                RenderBufferStoreAction.DontCare);
            cmdBuffer.ClearRenderTarget(true, true, Color.black); // clears the stencil as well

            var p = light.transform.position;
            cmdBuffer.SetGlobalVector(k_LightPosID, new Vector4(p.x, p.y, -p.z, 0));

            var incrementingGroupIndex = 0;
            var previousShadowGroupIndex = -1;

            s_Silhouettes.Clear();

            // Draw the shadow casting group first
            for (var i = 0; i < s_LightCasters.Count; i++)
            {
                var shadowCaster = s_LightCasters[i];

                // If the group has ended, draw the silhouettes..
                var shadowGroupIndex = shadowCaster.GetShadowGroup();
                if (LightUtility.CheckForChange(shadowGroupIndex, ref previousShadowGroupIndex))
                {
                    if (previousShadowGroupIndex != -1)
                    {
                        ExcludeSilhouettes(rendererData, cmdBuffer, layerToRender, incrementingGroupIndex);
                    }

                    incrementingGroupIndex++;
                }

                var shadowMaterial = rendererData.GetShadowMaterial(shadowCaster.materialType, incrementingGroupIndex);
                shadowCaster.CastShadows(cmdBuffer, layerToRender, light, shadowMaterial, incrementingGroupIndex);

                if (shadowCaster.useRendererSilhouette)
                    s_Silhouettes.Add(shadowCaster);
            }

            // Run the masking one last time.
            ExcludeSilhouettes(rendererData, cmdBuffer, layerToRender, incrementingGroupIndex);

            // Blur the final render into the light's shadow texture
            cmdBuffer.SetGlobalVector(k_MainTex_TexelSize, new Vector4(1f / width, 1f / height, width, height));
            cmdBuffer.SetGlobalFloat(k_BlurStrength, k_BlurStrength_Value);
            cmdBuffer.Blit(workingTexture, renderTexture, rendererData.GetPostRenderShadowMaterial(), -1);
        }

        private static void ExcludeSilhouettes(Renderer2DData rendererData, CommandBuffer cmdBuffer, int layerToRender, int groupIndex)
        {
            if (s_Silhouettes.Count == 0)
                return;

            var removeSelfShadowMaterial = rendererData.GetRemoveSelfShadowMaterial(groupIndex);
            for (var i = 0; i < s_Silhouettes.Count; i++)
                s_Silhouettes[i].ExcludeSilhouettes(cmdBuffer, layerToRender, removeSelfShadowMaterial, groupIndex);

            s_Silhouettes.Clear();
        }
    }
}
