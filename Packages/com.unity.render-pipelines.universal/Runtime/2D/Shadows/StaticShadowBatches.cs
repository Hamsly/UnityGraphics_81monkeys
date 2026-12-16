using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Anterra fork: draws static shadow casters merged into few meshes instead of one draw per caster.
    ///
    /// Static ShadowMeshCaster2D and standing ShadowSpriteCaster2D casters are grouped by kind, shadow texture,
    /// sorting layers and a 16 unit grid cell. A group is drawn once per light, as one mesh, when the light reaches
    /// any of its casters. Each vertex carries its caster's values and shadow caster ID (ShadowCasterID.hlsl), so
    /// casters of different shadow groups can share a mesh and still shadow each other.
    ///
    /// A caster leaves its batch, which is rebuilt the next time it is drawn, when it is disabled, destroyed, stops
    /// casting shadows, changes shape or height, or is forced to update (joining a group, a light filter change).
    /// Only used in Play Mode, where static casters don't move.
    /// </summary>
    internal static class StaticShadowBatches
    {
        private const float k_CellSize = 128f;
        private const float k_InvCellSize = 1 / k_CellSize;

        private enum Kind
        {
            Mesh,
            Sprite
        }

        private readonly struct Key : System.IEquatable<Key>
        {
            private readonly Kind m_Kind;
            private readonly int m_TextureID;
            private readonly ulong m_Layers;
            private readonly int m_CellX;
            private readonly int m_CellY;

            internal Key(Kind kind, int textureID, ulong layers, int cellX, int cellY)
            {
                m_Kind = kind;
                m_TextureID = textureID;
                m_Layers = layers;
                m_CellX = cellX;
                m_CellY = cellY;
            }

            public bool Equals(Key other) =>
                m_Kind == other.m_Kind && m_TextureID == other.m_TextureID && m_Layers == other.m_Layers &&
                m_CellX == other.m_CellX && m_CellY == other.m_CellY;

            public override bool Equals(object obj) => obj is Key other && Equals(other);

            public override int GetHashCode() =>
                System.HashCode.Combine((int)m_Kind, m_TextureID, m_Layers, m_CellX, m_CellY);
        }

        // A null value marks a caster that can't be batched, so it isn't checked again until it changes.
        private static readonly Dictionary<ShadowCaster2D, StaticShadowBatch> s_BatchOf = new Dictionary<ShadowCaster2D, StaticShadowBatch>();
        private static readonly Dictionary<Key, StaticShadowBatch> s_Batches = new Dictionary<Key, StaticShadowBatch>();

        /// <summary>
        /// Gets the batch a caster is drawn with. False if it is drawn on its own.
        /// </summary>
        internal static bool TryGetBatch(ShadowCaster2D caster, out StaticShadowBatch batch)
        {
            if (!s_BatchOf.TryGetValue(caster, out batch))
            {
                batch = CreateOrJoin(caster);
                s_BatchOf.Add(caster, batch);
            }

            return batch != null;
        }

        /// <summary>
        /// Takes a caster out of its batch. It is checked again the next time it is drawn.
        /// </summary>
        internal static void Invalidate(ShadowCaster2D caster)
        {
            if (!s_BatchOf.Remove(caster, out var batch) || batch == null)
                return;

            batch.Remove(caster);
            if (batch.memberCount == 0)
            {
                s_Batches.Remove((Key)batch.key);
                batch.Dispose();
            }
        }

        private static StaticShadowBatch CreateOrJoin(ShadowCaster2D caster)
        {
            if (!Application.isPlaying || !caster.isStaticCaster || caster.m_ShadowIsPersistent ||
                caster.m_FilterMode != ShadowCaster2D.ShadowFilterMode.None || !caster.CastsShadows || !caster.isActiveAndEnabled)
                return null;

            Kind kind;
            Texture2D texture = null;
            switch (caster)
            {
                case ShadowMeshCaster2D meshCaster
                    when meshCaster.materialType == Renderer2DData.ShadowMaterialTypes.MeshShadows &&
                         meshCaster.mesh != null && meshCaster.mesh.isReadable && meshCaster.mesh.subMeshCount > 0:
                    kind = Kind.Mesh;
                    break;

                case ShadowSpriteCaster2D spriteCaster when spriteCaster.TryGetStaticBatchInfo(out texture, out _):
                    kind = Kind.Sprite;
                    break;

                default:
                    return null;
            }

            var center = caster.shadowCenter;
            var key = new Key(kind, texture != null ? texture.GetInstanceID() : 0, LayerKey(caster.m_ApplyToSortingLayers),
                Mathf.FloorToInt(center.x * k_InvCellSize), Mathf.FloorToInt(center.y * k_InvCellSize));

            if (!s_Batches.TryGetValue(key, out var batch))
            {
                batch = kind == Kind.Mesh ? new StaticShadowMeshBatch(key) : new StaticShadowSpriteBatch(key, texture);
                s_Batches.Add(key, batch);
            }

            batch.Add(caster);
            return batch;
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
        /// Base of the merged meshes. Drawn with pass 1 of the caster kind's shadow shader.
        /// </summary>
        internal abstract class StaticShadowBatch
        {
            internal const int k_BatchedPass = 1;

            internal readonly object key;

            // Light pass the batch was last drawn in, so later members of the same pass are skipped.
            internal int lastDrawnPass = -1;

            protected readonly List<ShadowCaster2D> m_Members = new List<ShadowCaster2D>();
            protected Mesh m_Mesh;
            private bool m_Dirty = true;

            internal int memberCount => m_Members.Count;

            protected StaticShadowBatch(object key)
            {
                this.key = key;
            }

            internal void Add(ShadowCaster2D caster)
            {
                m_Members.Add(caster);
                m_Dirty = true;
            }

            internal void Remove(ShadowCaster2D caster)
            {
                m_Members.Remove(caster);
                m_Dirty = true;
            }

            internal void Dispose()
            {
                if (m_Mesh != null)
                    CoreUtils.Destroy(m_Mesh);
                m_Mesh = null;
            }

            internal void Draw(CommandBuffer cmdBuffer, Material material)
            {
                if (material == null)
                    return;

                if (m_Mesh == null)
                {
                    m_Mesh = new Mesh { name = "Static Shadow Batch", hideFlags = HideFlags.HideAndDontSave };
                    m_Dirty = true;
                }

                if (m_Dirty)
                {
                    m_Dirty = false;
                    m_Mesh.Clear();
                    Build(m_Mesh);
                }

                if (m_Mesh.vertexCount > 0)
                    DrawMesh(cmdBuffer, material, m_Mesh);
            }

            protected abstract void Build(Mesh mesh);

            protected virtual void DrawMesh(CommandBuffer cmdBuffer, Material material, Mesh mesh)
            {
                cmdBuffer.DrawMesh(mesh, Matrix4x4.identity, material, 0, k_BatchedPass);
            }

            protected static Vector2 CasterID(ShadowCaster2D caster)
            {
                return new Vector2(ShadowRendering.CasterID(caster.GetShadowGroup()), 0);
            }
        }

        /// <summary>
        /// Static ShadowMeshCaster2D shadow meshes merged in world space. Each vertex carries its caster's shadow
        /// center and height (TEXCOORD2) and ID (TEXCOORD3), which the single caster draw sets as globals.
        /// </summary>
        private sealed class StaticShadowMeshBatch : StaticShadowBatch
        {
            private static readonly List<Vector3> s_Vertices = new List<Vector3>();
            private static readonly List<Vector4> s_Tangents = new List<Vector4>();
            private static readonly List<Vector4> s_ShadowInfo = new List<Vector4>();
            private static readonly List<Vector2> s_CasterIDs = new List<Vector2>();
            private static readonly List<int> s_Indices = new List<int>();
            private static readonly List<Vector3> s_MemberVertices = new List<Vector3>();
            private static readonly List<Vector4> s_MemberTangents = new List<Vector4>();
            private static readonly List<int> s_MemberIndices = new List<int>();

            internal StaticShadowMeshBatch(object key) : base(key)
            {
            }

            protected override void Build(Mesh mesh)
            {
                s_Vertices.Clear();
                s_Tangents.Clear();
                s_ShadowInfo.Clear();
                s_CasterIDs.Clear();
                s_Indices.Clear();

                foreach (var caster in m_Members)
                {
                    if (caster is not ShadowMeshCaster2D member || member == null)
                        continue;

                    var memberMesh = member.mesh;
                    if (memberMesh == null || !memberMesh.isReadable || memberMesh.subMeshCount == 0)
                        continue;

                    // The single caster draw uses submesh 0 with the caster's transform.
                    var matrix = member.transform.localToWorldMatrix;
                    var center = member.shadowCenter;
                    var info = new Vector4(center.x, center.y, center.z, member.ShadowHeight);
                    var casterID = CasterID(member);
                    var baseVertex = s_Vertices.Count;

                    memberMesh.GetVertices(s_MemberVertices);
                    memberMesh.GetTangents(s_MemberTangents);
                    memberMesh.GetTriangles(s_MemberIndices, 0);

                    var hasTangents = s_MemberTangents.Count == s_MemberVertices.Count;
                    for (var v = 0; v < s_MemberVertices.Count; v++)
                    {
                        s_Vertices.Add(matrix.MultiplyPoint3x4(s_MemberVertices[v]));

                        // The shader normalizes the world tangent, as TransformObjectToWorldDir does.
                        var tangent = hasTangents ? s_MemberTangents[v] : Vector4.zero;
                        Vector3 worldTangent = matrix.MultiplyVector(tangent);
                        s_Tangents.Add(new Vector4(worldTangent.x, worldTangent.y, worldTangent.z, tangent.w));
                        s_ShadowInfo.Add(info);
                        s_CasterIDs.Add(casterID);
                    }

                    foreach (var index in s_MemberIndices)
                        s_Indices.Add(baseVertex + index);
                }

                mesh.indexFormat = s_Vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                mesh.SetVertices(s_Vertices);
                mesh.SetTangents(s_Tangents);
                mesh.SetUVs(2, s_ShadowInfo);
                mesh.SetUVs(3, s_CasterIDs);
                mesh.SetTriangles(s_Indices, 0, true);
            }
        }

        /// <summary>
        /// Standing ShadowSpriteCaster2D casters that use the same shadow texture, as a point mesh: one vertex per
        /// caster with its shadow center as the position, _ShadowInfo in TEXCOORD1 and its ID in TEXCOORD2. The
        /// geometry shader builds each shadow quad as it does for a single caster.
        /// </summary>
        internal sealed class StaticShadowSpriteBatch : StaticShadowBatch
        {
            private static readonly int k_ShadowTextureID = Shader.PropertyToID("_ShadowTexture");

            private static readonly List<Vector3> s_Vertices = new List<Vector3>();
            private static readonly List<Vector3> s_Corners  = new List<Vector3>();
            private static readonly List<Vector4> s_Info     = new List<Vector4>();
            private static readonly List<Vector4> s_UVRects  = new List<Vector4>();
            private static readonly List<Vector2> s_CasterIDs = new List<Vector2>();
            private static readonly List<int>     s_Indices  = new List<int>();

            private readonly Texture2D m_Texture;

            // Shared 4-vertex quad used by dynamic Standing shadows in Pass 0 (replaces DrawProcedural)
            private static Mesh s_StandingQuadMesh;
            public static Mesh StandingQuadMesh
            {
                get
                {
                    if (s_StandingQuadMesh == null)
                    {
                        s_StandingQuadMesh = new Mesh { name = "DynamicStandingShadowQuad" };
                        s_StandingQuadMesh.SetVertices(new List<Vector3>
                        {
                            Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero
                        });
                        s_StandingQuadMesh.SetUVs(0, new List<Vector2> { Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero });
                        s_StandingQuadMesh.SetUVs(1, new List<Vector3>
                        {
                            new Vector3( 1f, 0f, 1f), // v0: Bottom-Right
                            new Vector3( 1f, 1f, 1f), // v1: Top-Right
                            new Vector3(-1f, 1f, 1f), // v2: Top-Left
                            new Vector3(-1f, 0f, 1f)  // v3: Bottom-Left
                        });
                        s_StandingQuadMesh.SetTriangles(new[] { 0, 1, 3, 1, 2, 3 }, 0);
                        s_StandingQuadMesh.bounds = new Bounds(Vector3.zero, new Vector3(10000f, 10000f, 10000f));
                    }
                    return s_StandingQuadMesh;
                }
            }

            internal StaticShadowSpriteBatch(object key, Texture2D texture) : base(key)
            {
                m_Texture = texture;
            }

            protected override void Build(Mesh mesh)
            {
                s_Vertices.Clear();
                s_Corners.Clear();
                s_Info.Clear();
                s_UVRects.Clear();
                s_CasterIDs.Clear();
                s_Indices.Clear();

                foreach (var caster in m_Members)
                {
                    if (caster is not ShadowSpriteCaster2D member || member == null)
                        continue;

                    if (!member.TryGetStaticBatchInfo(out bool isStanding, out Vector4 info, out Vector4 uvRect))
                        continue;

                    int baseVertex = s_Vertices.Count;
                    Vector2 idVec = CasterID(member);

                    if (isStanding)
                    {
                        Vector3 center = member.shadowCenter;
                        for (int i = 0; i < 4; i++)
                        {
                            s_Vertices.Add(center);
                            s_Info.Add(info);
                            s_UVRects.Add(uvRect);
                            s_CasterIDs.Add(idVec);
                        }

                        s_Corners.Add(new Vector3( 1f, 0f, 1f)); // v0: Bottom-Right
                        s_Corners.Add(new Vector3( 1f, 1f, 1f)); // v1: Top-Right
                        s_Corners.Add(new Vector3(-1f, 1f, 1f)); // v2: Top-Left
                        s_Corners.Add(new Vector3(-1f, 0f, 1f)); // v3: Bottom-Left
                    }
                    else
                    {
                        // Flat sprite caster: bake its 4 world-space quad corners directly into the batch
                        member.GetFlatWorldQuad(out Vector3 w0, out Vector3 w1, out Vector3 w2, out Vector3 w3);
                        Vector3 center = member.shadowCenter;
                        Vector4 flatInfo = new Vector4(center.x, center.y, center.z, 1f); // w = 1.0 marks batched Flat

                        s_Vertices.Add(w0);
                        s_Vertices.Add(w1);
                        s_Vertices.Add(w2);
                        s_Vertices.Add(w3);

                        s_Corners.Add(new Vector3(0f, 0f, 0f)); // Bottom-Left
                        s_Corners.Add(new Vector3(0f, 1f, 0f)); // Top-Left
                        s_Corners.Add(new Vector3(1f, 1f, 0f)); // Top-Right
                        s_Corners.Add(new Vector3(1f, 0f, 0f)); // Bottom-Right

                        for (int i = 0; i < 4; i++)
                        {
                            s_Info.Add(flatInfo);
                            s_UVRects.Add(uvRect);
                            s_CasterIDs.Add(idVec);
                        }
                    }

                    // Two triangles per quad
                    s_Indices.Add(baseVertex + 0);
                    s_Indices.Add(baseVertex + 1);
                    s_Indices.Add(baseVertex + 3);

                    s_Indices.Add(baseVertex + 1);
                    s_Indices.Add(baseVertex + 2);
                    s_Indices.Add(baseVertex + 3);
                }

                mesh.Clear();
                mesh.indexFormat = s_Vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                mesh.SetVertices(s_Vertices);
                mesh.SetUVs(0, s_Corners);
                mesh.SetUVs(1, s_Info);
                mesh.SetUVs(2, s_UVRects);
                mesh.SetUVs(3, s_CasterIDs);
                mesh.SetTriangles(s_Indices, 0, false);
            }

            protected override void DrawMesh(CommandBuffer cmdBuffer, Material material, Mesh mesh)
            {
                if (m_Texture == null || mesh.vertexCount == 0)
                    return;

                cmdBuffer.SetGlobalTexture(k_ShadowTextureID, m_Texture);
                base.DrawMesh(cmdBuffer, material, mesh);
            }
        }
    }
}
