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
        private static readonly int k_ShadowTexID = Shader.PropertyToID("_ShadowTex");

        private static readonly int k_MainTex_TexelSize = Shader.PropertyToID("_MainTex_TexelSize");
        private static readonly int k_BlurStrength = Shader.PropertyToID("_BlurStrength");

        private const float k_BlurStrength_Value = 2;

        // Anterra fork: shadow caster IDs replace the stencil shadow groups (see ShadowCasterID.hlsl). A second render
        // target collects the lowest and highest caster ID of the shadows on each pixel, and a silhouette only
        // removes the shadow where all of it is its own caster's. This doesn't depend on draw order or on a material
        // per group, so casters of different groups can share materials and batches.
        private static readonly int k_ShadowCasterIDID = Shader.PropertyToID("_ShadowCasterID");
        private static readonly int k_ShadowCasterIDsID = Shader.PropertyToID("_ShadowCasterIDs");
        private static readonly RenderTargetIdentifier[] s_WorkingTargets = new RenderTargetIdentifier[2];
        private static GraphicsFormat s_CasterIDFormat = GraphicsFormat.None;

        /// <summary>
        /// The shadow caster ID of a shadow group, as the shaders read it: n / 65535 with n in 1..65534.
        /// </summary>
        internal static float CasterID(int shadowGroup)
        {
            return ((uint)shadowGroup % 65534u + 1u) / 65535f;
        }

        private static int[] m_RenderTargetIds = null;

        private static readonly List<ShadowCaster2D> s_LightCasters = new List<ShadowCaster2D>(128);
        private static readonly List<ShadowCaster2D> s_Silhouettes = new List<ShadowCaster2D>(128);

        private static readonly List<ShadowCaster2D> s_OverheadCasters = new List<ShadowCaster2D>(8);

        // Anterra fork: the camera being rendered, for the light area clear and blur.
        private static Camera s_Camera;
        private static int s_LightPassCount;
        private static Mesh s_UnitQuad;
        private static readonly int k_ShadowWorkingTexID = Shader.PropertyToID("_ShadowWorkingTex");
        private static readonly int k_ShadowAreaTexelSizeID = Shader.PropertyToID("_ShadowAreaTexelSize");

        private const int k_PassBlurFullScreen = 0;
        private const int k_PassBlurArea = 1;
        private const int k_PassClearArea = 2;
        private const int k_PassResolveOverhead = 3;

        private static readonly int k_ShadowResolveSourceID = Shader.PropertyToID("_ShadowResolveSource");

        // Shadow2DRemoveSelf pass that removes the shadows of every caster at once from _SpriteDataOwnerTexture.
        private const int k_PassRemoveSelfOwners = 1;

        // Render Graph: set by DrawShadow2DPass while it renders with the sprite data pre-pass's owner texture bound.
        // Compatibility Mode uses SpriteDataPrepass.s_OwnerCamera instead.
        internal static bool s_OwnerTextureBound;

        // Changes with every camera render, so each caster checks its silhouette materials once per render.
        internal static int s_PrepareVersion;

        /// <summary>
        /// Anterra fork: copies of one light's caster ID target and shadow texture, for SpriteHeightDebug's light views.
        /// </summary>
        internal sealed class DebugCapture
        {
            internal RenderTexture casterIDs;
            internal RenderTexture shadow;
            internal int version = -1;      // s_PrepareVersion of the camera render that wrote it
            internal int layer;             // sorting layer the shadows were rendered for
            internal Vector4 lightRect;     // world space square the light reads (x min, y min, x max, y max)
            internal bool areaOnly;         // only the light's square was cleared, so the rest is stale

            // The casters the light drew, for the window's legend.
            internal readonly List<ShadowCaster2D> casters = new List<ShadowCaster2D>();
            internal void Release()
            {
                CoreUtils.Destroy(casterIDs);
                CoreUtils.Destroy(shadow);
                casterIDs = shadow = null;
            }
        }

        // The light SpriteHeightDebug captures, or null. Set by SpriteHeightDebug for each camera render.
        internal static Light2D s_DebugLight;

        // Sorting layer ID to capture, or int.MinValue for any (the last one rendered wins).
        internal static int s_DebugLayer = int.MinValue;

        internal static readonly Dictionary<Camera, DebugCapture> s_DebugCaptures = new Dictionary<Camera, DebugCapture>();

        internal static void ReleaseDebugCaptures()
        {
            foreach (var capture in s_DebugCaptures.Values)
                capture.Release();
            s_DebugCaptures.Clear();
        }

        private static RenderTexture EnsureCopy(RenderTexture copy, RenderTextureDescriptor descriptor, string name)
        {
            if (copy != null && copy.width == descriptor.width && copy.height == descriptor.height && copy.graphicsFormat == descriptor.graphicsFormat)
                return copy;

            CoreUtils.Destroy(copy);
            copy = new RenderTexture(descriptor) { name = name, filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            copy.Create();
            return copy;
        }

        private static void CaptureForDebug(CommandBuffer cmdBuffer, Renderer2DData rendererData, RenderTextureDescriptor cameraDescriptor, int layerToRender, Vector4 lightRect, bool areaOnly, RenderTargetIdentifier shadowTexture)
        {
            var camera = s_Camera;
            if (camera == null)
                return;

            if (!s_DebugCaptures.TryGetValue(camera, out var capture))
                s_DebugCaptures[camera] = capture = new DebugCapture();

            capture.casterIDs = EnsureCopy(capture.casterIDs, s_CasterIDRT.descriptor, "_ShadowDebugCasterIDs");
            capture.shadow = EnsureCopy(capture.shadow, ShadowTextureDescriptor(rendererData, cameraDescriptor, GraphicsFormat.R8G8B8A8_UNorm), "_ShadowDebugShadowTex");
            capture.version = s_PrepareVersion;
            capture.layer = layerToRender;
            capture.lightRect = lightRect;
            capture.areaOnly = areaOnly;
            capture.casters.Clear();
            capture.casters.AddRange(s_LightCasters);

            cmdBuffer.CopyTexture(s_CasterIDRT, capture.casterIDs);
            cmdBuffer.Blit(shadowTexture, capture.shadow);
        }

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
            s_PrepareVersion++;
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

            CreateShadowRenderTexture(rendererData, cameraDescriptor, cmdBuffer, m_RenderTargetIds[shadowIndex]);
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
            // Anterra fork: the working textures are kept between frames (see EnsureWorkingTextures).
        }

        // Anterra fork: render textures rather than temporary render targets, because Render Graph ignores a binding
        // of several temporary render targets in its unsafe passes (the draws then go to the previous target).
        // Reallocated only when the size changes.
        private static RenderTexture s_WorkingRT;
        private static RenderTexture s_CasterIDRT;

        private static RenderTexture s_ResolveRT;

        private static void EnsureResolveTexture()
        {
            if (s_ResolveRT != null && s_ResolveRT.IsCreated() && s_ResolveRT.width == s_WorkingRT.width && s_ResolveRT.height == s_WorkingRT.height)
                return;

            if (s_ResolveRT != null)
            {
                s_ResolveRT.Release();
                CoreUtils.Destroy(s_ResolveRT);
            }

            s_ResolveRT = new RenderTexture(s_WorkingRT.descriptor) { name = "_ShadowResolveSource", filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            s_ResolveRT.Create();
        }

        private static void EnsureWorkingTextures(Renderer2DData rendererData, RenderTextureDescriptor cameraDescriptor)
        {
            var descriptor = ShadowTextureDescriptor(rendererData, cameraDescriptor, GraphicsFormat.R8G8B8A8_UNorm);
            if (s_WorkingRT != null && s_WorkingRT.IsCreated() && s_WorkingRT.width == descriptor.width && s_WorkingRT.height == descriptor.height)
                return;

            ReleaseWorkingTextures();

            s_WorkingRT = new RenderTexture(descriptor) { name = "_ShadowWorkingTexture", filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            s_WorkingRT.Create();

            // 16 bits per channel, so every caster ID (n / 65535) is stored exactly.
            if (s_CasterIDFormat == GraphicsFormat.None)
                s_CasterIDFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R16G16_UNorm, GraphicsFormatUsage.Render) &&
                                   SystemInfo.IsFormatSupported(GraphicsFormat.R16G16_UNorm, GraphicsFormatUsage.Blend)
                    ? GraphicsFormat.R16G16_UNorm
                    : GraphicsFormat.R32G32_SFloat;

            descriptor.graphicsFormat = s_CasterIDFormat;
            s_CasterIDRT = new RenderTexture(descriptor) { name = "_ShadowCasterIDs", filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            s_CasterIDRT.Create();
        }

        private static void ReleaseWorkingTextures()
        {
            if (s_WorkingRT != null)
            {
                s_WorkingRT.Release();
                CoreUtils.Destroy(s_WorkingRT);
            }

            if (s_CasterIDRT != null)
            {
                s_CasterIDRT.Release();
                CoreUtils.Destroy(s_CasterIDRT);
            }

            if (s_ResolveRT != null)
            {
                s_ResolveRT.Release();
                CoreUtils.Destroy(s_ResolveRT);
            }

            s_WorkingRT = null;
            s_CasterIDRT = null;
            s_ResolveRT = null;
        }

        private static RenderTextureDescriptor ShadowTextureDescriptor(Renderer2DData rendererData, RenderTextureDescriptor cameraDescriptor, GraphicsFormat format)
        {
            var renderTextureScale = Mathf.Clamp(rendererData.lightRenderTextureScale, 0.01f, 1.0f);
            var width = (int)(cameraDescriptor.width * renderTextureScale);
            var height = (int)(cameraDescriptor.height * renderTextureScale);

            var descriptor = new RenderTextureDescriptor(width, height);
            descriptor.useMipMap = false;
            descriptor.autoGenerateMips = false;
            descriptor.depthBufferBits = 0;
            descriptor.graphicsFormat = format;
            descriptor.msaaSamples = 1;
            descriptor.dimension = TextureDimension.Tex2D;
            return descriptor;
        }

        private static void CreateShadowRenderTexture(Renderer2DData rendererData, RenderTextureDescriptor cameraDescriptor, CommandBuffer cmdBuffer, int rtId)
        {
            cmdBuffer.GetTemporaryRT(rtId, ShadowTextureDescriptor(rendererData, cameraDescriptor, GraphicsFormat.R8G8B8A8_UNorm), FilterMode.Point);
        }

        private static Material GetShadowMaterial(this Renderer2DData rendererData, Renderer2DData.ShadowMaterialTypes shadowMaterialType)
        {
            if (shadowMaterialType == Renderer2DData.ShadowMaterialTypes.Custom)
                return null;

            if (rendererData.shadowMaterials == null)
                rendererData.RebuildMaterials();

            // One material per shader. Caster IDs (not stencil values) tell the casters apart.
            ref var material = ref rendererData.shadowMaterials[(int)shadowMaterialType, 0];
            if (material == null)
            {
                var shader = rendererData.GetShaderType(shadowMaterialType);
                if (shader == null)
                    return null;

                material = CoreUtils.CreateEngineMaterial(shader);
            }

            return material;
        }

        private static Material GetRemoveSelfShadowMaterial(this Renderer2DData rendererData)
        {
            if (rendererData.removeSelfShadowMaterials == null)
                rendererData.RebuildMaterials();

            ref var material = ref rendererData.removeSelfShadowMaterials[0];
            if (material == null)
            {
                var shader = rendererData.removeSelfShadowShader;
                if (shader == null)
                    return null;

                material = CoreUtils.CreateEngineMaterial(shader);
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
            // The working texture accumulates the shadows before they are blurred into the light's shadow texture, and
            // the caster ID texture their caster IDs (ShadowCasterID.hlsl).
            var width = cameraDescriptor.width;
            var height = cameraDescriptor.height;
            EnsureWorkingTextures(rendererData, cameraDescriptor);

            var workingTexture = new RenderTargetIdentifier(s_WorkingRT);
            var casterIDs = new RenderTargetIdentifier(s_CasterIDRT);
            s_WorkingTargets[0] = workingTexture;
            s_WorkingTargets[1] = casterIDs;

            // A point light only reads its shadow texture inside its square, so when that square is a small part of
            // the screen only that area (plus what the blur reads) is cleared and blurred.
            var postRenderMaterial = rendererData.GetPostRenderShadowMaterial();
            var textureScale = Mathf.Clamp(rendererData.lightRenderTextureScale, 0.01f, 1.0f); // as in CreateShadowRenderTexture
            var areaWidth = (int)(width * textureScale);
            var areaHeight = (int)(height * textureScale);
            var useArea = TryGetLightArea(light, areaHeight, out var outputMatrix, out var clearMatrix);

            // Always clear buffers
            // Each target on its own: a clear with both bound doesn't clear the second one in every render path.
            // Alpha 0 is "every height" (ShadowHeight.hlsl), IDs 0 is "no shadow".
            cmdBuffer.SetRenderTarget(casterIDs, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
            cmdBuffer.ClearRenderTarget(false, true, Color.clear);
            cmdBuffer.SetRenderTarget(workingTexture, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
            cmdBuffer.ClearRenderTarget(false, true, Color.clear);

            cmdBuffer.SetRenderTarget(s_WorkingTargets, BuiltinRenderTextureType.None);

            if (useArea)
            {
                cmdBuffer.DrawMesh(s_UnitQuad, clearMatrix, postRenderMaterial, 0, k_PassClearArea);
            }

            var p = light.transform.position;
            cmdBuffer.SetGlobalVector(k_LightPosID, new Vector4(p.x, p.y, -p.z, 0));

            var pass = ++s_LightPassCount;
            var currentCasterID = -1f;

            // With the pre-pass's owner texture, the casters whose silhouettes write their ID there are removed together.
            var useOwners = OwnerTextureAvailable();
            var ownerSilhouettes = false;

            s_Silhouettes.Clear();
            s_OverheadCasters.Clear();

            // The shadows blend with Max and the silhouettes are drawn after all of them, so the order doesn't matter.
            for (var i = 0; i < s_LightCasters.Count; i++)
            {
                var shadowCaster = s_LightCasters[i];

                // Collect overhead shadows for later.
                if (shadowCaster.isOverheadShadow)
                {
                    s_OverheadCasters.Add(shadowCaster);
                    continue; // don't need to do all the other shit, just move on.
                }

                var casterID = CasterID(shadowCaster.GetShadowGroup());
                var shadowMaterial = rendererData.GetShadowMaterial(shadowCaster.materialType);

                // Static casters are drawn once per light, as their batch, when the first one is reached.
                if (shadowCaster.isStaticCaster && StaticShadowBatches.TryGetBatch(shadowCaster, out var batch))
                {
                    if (batch.lastDrawnPass != pass)
                    {
                        batch.lastDrawnPass = pass;
                        batch.Draw(cmdBuffer, shadowMaterial);
                    }
                }
                else
                {
                    if (casterID != currentCasterID)
                    {
                        cmdBuffer.SetGlobalFloat(k_ShadowCasterIDID, casterID);
                        currentCasterID = casterID;
                    }

                    shadowCaster.CastShadows(cmdBuffer, layerToRender, light, shadowMaterial, 0);
                }

                if (shadowCaster.useRendererSilhouette)
                {
                    if (useOwners && shadowCaster.UsesOwnerSilhouette(s_PrepareVersion))
                        ownerSilhouettes = true;
                    else
                        s_Silhouettes.Add(shadowCaster);
                }
            }

            // Each silhouette removes the shadow from its sprite where all of the shadow is its own caster's.
            var silhouettesDrawn = s_Silhouettes.Count > 0 || ownerSilhouettes;
            if (silhouettesDrawn)
            {
                cmdBuffer.SetRenderTarget(workingTexture);
                cmdBuffer.SetGlobalTexture(k_ShadowCasterIDsID, casterIDs);
                ExcludeSilhouettes(rendererData, cmdBuffer, layerToRender, ownerSilhouettes);
            }

            // Enqueue overhead shadow draw calls if we have any.
            if (s_OverheadCasters.Count > 0)
                DrawOverheadShadows(cmdBuffer, layerToRender, light, postRenderMaterial, silhouettesDrawn, clearMatrix, workingTexture);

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

            if (s_DebugLight == light && (s_DebugLayer == int.MinValue || s_DebugLayer == layerToRender))
                CaptureForDebug(cmdBuffer, rendererData, cameraDescriptor, layerToRender, lightRect, useArea, renderTexture);
        }

        private static void DrawOverheadShadows(CommandBuffer cmdBuffer, int layerToRender, Light2D light, Material postRenderMaterial,
            bool silhouettesDrawn, Matrix4x4 clearMatrix, RenderTargetIdentifier workingTexture)
        {
            if (silhouettesDrawn)
            {
                // Remove silhouetts
                EnsureResolveTexture();
                cmdBuffer.CopyTexture(s_WorkingRT, s_ResolveRT);
                cmdBuffer.SetGlobalTexture(k_ShadowResolveSourceID, s_ResolveRT);

                cmdBuffer.SetRenderTarget(workingTexture);
                cmdBuffer.DrawProcedural(Matrix4x4.identity, postRenderMaterial, k_PassResolveOverhead, MeshTopology.Triangles, 3);
            }

            cmdBuffer.SetRenderTarget(s_WorkingTargets, BuiltinRenderTextureType.None);

            var currentCasterID = -1f;
            for (var i = 0; i < s_OverheadCasters.Count; i++)
            {
                var shadowCaster = s_OverheadCasters[i];
                var casterID = CasterID(shadowCaster.GetShadowGroup());
                if (casterID != currentCasterID)
                {
                    cmdBuffer.SetGlobalFloat(k_ShadowCasterIDID, casterID);
                    currentCasterID = casterID;
                }

                shadowCaster.CastShadows(cmdBuffer, layerToRender, light, null, 0);
            }

            s_OverheadCasters.Clear();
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

        private static bool OwnerTextureAvailable()
        {
            var camera = s_Camera;
            return camera != null &&
                   (s_OwnerTextureBound || SpriteDataPrepass.s_OwnerCamera == camera) &&
                   SpriteDataPrepassPass.SupportsDeferredLighting(camera); // the camera quad needs an orthographic camera without rotation
        }

        private static void ExcludeSilhouettes(Renderer2DData rendererData, CommandBuffer cmdBuffer, int layerToRender, bool drawOwners)
        {
            if (s_Silhouettes.Count == 0 && !drawOwners)
                return;

            var removeSelfShadowMaterial = rendererData.GetRemoveSelfShadowMaterial();
            if (drawOwners && removeSelfShadowMaterial != null)
            {
                var quad = SpriteDataPrepass.GetCameraQuad(s_Camera, out var quadMatrix);
                cmdBuffer.DrawMesh(quad, quadMatrix, removeSelfShadowMaterial, 0, k_PassRemoveSelfOwners);
            }

            var currentCasterID = -1f;
            for (var i = 0; i < s_Silhouettes.Count; i++)
            {
                var casterID = CasterID(s_Silhouettes[i].GetShadowGroup());
                if (casterID != currentCasterID)
                {
                    cmdBuffer.SetGlobalFloat(k_ShadowCasterIDID, casterID);
                    currentCasterID = casterID;
                }

                s_Silhouettes[i].ExcludeSilhouettes(cmdBuffer, layerToRender, removeSelfShadowMaterial, 0);
            }

            s_Silhouettes.Clear();
        }
    }
}
