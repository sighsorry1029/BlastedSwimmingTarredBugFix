using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

internal static class ZNetSceneRemoveObjectsPatch
{
    private sealed class ZdoReferenceComparer : IEqualityComparer<ZDO>
    {
        public bool Equals(ZDO? x, ZDO? y) => ReferenceEquals(x, y);
        public int GetHashCode(ZDO obj) => RuntimeHelpers.GetHashCode(obj);
    }

    private static readonly HashSet<ZDO> Keep = new(new ZdoReferenceComparer());
    private static readonly List<SceneObjectLifecycle.Entry> Candidates = new();
    private static ZNetScene? _scene;
    private static bool _running;
    internal static uint CleanPasses { get; private set; }

    internal static bool Prefix(ZNetScene __instance, List<ZDO> currentNearObjects,
        List<ZDO> currentDistantObjects, Dictionary<ZDO, ZNetView> ___m_instances, bool __runOriginal)
    {
        if (!__runOriginal)
            return true;
        if (_running)
            return false;

        _running = true;
        bool cleanupStarted = false;
        try
        {
            _scene = __instance;
            AddCurrent(currentNearObjects);
            AddCurrent(currentDistantObjects);
            foreach (KeyValuePair<ZDO, ZNetView> pair in ___m_instances)
            {
                if (!pair.Value || !ReferenceEquals(pair.Value.GetZDO(), pair.Key) || !Keep.Contains(pair.Key))
                    Candidates.Add(new SceneObjectLifecycle.Entry(pair.Key, pair.Value));
            }

            // Process every captured candidate in this pass, retaining the lifecycle
            // validation and per-entry failure recovery without a frame/count budget.
            foreach (SceneObjectLifecycle.Entry candidate in Candidates)
            {
                cleanupStarted = true;
                try
                {
                    // Captured UID, registration and view are checked immediately before mutation.
                    if (!SceneObjectLifecycle.TryCleanup(___m_instances, candidate, destroyView: true))
                        SceneObjectLifecycle.Warn("Scene cleanup skipped a changed or unregistered ZDO; no ZDO flags were changed.");
                }
                catch (Exception ex)
                {
                    SceneObjectLifecycle.Warn($"Scene cleanup deferred one failed entry: {ex.Message}");
                }
            }
            // Only this guard can certify that every registered view is live, matched its
            // ZDO and belongs to the current set, with no missing or deferred entries.
            if (Candidates.Count == 0 && Keep.Count == ___m_instances.Count)
                unchecked { CleanPasses++; }
            return false;
        }
        catch (Exception ex)
        {
            SceneObjectLifecycle.Warn($"Scene cleanup failed {(cleanupStarted ? "after starting; remaining entries are retained" : "before mutation; using vanilla")}: {ex.Message}");
            return !cleanupStarted;
        }
        finally
        {
            Keep.Clear();
            Candidates.Clear();
            _running = false;
        }
    }

    private static void AddCurrent(List<ZDO> objects)
    {
        for (int i = 0; i < objects.Count; ++i)
            if (objects[i] != null)
                Keep.Add(objects[i]);
    }

    internal static void ResetState()
    {
        Keep.Clear();
        Candidates.Clear();
        _scene = null;
        _running = false;
    }

    internal static void ForgetScene(ZNetScene scene)
    {
        if (ReferenceEquals(_scene, scene))
            ResetState();
    }
}
