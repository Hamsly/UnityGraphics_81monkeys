using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
// URP has its own internal RenderGraphUtils, which hides the core one inside this namespace.
using CoreRenderGraphUtils = UnityEngine.Rendering.RenderGraphModule.Util.RenderGraphUtils;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// What <see cref="SpriteHeightDebug"/> shows.
    /// </summary>
    public enum SpriteHeightDebugMode
    {
        /// <summary>No debug view.</summary>
        Off,
        /// <summary>Height of each pixel above the point it reads its lighting from, in pixels.</summary>
        Height,
        /// <summary>The world position each pixel reads its lighting from, as colored cells with grid lines.</summary>
        LightingPoint,
        /// <summary>The decoded offset vector (red = x, green = y).</summary>
        Offset,
        /// <summary>Whether a sprite has an offset map (green) or not (red).</summary>
        Coverage,
        /// <summary>Height read back from the sprite data pre-pass texture (what deferred lighting will use).</summary>
        PrepassHeight,
        /// <summary>Lighting point read back from the sprite data pre-pass texture.</summary>
        PrepassLightingPoint,
        /// <summary>
        /// The stencil value each pixel ends the frame with, rebuilt by redrawing the sprites with their own stencil
        /// properties (_StencilRef, _StencilComp, _StencilPass, _zFail) and depth state.
        /// </summary>
        Stencil,
        /// <summary>The shadow caster whose silhouette each pixel is, from the sprite data pre-pass.</summary>
        SilhouetteOwners,
        /// <summary>The shadow caster IDs of <see cref="SpriteHeightDebug.light"/>'s shadows.</summary>
        LightCasterIDs,
        /// <summary><see cref="SpriteHeightDebug.light"/>'s shadow texture: strength and the height it reaches.</summary>
        LightShadow,
    }

    /// <summary>
    /// Anterra fork: debug view of the sprite offset maps (the per pixel heights the depth sprite shaders use to
    /// place lighting). Redraws every visible sprite with Hidden/Anterra/SpriteHeightDebug in the 2D renderer's sort
    /// order, keeping each sprite's own material and renderer properties, and blends the result over the frame.
    /// Needs no renderer feature: the pass is enqueued per camera while a mode is active.
    /// The shader has to be in the build for this to work in a player (Always Included Shaders).
    /// </summary>
    public static class SpriteHeightDebug
    {
        private static SpriteHeightDebugMode s_Mode;
        private static SpriteHeightDebugPass s_Pass;
        private static bool s_Subscribed;

        private static readonly int k_ParamsID = Shader.PropertyToID("_SpriteHeightDebugParams");

        /// <summary>The active view. Setting a mode other than Off starts drawing it.</summary>
        public static SpriteHeightDebugMode mode
        {
            get => s_Mode;
            set
            {
                var wasPrepass = UsesPrepass(s_Mode);
                s_Mode = value;
                var isPrepass = UsesPrepass(s_Mode);
                if (isPrepass && !wasPrepass)
                    SpriteDataPrepass.Request();
                else if (!isPrepass && wasPrepass)
                    SpriteDataPrepass.Release();
                if (!UsesLight(s_Mode))
                {
                    ShadowRendering.s_DebugLight = null;
                    ShadowRendering.ReleaseDebugCaptures();
                }
                UpdateSubscription();
            }
        }

        internal static bool UsesPrepass(SpriteHeightDebugMode m) => m == SpriteHeightDebugMode.PrepassHeight || m == SpriteHeightDebugMode.PrepassLightingPoint || m == SpriteHeightDebugMode.SilhouetteOwners;

        internal static bool UsesLight(SpriteHeightDebugMode m) => m == SpriteHeightDebugMode.LightCasterIDs || m == SpriteHeightDebugMode.LightShadow;

        /// <summary>The light the light views show.</summary>
        public static Light2D light;

        /// <summary>
        /// Sorting layer ID whose shadows the light views show (a light renders its shadows once per layer batch).
        /// int.MinValue shows the last one rendered.
        /// </summary>
        public static int lightSortingLayer = int.MinValue;

        /// <summary>
        /// The light view's copy for this camera, or null when the light rendered no shadows in the camera's last render.
        /// </summary>
        internal static ShadowRendering.DebugCapture GetCapture(Camera camera)
        {
            if (camera == null || !ShadowRendering.s_DebugCaptures.TryGetValue(camera, out var capture))
                return null;
            return capture.casterIDs != null && capture.shadow != null ? capture : null;
        }

        /// <summary>The color the views give a shadow caster ID or stencil value (the shader's IDColor).</summary>
        public static Color IDColor(int n)
        {
            static float Frac(float v) => v - Mathf.Floor(v);
            float x = n, y = 3;
            var p = new Vector3(Frac(x * 0.1031f), Frac(y * 0.1030f), Frac(x * 0.0973f));
            var d = p.x * (p.y + 33.33f) + p.y * (p.x + 33.33f) + p.z * (p.z + 33.33f);
            p += new Vector3(d, d, d);
            return new Color(
                0.3f + 0.7f * Frac((p.x + p.y) * p.z),
                0.3f + 0.7f * Frac((p.x + p.z) * p.y),
                0.3f + 0.7f * Frac((p.y + p.z) * p.x));
        }

        /// <summary>The ID the views show for a shadow caster (its shadow caster ID as an integer, 1 to 65534).</summary>
        public static int CasterIDNumber(ShadowCaster2D caster) => (int)((uint)caster.GetShadowGroup() % 65534u + 1u);

        /// <summary>How strongly the view covers the frame (0 to 1).</summary>
        public static float opacity = 0.85f;

        /// <summary>Height in pixels at the top of the Height color ramp.</summary>
        public static float maxHeight = 96f;

        /// <summary>Pixels between the contour lines of the Height view. 0 hides them.</summary>
        public static float contourStep = 8f;

        /// <summary>World units per cell of the LightingPoint view.</summary>
        public static float cellSize = 1f;

        /// <summary>Draw the view in the game cameras.</summary>
        public static bool gameView = true;

        /// <summary>Draw the view in the scene view.</summary>
        public static bool sceneView = true;

        /// <summary>Override for the debug shader. Found by name when null.</summary>
        public static Shader shader;

        private static void UpdateSubscription()
        {
            var wanted = s_Mode != SpriteHeightDebugMode.Off;
            if (wanted == s_Subscribed)
                return;

            if (wanted)
            {
                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            }
            else
            {
                RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
                s_Pass?.Dispose();
                s_Pass = null;
            }

            s_Subscribed = wanted;
        }

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (s_Mode == SpriteHeightDebugMode.Off)
                return;

            // ShadowRendering copies this light's textures while it renders them.
            var showLight = UsesLight(s_Mode);
            ShadowRendering.s_DebugLight = showLight ? light : null;
            ShadowRendering.s_DebugLayer = lightSortingLayer;
            if (showLight && light == null)
                return;

            var wanted = camera.cameraType switch
            {
                CameraType.Game => gameView,
                CameraType.SceneView => sceneView,
                _ => false,
            };
            if (!wanted)
                return;

            var cameraData = camera.GetUniversalAdditionalCameraData();
            if (cameraData == null || cameraData.scriptableRenderer is not Renderer2D)
                return;

            if (s_Pass == null)
            {
                var debugShader = shader != null ? shader : Shader.Find("Hidden/Anterra/SpriteHeightDebug");
                if (debugShader == null)
                    return;

                s_Pass = new SpriteHeightDebugPass(debugShader);
            }

            Shader.SetGlobalVector(k_ParamsID, new Vector4(VisualMode(s_Mode), Mathf.Max(1f, maxHeight), Mathf.Max(0f, contourStep), Mathf.Max(0.01f, cellSize)));
            s_Pass.opacity = Mathf.Clamp01(opacity);
            s_Pass.mode = s_Mode;
            cameraData.scriptableRenderer.EnqueuePass(s_Pass);
        }

        // The shader's coloring mode: the pre-pass views color like the per sprite ones.
        private static int VisualMode(SpriteHeightDebugMode m) => m switch
        {
            SpriteHeightDebugMode.PrepassHeight => (int)SpriteHeightDebugMode.Height,
            SpriteHeightDebugMode.PrepassLightingPoint => (int)SpriteHeightDebugMode.LightingPoint,
            _ => (int)m,
        };
    }

    internal class SpriteHeightDebugPass : ScriptableRenderPass
    {
        // The passes the 2D renderer draws sprites with.
        private static readonly List<ShaderTagId> k_ShaderTags = new List<ShaderTagId> { new ShaderTagId("SRPDefaultUnlit"), new ShaderTagId("Universal2D") };
        private static readonly ProfilingSampler k_Sampler = new ProfilingSampler("Sprite Height Debug");
        private static readonly int k_OpacityID = Shader.PropertyToID("_SpriteHeightDebugOpacity");
        private static readonly int k_CasterIDsID = Shader.PropertyToID("_ShadowDebugCasterIDs");
        private static readonly int k_ShadowTexID = Shader.PropertyToID("_ShadowDebugShadowTex");
        private static readonly int k_LightParamsID = Shader.PropertyToID("_ShadowDebugParams");
        private static readonly int k_LightRectID = Shader.PropertyToID("_ShadowDebugLightRect");

        private const int k_SpritePass = 0;
        private const int k_CompositePass = 1;
        private const int k_PrepassViewPass = 2;
        private const int k_SpriteStencilPass = 3;
        private const int k_StencilBitPass0 = 4;
        private const int k_LightViewPass = 12;
        private const int k_OwnerViewPass = 13;

        private readonly Material m_Material;
        private readonly MaterialPropertyBlock m_Properties = new MaterialPropertyBlock();
        private Mesh m_Quad;
        internal float opacity;
        internal SpriteHeightDebugMode mode;

        // Compatibility Mode targets.
        private RTHandle m_Color;
        private RTHandle m_Depth;

        // What the pass draws for a mode.
        private enum View { Sprites, Stencil, Prepass, Owners, Light }

        private static View ViewOf(SpriteHeightDebugMode m) => m switch
        {
            SpriteHeightDebugMode.PrepassHeight or SpriteHeightDebugMode.PrepassLightingPoint => View.Prepass,
            SpriteHeightDebugMode.Stencil => View.Stencil,
            SpriteHeightDebugMode.SilhouetteOwners => View.Owners,
            SpriteHeightDebugMode.LightCasterIDs or SpriteHeightDebugMode.LightShadow => View.Light,
            _ => View.Sprites,
        };

        internal SpriteHeightDebugPass(Shader shader)
        {
            m_Material = CoreUtils.CreateEngineMaterial(shader);
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
            profilingSampler = k_Sampler;
        }

        internal void Dispose()
        {
            m_Color?.Release();
            m_Depth?.Release();
            m_Color = m_Depth = null;
            CoreUtils.Destroy(m_Material);
            CoreUtils.Destroy(m_Quad);
        }

        private DrawingSettings SetupDrawing(DrawingSettings drawSettings, Renderer2D renderer, Camera camera, View view)
        {
            drawSettings = SpriteDataPrepassPass.SetupDrawing(drawSettings, renderer, camera);

            // Keeps the properties of each sprite's own material and renderer (offset map, depth scale, stencil, z state).
            drawSettings.overrideShader = m_Material.shader;
            drawSettings.overrideShaderPassIndex = view == View.Stencil ? k_SpriteStencilPass : k_SpritePass;
            return drawSettings;
        }

        // A world space quad covering the camera, so the full screen views know each pixel's world position.
        private Matrix4x4 GetCameraQuad(Camera camera)
        {
            if (m_Quad == null)
            {
                m_Quad = new Mesh { name = "Sprite Height Debug Quad", hideFlags = HideFlags.HideAndDontSave };
                m_Quad.vertices = new[] { new Vector3(0, 0), new Vector3(0, 1), new Vector3(1, 1), new Vector3(1, 0) };
                m_Quad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                m_Quad.UploadMeshData(true);
            }

            var halfHeight = camera.orthographicSize;
            var halfWidth = halfHeight * camera.aspect;
            var p = camera.transform.position;
            var z = p.z + 0.5f * (camera.nearClipPlane + camera.farClipPlane);
            return Matrix4x4.TRS(new Vector3(p.x - halfWidth, p.y - halfHeight, z), Quaternion.identity, new Vector3(2 * halfWidth, 2 * halfHeight, 1));
        }

        // Light view properties from the light's copies. False when the light rendered no shadows for this camera render.
        // Called when the pass runs, after the shadow passes of the same camera render.
        private static bool SetLightProperties(MaterialPropertyBlock properties, Camera camera, int targetWidth, bool hasOwners)
        {
            var capture = SpriteHeightDebug.GetCapture(camera);
            if (capture == null || capture.version != ShadowRendering.s_PrepareVersion)
                return false;

            properties.SetTexture(k_CasterIDsID, capture.casterIDs);
            properties.SetTexture(k_ShadowTexID, capture.shadow);
            properties.SetVector(k_LightParamsID, new Vector4((float)capture.casterIDs.width / Mathf.Max(1, targetWidth), hasOwners ? 1 : 0, capture.areaOnly ? 1 : 0, 0));
            properties.SetVector(k_LightRectID, capture.lightRect);
            return true;
        }

        private void DrawStencilBits(RasterCommandBuffer cmd, Matrix4x4 quadMatrix)
        {
            for (var bit = 0; bit < 8; bit++)
                cmd.DrawMesh(m_Quad, quadMatrix, m_Material, 0, k_StencilBitPass0 + bit);
        }

        private class PassData
        {
            internal SpriteHeightDebugPass pass;
            internal View view;
            internal RendererListHandle rendererList;
            internal Mesh quad;
            internal Matrix4x4 quadMatrix;
            internal Material material;
            internal Camera camera;
            internal int targetWidth;
            internal TextureHandle owners;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            var renderingData = frameData.Get<UniversalRenderingData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            var lightData = frameData.Get<UniversalLightData>();

            if (cameraData.renderer is not Renderer2D renderer || m_Material == null)
                return;

            var target = resourceData.activeColorTexture;
            if (!target.IsValid())
                return;

            var view = ViewOf(mode);
            var spriteData = frameData.Contains<SpriteDataFrameData>() ? frameData.Get<SpriteDataFrameData>() : null;
            var prepass = spriteData?.texture ?? TextureHandle.nullHandle;
            var owners = spriteData?.owners ?? TextureHandle.nullHandle;
            if (view == View.Prepass && !prepass.IsValid() || view == View.Owners && !owners.IsValid())
                return;

            var colorDesc = new TextureDesc(renderGraph.GetTextureDesc(target))
            {
                name = "_SpriteHeightDebugColor",
                format = GraphicsFormat.R8G8B8A8_UNorm,
                msaaSamples = MSAASamples.None,
                bindTextureMS = false,
                useMipMap = false,
                enableRandomWrite = false,
                filterMode = FilterMode.Point,
                clearBuffer = true,
                clearColor = Color.clear,
            };
            var color = renderGraph.CreateTexture(colorDesc);

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("Sprite Height Debug", out var passData, k_Sampler))
            {
                builder.SetRenderAttachment(color, 0);

                passData.pass = this;
                passData.view = view;
                passData.quadMatrix = GetCameraQuad(cameraData.camera);
                passData.quad = m_Quad;
                passData.material = m_Material;
                passData.camera = cameraData.camera;
                passData.targetWidth = cameraData.cameraTargetDescriptor.width;
                passData.owners = TextureHandle.nullHandle;

                if (view == View.Owners || view == View.Light)
                {
                    if (owners.IsValid())
                    {
                        builder.UseTexture(owners);
                        passData.owners = owners;
                    }

                    builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                    {
                        var properties = data.pass.m_Properties;
                        properties.Clear();
                        if (data.owners.IsValid())
                            properties.SetTexture(SpriteDataPrepass.k_SpriteDataOwnerTextureID, data.owners);
                        if (data.view == View.Light && !SetLightProperties(properties, data.camera, data.targetWidth, data.owners.IsValid()))
                            return;
                        context.cmd.DrawMesh(data.quad, data.quadMatrix, data.material, 0, data.view == View.Light ? k_LightViewPass : k_OwnerViewPass, properties);
                    });
                }
                else if (view == View.Prepass)
                {
                    builder.UseTexture(prepass);
                    builder.UseGlobalTexture(SpriteDataPrepass.k_SpriteDataTextureID);
                    builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                        context.cmd.DrawMesh(data.quad, data.quadMatrix, data.material, 0, k_PrepassViewPass));
                }
                else
                {
                    var depthDesc = colorDesc;
                    depthDesc.name = "_SpriteHeightDebugDepth";
                    depthDesc.format = GraphicsFormat.D32_SFloat_S8_UInt;
                    var depth = renderGraph.CreateTexture(depthDesc);

                    var drawSettings = SetupDrawing(RenderingUtils.CreateDrawingSettings(k_ShaderTags, renderingData, cameraData, lightData, SortingCriteria.CommonTransparent), renderer, cameraData.camera, view);
                    var filterSettings = new FilteringSettings(RenderQueueRange.all, cameraData.camera.cullingMask);
                    passData.rendererList = renderGraph.CreateRendererList(new RendererListParams(renderingData.cullResults, drawSettings, filterSettings));

                    // The camera matrices the sprites were drawn with are still set, so the debug texture has the same
                    // orientation as the camera color and the composite is a plain copy.
                    builder.UseRendererList(passData.rendererList);
                    builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
                    builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                    {
                        context.cmd.DrawRendererList(data.rendererList);
                        if (data.view == View.Stencil)
                            data.pass.DrawStencilBits(context.cmd, data.quadMatrix);
                    });
                }
            }

            m_Material.SetFloat(k_OpacityID, opacity);
            renderGraph.AddBlitPass(new CoreRenderGraphUtils.BlitMaterialParameters(color, target, m_Material, k_CompositePass), "Sprite Height Debug Composite");
        }

#if URP_COMPATIBILITY_MODE
#pragma warning disable 618, 672
        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            ref var cameraData = ref renderingData.cameraData;
            if (cameraData.renderer is not Renderer2D renderer || m_Material == null)
                return;

            var view = ViewOf(mode);
            var camera = cameraData.camera;

            // The pre-pass ran earlier this camera render and left its textures set as globals.
            var hasOwners = SpriteDataPrepass.s_OwnerCamera == camera;
            if (view == View.Owners && !hasOwners)
                return;

            var colorDesc = cameraData.cameraTargetDescriptor;
            colorDesc.msaaSamples = 1;
            colorDesc.depthStencilFormat = GraphicsFormat.None;
            colorDesc.graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm;
            colorDesc.useMipMap = false;
            colorDesc.enableRandomWrite = false;
            RenderingUtils.ReAllocateHandleIfNeeded(ref m_Color, colorDesc, FilterMode.Point, TextureWrapMode.Clamp, name: "_SpriteHeightDebugColor");

            var depthDesc = colorDesc;
            depthDesc.graphicsFormat = GraphicsFormat.None;
            depthDesc.depthStencilFormat = GraphicsFormat.D32_SFloat_S8_UInt;
            RenderingUtils.ReAllocateHandleIfNeeded(ref m_Depth, depthDesc, FilterMode.Point, TextureWrapMode.Clamp, name: "_SpriteHeightDebugDepth");

            var cmd = CommandBufferPool.Get();
            using (new ProfilingScope(cmd, k_Sampler))
            {
                CoreUtils.SetRenderTarget(cmd, m_Color, m_Depth, ClearFlag.All, Color.clear);
                var quadMatrix = GetCameraQuad(camera);

                switch (view)
                {
                    case View.Prepass:
                        cmd.DrawMesh(m_Quad, quadMatrix, m_Material, 0, k_PrepassViewPass);
                        break;

                    case View.Owners:
                        cmd.DrawMesh(m_Quad, quadMatrix, m_Material, 0, k_OwnerViewPass);
                        break;

                    case View.Light:
                        m_Properties.Clear();
                        if (SetLightProperties(m_Properties, camera, cameraData.cameraTargetDescriptor.width, hasOwners))
                            cmd.DrawMesh(m_Quad, quadMatrix, m_Material, 0, k_LightViewPass, m_Properties);
                        break;

                    default:
                    {
                        var drawSettings = SetupDrawing(CreateDrawingSettings(k_ShaderTags, ref renderingData, SortingCriteria.CommonTransparent), renderer, camera, view);
                        var filterSettings = new FilteringSettings(RenderQueueRange.all, camera.cullingMask);
                        var listParams = new RendererListParams(renderingData.cullResults, drawSettings, filterSettings);
                        cmd.DrawRendererList(context.CreateRendererList(ref listParams));
                        if (view == View.Stencil)
                            for (var bit = 0; bit < 8; bit++)
                                cmd.DrawMesh(m_Quad, quadMatrix, m_Material, 0, k_StencilBitPass0 + bit);
                        break;
                    }
                }

                m_Material.SetFloat(k_OpacityID, opacity);
                Blitter.BlitCameraTexture(cmd, m_Color, cameraData.renderer.cameraColorTargetHandle, m_Material, k_CompositePass);
            }

            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }
#pragma warning restore 618, 672
#endif
    }
}