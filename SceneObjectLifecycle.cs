using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BlastedSwimmingTarredBugFix;

// No queued ZDO references survive a cleanup pass. A ZDO is pooled and its hash/UID can change.
internal static class SceneObjectLifecycle
{
    private static AccessTools.FieldRef<ZNetScene, Dictionary<ZDO, ZNetView>> _instances = null!;
    private static AccessTools.FieldRef<ZNetView, ZDO> _viewZdo = null!;
    private static ZNetScene? _recoveryScene;
    private static float _nextRecovery;
    private static float _nextWarning;

    internal readonly struct Entry
    {
        internal readonly ZDO Zdo;
        internal readonly ZDOID Uid;
        internal readonly ZNetView? View;

        internal Entry(ZDO zdo, ZNetView? view)
        {
            Zdo = zdo;
            Uid = zdo.m_uid;
            View = view;
        }
    }

    internal readonly struct DestroyState
    {
        internal readonly ZNetScene? Scene;
        internal readonly ZDOMan? Manager;
        internal readonly Entry Entry;

        internal DestroyState(ZNetScene scene, ZDOMan manager, ZDO zdo, ZNetView view)
        {
            Scene = scene;
            Manager = manager;
            Entry = new Entry(zdo, view);
        }
    }

    internal static void InitializeAccessors()
    {
        _instances = AccessTools.FieldRefAccess<ZNetScene, Dictionary<ZDO, ZNetView>>("m_instances");
        _viewZdo = AccessTools.FieldRefAccess<ZNetView, ZDO>("m_zdo");
    }

    internal static void BeforeViewDestroyed(ZNetView __instance, ZDO ___m_zdo, bool ___m_ghost,
        bool __runOriginal, out DestroyState __state)
    {
        __state = default;
        if (!__runOriginal || ___m_ghost || ___m_zdo == null)
            return;

        ZNetScene scene = ZNetScene.instance;
        ZDOMan manager = ZDOMan.instance;
        if (scene && manager != null)
            __state = new DestroyState(scene, manager, ___m_zdo, __instance);
    }

    internal static void AfterViewDestroyed(bool __runOriginal, DestroyState __state)
    {
        if (!__runOriginal || !__state.Scene || !ReferenceEquals(__state.Scene, ZNetScene.instance) ||
            !ReferenceEquals(__state.Manager, ZDOMan.instance))
            return;

        try
        {
            // Original OnDestroy releases asset references. Revalidate after those callbacks.
            if (ReferenceEquals(__state.Entry.View, null) ||
                !ReferenceEquals(__state.Entry.View!.GetZDO(), __state.Entry.Zdo))
                return;
            TryCleanup(_instances(__state.Scene!), __state.Entry, destroyView: false);
        }
        catch (Exception ex)
        {
            Warn($"Early scene cleanup deferred to the regular sweep: {ex.Message}");
        }
    }

    internal static void AfterAreaReady(ZNetScene __instance, Vector3 point, bool __result, bool __runOriginal,
        List<ZDO> ___m_tempCurrentObjects, Dictionary<ZDO, ZNetView> ___m_instances)
    {
        if (__result || !__runOriginal || !ZoneSystem.instance ||
            !ZoneSystem.instance.IsZoneLoaded(ZoneSystem.GetZone(point)))
            return;

        if (!ReferenceEquals(_recoveryScene, __instance))
        {
            _recoveryScene = __instance;
            _nextRecovery = 0f;
        }

        float now = Time.realtimeSinceStartup;
        if (now < _nextRecovery)
            return;
        _nextRecovery = now + 1f;

        // This is the original method's list, including SkadiNet's layer filtering.
        // A missing entry with Created=true can be a legitimate pending network destruction.
        // Only repair an actual dead mapping; never force readiness or requery all sectors.
        for (int i = 0; i < ___m_tempCurrentObjects.Count; ++i)
        {
            ZDO zdo = ___m_tempCurrentObjects[i];
            if (zdo == null || !zdo.Created || !___m_instances.TryGetValue(zdo, out ZNetView? view) || view)
                continue;
            try
            {
                TryCleanup(___m_instances, new Entry(zdo, view), destroyView: false);
            }
            catch (Exception ex)
            {
                Warn($"Loading cleanup deferred for one scene entry: {ex.Message}");
            }
        }
    }

    internal static bool TryCleanup(Dictionary<ZDO, ZNetView> instances, Entry entry, bool destroyView)
    {
        ZDO zdo = entry.Zdo;
        ZDOMan manager = ZDOMan.instance;
        if (zdo.m_uid != entry.Uid || manager == null || !ReferenceEquals(manager.GetZDO(entry.Uid), zdo))
            return false;
        if (!instances.TryGetValue(zdo, out ZNetView? current) || !ReferenceEquals(current, entry.View))
            return false;

        ZNetView? view = entry.View;
        ZDO? attached = ReferenceEquals(view, null) ? null : view!.GetZDO();
        bool ownsView = ReferenceEquals(attached, zdo);
        // A stale key may point to another ZDO's view. Remove only the stale registration.
        GameObject? gameObject = destroyView && view && (attached == null || ownsView) ? view!.gameObject : null;
        bool destroyZdo = !zdo.Persistent && zdo.IsOwner();
        if (destroyZdo)
            manager.DestroyZDO(zdo);

        // Unity schedules Destroy for the end of the frame. Request it before dropping the
        // registration so a failed request still leaves an entry the next pass can retry.
        if (gameObject)
            Object.Destroy(gameObject!);

        if (ownsView)
            _viewZdo(view!) = null!;

        // DestroyZDO queues an RPC. Keep Created true until HandleDestroyedZDO consumes it,
        // otherwise CreateObjects could recreate this object before the RPC is delivered.
        zdo.Created = destroyZdo;
        instances.Remove(zdo);
        return true;
    }

    internal static void Warn(string message)
    {
        float now = Time.realtimeSinceStartup;
        if (now < _nextWarning)
            return;
        _nextWarning = now + 10f;
        LiquidStuckFixPlugin.Log.LogWarning(message);
    }

    internal static void ResetState()
    {
        _recoveryScene = null;
        _nextRecovery = 0f;
        _nextWarning = 0f;
    }

    internal static void AfterSceneDestroyed(ZNetScene __instance)
    {
        if (ReferenceEquals(_recoveryScene, __instance))
            ResetState();
        ZNetSceneRemoveObjectsPatch.ForgetScene(__instance);
    }
}
