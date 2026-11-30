using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Anterra fork: draws the sprite data texture (see Shaders/2D/Include/SpriteData.hlsl) before the 2D lighting
    /// pass: for the topmost sprite at each screen pixel, where it takes its lighting from and its height above that
    /// point. Every sprite whose shader has an "AnterraSpriteData" pass is drawn again with that pass, in the 2D
    /// renderer's sort order and with its own depth and stencil state. Sprites without the pass write nothing.
    /// The result is the global texture _SpriteDataTexture.
    /// Runs only while something requests it (deferred lighting, the height debug view).
    /// </summary>
    public static class SpriteDataPrepass
    {
        internal static readonly int k_SpriteDataTextureID = Shader.PropertyToID("_SpriteDataTexture");
        internal static readonly int k_SpriteDataLightingID = Shader.PropertyToID("_SpriteDataLighting");
        internal static readonly int k_SpriteDataMaxHeightID = Shader.PropertyToID("_SpriteDataMaxHeight");

        private static int s_Requests;
        private static SpriteDataPrepassPass s_Pass;

        // Compatibility Mode: the camera the pre-pass is drawn for, set while that camera renders.
        internal static Camera s_PrepassCamera;

        /// <summary>True while any system requests the pre-pass.</summary>
        public static bool isActive => s_Requests > 0;

        /// <summary>
        /// Starts drawing the pre-pass for game and scene view cameras. Each call needs a matching <see cref="Release"/>.
        /// </summary>
        public static void Request()
        {
            if (s_Requests++ == 0)
                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        /// <summary>Releases a <see cref="Request"/>.</summary>
        public static void Release()
        {
            if (s_Requests == 0)
                return;

            if (--s_Requests == 0)
            {
                RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
                s_Pass?.Dispose();
                s_Pass = null;
                s_PrepassCamera = null;
                Shader.SetGlobalFloat(k_SpriteDataLightingID, 0);
            }
        }

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            // Set by the pre-pass itself, so it is only on for cameras the pre-pass actually ran for.
            Shader.SetGlobalFloat(k_SpriteDataLightingID, 0);
            Shader.SetGlobalFloat(k_SpriteDataMaxHeightID, SpriteDeferredLighting.maxSpriteHeight);
            s_PrepassCamera = null;

            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)
                return;

            var cameraData = camera.GetUniversalAdditionalCameraData();
            if (cameraData == null || cameraData.scriptableRenderer is not Renderer2D)
                return;

            s_Pass ??= new SpriteDataPrepassPass();
            cameraData.scriptableRenderer.EnqueuePass(s_Pass);
        }

        private static Mesh s_CameraQuad;

        /// <summary>
        /// A unit quad and the matrix placing it over the camera's view in world space, halfway between the clip planes.
        /// </summary>
        internal static Mesh GetCameraQuad(Camera camera, out Matrix4x4 matrix)
        {
            if (s_CameraQuad == null)
            {
                s_CameraQuad = new Mesh { name = "Sprite Data Camera Quad", hideFlags = HideFlags.HideAndDontSave };
                s_CameraQuad.vertices = new[] { new Vector3(0, 0), new Vector3(0, 1), new Vector3(1, 1), new Vector3(1, 0) };
                s_CameraQuad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                s_CameraQuad.UploadMeshData(true);
            }

            var halfHeight = camera.orthographicSize;
            var halfWidth = halfHeight * camera.aspect;
            var p = camera.transform.position;
            var z = p.z + 0.5f * (camera.nearClipPlane + camera.farClipPlane);
            matrix = Matrix4x4.TRS(new Vector3(p.x - halfWidth, p.y - halfHeight, z), Quaternion.identity, new Vector3(2 * halfWidth, 2 * halfHeight, 1));
            return s_CameraQuad;
        }
    }

    /// <summary>
    /// Anterra fork: deferred sprite lighting. Point lights are evaluated per screen pixel at the point the pixel takes
    /// its lighting from (from the sprite data pre-pass), and the other lights' ground result is moved to each pixel the
    /// same way. The depth sprite shaders then sample the light textures at their own pixel.
    /// Needs an orthographic camera without rotation.
    /// </summary>
    public static class SpriteDeferredLighting
    {
        private static bool s_Enabled;
        private static Material s_RemapMaterial;

        internal static readonly int k_RemapSourceID = Shader.PropertyToID("_SpriteDataLightSource");

        /// <summary>World units point lights reach above their area, for the tallest sprites.</summary>
        public static float maxSpriteHeight = 8f;

        /// <summary>Turns deferred sprite lighting on for game and scene view cameras.</summary>
        public static bool enabled
        {
            get => s_Enabled;
            set
            {
                if (value == s_Enabled)
                    return;

                s_Enabled = value;
                if (value)
                    SpriteDataPrepass.Request();
                else
                    SpriteDataPrepass.Release();
            }
        }

        /// <summary>Render Graph: true if this frame's lights are evaluated deferred.</summary>
        internal static bool IsActive(ContextContainer frameData, out TextureHandle spriteData)
        {
            spriteData = TextureHandle.nullHandle;
            if (!s_Enabled || !frameData.Contains<SpriteDataFrameData>())
                return false;

            spriteData = frameData.Get<SpriteDataFrameData>().texture;
            return frameData.Get<SpriteDataFrameData>().deferredLighting && spriteData.IsValid() && GetRemapMaterial() != null;
        }

        /// <summary>Compatibility Mode: true if this camera's lights are evaluated deferred.</summary>
        internal static bool IsActive(Camera camera)
        {
            return s_Enabled && camera != null && SpriteDataPrepass.s_PrepassCamera == camera && GetRemapMaterial() != null;
        }

        internal static Material GetRemapMaterial()
        {
            if (s_RemapMaterial == null)
            {
                var shader = Shader.Find("Hidden/Anterra/SpriteDataLightRemap");
                if (shader != null)
                    s_RemapMaterial = CoreUtils.CreateEngineMaterial(shader);
            }
            return s_RemapMaterial;
        }

        /// <summary>True for the lights evaluated on the ground and then moved by the remap pass.</summary>
        internal static bool IsRemappedLight(Light2D light)
        {
            return light.lightType != Light2D.LightType.Point && light.lightType != Light2D.LightType.Global;
        }
    }

    /// <summary>
    /// Anterra fork: the sprite data texture of the current frame, for later Render Graph passes.
    /// </summary>
    internal class SpriteDataFrameData : ContextItem
    {
        internal TextureHandle texture;

        // The pre-pass turned deferred lighting on for this camera.
        internal bool deferredLighting;

        public override void Reset()
        {
            texture = TextureHandle.nullHandle;
            deferredLighting = false;
        }
    }

    internal class SpriteDataPrepassPass : ScriptableRenderPass
    {
        private static readonly List<ShaderTagId> k_ShaderTags = new List<ShaderTagId> { new ShaderTagId("AnterraSpriteData") };
        private static readonly ProfilingSampler k_Sampler = new ProfilingSampler("Sprite Data Prepass");

        internal const GraphicsFormat k_Format = GraphicsFormat.R16G16B16A16_SFloat;
        internal const GraphicsFormat k_DepthFormat = GraphicsFormat.D32_SFloat_S8_UInt;

        // Compatibility Mode targets.
        private RTHandle m_Data;
        private RTHandle m_Depth;

        internal SpriteDataPrepassPass()
        {
            // Maps to the 2D renderer's BeforeRendering injection point (after the camera setup, before any layer
            // batch) in both render paths.
            renderPassEvent = RenderPassEvent.BeforeRenderingOpaques;
            profilingSampler = k_Sampler;
        }

        internal void Dispose()
        {
            m_Data?.Release();
            m_Depth?.Release();
            m_Data = m_Depth = null;
        }

        internal static DrawingSettings SetupDrawing(DrawingSettings drawSettings, Renderer2D renderer, Camera camera)
        {
            var sortSettings = drawSettings.sortingSettings;
            RendererLighting.GetTransparencySortingMode(renderer.GetRenderer2DData(), camera, ref sortSettings);
            drawSettings.sortingSettings = sortSettings;
            return drawSettings;
        }

        private class PassData
        {
            internal RendererListHandle rendererList;
            internal float deferredLighting;
        }

        // Deferred lighting needs an orthographic camera without rotation (the light quads and the remap assume one).
        internal static bool SupportsDeferredLighting(Camera camera)
        {
            return camera.orthographic && camera.transform.rotation == Quaternion.identity;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            var renderingData = frameData.Get<UniversalRenderingData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            var lightData = frameData.Get<UniversalLightData>();

            if (cameraData.renderer is not Renderer2D renderer)
                return;

            var target = resourceData.activeColorTexture;
            if (!target.IsValid())
                return;

            var dataDesc = new TextureDesc(renderGraph.GetTextureDesc(target))
            {
                name = "_SpriteDataTexture",
                format = k_Format,
                msaaSamples = MSAASamples.None,
                bindTextureMS = false,
                useMipMap = false,
                enableRandomWrite = false,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                clearBuffer = true,
                clearColor = Color.clear,
            };
            var data = renderGraph.CreateTexture(dataDesc);

            var depthDesc = dataDesc;
            depthDesc.name = "_SpriteDataDepth";
            depthDesc.format = k_DepthFormat;
            var depth = renderGraph.CreateTexture(depthDesc);

            var deferred = SpriteDeferredLighting.enabled && SupportsDeferredLighting(cameraData.camera);

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("Sprite Data Prepass", out var passData, k_Sampler))
            {
                var drawSettings = SetupDrawing(RenderingUtils.CreateDrawingSettings(k_ShaderTags, renderingData, cameraData, lightData, SortingCriteria.CommonTransparent), renderer, cameraData.camera);
                var filterSettings = new FilteringSettings(RenderQueueRange.all, cameraData.camera.cullingMask);

                passData.rendererList = renderGraph.CreateRendererList(new RendererListParams(renderingData.cullResults, drawSettings, filterSettings));
                passData.deferredLighting = deferred ? 1 : 0;

                builder.UseRendererList(passData.rendererList);
                builder.SetRenderAttachment(data, 0);
                builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(data, SpriteDataPrepass.k_SpriteDataTextureID);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((PassData d, RasterGraphContext context) =>
                {
                    context.cmd.DrawRendererList(d.rendererList);
                    context.cmd.SetGlobalFloat(SpriteDataPrepass.k_SpriteDataLightingID, d.deferredLighting);
                });
            }

            var frame = frameData.GetOrCreate<SpriteDataFrameData>();
            frame.texture = data;
            frame.deferredLighting = deferred;
        }

#if URP_COMPATIBILITY_MODE
#pragma warning disable 618, 672
        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            ref var cameraData = ref renderingData.cameraData;
            if (cameraData.renderer is not Renderer2D renderer)
                return;

            var dataDesc = cameraData.cameraTargetDescriptor;
            dataDesc.msaaSamples = 1;
            dataDesc.depthStencilFormat = GraphicsFormat.None;
            dataDesc.graphicsFormat = k_Format;
            dataDesc.useMipMap = false;
            dataDesc.enableRandomWrite = false;
            RenderingUtils.ReAllocateHandleIfNeeded(ref m_Data, dataDesc, FilterMode.Point, TextureWrapMode.Clamp, name: "_SpriteDataTexture");

            var depthDesc = dataDesc;
            depthDesc.graphicsFormat = GraphicsFormat.None;
            depthDesc.depthStencilFormat = k_DepthFormat;
            RenderingUtils.ReAllocateHandleIfNeeded(ref m_Depth, depthDesc, FilterMode.Point, TextureWrapMode.Clamp, name: "_SpriteDataDepth");

            var drawSettings = SetupDrawing(CreateDrawingSettings(k_ShaderTags, ref renderingData, SortingCriteria.CommonTransparent), renderer, cameraData.camera);
            var filterSettings = new FilteringSettings(RenderQueueRange.all, cameraData.camera.cullingMask);
            var listParams = new RendererListParams(renderingData.cullResults, drawSettings, filterSettings);
            var rendererList = context.CreateRendererList(ref listParams);

            var cmd = CommandBufferPool.Get();
            using (new ProfilingScope(cmd, k_Sampler))
            {
                CoreUtils.SetRenderTarget(cmd, m_Data, m_Depth, ClearFlag.All, Color.clear);
                cmd.DrawRendererList(rendererList);
                cmd.SetGlobalTexture(SpriteDataPrepass.k_SpriteDataTextureID, m_Data);

                var deferred = SpriteDeferredLighting.enabled && SupportsDeferredLighting(cameraData.camera);
                cmd.SetGlobalFloat(SpriteDataPrepass.k_SpriteDataLightingID, deferred ? 1 : 0);
                SpriteDataPrepass.s_PrepassCamera = deferred ? cameraData.camera : null;
            }

            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }
#pragma warning restore 618, 672
#endif
    }
}
