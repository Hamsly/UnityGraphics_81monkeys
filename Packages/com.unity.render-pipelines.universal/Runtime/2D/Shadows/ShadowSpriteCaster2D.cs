using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;


namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Class <c>ShadowCaster2D</c> contains properties used for shadow casting
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/2D/Shadow Sprite Caster 2D")]
    public class ShadowSpriteCaster2D : ShadowCaster2D
    {
        enum SpriteCasterType
        {
            Standing,
            Flat,
        }

        [SerializeField] float m_Direction = 0f;
        [SerializeField] Vector2 m_Size = Vector2.one;
        Mesh m_Mesh;
        [SerializeField] Sprite m_Sprite;
        [SerializeField] Texture2D m_Texture;
        [SerializeField] SpriteCasterType m_SpriteCasterType;
        [SerializeField] private bool m_ReorientPerLight;
        [SerializeField,Range(0f,1f)] private float m_basePoint;

        internal static readonly int k_ShadowTexture = Shader.PropertyToID("_ShadowTexture");
        internal static readonly int k_ShadowBasePos = Shader.PropertyToID("_ShadowBasePos");
		internal static readonly int k_ShadowUVRect = Shader.PropertyToID("_ShadowUVRect");
        internal static readonly int k_ShadowInfo = Shader.PropertyToID("_ShadowInfo");

        private static readonly Vector3[] s_FlatVertices = new Vector3[4];
        private static readonly List<Vector3> s_FlatCorners = new List<Vector3>
        {
            new Vector3(0f, 0f, 0f), // Bottom-Left
            new Vector3(0f, 1f, 0f), // Top-Left
            new Vector3(1f, 0f, 0f), // Bottom-Right
            new Vector3(1f, 1f, 0f)  // Top-Right
        };
        private static readonly int[] s_FlatTriangles = { 0, 1, 2, 2, 1, 3 };

        private VertexAttributeDescriptor[] vertexLayout;

        private Vector2 basePos1;
        private Vector2 basePos2;
        private Vector4 cachedUVRect;

        private float directionPrev = 0;
        private Vector2 sizePrev = Vector2.zero;
        private SpriteCasterType spriteCasterTypePrev = SpriteCasterType.Standing;
        private bool reorientPerLightPrev = false;

        public Texture2D ActiveTexture => m_Sprite != null ? m_Sprite.texture : m_Texture;

        /// <summary>
        /// Anterra fork: the values a StaticShadowBatches sprite batch draws this caster with, the same ones
        /// CastShadows sets. False for casters that can't be batched (reoriented for each light).
        /// </summary>
        internal bool TryGetStaticBatchInfo(out Texture2D shadowTexture, out Vector4 shadowInfo)
        {
            shadowTexture = ActiveTexture;
            return TryGetStaticBatchInfo(out _, out shadowInfo, out _);
        }

        internal bool TryGetStaticBatchInfo(out bool isStanding, out Vector4 shadowInfo, out Vector4 uvRect)
        {
            isStanding = m_SpriteCasterType == SpriteCasterType.Standing;
            shadowInfo = default;
            uvRect = cachedUVRect;

            if (m_ReorientPerLight || ActiveTexture == null)
                return false;

            if (isStanding)
                shadowInfo = new Vector4(m_Size.x, m_Size.y * (1f - m_basePoint), m_Direction * Mathf.Deg2Rad, m_basePoint);

            return true;
        }

        internal void GetFlatWorldQuad(out Vector3 w0, out Vector3 w1, out Vector3 w2, out Vector3 w3)
        {
            float dir = m_Direction * Mathf.Deg2Rad;
            Vector3 wDir = new Vector3(Mathf.Cos(dir), Mathf.Sin(dir), 0f);
            Vector3 hDir = new Vector3(-wDir.y, wDir.x, 0f);

            float ww = m_Size.x * 0.5f;
            float hh = m_Size.y * 0.5f;
            Matrix4x4 l2w = transform.localToWorldMatrix;

            w0 = l2w.MultiplyPoint3x4((wDir * -ww) + (hDir * -hh));
            w1 = l2w.MultiplyPoint3x4((wDir * -ww) + (hDir *  hh));
            w2 = l2w.MultiplyPoint3x4((wDir *  ww) + (hDir *  hh));
            w3 = l2w.MultiplyPoint3x4((wDir *  ww) + (hDir * -hh));
        }


        private new void Awake()
        {
            m_Mesh = null;
            materialType = Renderer2DData.ShadowMaterialTypes.SpriteShadow;
            base.Awake();
        }

        private Vector4 GetAtlasUVRect()
        {
            if (m_Sprite == null || m_Sprite.texture == null)
                return new Vector4(0f, 0f, 1f, 1f);

            Rect rect = m_Sprite.packed ? m_Sprite.textureRect : m_Sprite.rect;
            float texW = m_Sprite.texture.width;
            float texH = m_Sprite.texture.height;

            return new Vector4(
                rect.xMin / texW,
                rect.yMin / texH,
                rect.xMax / texW,
                rect.yMax / texH
            );
        }

        private void GenerateMesh(Vector2 size,float direction, ref Mesh mesh)
        {
            switch (m_SpriteCasterType)
            {
                case SpriteCasterType.Standing:
                    GenerateStandingSpriteMesh(ref mesh);
                    RecalculateBounds();
                    break;

                case SpriteCasterType.Flat:
                    GenerateFlatSpriteMesh(size, direction, ref mesh);
                    RecalculateBounds();
                    break;
            }

            directionPrev = m_Direction;
            sizePrev = size;
            spriteCasterTypePrev = m_SpriteCasterType;
            reorientPerLightPrev = m_ReorientPerLight;
        }

        private void RecalculateBounds()
        {
            float rr = 0;
            switch (m_SpriteCasterType)
            {
                case SpriteCasterType.Standing:
                    rr = Mathf.Max(m_Size.x, m_Size.y);
                    break;

                case SpriteCasterType.Flat:
                    rr = m_Size.magnitude;
                    break;
            }

            Bounds = new Rect(-rr, -rr, rr * 2, rr * 2);
        }

        private void GenerateStandingSpriteMesh( ref Mesh mesh)
        {
            mesh = null;
        }

        const int NUMBER_OF_VERTS = 5;
        Vector3[] vertices = new Vector3[NUMBER_OF_VERTS];
        Vector2[] UVs = new Vector2[NUMBER_OF_VERTS];
        int[] triangles = new int[4 * 3];

        private void GenerateFlatSpriteMesh(Vector2 size, float direction, ref Mesh mesh)
        {
            if (mesh == null)
                mesh = new Mesh { name = gameObject.name };

            Vector3 wDirectionVector = new Vector3(Mathf.Cos(direction), Mathf.Sin(direction), 0f);
            Vector3 hDirectionVector = new Vector3(-wDirectionVector.y, wDirectionVector.x, 0f);

            float ww = size.x * 0.5f;
            float hh = size.y * 0.5f;

            s_FlatVertices[0] = (wDirectionVector * -ww) + (hDirectionVector * -hh);
            s_FlatVertices[1] = (wDirectionVector * -ww) + (hDirectionVector *  hh);
            s_FlatVertices[2] = (wDirectionVector *  ww) + (hDirectionVector * -hh);
            s_FlatVertices[3] = (wDirectionVector *  ww) + (hDirectionVector *  hh);

            mesh.Clear();
            mesh.vertices = s_FlatVertices;
            mesh.SetUVs(1, s_FlatCorners); // Binds to TEXCOORD1 (float3 corner) with z = 0.0
            mesh.triangles = s_FlatTriangles;
        }

        protected new void Start()
        {
            cachedUVRect = GetAtlasUVRect();
            GenerateMesh(m_Size, m_Direction * Mathf.Deg2Rad, ref m_Mesh);
            base.Start();
        }

        protected override void OnFrameUpdate()
        {
            bool rebuildMesh = LightUtility.CheckForChange(m_Direction, ref directionPrev);
            if (m_Size != sizePrev)
            {
                sizePrev = m_Size;
                rebuildMesh = true;
            }

            if (m_SpriteCasterType != spriteCasterTypePrev)
            {
                spriteCasterTypePrev = m_SpriteCasterType;
                rebuildMesh = true;
            }

            if (m_ReorientPerLight != reorientPerLightPrev)
            {
                reorientPerLightPrev = m_ReorientPerLight;
                rebuildMesh = true;
            }

            if (rebuildMesh)
            {
                GenerateMesh(m_Size, m_Direction * Mathf.Deg2Rad, ref m_Mesh);
            }
        }

        public override void CastShadows(CommandBuffer cmdBuffer, int layerToRender, Light2D light, Material material, int groupIndex)
        {
            if (!CastsShadows || material == null || !IsShadowedLayer(layerToRender))
                return;

            cmdBuffer.SetGlobalVector(k_ShadowCenterID, shadowPosition);
            cmdBuffer.SetGlobalTexture(k_ShadowTexture, ActiveTexture);
            cmdBuffer.SetGlobalVector(k_ShadowUVRect, cachedUVRect);

            Vector2 lightPos = (Vector2)light.transform.position - new Vector2(shadowPosition.x, shadowPosition.y);
            float dir = m_ReorientPerLight
                ? ((m_Direction + 90f) * Mathf.Deg2Rad) + Mathf.Atan2(lightPos.y, lightPos.x)
                : m_Direction * Mathf.Deg2Rad;

            cmdBuffer.SetGlobalVector(k_ShadowInfo, new Vector4(m_Size.x, m_Size.y * (1f - m_basePoint), dir, m_basePoint));

            if (m_SpriteCasterType == SpriteCasterType.Standing)
            {
                cmdBuffer.DrawMesh(StaticShadowBatches.StaticShadowSpriteBatch.StandingQuadMesh, Matrix4x4.identity, material, 0, 0);
            }
            else
            {
                if (m_ReorientPerLight)
                    GenerateMesh(m_Size, dir, ref m_Mesh);

                cmdBuffer.DrawMesh(m_Mesh, transform.localToWorldMatrix, material, 0, 0);
            }
        }

        private void OnDrawGizmosSelected()
        {
            switch (m_SpriteCasterType)
            {
                case SpriteCasterType.Standing:
                    var basePos = transform.position;

                    var dd = (m_Direction) * Mathf.Deg2Rad;
                    Vector3 wDirectionVector = new Vector3(Mathf.Cos(dd), Mathf.Sin(dd), 0);
                    var p1 = basePos + (wDirectionVector * (m_Size.x * 0.5f));
                    var p2 = basePos + (wDirectionVector * (m_Size.x * -0.5f));

                    Gizmos.color = Color.white;
                    Gizmos.DrawLine(p1, p2);
                    break;
            }
        }

        private void OnValidate()
        {
            m_Direction = Mathf.Repeat(m_Direction, 360);
        }

#if UNITY_EDITOR
        void Reset()
        {
            Awake();
            OnEnable();
        }

#endif
    }
}
