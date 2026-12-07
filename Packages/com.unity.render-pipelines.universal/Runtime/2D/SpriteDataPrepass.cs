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
    /// Runs for the cameras of a 2D renderer with a <see cref="SpriteDeferredLightingFeature"/>, and while something
    /// requests it (the height debug view).
    /// </summary>
    public static class SpriteDataPrepass
    {
        internal static readonly int k_SpriteDataTextureID = Shader.PropertyToID("_SpriteDataTexture");
        internal static readonly int k_SpriteDataOwnerTextureID = Shader.PropertyToID("_SpriteDataOwnerTexture");
        internal static readonly int k_SpriteDataLightingID = Shader.PropertyToID("_SpriteDataLighting");
        internal static readonly int k_SpriteDataMaxHeightID = Shader.PropertyToID("_SpriteDataMaxHeight");
        internal static readonly int k_SpriteDataLightHeightID = Shader.PropertyToID("_SpriteDataLightHeight");
        internal static readonly int k_SpriteDataSurfaceShadingID = Shader.PropertyToID("_SpriteDataSurfaceShading");
        internal static readonly int k_SpriteDataSurfaceSmoothingID = Shader.PropertyToID("_SpriteDataSurfaceSmoothing");

        private static int s_Requests;
        private static SpriteDataPrepassPass s_Pass;

        // The camera the pass is enqueued for in the current camera render, so it isn't enqueued twice.
        private static Camera s_EnqueuedCamera;

        // Compatibility Mode: the camera the pre-pass is drawn for, set while that camera renders.
        internal static Camera s_PrepassCamera;

        // Compatibility Mode: the blurred ambient occlusion of the current camera, or null.
        internal static RTHandle s_AOTexture;

        // Compatibility Mode: the camera _SpriteDataOwnerTexture was drawn for in the current camera render, or null.
        internal static Camera s_OwnerCamera;

        /// <summary>True while any system requests the pre-pass.</summary>
        public static bool isActive => s_Requests > 0;

        // Shader globals outlive a script reload (and Play Mode without one), while the statics don't. A
        // _SpriteDataLighting left at 1 makes the sprite shaders skip their lighting offset with no pre-pass behind
        // it, which draws every shadow straight over the sprites. Reset it whenever the statics start over, and for
        // every camera before its passes are set up.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        private static void Initialize()
        {
            Shader.SetGlobalFloat(k_SpriteDataLightingID, 0);
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        /// <summary>
        /// Starts drawing the pre-pass for game and scene view cameras of 2D renderers, without deferred lighting
        /// unless the renderer has a <see cref="SpriteDeferredLightingFeature"/>. Each call needs a matching
        /// <see cref="Release"/>.
        /// </summary>
        public static void Request()
        {
            s_Requests++;
        }

        /// <summary>Releases a <see cref="Request"/>.</summary>
        public static void Release()
        {
            if (s_Requests > 0)
                s_Requests--;
        }

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            // Set by the pre-pass itself, so it is only on for cameras the pre-pass actually ran for.
            Shader.SetGlobalFloat(k_SpriteDataLightingID, 0);
            s_AOTexture = null;
            s_PrepassCamera = null;
            s_OwnerCamera = null;
            s_EnqueuedCamera = null;

            if (s_Requests == 0 || (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView))
                return;

            var cameraData = camera.GetUniversalAdditionalCameraData();
            if (cameraData == null || cameraData.scriptableRenderer is not Renderer2D renderer)
                return;

            // Without deferred lighting; a SpriteDeferredLightingFeature turns it on when it adds its passes.
            Enqueue(renderer, camera, null);
        }

        /// <summary>
        /// Adds the pre-pass to the renderer for this camera render, once. With settings it also turns deferred
        /// lighting on for the camera.
        /// </summary>
        internal static void Enqueue(ScriptableRenderer renderer, Camera camera, SpriteDeferredLightingSettings settings)
        {
            s_Pass ??= new SpriteDataPrepassPass();

            if (s_EnqueuedCamera != camera)
            {
                s_EnqueuedCamera = camera;
                s_Pass.settings = settings;
                renderer.EnqueuePass(s_Pass);
            }
            else if (settings != null)
            {
                s_Pass.settings = settings;
            }
        }

        internal static void DisposePass()
        {
            s_Pass?.Dispose();
            s_Pass = null;
            s_PrepassCamera = null;
            s_EnqueuedCamera = null;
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

        /// <summary>Sets the shader globals of the deferred lighting effects.</summary>
        internal static void SetGlobals(SpriteDeferredLightingSettings settings)
        {
            Shader.SetGlobalFloat(k_SpriteDataMaxHeightID, settings != null ? settings.maxSpriteHeight : 0);
            Shader.SetGlobalFloat(k_SpriteDataLightHeightID, settings != null && settings.heightFalloff ? 1 : 0);
            Shader.SetGlobalFloat(k_SpriteDataSurfaceShadingID, settings != null ? Mathf.Max(0, settings.surfaceShading) : 0);
            Shader.SetGlobalFloat(k_SpriteDataSurfaceSmoothingID, settings != null ? Mathf.Max(1, settings.surfaceSmoothing) : 1);
            Shader.SetGlobalFloat(SpriteDeferredLighting.k_AOStrengthID, settings != null ? Mathf.Max(0, settings.ambientOcclusion) : 0);
            Shader.SetGlobalFloat(SpriteDeferredLighting.k_AORadiusID, settings != null ? Mathf.Max(0.01f, settings.ambientOcclusionRadius) : 0.5f);
        }
    }

    /// <summary>
    /// Anterra fork: deferred sprite lighting. Point lights are evaluated per screen pixel at the point the pixel takes
    /// its lighting from (from the sprite data pre-pass), and the other lights' ground result is moved to each pixel the
    /// same way. The depth sprite shaders then sample the light textures at their own pixel.
    /// Turned on per 2D renderer by a <see cref="SpriteDeferredLightingFeature"/>, which also holds the settings.
    /// Needs an orthographic camera without rotation.
    /// </summary>
    public static class SpriteDeferredLighting
    {
        private static Material s_RemapMaterial;
        private static Material s_AOMaterial;
        private static Shader s_RemapShader;
        private static Shader s_AOShader;

        /// <summary>
        /// Runtime switch for every renderer, for example for a graphics option. Deferred lighting runs where this is
        /// true (the default) and the renderer's <see cref="SpriteDeferredLightingFeature"/> has it enabled.
        /// </summary>
        public static bool enabled { get; set; } = true;

        internal static readonly int k_RemapSourceID = Shader.PropertyToID("_SpriteDataLightSource");
        internal static readonly int k_AOSourceID = Shader.PropertyToID("_SpriteDataAOSource");
        internal static readonly int k_AOTexelSizeID = Shader.PropertyToID("_SpriteDataAOTexelSize");
        internal static readonly int k_AOStrengthID = Shader.PropertyToID("_SpriteDataAOStrength");
        internal static readonly int k_AORadiusID = Shader.PropertyToID("_SpriteDataAORadius");

        internal const int k_AOPassOcclusion = 0;
        internal const int k_AOPassBlur = 1;
        internal const int k_AOPassApply = 2;

        /// <summary>The shaders from the feature, so builds include them. Shader.Find is the fallback.</summary>
        internal static void SetShaders(Shader remap, Shader ao)
        {
            if (remap != null && remap != s_RemapShader)
            {
                s_RemapShader = remap;
                CoreUtils.Destroy(s_RemapMaterial);
                s_RemapMaterial = null;
            }

            if (ao != null && ao != s_AOShader)
            {
                s_AOShader = ao;
                CoreUtils.Destroy(s_AOMaterial);
                s_AOMaterial = null;
            }
        }

        internal static Material GetAOMaterial()
        {
            if (s_AOMaterial == null)
            {
                var shader = s_AOShader != null ? s_AOShader : Shader.Find("Hidden/Anterra/SpriteDataAO");
                if (shader != null)
                    s_AOMaterial = CoreUtils.CreateEngineMaterial(shader);
            }
            return s_AOMaterial;
        }

        internal static Material GetRemapMaterial()
        {
            if (s_RemapMaterial == null)
            {
                var shader = s_RemapShader != null ? s_RemapShader : Shader.Find("Hidden/Anterra/SpriteDataLightRemap");
                if (shader != null)
                    s_RemapMaterial = CoreUtils.CreateEngineMaterial(shader);
            }
            return s_RemapMaterial;
        }

        /// <summary>Render Graph: true if this frame's lights are evaluated deferred.</summary>
        internal static bool IsActive(ContextContainer frameData, out TextureHandle spriteData)
        {
            spriteData = TextureHandle.nullHandle;
            if (!frameData.Contains<SpriteDataFrameData>())
                return false;

            spriteData = frameData.Get<SpriteDataFrameData>().texture;
            return frameData.Get<SpriteDataFrameData>().deferredLighting && spriteData.IsValid() && GetRemapMaterial() != null;
        }

        /// <summary>Compatibility Mode: true if this camera's lights are evaluated deferred.</summary>
        internal static bool IsActive(Camera camera)
        {
            return camera != null && SpriteDataPrepass.s_PrepassCamera == camera && GetRemapMaterial() != null;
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

        // The silhouette owners (SpriteDataOwner), read by the shadow pass.
        internal TextureHandle owners;

        // The pre-pass turned deferred lighting on for this camera.
        internal bool deferredLighting;

        // The blurred ambient occlusion (SpriteDeferredLightingSettings.ambientOcclusion), or null when it is off.
        internal TextureHandle ambientOcclusion;

        public override void Reset()
        {
            texture = TextureHandle.nullHandle;
            owners = TextureHandle.nullHandle;
            deferredLighting = false;
            ambientOcclusion = TextureHandle.nullHandle;
        }
    }

    internal class SpriteDataPrepassPass : ScriptableRenderPass
    {
        private static readonly List<ShaderTagId> k_ShaderTags = new List<ShaderTagId> { new ShaderTagId("AnterraSpriteData") };
        private static readonly ProfilingSampler k_Sampler = new ProfilingSampler("Sprite Data Prepass");

        internal const GraphicsFormat k_Format = GraphicsFormat.R16G16B16A16_SFloat;
        internal const GraphicsFormat k_DepthFormat = GraphicsFormat.D32_SFloat_S8_UInt;

        // Deferred lighting settings for the camera being rendered, or null to draw the pre-pass without it.
        internal SpriteDeferredLightingSettings settings;

        // Compatibility Mode targets.
        private RTHandle m_Data;
        private RTHandle m_Owner;
        private RTHandle m_Depth;
        private static readonly RenderTargetIdentifier[] s_Targets = new RenderTargetIdentifier[2];

        private static GraphicsFormat s_OwnerFormat = GraphicsFormat.None;

        // 16 bits, so every shadow caster ID (n / 65535) is stored exactly, and blendable (the data passes blend).
        internal static GraphicsFormat OwnerFormat()
        {
            if (s_OwnerFormat == GraphicsFormat.None)
                s_OwnerFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R16_UNorm, GraphicsFormatUsage.Render) &&
                                SystemInfo.IsFormatSupported(GraphicsFormat.R16_UNorm, GraphicsFormatUsage.Blend)
                    ? GraphicsFormat.R16_UNorm
                    : GraphicsFormat.R32_SFloat;
            return s_OwnerFormat;
        }
        private RTHandle m_AO;
        private RTHandle m_AOBlurred;

        private const GraphicsFormat k_AOFormat = GraphicsFormat.R8_UNorm;
        private static readonly ProfilingSampler k_AOSampler = new ProfilingSampler("Sprite Data AO");
        private static readonly MaterialPropertyBlock s_AOOcclusionProperties = new MaterialPropertyBlock();
        private static readonly MaterialPropertyBlock s_AOBlurProperties = new MaterialPropertyBlock();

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
            m_Owner?.Release();
            m_Depth?.Release();
            m_AO?.Release();
            m_AOBlurred?.Release();
            m_Data = m_Owner = m_Depth = m_AO = m_AOBlurred = null;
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

        private bool ambientOcclusionActive => settings != null && settings.ambientOcclusion > 0 && SpriteDeferredLighting.GetAOMaterial() != null;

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

            var ownerDesc = dataDesc;
            ownerDesc.name = "_SpriteDataOwnerTexture";
            ownerDesc.format = OwnerFormat();
            var owner = renderGraph.CreateTexture(ownerDesc);

            var depthDesc = dataDesc;
            depthDesc.name = "_SpriteDataDepth";
            depthDesc.format = k_DepthFormat;
            var depth = renderGraph.CreateTexture(depthDesc);

            var deferred = settings != null && SupportsDeferredLighting(cameraData.camera);
            SpriteDataPrepass.SetGlobals(settings);

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("Sprite Data Prepass", out var passData, k_Sampler))
            {
                var drawSettings = SetupDrawing(RenderingUtils.CreateDrawingSettings(k_ShaderTags, renderingData, cameraData, lightData, SortingCriteria.CommonTransparent), renderer, cameraData.camera);
                var filterSettings = new FilteringSettings(RenderQueueRange.all, cameraData.camera.cullingMask);

                passData.rendererList = renderGraph.CreateRendererList(new RendererListParams(renderingData.cullResults, drawSettings, filterSettings));
                passData.deferredLighting = deferred ? 1 : 0;

                builder.UseRendererList(passData.rendererList);
                builder.SetRenderAttachment(data, 0);
                builder.SetRenderAttachment(owner, 1);
                builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(data, SpriteDataPrepass.k_SpriteDataTextureID);
                builder.SetGlobalTextureAfterPass(owner, SpriteDataPrepass.k_SpriteDataOwnerTextureID);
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
            frame.owners = owner;
            frame.deferredLighting = deferred;
            frame.ambientOcclusion = deferred && ambientOcclusionActive
                ? RecordAmbientOcclusion(renderGraph, cameraData.camera, data, dataDesc)
                : TextureHandle.nullHandle;
        }

        private class AOPassData
        {
            internal TextureHandle source;
            internal Material material;
            internal Mesh quad;
            internal Matrix4x4 matrix;
            internal int pass;
            internal Vector4 texelSize;
        }

        private static readonly MaterialPropertyBlock s_AOPassProperties = new MaterialPropertyBlock();

        // Full resolution: at half resolution the texels shift against the world with every camera step, which made
        // the occlusion flicker while the camera follows a moving player.
        private static Vector2Int AOSize(int width, int height)
        {
            return new Vector2Int(Mathf.Max(1, width), Mathf.Max(1, height));
        }

        private static TextureHandle RecordAmbientOcclusion(RenderGraph renderGraph, Camera camera, TextureHandle spriteData, TextureDesc dataDesc)
        {
            var fullSize = dataDesc.sizeMode == TextureSizeMode.Explicit
                ? new Vector2Int(dataDesc.width, dataDesc.height)
                : new Vector2Int(camera.pixelWidth, camera.pixelHeight);
            var size = AOSize(fullSize.x, fullSize.y);

            var desc = dataDesc;
            desc.sizeMode = TextureSizeMode.Explicit;
            desc.width = size.x;
            desc.height = size.y;
            desc.format = k_AOFormat;
            desc.filterMode = FilterMode.Bilinear;
            desc.clearBuffer = false;
            desc.name = "_SpriteDataAO";
            var occlusion = renderGraph.CreateTexture(desc);
            desc.name = "_SpriteDataAOBlurred";
            var blurred = renderGraph.CreateTexture(desc);

            var texelSize = new Vector4(1f / size.x, 1f / size.y, size.x, size.y);
            AddAOPass(renderGraph, camera, "Sprite Data AO", spriteData, TextureHandle.nullHandle, occlusion, SpriteDeferredLighting.k_AOPassOcclusion, texelSize);
            AddAOPass(renderGraph, camera, "Sprite Data AO Blur", spriteData, occlusion, blurred, SpriteDeferredLighting.k_AOPassBlur, texelSize);
            return blurred;
        }

        private static void AddAOPass(RenderGraph renderGraph, Camera camera, string name, TextureHandle spriteData, TextureHandle source, TextureHandle target, int pass, Vector4 texelSize)
        {
            using (var builder = renderGraph.AddRasterRenderPass<AOPassData>(name, out var passData, k_AOSampler))
            {
                passData.source = source;
                passData.material = SpriteDeferredLighting.GetAOMaterial();
                passData.quad = SpriteDataPrepass.GetCameraQuad(camera, out passData.matrix);
                passData.pass = pass;
                passData.texelSize = texelSize;

                builder.UseTexture(spriteData);
                if (source.IsValid())
                    builder.UseTexture(source);
                builder.SetRenderAttachment(target, 0);
                builder.SetRenderFunc((AOPassData data, RasterGraphContext context) =>
                {
                    s_AOPassProperties.Clear();
                    if (data.source.IsValid())
                        s_AOPassProperties.SetTexture(SpriteDeferredLighting.k_AOSourceID, data.source);
                    s_AOPassProperties.SetVector(SpriteDeferredLighting.k_AOTexelSizeID, data.texelSize);
                    context.cmd.DrawMesh(data.quad, data.matrix, data.material, 0, data.pass, s_AOPassProperties);
                });
            }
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

            var ownerDesc = dataDesc;
            ownerDesc.graphicsFormat = OwnerFormat();
            RenderingUtils.ReAllocateHandleIfNeeded(ref m_Owner, ownerDesc, FilterMode.Point, TextureWrapMode.Clamp, name: "_SpriteDataOwnerTexture");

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
                s_Targets[0] = m_Data;
                s_Targets[1] = m_Owner;
                cmd.SetRenderTarget(s_Targets, m_Depth);
                cmd.ClearRenderTarget(true, true, Color.clear);
                cmd.DrawRendererList(rendererList);
                cmd.SetGlobalTexture(SpriteDataPrepass.k_SpriteDataTextureID, m_Data);
                cmd.SetGlobalTexture(SpriteDataPrepass.k_SpriteDataOwnerTextureID, m_Owner);
                SpriteDataPrepass.s_OwnerCamera = cameraData.camera;

                var deferred = settings != null && SupportsDeferredLighting(cameraData.camera);
                SpriteDataPrepass.SetGlobals(settings);
                cmd.SetGlobalFloat(SpriteDataPrepass.k_SpriteDataLightingID, deferred ? 1 : 0);
                SpriteDataPrepass.s_PrepassCamera = deferred ? cameraData.camera : null;

                SpriteDataPrepass.s_AOTexture = null;
                if (deferred && ambientOcclusionActive)
                {
                    using (new ProfilingScope(cmd, k_AOSampler))
                    {
                        var size = AOSize(dataDesc.width, dataDesc.height);
                        var aoDesc = dataDesc;
                        aoDesc.width = size.x;
                        aoDesc.height = size.y;
                        aoDesc.graphicsFormat = k_AOFormat;
                        RenderingUtils.ReAllocateHandleIfNeeded(ref m_AO, aoDesc, FilterMode.Bilinear, TextureWrapMode.Clamp, name: "_SpriteDataAO");
                        RenderingUtils.ReAllocateHandleIfNeeded(ref m_AOBlurred, aoDesc, FilterMode.Bilinear, TextureWrapMode.Clamp, name: "_SpriteDataAOBlurred");

                        var material = SpriteDeferredLighting.GetAOMaterial();
                        var quad = SpriteDataPrepass.GetCameraQuad(cameraData.camera, out var matrix);
                        var texelSize = new Vector4(1f / size.x, 1f / size.y, size.x, size.y);

                        s_AOOcclusionProperties.SetVector(SpriteDeferredLighting.k_AOTexelSizeID, texelSize);
                        CoreUtils.SetRenderTarget(cmd, m_AO);
                        cmd.DrawMesh(quad, matrix, material, 0, SpriteDeferredLighting.k_AOPassOcclusion, s_AOOcclusionProperties);

                        s_AOBlurProperties.SetTexture(SpriteDeferredLighting.k_AOSourceID, m_AO.rt);
                        s_AOBlurProperties.SetVector(SpriteDeferredLighting.k_AOTexelSizeID, texelSize);
                        CoreUtils.SetRenderTarget(cmd, m_AOBlurred);
                        cmd.DrawMesh(quad, matrix, material, 0, SpriteDeferredLighting.k_AOPassBlur, s_AOBlurProperties);

                        SpriteDataPrepass.s_AOTexture = m_AOBlurred;
                    }
                }

                // Rebind the camera targets. The renderer still takes them as bound, so a later pass that draws without
                // setting a target (OutlineRenderFeature) would otherwise draw into the sprite data or AO texture,
                // and with ambient occlusion on, its outlines then darkened the light (black silhouettes).
                CoreUtils.SetRenderTarget(cmd, renderer.cameraColorTargetHandle, renderer.cameraDepthTargetHandle);
            }

            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }
#pragma warning restore 618, 672
#endif
    }
}
