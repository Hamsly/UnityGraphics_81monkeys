using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Profiling;
using UnityEngine.Jobs;
using UnityEngine.LowLevel;
// Inside UnityEngine.*, plain "PlayerLoop" binds to the UnityEngine.PlayerLoop namespace.
using LowLevelPlayerLoop = UnityEngine.LowLevel.PlayerLoop;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Anterra fork: runs the per frame work of every enabled ShadowCaster2D from two player loop systems, instead of
    /// an Update and a LateUpdate message per caster. Large scenes have hundreds of casters, and most of them have
    /// nothing to do in a given frame, so the per message overhead was most of their cost. Caster positions are read
    /// by one job instead of one main thread call per caster.
    /// </summary>
    internal static class ShadowCaster2DUpdater
    {
        // Identify the systems in the player loop.
        struct ShadowCaster2DUpdate { }
        struct ShadowCaster2DLateUpdate { }

        // s_Transforms[i] is s_Casters[i].transform. Both are kept in step by swap back removal.
        static readonly List<ShadowCaster2D> s_Casters = new List<ShadowCaster2D>();
        static TransformAccessArray s_Transforms;
        static NativeArray<Vector2> s_Positions;

        // Changes whenever s_Casters does, so a loop can tell that its indices went stale.
        static int s_Version;

        static readonly ProfilerMarker s_UpdateMarker = new ProfilerMarker("ShadowCaster2D.Update");
        static readonly ProfilerMarker s_LateUpdateMarker = new ProfilerMarker("ShadowCaster2D.LateUpdate");

        [BurstCompile]
        struct ReadPositionsJob : IJobParallelForTransform
        {
            [WriteOnly] public NativeArray<Vector2> positions;

            public void Execute(int index, TransformAccess transform)
            {
                var p = transform.position;
                positions[index] = new Vector2(p.x, p.y);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Initialize()
        {
            // Also runs at the start of every Play Mode session that skips the domain reload.
            Dispose();
            Application.quitting -= Dispose;
            Application.quitting += Dispose;

            var loop = LowLevelPlayerLoop.GetCurrentPlayerLoop();
            var changed = Insert(ref loop, typeof(UnityEngine.PlayerLoop.Update), typeof(UnityEngine.PlayerLoop.Update.ScriptRunBehaviourUpdate), typeof(ShadowCaster2DUpdate), UpdateCasters);
            changed |= Insert(ref loop, typeof(UnityEngine.PlayerLoop.PreLateUpdate), typeof(UnityEngine.PlayerLoop.PreLateUpdate.ScriptRunBehaviourLateUpdate), typeof(ShadowCaster2DLateUpdate), LateUpdateCasters);
            if (changed)
                LowLevelPlayerLoop.SetPlayerLoop(loop);
        }

        // Exiting Play Mode calls Application.quitting before the casters are disabled.
        static void Dispose()
        {
            foreach (var caster in s_Casters)
            {
                if (caster is not null)
                    caster.m_UpdaterIndex = -1;
            }
            s_Casters.Clear();
            s_Version++;

            if (s_Transforms.isCreated)
                s_Transforms.Dispose();
            if (s_Positions.IsCreated)
                s_Positions.Dispose();
        }

        /// <summary>
        /// Adds a system to a player loop phase, right after the given system. Returns false if it is already there.
        /// </summary>
        static bool Insert(ref PlayerLoopSystem loop, Type phase, Type after, Type system, PlayerLoopSystem.UpdateFunction update)
        {
            var phases = loop.subSystemList;
            for (var i = 0; i < phases.Length; i++)
            {
                if (phases[i].type != phase)
                    continue;

                var systems = new List<PlayerLoopSystem>(phases[i].subSystemList ?? Array.Empty<PlayerLoopSystem>());
                if (systems.Exists(s => s.type == system))
                    return false;

                var index = systems.FindIndex(s => s.type == after);
                systems.Insert(index < 0 ? systems.Count : index + 1, new PlayerLoopSystem { type = system, updateDelegate = update });
                phases[i].subSystemList = systems.ToArray();
                return true;
            }

            return false;
        }

        internal static void Add(ShadowCaster2D caster)
        {
            // Casters only update in Play Mode, as they did with Update messages.
            if (caster.m_UpdaterIndex >= 0 || !Application.isPlaying)
                return;

            if (!s_Transforms.isCreated)
                s_Transforms = new TransformAccessArray(256);
            else if (s_Transforms.length == s_Transforms.capacity)
                s_Transforms.capacity *= 2;

            caster.m_UpdaterIndex = s_Casters.Count;
            s_Casters.Add(caster);
            s_Transforms.Add(caster.transform);
            s_Version++;
        }

        internal static void Remove(ShadowCaster2D caster)
        {
            var index = caster.m_UpdaterIndex;
            if (index < 0)
                return;

            caster.m_UpdaterIndex = -1;
            if (index >= s_Casters.Count || !ReferenceEquals(s_Casters[index], caster))
                return;

            // Swap with the last caster so removal is O(1), the same way TransformAccessArray removes.
            var last = s_Casters.Count - 1;
            if (index != last)
            {
                var moved = s_Casters[last];
                s_Casters[index] = moved;
                moved.m_UpdaterIndex = index;
            }
            s_Casters.RemoveAt(last);
            if (s_Transforms.isCreated)
                s_Transforms.RemoveAtSwapBack(index);
            s_Version++;
        }

        // Both loops walk backwards: a caster removed during the loop swaps in one that was already updated,
        // so no caster is skipped. Each caster is isolated like a Unity message, so one exception doesn't stop the rest.
        static void UpdateCasters()
        {
            if (s_Casters.Count == 0)
                return;

            using (s_UpdateMarker.Auto())
            {
                for (var i = s_Casters.Count - 1; i >= 0; i--)
                {
                    if (i >= s_Casters.Count)
                        continue;

                    var caster = s_Casters[i];
                    try { caster.DoUpdate(); }
                    catch (Exception e) { Debug.LogException(e, caster); }
                }
            }
        }

        static void LateUpdateCasters()
        {
            var count = s_Casters.Count;
            if (count == 0)
                return;

            using (s_LateUpdateMarker.Auto())
            {
                if (!s_Positions.IsCreated || s_Positions.Length < count)
                {
                    if (s_Positions.IsCreated)
                        s_Positions.Dispose();
                    s_Positions = new NativeArray<Vector2>(Mathf.NextPowerOfTwo(count), Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                }

                new ReadPositionsJob { positions = s_Positions }.ScheduleReadOnly(s_Transforms, 64).Complete();

                var version = s_Version;
                for (var i = count - 1; i >= 0; i--)
                {
                    if (i >= s_Casters.Count)
                        continue;

                    var caster = s_Casters[i];
                    try
                    {
                        // If a caster was added or removed during the loop the indices moved, so read the transform.
                        var position = version == s_Version ? s_Positions[i] : (Vector2)caster.transform.position;
                        caster.DoLateUpdate(position);
                    }
                    catch (Exception e) { Debug.LogException(e, caster); }
                }
            }
        }
    }
}
