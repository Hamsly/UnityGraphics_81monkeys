using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityEngine.Rendering.Universal
{
    internal class ShadowCasterGroup2DManager
    {
        private static List<ShadowCasterGroup2D> shadowCasterGroups = new List<ShadowCasterGroup2D>();
        public static List<ShadowCaster2D> ShadowCastersCulled = new List<ShadowCaster2D>();

        private static List<ShadowCaster2D> dynamicShadows = new List<ShadowCaster2D>();
        private static List<ShadowCaster2D> staticShadows = new List<ShadowCaster2D>();
        private static List<ShadowCaster2D> persistentShadows = new List<ShadowCaster2D>();

        //private static bool hasDoneInit = false;

        // The previous fork subscribed in an instance constructor that was never invoked, so static casters
        // that started before the ShadowRealm2D was initialized never reached the static quadtree.
        static ShadowCasterGroup2DManager()
        {
            ShadowRealm2D.OnInit += OnShadowWorldInit;
        }

        public ShadowCasterGroup2DManager()
        {
        }

        public static void UnregisterStaticShadow(ShadowCaster2D shadowCaster)
        {
            staticShadows.Remove(shadowCaster);
        }

        public static void AddShadowCasterGroupToList(ShadowCasterGroup2D shadowCaster, List<ShadowCasterGroup2D> list)
        {
            var positionToInsert = 0;
            for (positionToInsert = 0; positionToInsert < list.Count; positionToInsert++)
            {
                if (shadowCaster.GetShadowGroup() == list[positionToInsert].GetShadowGroup())
                    break;
            }

            list.Insert(positionToInsert, shadowCaster);
        }

        public static void RemoveShadowCasterGroupFromList(ShadowCasterGroup2D shadowCaster, List<ShadowCasterGroup2D> list)
        {
            list.Remove(shadowCaster);
        }

        private void OnSceneUnloaded(Scene scene)
        {
            ClearAllStaticShadowReferences();
        }

        private static void OnShadowWorldInit()
        {
            foreach (var caster in staticShadows)
            {
                ShadowRealm2D.Instance.RegisterStaticShadow(caster);
            }
        }

        // Anterra fork: one GetComponentsInParent call instead of a TryGetComponent per ancestor. Casters run this every
        // 16 frames and sit under deep hierarchies, so it was most of their update cost. Same result: the topmost
        // CompositeShadowCaster2D above the caster.
        static readonly List<CompositeShadowCaster2D> s_CompositeBuffer = new List<CompositeShadowCaster2D>();

        static CompositeShadowCaster2D FindTopMostCompositeShadowCaster(ShadowCaster2D shadowMeshCaster)
        {
            var parent = shadowMeshCaster.transform.parent;
            if (parent == null)
                return null;

            // Ordered from the parent up to the root. The caster is active, so all of its ancestors are.
            parent.GetComponentsInParent(false, s_CompositeBuffer);
            var count = s_CompositeBuffer.Count;
            if (count == 0)
                return null;

            var retGroup = s_CompositeBuffer[count - 1];
            s_CompositeBuffer.Clear();
            return retGroup;
        }

        public static bool AddToShadowCasterGroup(ShadowCaster2D shadowCaster2D, ref ShadowCasterGroup2D shadowCasterGroup)
        {
            var newShadowCasterGroup = FindTopMostCompositeShadowCaster(shadowCaster2D) as ShadowCasterGroup2D;

            if (newShadowCasterGroup == null)
                newShadowCasterGroup = shadowCaster2D.GetComponent<ShadowCaster2D>();

            if (newShadowCasterGroup == null || shadowCasterGroup == newShadowCasterGroup) return false;

            newShadowCasterGroup.RegisterShadowCaster2D(shadowCaster2D);
            shadowCasterGroup = newShadowCasterGroup;
            return true;

        }

        public static void RegisterStaticShadow(ShadowCaster2D shadowCaster)
        {
            if (!staticShadows.Contains(shadowCaster))
            {
                staticShadows.Add(shadowCaster);
            }

            if (ShadowRealm2D.Instance is { HasDoneInit: true })
            {
                ShadowRealm2D.Instance.RegisterStaticShadow(shadowCaster);
            }
        }

        public static void RegisterDynamicShadow(ShadowCaster2D shadowCaster)
        {
            if (!dynamicShadows.Contains(shadowCaster))
            {
                dynamicShadows.Add(shadowCaster);
            }
        }

        public static void RegisterPersistentShadow(ShadowCaster2D shadowCaster)
        {
            if (!persistentShadows.Contains(shadowCaster))
            {
                persistentShadows.Add(shadowCaster);
            }
        }

        public static void UnregisterDynamicShadow(ShadowCaster2D shadowCaster)
        {
            dynamicShadows.Remove(shadowCaster);
        }

        public static void UnregisterPersistentShadow(ShadowCaster2D shadowCaster)
        {
            persistentShadows.Remove(shadowCaster);

        }

        public static List<ShadowCaster2D> GetDynamicShadows()
        {
            return dynamicShadows;
        }

        public static void ClearAllStaticShadowReferences()
        {
            staticShadows?.Clear();
        }

        // Per-frame caches derived from ShadowCastersCulled. Cleared whenever the culled set is rebuilt.
        private static readonly Dictionary<int, bool> s_LayerHasShadows = new Dictionary<int, bool>();
        private static readonly Dictionary<int, ulong> s_LayerSignature = new Dictionary<int, ulong>();

        /// <summary>
        /// True if any culled shadow caster applies to the sorting layer with the given id.
        /// </summary>
        internal static bool HasShadowCastersForLayer(int layerId)
        {
            if (s_LayerHasShadows.TryGetValue(layerId, out var result))
                return result;

            result = false;
            for (var i = 0; i < ShadowCastersCulled.Count; i++)
            {
                var caster = ShadowCastersCulled[i];
                if (caster != null && caster.CastsShadows && caster.IsShadowedLayer(layerId))
                {
                    result = true;
                    break;
                }
            }

            s_LayerHasShadows[layerId] = result;
            return result;
        }

        /// <summary>
        /// Order independent hash of the set of culled shadow casters that apply to a sorting layer.
        /// Two layers with the same signature can share a light batch.
        /// </summary>
        internal static ulong GetShadowSignatureForLayer(int layerId)
        {
            if (s_LayerSignature.TryGetValue(layerId, out var signature))
                return signature;

            signature = 0;
            for (var i = 0; i < ShadowCastersCulled.Count; i++)
            {
                var caster = ShadowCastersCulled[i];
                if (caster != null && caster.IsShadowedLayer(layerId))
                {
                    // Scramble the id so that XOR of ids doesn't cancel structure.
                    ulong x = EntityId.ToULong(caster.GetEntityId()) + 0x9E3779B97F4A7C15UL;
                    x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
                    x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
                    signature ^= x ^ (x >> 31);
                }
            }

            s_LayerSignature[layerId] = signature;
            return signature;
        }

        public static void OptimizeShadows(Rect cameraBounds)
        {
            s_LayerHasShadows.Clear();
            s_LayerSignature.Clear();

            ShadowCastersCulled.Clear();
            ShadowCastersCulled.AddRange(persistentShadows);

            if (ShadowRealm2D.Instance != null)
            {
                ShadowRealm2D.Instance.GetShadowCasters(ref ShadowCastersCulled,cameraBounds);
            }
        }

        public static void RemoveFromShadowCasterGroup(ShadowCaster2D shadowMeshCaster, ShadowCasterGroup2D shadowCasterGroup)
        {
            if (shadowCasterGroup != null)
                shadowCasterGroup.UnregisterShadowCaster2D(shadowMeshCaster);
        }

        public static void AddGroup(ShadowCasterGroup2D group)
        {
            if (group == null)
                return;

            AddShadowCasterGroupToList(group, shadowCasterGroups);
        }

        public static void RemoveGroup(ShadowCasterGroup2D group)
        {
            if (group != null && shadowCasterGroups != null)
                RemoveShadowCasterGroupFromList(group, shadowCasterGroups);
        }

    }
}
