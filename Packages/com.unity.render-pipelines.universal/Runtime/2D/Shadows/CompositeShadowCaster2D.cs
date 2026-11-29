using System.Collections;
using System.Collections.Generic;
using UnityEngine;


namespace UnityEngine.Rendering.Universal
{
    [AddComponentMenu("Rendering/2D/Composite Shadow Caster 2D (Experimental)")]
    public class CompositeShadowCaster2D : ShadowCasterGroup2D
    {
        // Anterra fork: the static ShadowMeshCaster2D members are drawn as one merged mesh per set of sorting layers.
        // Members of a composite share a stencil value and are drawn one after another, and every mesh shadow
        // fragment writes the same value, so one draw gives the same result as one draw per member.
        private readonly List<StaticShadowMeshBatch> m_StaticMeshBatches = new List<StaticShadowMeshBatch>();
        private readonly Dictionary<ShadowMeshCaster2D, StaticShadowMeshBatch> m_BatchOfMember = new Dictionary<ShadowMeshCaster2D, StaticShadowMeshBatch>();
        private int m_BatchesVersion = -1;

        protected void OnEnable()
        {
            ShadowCasterGroup2DManager.AddGroup(this);
        }

        protected void OnDisable()
        {
            ShadowCasterGroup2DManager.RemoveGroup(this);
        }

        protected void OnDestroy()
        {
            foreach (var batch in m_StaticMeshBatches)
                batch.Dispose();
            m_StaticMeshBatches.Clear();
            m_BatchOfMember.Clear();
        }

        /// <summary>
        /// Gets the merged mesh batch a member is drawn with. False if the member is drawn on its own.
        /// </summary>
        internal bool TryGetStaticMeshBatch(ShadowMeshCaster2D caster, out StaticShadowMeshBatch batch)
        {
            if (m_BatchesVersion != m_MembersVersion)
                RebuildBatches();

            return m_BatchOfMember.TryGetValue(caster, out batch);
        }

        private static bool CanMerge(ShadowCaster2D caster)
        {
            return caster is ShadowMeshCaster2D meshCaster
                && meshCaster.isStaticCaster
                && !meshCaster.m_ShadowIsPersistent
                && meshCaster.m_FilterMode == ShadowCaster2D.ShadowFilterMode.None
                && meshCaster.materialType == Renderer2DData.ShadowMaterialTypes.MeshShadows
                && meshCaster.mesh != null
                && meshCaster.mesh.isReadable;
        }

        private void RebuildBatches()
        {
            m_BatchesVersion = m_MembersVersion;

            foreach (var batch in m_StaticMeshBatches)
                batch.Dispose();
            m_StaticMeshBatches.Clear();
            m_BatchOfMember.Clear();

            var members = this.members;
            if (members == null)
                return;

            // One batch per set of sorting layers, so a batch is either drawn for a layer or not at all.
            var byLayers = new Dictionary<ulong, StaticShadowMeshBatch>();
            foreach (var member in members)
            {
                if (member == null || !CanMerge(member))
                    continue;

                var meshCaster = (ShadowMeshCaster2D)member;
                var key = StaticShadowMeshBatch.LayerKey(meshCaster.m_ApplyToSortingLayers);
                if (!byLayers.TryGetValue(key, out var batch))
                {
                    batch = new StaticShadowMeshBatch(name);
                    byLayers.Add(key, batch);
                    m_StaticMeshBatches.Add(batch);
                }

                batch.members.Add(meshCaster);
                m_BatchOfMember.Add(meshCaster, batch);
            }

            // A batch of one member gains nothing.
            for (var i = m_StaticMeshBatches.Count - 1; i >= 0; i--)
            {
                var batch = m_StaticMeshBatches[i];
                if (batch.members.Count > 1)
                    continue;

                m_BatchOfMember.Remove(batch.members[0]);
                batch.Dispose();
                m_StaticMeshBatches.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Anterra fork: the shadow meshes of static ShadowMeshCaster2D members of a composite, merged in world space.
    /// Each vertex carries its caster's shadow center and height (TEXCOORD2), which the single caster draw sets
    /// as globals. Drawn with pass 1 of ShadowMeshGroup2D.
    /// </summary>
    internal class StaticShadowMeshBatch
    {
        internal const int k_MergedPass = 1;

        internal readonly List<ShadowMeshCaster2D> members = new List<ShadowMeshCaster2D>();

        // Light pass the batch was last drawn in, so later members of the same pass are skipped.
        internal int lastDrawnPass = -1;

        private readonly string m_Name;
        private Mesh m_Mesh;
        private ulong m_BuiltSignature;
        private int m_SignatureFrame = -1;
        private ulong m_Signature;

        private static readonly List<Vector3> s_Vertices = new List<Vector3>();
        private static readonly List<Vector4> s_Tangents = new List<Vector4>();
        private static readonly List<Vector4> s_ShadowInfo = new List<Vector4>();
        private static readonly List<int> s_Indices = new List<int>();
        private static readonly List<Vector3> s_MemberVertices = new List<Vector3>();
        private static readonly List<Vector4> s_MemberTangents = new List<Vector4>();
        private static readonly List<int> s_MemberIndices = new List<int>();

        internal StaticShadowMeshBatch(string name)
        {
            m_Name = name;
        }

        internal void Dispose()
        {
            if (m_Mesh != null)
                CoreUtils.Destroy(m_Mesh);
            m_Mesh = null;
        }

        internal static ulong LayerKey(int[] layers)
        {
            ulong key = 0;
            if (layers == null)
                return key;

            // Order independent.
            foreach (var layer in layers)
                key += Mix((ulong)(uint)layer);
            return key;
        }

        private static ulong Mix(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }

        /// <summary>
        /// Draws the merged mesh, rebuilding it first if a member was disabled, stopped casting shadows or changed
        /// height. Checked once per frame.
        /// </summary>
        internal void Draw(CommandBuffer cmdBuffer, Material material)
        {
            if (material == null)
                return;

            var frame = Time.frameCount;
            if (frame != m_SignatureFrame)
            {
                m_SignatureFrame = frame;
                m_Signature = ComputeSignature();
            }

            if (m_Mesh == null || m_Signature != m_BuiltSignature)
            {
                Build();
                m_BuiltSignature = m_Signature;
            }

            if (m_Mesh.vertexCount > 0)
                cmdBuffer.DrawMesh(m_Mesh, Matrix4x4.identity, material, 0, k_MergedPass);
        }

        private ulong ComputeSignature()
        {
            ulong signature = 0;
            for (var i = 0; i < members.Count; i++)
            {
                var member = members[i];
                ulong state = member == null ? 0 : member.isActiveAndEnabled && member.CastsShadows ? 1UL : 2UL;
                if (state == 1)
                {
                    state = Mix(state ^ (ulong)(uint)member.ShadowHeight.GetHashCode());
                    state = Mix(state ^ (ulong)(uint)member.shadowCenter.GetHashCode());
                    state = Mix(state ^ (ulong)(uint)(member.mesh != null ? member.mesh.GetInstanceID() : 0));
                }
                signature = Mix(signature ^ Mix(state + (ulong)i));
            }
            return signature;
        }

        private void Build()
        {
            if (m_Mesh == null)
                m_Mesh = new Mesh { name = $"Static Shadow Batch ({m_Name})", hideFlags = HideFlags.HideAndDontSave };

            s_Vertices.Clear();
            s_Tangents.Clear();
            s_ShadowInfo.Clear();
            s_Indices.Clear();

            foreach (var member in members)
            {
                if (member == null || !member.isActiveAndEnabled || !member.CastsShadows)
                    continue;

                var mesh = member.mesh;
                if (mesh == null || !mesh.isReadable || mesh.subMeshCount == 0)
                    continue;

                // The single caster draw uses submesh 0 with the caster's transform.
                var matrix = member.transform.localToWorldMatrix;
                var center = member.shadowCenter;
                var info = new Vector4(center.x, center.y, center.z, member.ShadowHeight);
                var baseVertex = s_Vertices.Count;

                mesh.GetVertices(s_MemberVertices);
                mesh.GetTangents(s_MemberTangents);
                mesh.GetTriangles(s_MemberIndices, 0);

                var hasTangents = s_MemberTangents.Count == s_MemberVertices.Count;
                for (var v = 0; v < s_MemberVertices.Count; v++)
                {
                    s_Vertices.Add(matrix.MultiplyPoint3x4(s_MemberVertices[v]));

                    // The shader normalizes the world tangent, as TransformObjectToWorldDir does.
                    var tangent = hasTangents ? s_MemberTangents[v] : Vector4.zero;
                    Vector3 worldTangent = matrix.MultiplyVector(tangent);
                    s_Tangents.Add(new Vector4(worldTangent.x, worldTangent.y, worldTangent.z, tangent.w));
                    s_ShadowInfo.Add(info);
                }

                foreach (var index in s_MemberIndices)
                    s_Indices.Add(baseVertex + index);
            }

            m_Mesh.Clear();
            m_Mesh.indexFormat = s_Vertices.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            m_Mesh.SetVertices(s_Vertices);
            m_Mesh.SetTangents(s_Tangents);
            m_Mesh.SetUVs(2, s_ShadowInfo);
            m_Mesh.SetTriangles(s_Indices, 0, true);
        }
    }
}
