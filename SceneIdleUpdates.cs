using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

internal static class SceneIdleUpdates
{
    // Also rerun the guarded cleanup for Unity destruction or third-party field writes
    // that have no managed notification. Never extend this deadline on a skipped tick.
    private const float AuditInterval = 0.25f;
    private static bool _enabled, _settled, _checking;
    private static uint _revision;
    private static float _auditAt, _zoneSize;
    private static ZNetScene? _scene;
    private static ZDOMan? _manager;
    private static ZoneSystem? _zones;
    private static Vector2s _center;
    private static SimulationDistance _distance;
    private static int _registryVersion;
    private static AccessTools.FieldRef<Dictionary<ZDO, ZNetView>, int> _version = null!;
    private static PatchInfo[] _plain = Array.Empty<PatchInfo>();
    private static (PatchInfo Info, Patch Hook)[] _wakeHooks = Array.Empty<(PatchInfo, Patch)>();
    private static PatchInfo _driver = null!, _remove = null!;
    private static Patch _before = null!, _after = null!, _cleanup = null!;

    internal static void Install(Harmony harmony)
    {
        // A headless server has no local player whose settled scene can be reused.
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
        MethodInfo Method(Type type, string name, params Type[] args) =>
            AccessTools.DeclaredMethod(type, name, args) ?? throw new MissingMethodException(type.FullName, name);
        var scene = typeof(ZNetScene);
        var manager = typeof(ZDOMan);
        var list = typeof(List<ZDO>);
        var step = Method(scene, "CreateDestroyObjects");
        _driver = PatchManager.ToPatchInfo(step);
        _remove = PatchManager.ToPatchInfo(Method(scene, "RemoveObjects", list, list));
        _plain = new[]
        {
            Method(manager, "FindSectorObjects", typeof(Vector2s), typeof(SimulationDistance), list, list),
            Method(manager, "FindObjects", typeof(Vector2s), list, typeof(HashSet<ZoneSystem.SectorIndex>)),
            Method(manager, "FindDistantObjects", typeof(Vector2s), list, typeof(HashSet<ZoneSystem.SectorIndex>)),
            Method(scene, "CreateObjects", list, list), Method(scene, "CreateObjectsSorted", list, typeof(int), typeof(int).MakeByRefType()),
            Method(scene, "CreateDistantObjects", list, typeof(int), typeof(int).MakeByRefType()),
            Method(scene, "CreateObject", typeof(ZDO)), Method(scene, "InLoadingScreen"),
            Method(typeof(ZoneSystem), "IsActiveAreaLoaded"),
            Method(typeof(ZoneSystem), "ZonesWithinRadius", typeof(Vector2s), typeof(Vector2s), typeof(int), typeof(bool)),
            Method(typeof(ZoneSystem), "GetZone", typeof(Vector3)), Method(typeof(ZNet), "GetReferencePosition"),
            Method(typeof(ZNet), "GetSyncedSimulationDistance"), Method(typeof(Player), "IsTeleporting")
        }.Select(m => PatchManager.ToPatchInfo(m)).ToArray();
        var guard = AccessTools.DeclaredMethod(typeof(ZNetSceneRemoveObjectsPatch), nameof(ZNetSceneRemoveObjectsPatch.Prefix));
        if (Count(_driver) != 0 || Count(_remove) != 1 || _remove.prefixes.Length != 1 ||
            _remove.prefixes[0].PatchMethod != guard || _plain.Any(p => Count(p) != 0))
        {
            LiquidStuckFixPlugin.Log.LogInfo("Settled scene updates deferred to existing scene hooks.");
            return;
        }
        _cleanup = _remove.prefixes[0];
        var dict = typeof(Dictionary<ZDO, ZNetView>);
        var field = AccessTools.DeclaredField(dict, "_version") ?? AccessTools.DeclaredField(dict, "version");
        if (field?.FieldType != typeof(int)) throw new MissingFieldException(dict.FullName, "version");
        _version = AccessTools.FieldRefAccess<Dictionary<ZDO, ZNetView>, int>(field);

        var index = typeof(ZoneSystem.SectorIndex);
        // Use the high-level reset/network paths as well as flag setters. A Mono caller
        // may already have inlined a trivial setter before this plugin starts.
        var changes = new[]
        {
            Method(manager, "AddToSector", typeof(ZDO), index), Method(manager, "InitialAddToSector", typeof(ZDO), index),
            Method(manager, "RemoveFromSector", typeof(ZDO), index), Method(manager, "ResetSectorArray"),
            Method(typeof(ZDO), "set_Created", typeof(bool)), Method(typeof(ZDO), "set_Distant", typeof(bool)),
            Method(typeof(ZDO), "SetDistant", typeof(bool)), Method(typeof(ZDO), "Deserialize", typeof(ZPackage)),
            Method(typeof(ZNetView), "ResetZDO"), Method(typeof(ZNetView), "OnDestroy", Type.EmptyTypes)
        };
        try
        {
            var dirty = new HarmonyMethod(typeof(SceneIdleUpdates), nameof(Invalidate));
            foreach (var mutation in changes) harmony.Patch(mutation, prefix: dirty);
            _wakeHooks = changes.Select(m =>
            {
                var info = PatchManager.ToPatchInfo(m);
                return (info, info.prefixes.Single(p => p.owner == harmony.Id));
            }).ToArray();
            var forget = new HarmonyMethod(typeof(SceneIdleUpdates), nameof(Forget));
            harmony.Patch(Method(scene, "Shutdown"), prefix: forget);
            harmony.Patch(Method(scene, "OnDestroy"), prefix: forget);
            harmony.Patch(step, prefix: new HarmonyMethod(typeof(SceneIdleUpdates), nameof(Before)) { priority = Priority.Last },
                finalizer: new HarmonyMethod(typeof(SceneIdleUpdates), nameof(Finish)) { priority = Priority.Last });
            _before = _driver.prefixes.Single(p => p.owner == harmony.Id);
            _after = _driver.finalizers.Single(p => p.owner == harmony.Id);
            _enabled = true;
            LiquidStuckFixPlugin.Log.LogInfo("Installed settled scene creation and cleanup skip.");
        }
        catch
        {
            Stop();
            harmony.UnpatchSelf();
            throw;
        }
    }

    private static int Count(PatchInfo p) => p.prefixes.Length + p.postfixes.Length +
        p.transpilers.Length + p.finalizers.Length + p.ilmanipulators.Length;

    private static bool CanOwnStep()
    {
        if (Count(_driver) != 2 || _driver.prefixes.Length != 1 || _driver.finalizers.Length != 1 ||
            !ReferenceEquals(_driver.prefixes[0], _before) || !ReferenceEquals(_driver.finalizers[0], _after) ||
            Count(_remove) != 1 || _remove.prefixes.Length != 1 || !ReferenceEquals(_remove.prefixes[0], _cleanup)) return false;
        foreach (var info in _plain) if (Count(info) != 0) return false;
        // Losing even one wake notification invalidates the proof. Other observers of
        // those mutations can coexist; their prefixes do not replace our notification.
        foreach (var wake in _wakeHooks) if (Array.IndexOf(wake.Info.prefixes, wake.Hook) < 0) return false;
        return true;
    }

    private static void Invalidate()
    {
        _settled = false;
        unchecked { _revision++; }
    }

    private static void Forget()
    {
        Invalidate();
        _scene = null;
        _manager = null;
        _zones = null;
    }

    internal static void Stop()
    {
        _enabled = false;
        _checking = false;
        Forget();
        _plain = Array.Empty<PatchInfo>();
        _wakeHooks = Array.Empty<(PatchInfo, Patch)>();
    }

    private static bool Before(ZNetScene __instance, Dictionary<ZDO, ZNetView> ___m_instances, bool __runOriginal,
        out (bool Check, uint Revision, uint Pass) __state)
    {
        __state = default;
        var net = ZNet.instance;
        var zones = ZoneSystem.instance;
        var player = Player.m_localPlayer;
        var manager = ZDOMan.instance;
        if (!_enabled || _checking || !__runOriginal || !ReferenceEquals(__instance, ZNetScene.instance) ||
            !net || !zones || manager == null || !player || player.IsTeleporting() || !CanOwnStep())
        {
            Invalidate();
            return true;
        }
        var center = ZoneSystem.GetZone(net.GetReferencePosition());
        var distance = net.GetSyncedSimulationDistance();
        float size = zones.m_zoneSize;
        int version = _version(___m_instances);
        if (_settled && ReferenceEquals(_scene, __instance) && ReferenceEquals(_manager, manager) &&
            ReferenceEquals(_zones, zones) && _center == center && _distance.Equals(distance) &&
            _zoneSize == size && _registryVersion == version && Time.realtimeSinceStartup < _auditAt)
            return false;

        Invalidate(); // Reentry, an exception, or an incomplete sweep cannot certify an earlier pass.
        _scene = __instance;
        _manager = manager;
        _zones = zones;
        _center = center;
        _distance = distance;
        _zoneSize = size;
        _registryVersion = version;
        _checking = true;
        __state = (true, _revision, ZNetSceneRemoveObjectsPatch.CleanPasses);
        return true;
    }

    private static Exception? Finish(Exception? __exception, (bool Check, uint Revision, uint Pass) __state,
        Dictionary<ZDO, ZNetView> ___m_instances, List<ZDO> ___m_tempCurrentObjects, List<ZDO> ___m_tempCurrentDistantObjects)
    {
        if (!__state.Check) return __exception;
        _checking = false;
        if (__exception != null || _revision != __state.Revision ||
            ZNetSceneRemoveObjectsPatch.CleanPasses != unchecked(__state.Pass + 1) ||
            _registryVersion != _version(___m_instances)) return __exception;
        // A budget-limited creation, unknown prefab or delayed owner destruction must
        // get the next ordinary processing opportunity. Never retain these shared lists.
        foreach (var zdo in ___m_tempCurrentObjects) if (zdo == null || !zdo.Created) return null;
        foreach (var zdo in ___m_tempCurrentDistantObjects) if (zdo == null || !zdo.Created) return null;
        if (!_zones || !_zones!.IsActiveAreaLoaded()) return null;
        _auditAt = Time.realtimeSinceStartup + AuditInterval;
        _settled = true;
        return null;
    }
}
