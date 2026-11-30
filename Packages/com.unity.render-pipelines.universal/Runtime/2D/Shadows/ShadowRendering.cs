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

        // Anterra fork: stencil values 1..239 go to shadow groups in draw order (wrapping around). The top values are
        // reserved for ShadowCustomCaster2D: its materials are also driven by game scripts every frame, so they can't
        // be swapped for one copy per group, and each custom caster keeps a fixed value instead.
        internal const int k_CustomCasterStencilValues = 16;
        private const int k_GroupStencilValues = 255 - k_CustomCasterStencilValues;

        private static int m_WorkingTextureId;
        private static int[] m_RenderTargetIds = null;

        // The working texture is shared by every light of a frame. It is allocated on first use
        // and released by ReleaseWorkingTexture, instead of once per light.
        private static bool m_WorkingTextureAllocated = false;
        private static Vector2Int m_WorkingTextureSize;

        private static readonly List<ShadowCaster2D> s_LightCasters = new List<ShadowCaster2D>(128);
        private static readonly List<ShadowCaster2D> s_Silhouettes = new List<ShadowCaster2D>(128);

        // Anterra fork: the camera being rendered, for the light area clear and blur.
        private static Camera s_Camera;
        private static int s_LightPassCount;
        private static Mesh s_UnitQuad;
        private static readonly int k_ShadowWorkingTexID = Shader.PropertyToID("_ShadowWorkingTex");
        private static readonly int k_ShadowAreaTexelSizeID = Shader.PropertyToID("_ShadowAreaTexelSize");

        private const int k_PassBlurFullScreen = 0;
        private const int k_PassBlurArea = 1;
        private const int k_PassClearArea = 2;

        // Texels around the light's square that are still written, and the extra texels the blur reads beyond those.
        private const float k_AreaOutputMargin = 2;
        private const float k_AreaClearMargin = k_AreaOutputMargin + 3;

        // Above this share of the screen a full screen clear and blur is cheaper than drawing quads.
        private const float k_AreaMaxScreenShare = 0.8f;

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
            s_Camera = camera;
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

            var shadowMaterialIndex = index % k_GroupStencilValues;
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

            var shadowMaterialIndex = index % k_GroupStencilValues;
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

            // A point light only reads its shadow texture inside its square, so when that square is a small part of
            // the screen only that area (plus what the blur reads) is cleared and blurred.
            var postRenderMaterial = rendererData.GetPostRenderShadowMaterial();
            var textureScale = Mathf.Clamp(rendererData.lightRenderTextureScale, 0.01f, 1.0f); // as in CreateShadowRenderTexture
            var areaWidth = (int)(width * textureScale);
            var areaHeight = (int)(height * textureScale);
            var useArea = TryGetLightArea(light, areaHeight, out var outputMatrix, out var clearMatrix);
            if (useArea)
                cmdBuffer.DrawMesh(s_UnitQuad, clearMatrix, postRenderMaterial, 0, k_PassClearArea);
            else
                cmdBuffer.ClearRenderTarget(true, true, Color.clear); // clears the stencil as well, alpha is the shadow height (see ShadowHeight.hlsl)

            var p = light.transform.position;
            cmdBuffer.SetGlobalVector(k_LightPosID, new Vector4(p.x, p.y, -p.z, 0));

            var incrementingGroupIndex = 0;
            var previousShadowGroupIndex = -1;
            var pass = ++s_LightPassCount;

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

                // Static mesh members of a composite are drawn once, as their merged mesh, when the first one is reached.
                if (shadowCaster is ShadowMeshCaster2D meshCaster &&
                    meshCaster.m_ShadowCasterGroup is CompositeShadowCaster2D composite &&
                    composite.TryGetStaticMeshBatch(meshCaster, out var batch))
                {
                    if (batch.lastDrawnPass != pass)
                    {
                        batch.lastDrawnPass = pass;
                        batch.Draw(cmdBuffer, shadowMaterial);
                    }
                }
                else
                {
                    shadowCaster.CastShadows(cmdBuffer, layerToRender, light, shadowMaterial, incrementingGroupIndex);
                }

                if (shadowCaster.useRendererSilhouette)
                    s_Silhouettes.Add(shadowCaster);
            }

            // Run the masking one last time.
            ExcludeSilhouettes(rendererData, cmdBuffer, layerToRender, incrementingGroupIndex);

            // Blur the final render into the light's shadow texture
            cmdBuffer.SetGlobalVector(k_MainTex_TexelSize, new Vector4(1f / width, 1f / height, width, height));
            cmdBuffer.SetGlobalFloat(k_BlurStrength, k_BlurStrength_Value);
            if (useArea)
            {
                // Pixels outside the area keep whatever the texture held. The light never reads them.
                cmdBuffer.SetGlobalTexture(k_ShadowWorkingTexID, workingTexture);
                cmdBuffer.SetGlobalVector(k_ShadowAreaTexelSizeID, new Vector4(1f / areaWidth, 1f / areaHeight, areaWidth, areaHeight));
                cmdBuffer.SetRenderTarget(renderTexture, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                cmdBuffer.DrawMesh(s_UnitQuad, outputMatrix, postRenderMaterial, 0, k_PassBlurArea);
            }
            else
            {
                cmdBuffer.Blit(workingTexture, renderTexture, postRenderMaterial, k_PassBlurFullScreen);
            }
        }

        /// <summary>
        /// Gets the world space quads covering a point light's square (plus the blur margins), clipped to the
        /// camera. Returns false when the full screen path must be used: not an orthographic camera, not a point
        /// light, a persistent light (drawn at the origin), or a square that covers most of the screen.
        /// </summary>
        private static bool TryGetLightArea(Light2D light, int height, out Matrix4x4 outputMatrix, out Matrix4x4 clearMatrix)
        {
            outputMatrix = clearMatrix = default;

            var camera = s_Camera;
            if (camera == null || !camera.orthographic || !light.isPointLight || light.lightIsPersistent || height <= 0)
                return false;

            var cameraTransform = camera.transform;
            if (cameraTransform.rotation != Quaternion.identity)
                return false;

            var halfHeight = camera.orthographicSize;
            var halfWidth = halfHeight * camera.aspect;
            var cameraPosition = cameraTransform.position;
            var worldPerTexel = 2f * halfHeight / height;

            var p = light.transform.position;
            var radius = light.pointLightOuterRadius;

            // Area the light reads, plus a small margin for rasterization and sampling.
            var outputMargin = k_AreaOutputMargin * worldPerTexel;
            var output = Rect.MinMaxRect(
                Mathf.Max(p.x - radius - outputMargin, cameraPosition.x - halfWidth),
                Mathf.Max(p.y - radius - outputMargin, cameraPosition.y - halfHeight),
                Mathf.Min(p.x + radius + outputMargin, cameraPosition.x + halfWidth),
                Mathf.Min(p.y + radius + outputMargin, cameraPosition.y + halfHeight));

            if (output.width <= 0 || output.height <= 0)
                return false;

            if (output.width * output.height > k_AreaMaxScreenShare * 4f * halfWidth * halfHeight)
                return false;

            var clearMargin = (k_AreaClearMargin - k_AreaOutputMargin) * worldPerTexel;
            var clear = Rect.MinMaxRect(output.xMin - clearMargin, output.yMin - clearMargin, output.xMax + clearMargin, output.yMax + clearMargin);

            if (s_UnitQuad == null)
            {
                s_UnitQuad = new Mesh { name = "Shadow2D Area Quad", hideFlags = HideFlags.HideAndDontSave };
                s_UnitQuad.vertices = new[] { new Vector3(0, 0), new Vector3(0, 1), new Vector3(1, 1), new Vector3(1, 0) };
                s_UnitQuad.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
                s_UnitQuad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                s_UnitQuad.UploadMeshData(true);
            }

            // Halfway between the clip planes, so the quads are never clipped.
            var z = cameraPosition.z + 0.5f * (camera.nearClipPlane + camera.farClipPlane);
            outputMatrix = Matrix4x4.TRS(new Vector3(output.xMin, output.yMin, z), Quaternion.identity, new Vector3(output.width, output.height, 1));
            clearMatrix = Matrix4x4.TRS(new Vector3(clear.xMin, clear.yMin, z), Quaternion.identity, new Vector3(clear.width, clear.height, 1));
            return true;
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
