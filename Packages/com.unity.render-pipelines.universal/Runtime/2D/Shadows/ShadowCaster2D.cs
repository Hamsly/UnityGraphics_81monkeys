using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

#if UNITY_EDITOR
using UnityEditor;
#endif


namespace UnityEngine.Rendering.Universal
{
    public class ShadowCaster2D : ShadowCasterGroup2D
    {
        [SerializeField] protected Renderer[] m_SilhouettedRenderers;
        [SerializeField] protected bool m_UseRendererSilhouette = true;
        [SerializeField] private bool m_UseTransformZ = true;
        [SerializeField] private float m_ZPosition = 0f;
        [SerializeField] protected int m_InstanceId;
        [SerializeField] bool m_CastsShadows = true;
        [SerializeField] public int[] m_ApplyToSortingLayers = null;
        [SerializeField] Renderer2DData.ShadowMaterialTypes m_materialType = Renderer2DData.ShadowMaterialTypes.MeshShadows;

        protected Transform Transform => transform;

        public enum ShadowFilterMode
        {
            None,
            WhiteList,
            BlackList,
        };

        [SerializeField] public ShadowFilterMode m_FilterMode = ShadowFilterMode.None;
        [SerializeField] public List<Light2D> m_FilterLights = new List<Light2D>();

        public bool m_ShadowIsPersistent = false;

        private int tick;
        private static int startTick = 0;
        private const int TICK_COUNT = 0x0F;

        private bool isStatic = false;

        private bool forceUpdate = false;

        // Anterra fork: GameObject.isStatic is always false in a player, so ShadowCaster2DProcessScene stores the
        // static flag in the scene when it is built (and when it is loaded in Play Mode).
        [SerializeField, HideInInspector] internal bool m_StaticWhenBuilt;

        // Position in ShadowCaster2DUpdater's list, -1 when not updated.
        internal int m_UpdaterIndex = -1;
        private bool m_Started;

        private bool m_CachedHasDataPass;
        private bool m_DataPassDirty = true;

        // Position the cached bounds were computed for. NaN forces the first computation.
        private float m_BoundsPositionX = float.NaN;
        private float m_BoundsPositionY = float.NaN;

        protected Rect m_Bounds;

        protected float radius = 0;

        private Transform _cachedTransform;
        private Rect _cachedBounds;

        [NonSerialized] public float XMin;
        [NonSerialized] public float YMin;
        [NonSerialized] public float XMax;
        [NonSerialized] public float YMax;

        public Rect Bounds
        {
            get
            {
                return _cachedBounds;
            }

            set
            {
                m_Bounds = value;
                UpdateCachedBounds();
            }
        }

        public float ZPosition
        {
            set => m_ZPosition = value;
            get => m_UseTransformZ ? -_cachedTransform.position.z : m_ZPosition;
        }

        int m_PreviousShadowGroup = 0;
        bool m_PreviousCastsShadows = true;

        internal ShadowCasterGroup2D m_ShadowCasterGroup = null;
        internal ShadowCasterGroup2D m_PreviousShadowCasterGroup = null;

        internal static readonly int k_ShadowHeightID = Shader.PropertyToID("_ShadowHeight");
        internal static readonly int k_ShadowCenterID = Shader.PropertyToID("_ShadowCenter");

        /// <summary>
        /// If selfShadows is true, useRendererSilhoutte specifies that the renderer's sihouette should be considered part of the shadow. If selfShadows is false, useRendererSilhoutte specifies that the renderer's sihouette should be excluded from the shadow
        /// </summary>
        public bool useRendererSilhouette
        {
            set
            {
                m_UseRendererSilhouette = value;
                ApplySilhouetteUserValue();
            }
            get { return m_UseRendererSilhouette && HasSilhouettedRenderer; }
        }

        // Anterra fork: the silhouetted renderers carry the caster's shadow caster ID as their shader user value, which
        // the sprite data passes write to _SpriteDataOwnerTexture (SpriteDataOwner in SpriteData.hlsl). With that
        // texture ShadowRendering removes every such caster's own shadow in one full screen draw per light.
        private uint m_SilhouetteUserValue;
        private bool m_SilhouetteUserValueSet;
        private bool m_UseFallbackUserValue;
        private int m_OwnerCheckVersion = -1;
        private bool m_OwnerSilhouette;
        private static readonly Dictionary<Shader, bool> s_HasDataPass = new Dictionary<Shader, bool>();

        protected virtual int silhouetteRendererCount => m_SilhouettedRenderers?.Length ?? 0;
        protected virtual Renderer GetSilhouetteRenderer(int index) => m_SilhouettedRenderers[index];
        protected virtual bool UseRenderersForSilhouettes() => true;

        private uint desiredSilhouetteUserValue =>
            isActiveAndEnabled &&
            useRendererSilhouette &&
            UseRenderersForSilhouettes()
            ? (uint)GetShadowGroup() % 65534u + 1u
            : 0u;

        private bool TryGetShaderUserValue(Renderer renderer, out uint value)
        {
            switch (renderer)
            {
                case SpriteRenderer spriteRenderer:
                    value = m_UseFallbackUserValue
                    ? U2D.SpriteRendererDataAccessExtensions.GetShaderUserValue(spriteRenderer)
                    : DecodeColorOwner(spriteRenderer.color);
                    return true;
                case MeshRenderer meshRenderer: value = meshRenderer.GetShaderUserValue(); return true;
                case SkinnedMeshRenderer skinnedMeshRenderer: value = skinnedMeshRenderer.GetShaderUserValue(); return true;
                case UnityEngine.Tilemaps.TilemapRenderer tilemapRenderer: value = tilemapRenderer.GetShaderUserValue(); return true;
                default: value = 0; return false;
            }
        }

        private void SetShaderUserValue(Renderer renderer, uint value)
        {
            switch (renderer)
            {
                case SpriteRenderer spriteRenderer:
                    if (m_UseFallbackUserValue)
                        U2D.SpriteRendererDataAccessExtensions.SetShaderUserValue(spriteRenderer, value);
                    else
                        spriteRenderer.color = EncodeColorOwner(spriteRenderer.color, value);
                    break;
                    spriteRenderer.color = EncodeColorOwner(spriteRenderer.color, value);
                    break;
                case MeshRenderer meshRenderer: meshRenderer.SetShaderUserValue(value); break;
                case SkinnedMeshRenderer skinnedMeshRenderer: skinnedMeshRenderer.SetShaderUserValue(value); break;
                case UnityEngine.Tilemaps.TilemapRenderer tilemapRenderer: tilemapRenderer.SetShaderUserValue(value); break;
            }
        }

        private static Color EncodeColorOwner(Color32 c, uint owner)
        {
            uint encoded = owner ^ 0xFFFFu;
            c.r = (byte)((c.r & 0xF0) | ((int)encoded & 0x0F));
            c.g = (byte)((c.g & 0xF0) | (((int)encoded >> 4) & 0x0F));
            c.b = (byte)((c.b & 0xF0) | (((int)encoded >> 8) & 0x0F));
            c.a = (byte)((c.a & 0xF0) | (((int)encoded >> 12) & 0x0F));
            return c;
        }

        private static uint DecodeColorOwner(Color32 c)
        {
            uint b0 = (uint)(c.r & 0x0F);
            uint b1 = (uint)(c.g & 0x0F) << 4;
            uint b2 = (uint)(c.b & 0x0F) << 8;
            uint b3 = (uint)(c.a & 0x0F) << 12;
            return (b0 | b1 | b2 | b3) ^ 0xFFFFu;
        }

        /// <summary>
        /// Writes the caster ID to the silhouetted renderers (0 when the caster is off). A renderer that already holds
        /// another caster's ID keeps it, and this caster then draws its silhouettes itself (UsesOwnerSilhouette).
        /// </summary>
        private void ApplySilhouetteUserValue()
        {
            var value = desiredSilhouetteUserValue;
            var count = silhouetteRendererCount;
            var allSet = value != 0;

            if (count > 0)
            {
                for (var i = 0; i < count; i++)
                {
                    var renderer = GetSilhouetteRenderer(i);
                    if (renderer == null)
                        continue;

                    if (!TryGetShaderUserValue(renderer, out var current))
                    {
                        allSet = false;
                        continue;
                    }

                    if (current == value)
                        continue;

                    // Only change values this caster wrote, or that nobody did.
                    if (current != 0 && current != m_SilhouetteUserValue)
                    {
                        allSet = false;
                        continue;
                    }

                    SetShaderUserValue(renderer, value);
                }
            }

            m_SilhouetteUserValue = value;
            m_SilhouetteUserValueSet = allSet;
        }

        /// <summary>
        /// True if every silhouetted renderer writes this caster's ID to _SpriteDataOwnerTexture, so its silhouettes
        /// don't need to be drawn. Checked once per <paramref name="version"/> (camera render), as materials can change.
        /// </summary>
        internal bool UsesOwnerSilhouette(int version)
        {
            if (m_OwnerCheckVersion == version)
                return m_OwnerSilhouette;

            m_OwnerCheckVersion = version;

            var desired = desiredSilhouetteUserValue;
            if (!m_SilhouetteUserValueSet || m_SilhouetteUserValue != desired || HasColorBeenOverwritten(desired))
            {
                ApplySilhouetteUserValue();
            }

            m_OwnerSilhouette = m_SilhouetteUserValueSet && SilhouettesHaveDataPass();
            return m_OwnerSilhouette;
        }

        private bool HasColorBeenOverwritten(uint expectedValue)
        {
            if (m_UseFallbackUserValue || expectedValue == 0 || m_SilhouettedRenderers == null)
                return false;

            for (int i = 0; i < m_SilhouettedRenderers.Length; i++)
            {
                if (m_SilhouettedRenderers[i] is SpriteRenderer sr && DecodeColorOwner(sr.color) != expectedValue)
                {
                    // An external script/animation overwrote sr.color -> switch to SetShaderUserValue permanently
                    m_UseFallbackUserValue = true;
                    return true;
                }
            }

            return false;
        }

        private bool SilhouettesHaveDataPass()
        {
            if (!m_DataPassDirty)
                return m_CachedHasDataPass;

            if (silhouetteRendererCount == 0)
            {
                m_CachedHasDataPass = false;
                m_DataPassDirty = false;
                return false;
            }

            for (var i = 0; i < silhouetteRendererCount; i++)
            {
                var renderer = GetSilhouetteRenderer(i);
                if (renderer == null)
                    continue;

                var material = renderer.sharedMaterial;
                if (material == null)
                {
                    m_CachedHasDataPass = false;
                    m_DataPassDirty = false;
                    return false;
                }

                var shader = material.shader;
                if (!s_HasDataPass.TryGetValue(shader, out var hasPass))
                {
                    hasPass = material.FindPass("SpriteData") >= 0;
                    s_HasDataPass[shader] = hasPass;
                }

                if (!hasPass)
                {
                    m_CachedHasDataPass = false;
                    m_DataPassDirty = false;
                    return false;
                }
            }

            m_CachedHasDataPass = true;
            m_DataPassDirty = false;
            return true;
        }

        /// <summary>
        /// Specifies if shadows will be cast.
        /// </summary>
        public bool CastsShadows
        {
            set
            {
                if (m_CastsShadows != value)
                    StaticShadowBatches.Invalidate(this);
                m_CastsShadows = value;
            }
            get { return m_CastsShadows; }
        }

        internal virtual bool isOverheadShadow => false;

        public virtual bool HasSilhouettedRenderer => (m_SilhouettedRenderers?.Length ?? 0) > 0;

        public Renderer[] SilhouettedRenderer => m_SilhouettedRenderers;

        public void AddSilhouettedRenderer(Renderer renderer)
        {
            if (!m_SilhouettedRenderers.Contains(renderer))
            {
                Array.Resize(ref m_SilhouettedRenderers, m_SilhouettedRenderers.Length + 1);
                m_SilhouettedRenderers[m_SilhouettedRenderers.Length - 1] = renderer;
                ApplySilhouetteUserValue();
            }
        }

        protected Vector3 shadowPosition
        {
            get
            {
                var pos = _cachedTransform.position;
                return new Vector3(pos.x, pos.y, ZPosition);
            }
        }

        // Anterra fork: used by StaticShadowBatches.
        internal bool isStaticCaster => isStatic;
        internal Vector3 shadowCenter => shadowPosition;

        /// <summary>
        /// Anterra fork: marks a caster created at runtime as static. GameObject.isStatic can't be set in a player.
        /// Must be called before the caster's first frame (Start), when it registers as static or dynamic.
        /// </summary>
        internal void MarkStatic()
        {
            if (m_Started)
                return;

            m_StaticWhenBuilt = true;
            isStatic = true;
        }

        public Renderer2DData.ShadowMaterialTypes materialType
        {
            get => m_materialType;
            protected set => m_materialType = value;
        }

        internal bool IsShadowedLayer(int layer)
        {
            for (int i = 0; i < m_ApplyToSortingLayers.Length; ++i)
            {
                if (m_ApplyToSortingLayers[i] == layer) return true;
            }
            return false;
        }

        static int[] SetDefaultSortingLayers()
        {
            return new int[0];
        }

        protected new void Awake()
        {
            _cachedTransform = this.transform;

            base.Awake();

            ForceUpdate();

            tick = startTick;

            startTick += 1;
            startTick &= TICK_COUNT;


            if (m_ApplyToSortingLayers == null)
                m_ApplyToSortingLayers = SetDefaultSortingLayers();
        }

        protected void OnEnable()
        {
            m_SilhouettedRenderers ??= new Renderer[0];

            if (m_InstanceId != GetInstanceID())
            {
                m_InstanceId = GetInstanceID();
            }

            m_ShadowCasterGroup = null;

            isStatic = m_StaticWhenBuilt || gameObject.isStatic;

            ApplySilhouetteUserValue();

            // Unity sends Update only after Start, so the first registration happens in Start. Static casters are
            // only registered while a forced update is pending.
            if (m_Started && (!isStatic || forceUpdate))
                ShadowCaster2DUpdater.Add(this);
        }

        protected void OnDisable()
        {
            ShadowCaster2DUpdater.Remove(this);
            StaticShadowBatches.Invalidate(this);
            ApplySilhouetteUserValue();
        }

        protected void Start()
        {
            if (!m_ShadowIsPersistent)
            {
                if (!isStatic)
                {
                    ShadowCasterGroup2DManager.RegisterDynamicShadow(this);
                }
                else
                {
                    ShadowCasterGroup2DManager.RegisterStaticShadow(this);
                }
            }
            else
            {
                ShadowCasterGroup2DManager.RegisterPersistentShadow(this);
            }

            m_Started = true;
            if (!isStatic || forceUpdate)
                ShadowCaster2DUpdater.Add(this);
        }


        protected void OnDestroy()
        {
            StaticShadowBatches.Invalidate(this);

            // Must match the list Start registered with (GameObject.isStatic is false in a player).
            if (!isStatic)
            {
                ShadowCasterGroup2DManager.UnregisterDynamicShadow(this);
            }
            else
            {
                ShadowCasterGroup2DManager.UnregisterStaticShadow(this);
            }

            if (m_ShadowIsPersistent)
            {
                ShadowCasterGroup2DManager.UnregisterPersistentShadow(this);
            }
        }

        protected virtual void OnUpdate()
        {

        }

        /// <summary>
        /// Called every frame, before the throttled update. Anterra fork: replaces overriding Update.
        /// </summary>
        protected virtual void OnFrameUpdate()
        {
        }

        /// <summary>
        /// Called every frame after all LateUpdate scripts. Anterra fork: replaces overriding LateUpdate.
        /// </summary>
        protected virtual void OnLateUpdate()
        {
        }

        public void ForceUpdate()
        {
            forceUpdate = true;
            StaticShadowBatches.Invalidate(this);

            // The shadow group (and so the caster ID) may have changed.
            ApplySilhouetteUserValue();

            // Anterra fork: static casters only stay in the updater until their forced update has run.
            if (isStatic && m_Started && isActiveAndEnabled)
                ShadowCaster2DUpdater.Add(this);
        }

        // Called by ShadowCaster2DUpdater in the Update phase, after all Update scripts.
        internal void DoUpdate()
        {
            // Anterra fork: a static caster has nothing to do until it is forced to update, so it leaves the updater
            // (ForceUpdate adds it back). This also skips OnFrameUpdate, so a static sprite caster no longer picks up
            // size or direction changes made at runtime.
            if (isStatic && !forceUpdate)
            {
                ShadowCaster2DUpdater.Remove(this);
                return;
            }

            OnFrameUpdate();

            if (!forceUpdate)
            {
                if (tick != 0)
                {
                    tick -= 1;

                    return;
                }

                tick = TICK_COUNT;
            }

            forceUpdate = false;


            OnUpdate();

            m_PreviousShadowCasterGroup = m_ShadowCasterGroup;
            bool addedToNewGroup = ShadowCasterGroup2DManager.AddToShadowCasterGroup(this, ref m_ShadowCasterGroup);
            if (addedToNewGroup && m_ShadowCasterGroup != null)
            {
                if (m_PreviousShadowCasterGroup == this)
                    ShadowCasterGroup2DManager.RemoveGroup(this);

                ShadowCasterGroup2DManager.RemoveFromShadowCasterGroup(this, m_PreviousShadowCasterGroup);
                if (m_ShadowCasterGroup == this)
                    ShadowCasterGroup2DManager.AddGroup(this);
            }

            if (LightUtility.CheckForChange(m_ShadowGroup, ref m_PreviousShadowGroup))
            {
                ShadowCasterGroup2DManager.RemoveGroup(this);
                ShadowCasterGroup2DManager.AddGroup(this);
            }

            if (LightUtility.CheckForChange(m_CastsShadows, ref m_PreviousCastsShadows))
            {
                if (m_CastsShadows)
                    ShadowCasterGroup2DManager.AddGroup(this);
                else
                    ShadowCasterGroup2DManager.RemoveGroup(this);
            }

            // A static caster leaves the updater once nothing is pending. Joining a group forces another update
            // (RegisterShadowCaster2D), which runs next frame as it did before.
            if (isStatic && !forceUpdate)
                ShadowCaster2DUpdater.Remove(this);
        }

        // Called by ShadowCaster2DUpdater in the PreLateUpdate phase, after all LateUpdate scripts, with the
        // caster's position read by its job.
        internal void DoLateUpdate(Vector2 position)
        {
            OnLateUpdate();

            if (isStatic) return;

            // Bounds only depend on the position, so skip the update while the caster stands still.
            if (position.x != m_BoundsPositionX || position.y != m_BoundsPositionY)
                UpdateCachedBounds(position);
        }

        private void UpdateCachedBounds()
        {
            if (_cachedTransform == null) return;
            UpdateCachedBounds(_cachedTransform.position);
        }

        private void UpdateCachedBounds(Vector2 p)
        {
            m_BoundsPositionX = p.x;
            m_BoundsPositionY = p.y;

            this.XMin = m_Bounds.x + p.x;
            this.YMin = m_Bounds.y + p.y;
            this.XMax = XMin + m_Bounds.width;
            this.YMax = YMin + m_Bounds.height;
            this._cachedBounds = new Rect(this.XMin, this.YMin, m_Bounds.width, m_Bounds.height);
        }

        public bool Overlaps(float otherXMin, float otherYMin, float otherXMax, float otherYMax)
        {
            return otherXMax > this.XMin && otherXMin < this.XMax && otherYMax > this.YMin && otherYMin < this.YMax;
        }

        public virtual void CastShadows(CommandBuffer cmdBuffer,int layerToRender,Light2D light,Material material, int groupIndex)
        {
        }

        public virtual void ExcludeSilhouettes(CommandBuffer cmdBuffer,int layerToRender,Material material,int groupIndex)
        {
            if (!useRendererSilhouette || !IsShadowedLayer(layerToRender)) return;

            var renderers = SilhouettedRenderer;
            if (renderers == null) return;

            foreach (var currentRenderer in renderers)
            {
                if (currentRenderer != null)
                {
                    cmdBuffer.DrawRenderer(currentRenderer, material);
                }
            }
        }
    }
}
