using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

internal static class Program
{
    [DllImport("mono-2.0-sgen.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int OffsetCall();
    private static readonly OffsetCall Offset = () => 0;
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static int Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("final mod DLL, original Managed directory, BepInEx core required");
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string dir in new[] { args[1], args[2], AppDomain.CurrentDomain.BaseDirectory })
            { string path = Path.Combine(dir, name); if (File.Exists(path)) return Assembly.LoadFrom(path); }
            return null;
        };
        string sandbox = Path.Combine(Path.GetTempPath(), "BlastedTerrainCleanup", Guid.NewGuid().ToString("N"));
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", F)!.Invoke(null,
            new object[] { Path.Combine(sandbox, "valheim.exe"), Path.Combine(sandbox, "BepInEx"), args[1], new[] { args[1], args[2] } });
        Type helperType = typeof(BepInEx.Paths).Assembly.GetType("BepInEx.ThreadingHelper", true)!;
        object helper = FormatterServices.GetUninitializedObject(helperType);
        helperType.GetField("_invokeLock", F)!.SetValue(helper, new object());
        helperType.GetProperty("Instance", F)!.SetValue(null, helper);
        mono_add_internal_call("UnityEngine.Object::GetOffsetOfInstanceIDInCPlusPlusObject", Marshal.GetFunctionPointerForDelegate(Offset));
        try
        {
            return (int)typeof(Program).Assembly.GetType("Checks", true)!.GetMethod("Run", F)!.Invoke(null, new object[] { args })!;
        }
        catch (Exception e) { System.Console.Error.WriteLine(e); return 1; }
        finally { helperType.GetProperty("Instance", F)!.SetValue(null, null); }
    }
}

internal static class Checks
{
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static Type Module = null!;
    private static int assertions, sequence, frame = 100, rebuilds, claims;
    private static bool throwDestroy;
    private static Action<Fixture>? afterDestroy;
    private static readonly List<IntPtr> Tokens = new();
    private static readonly Dictionary<Component, Transform> Transforms = new();
    private static readonly Dictionary<Component, GameObject> Objects = new();
    private static readonly Dictionary<Transform, Vector3> Positions = new();
    private static readonly Dictionary<GameObject, Fixture> Fixtures = new();
    private static readonly Dictionary<int, Heightmap> Heightmaps = new();
    private static readonly List<Fixture> Deleted = new();
    private static readonly List<Fixture> PendingNativeDestruction = new();
    private static readonly Exception Expected = new InvalidOperationException("fixture native destroy failure");
    private static Dictionary<ZDO, ZNetView> SceneViews = null!;
    private static Dictionary<ZDOID, ZDO> ManagerZdos = null!;
    private static List<TerrainComp> Instances => (List<TerrainComp>)AccessTools.Field(typeof(TerrainComp), "s_instances").GetValue(null);
    private static HashSet<TerrainComp> Duplicates => (HashSet<TerrainComp>)AccessTools.Field(typeof(TerrainComp), "s_duplicateInstances").GetValue(null);
    private static MethodInfo Cleanup => AccessTools.DeclaredMethod(typeof(TerrainComp), "TryCleanInvalidTCs");
    private static MethodInfo Load => AccessTools.DeclaredMethod(typeof(TerrainComp), "Load");
    private static object? Call(string name, params object?[] args) => Module.GetMethod(name, F)!.Invoke(null, args);
    private static void Check(bool value, string message) { assertions++; if (!value) throw new Exception(message); }
    private static void Set(object target, string name, object? value) => AccessTools.Field(target.GetType(), name).SetValue(target, value);
    private static T Get<T>(object target, string name) => (T)AccessTools.Field(target.GetType(), name).GetValue(target);
    private static T Raw<T>() where T : class => (T)FormatterServices.GetUninitializedObject(typeof(T));
    private static T Alive<T>() where T : UnityEngine.Object
    {
        T value = Raw<T>(); IntPtr token = Marshal.AllocHGlobal(4); Marshal.WriteInt32(token, ++sequence);
        Tokens.Add(token); Set(value, "m_CachedPtr", token); return value;
    }
    private sealed class Fixture
    {
        internal TerrainComp Comp = null!;
        internal ZNetView View = null!;
        internal ZDO Zdo = null!;
        internal Heightmap Hmap = null!;
        internal GameObject Object = null!;
    }

    internal static int Run(string[] args)
    {
        Assembly built = Assembly.LoadFrom(args[0]);
        Module = built.GetType("BlastedSwimmingTarredBugFix.TerrainCompilerCleanup", true)!;
        built.GetType("BlastedSwimmingTarredBugFix.LiquidStuckFixPlugin", true)!
            .GetProperty("Log", F)!.SetValue(null, BepInEx.Logging.Logger.CreateLogSource("TerrainCleanupTests"));
        var native = new Harmony("blasted.tests.terraincleanup.native");
        var ours = new Harmony("blasted.tests.terraincleanup.production");
        try
        {
            // No access levels are modified. These substitutes implement only
            // engine-owned transforms/clock and destruction, not the cleanup policy.
            Patch(native, AccessTools.PropertyGetter(typeof(Component), "transform"), nameof(TransformOf));
            Patch(native, AccessTools.PropertyGetter(typeof(Component), "gameObject"), nameof(ObjectOf));
            Patch(native, AccessTools.PropertyGetter(typeof(Transform), "position"), nameof(PositionOf));
            Patch(native, AccessTools.PropertyGetter(typeof(Time), "frameCount"), nameof(Frame));
            Patch(native, AccessTools.PropertyGetter(typeof(Application), "persistentDataPath"), nameof(PersistentDataPath));
            Patch(native, AccessTools.DeclaredMethod(typeof(ZNetScene), "Destroy", new[] { typeof(GameObject) }), nameof(Destroy));
            Patch(native, AccessTools.DeclaredMethod(typeof(Heightmap), "Regenerate"), nameof(Regenerate));
            Patch(native, AccessTools.DeclaredMethod(typeof(ZNetView), "ClaimOwnership"), nameof(Claim));
            foreach (string name in new[] { "Log", "LogWarning", "LogError" })
                Patch(native, AccessTools.DeclaredMethod(typeof(ZLog), name, new[] { typeof(object) }), nameof(Log));

            Call("Install", ours);
            Check(Harmony.GetPatchInfo(Cleanup).Prefixes.Any(p => p.owner == ours.Id), "cleanup prefix installed on original private target");
            Check(Harmony.GetPatchInfo(Load).Prefixes.Any(p => p.owner == ours.Id) &&
                Harmony.GetPatchInfo(Load).Postfixes.Any(p => p.owner == ours.Id), "actual load receipt hooks installed");
            int hookCount = ours.GetPatchedMethods().Count(); Call("Install", ours);
            Check(ours.GetPatchedMethods().Count() == hookCount, "automatic install is idempotent");
            Check(Cleanup.IsPrivate && AccessTools.Field(typeof(TerrainComp), "m_operations").IsPrivate,
                "test uses original access restrictions");

            EmptyCases(); MultiZoneCases(); TieCases(); LoadCases(); IdentityCases(); OwnershipCases();
            RevalidationCases(); RebuildCases(); LifecycleCases(ours, native);
            System.Console.WriteLine($"PASS: {assertions} final merged terrain cleanup checks; original game {typeof(TerrainComp).Assembly.ManifestModule.ModuleVersionId}. Native Unity terrain/network execution was substituted.");
            return 0;
        }
        finally
        {
            throwDestroy = false; afterDestroy = null;
            Call("Stop"); ours.UnpatchSelf(); native.UnpatchSelf();
            Instances.Clear(); Duplicates.Clear();
            AccessTools.Field(typeof(ZNetScene), "s_instance").SetValue(null, null);
            AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, null);
            AccessTools.Field(typeof(ZNet), "m_instance").SetValue(null, null);
            foreach (IntPtr token in Tokens) Marshal.FreeHGlobal(token);
        }
    }

    private static void Patch(Harmony h, MethodInfo target, string prefix) => h.Patch(target, prefix: new HarmonyMethod(typeof(Checks), prefix));
    private static bool TransformOf(Component __instance, ref Transform __result) { __result = Transforms[__instance]; return false; }
    private static bool ObjectOf(Component __instance, ref GameObject __result) { __result = Objects[__instance]; return false; }
    private static bool PositionOf(Transform __instance, ref Vector3 __result) { __result = Positions[__instance]; return false; }
    private static bool Frame(ref int __result) { __result = frame; return false; }
    private static bool PersistentDataPath(ref string __result) { __result = Path.Combine(Path.GetTempPath(), "BlastedTerrainCleanup"); return false; }
    private static bool Regenerate() { rebuilds++; return false; }
    private static bool Log() => false;
    private static bool Claim(ZNetView __instance)
    {
        claims++; Owner(__instance.GetZDO(), 0x60); return false;
    }
    private static bool Destroy(ZNetScene __instance, GameObject go)
    {
        if (throwDestroy) throw Expected;
        Fixture f = Fixtures[go];
        Check(Instances.Contains(f.Comp) && SceneViews.ContainsKey(f.Zdo), "destroy starts from currently registered candidate");
        Deleted.Add(f); SceneViews.Remove(f.Zdo);
        if (f.Zdo.IsOwner()) ManagerZdos.Remove(f.Zdo.m_uid);
        f.View.ResetZDO();
        // Object.Destroy defers native OnDestroy until after the current update;
        // synchronous user callbacks below are a distinct mutation boundary.
        PendingNativeDestruction.Add(f);
        afterDestroy?.Invoke(f);
        return false;
    }

    private static void Reset()
    {
        // This is the production scene teardown hook, called before the test's
        // native scene replacement. It never simulates a game shutdown body.
        Call("SceneShutdownPrefix");
        Instances.Clear(); Duplicates.Clear(); Fixtures.Clear(); Heightmaps.Clear(); Deleted.Clear(); PendingNativeDestruction.Clear();
        Transforms.Clear(); Objects.Clear(); Positions.Clear();
        claims = rebuilds = 0; throwDestroy = false; afterDestroy = null; frame++;
        var scene = Alive<ZNetScene>(); var manager = Raw<ZDOMan>(); var net = Alive<ZNet>();
        SceneViews = new Dictionary<ZDO, ZNetView>(); ManagerZdos = new Dictionary<ZDOID, ZDO>();
        Set(scene, "m_instances", SceneViews); Set(manager, "m_objectsByID", ManagerZdos); Set(manager, "m_sessionID", 71L);
        AccessTools.Field(typeof(ZNetScene), "s_instance").SetValue(null, scene);
        AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, manager);
        AccessTools.Field(typeof(ZNet), "m_instance").SetValue(null, net);
        AccessTools.Field(typeof(ZNet), "m_isServer").SetValue(null, true);
    }
    private static void Owner(ZDO zdo, int flags)
    {
        // Keep both the original owner flags and the ZDOExtraData owner mapping
        // coherent, so GetOwner-based deletion-boundary checks are exercised.
        zdo.SetOwnerInternal(flags == 0x60 ? 71L : flags == 0x40 ? 999L : 0L);
    }
    private static void Map(Component comp, GameObject go, Vector3 position)
    {
        Transform transform = Alive<Transform>(); Transforms.Add(comp, transform); Objects.Add(comp, go); Positions.Add(transform, position);
    }
    private static Fixture New(int zone, int operations, long user = 71, uint? id = null, bool load = true)
    {
        Vector3 position = new Vector3(zone * 64f, 0f, 0f);
        if (!Heightmaps.TryGetValue(zone, out Heightmap hmap))
        {
            hmap = Alive<Heightmap>(); Map(hmap, Alive<GameObject>(), position); Heightmaps.Add(zone, hmap);
        }
        var f = new Fixture { Comp = Alive<TerrainComp>(), View = Alive<ZNetView>(), Zdo = Raw<ZDO>(), Hmap = hmap, Object = Alive<GameObject>() };
        f.Zdo.m_uid = new ZDOID(user, id ?? (uint)++sequence); Owner(f.Zdo, 0x60);
        f.Zdo.Persistent = true; f.Zdo.Created = true;
        Set(f.Zdo, "m_prefab", "_TerrainCompiler".GetStableHashCode()); Set(f.Zdo, "m_position", position);
        Set(f.View, "m_zdo", f.Zdo); Set(f.Comp, "m_nview", f.View); Set(f.Comp, "m_hmap", hmap);
        Set(f.Comp, "m_initialized", true); Set(f.Comp, "m_operations", operations); Set(f.Comp, "m_width", 1);
        Set(f.Comp, "m_pitch", 2); Set(f.Comp, "m_size", 64f);
        Set(f.Comp, "m_modifiedHeight", new bool[4]); Set(f.Comp, "m_levelDelta", new float[4]); Set(f.Comp, "m_smoothDelta", new float[4]);
        Set(f.Comp, "m_modifiedPaint", new bool[4]); Set(f.Comp, "m_paintMask", new Color[4]);
        Map(f.Comp, f.Object, position); Map(f.View, f.Object, position);
        Fixtures.Add(f.Object, f); SceneViews.Add(f.Zdo, f.View); ManagerZdos.Add(f.Zdo.m_uid, f.Zdo);
        Instances.Add(f.Comp); Duplicates.Add(f.Comp);
        if (load) { PutData(f, operations); Check((bool)Load.Invoke(f.Comp, null)!, "original terrain payload loaded"); }
        else Set(f.Comp, "m_lastDataRevision", f.Zdo.DataRevision);
        return f;
    }
    private static void PutData(Fixture f, int operations, int heightLength = 4)
    {
        var package = new ZPackage(); package.Write(1); package.Write(operations); package.Write(Vector3.zero); package.Write(0f);
        package.Write(heightLength); for (int i = 0; i < heightLength; i++) package.Write(false);
        package.Write(4); for (int i = 0; i < 4; i++) package.Write(false);
        int key = (int)typeof(ZDO).Assembly.GetType("ZDOVars", true)!.GetField("s_TCData", F)!.GetValue(null)!;
        bool persistent = f.Zdo.Persistent; f.Zdo.Persistent = false;
        f.Zdo.Set(key, Utils.Compress(package.GetArray())); f.Zdo.Persistent = persistent;
    }
    private static bool CleanupPrefix(Fixture f, bool runOriginal = true)
    {
        try { return (bool)Call("Prefix", f.Comp, runOriginal)!; }
        finally
        {
            foreach (Fixture dead in PendingNativeDestruction)
            {
                AccessTools.DeclaredMethod(typeof(TerrainComp), "OnDestroy").Invoke(dead.Comp, null);
                Set(dead.Comp, "m_CachedPtr", IntPtr.Zero); Set(dead.View, "m_CachedPtr", IntPtr.Zero); Set(dead.Object, "m_CachedPtr", IntPtr.Zero);
            }
            PendingNativeDestruction.Clear();
        }
    }
    private static bool Kept(Fixture f) => Instances.Contains(f.Comp) && SceneViews.TryGetValue(f.Zdo, out ZNetView view) && ReferenceEquals(view, f.View);

    private static void EmptyCases()
    {
        Reset(); var f = New(0, 7); Duplicates.Clear();
        Cleanup.Invoke(f.Comp, null);
        Check(Deleted.Count == 0 && Kept(f), "empty actual detour preserves compiler");
        Duplicates.Add(f.Comp);
        Check(!CleanupPrefix(f) && Deleted.Count == 0 && Kept(f), "singleton is never deleted");
        var spare = New(0, 1);
        Check(!CleanupPrefix(f, false) && Deleted.Count == 0 && Kept(spare), "earlier original skip respected");
    }
    private static void MultiZoneCases()
    {
        Reset(); var a = New(0, 100); var b = New(1, 50); var aSpare = New(0, 3); var bSpare = New(1, 2); var singleton = New(2, 0);
        Check(!CleanupPrefix(a), "successful cleanup suppresses unsafe original global deletion");
        Check(Kept(a) && Kept(b) && Kept(singleton), "one winner retained in every zone including singleton");
        Check(!Kept(aSpare) && !Kept(bSpare) && Deleted.Count == 2, "only within-zone losers destroyed");
        Check(ManagerZdos.ContainsKey(a.Zdo.m_uid) && ManagerZdos.ContainsKey(b.Zdo.m_uid), "winning terrain ZDO records survive");
        Check(rebuilds == 0 && Get<int>(a.Hmap, "m_doLateUpdate") > 0 && Get<int>(b.Hmap, "m_doLateUpdate") > 0,
            "changed zones queue work without immediate terrain regeneration");
        Check(Get<int>(singleton.Hmap, "m_doLateUpdate") == 0, "unmodified singleton needs no rebuild");
        int count = Deleted.Count; CleanupPrefix(a);
        Check(Deleted.Count == count, "repeat cleanup does not destroy retained winners");
    }
    private static void TieCases()
    {
        foreach (bool reverse in new[] { false, true })
        {
            Reset(); Fixture first, second;
            if (reverse) { second = New(0, 10, 91, 9); first = New(0, 10, 11, 90); }
            else { first = New(0, 10, 11, 90); second = New(0, 10, 91, 9); }
            CleanupPrefix(first); Check(Kept(first) && !Kept(second), "same operations uses stable public user identity, not insertion/user-key order");
        }
        Reset(); var low = New(0, 10, 71, 5); var high = New(0, 10, 71, 8);
        CleanupPrefix(high); Check(Kept(low) && !Kept(high), "same user operations tie uses lower ZDO object ID");
    }
    private static void LoadCases()
    {
        Reset(); var keeper = New(0, 100); var unloaded = New(0, 2, load: false);
        CleanupPrefix(keeper); Check(Kept(keeper) && Kept(unloaded) && Deleted.Count == 0, "unknown load state blocks destructive selection for that zone");
        PutData(unloaded, 2); Check((bool)Load.Invoke(unloaded.Comp, null)!, "late successful original load accepted");
        CleanupPrefix(keeper); Check(Kept(keeper) && !Kept(unloaded), "known late load allows next natural cleanup");

        Reset(); keeper = New(0, 100); var failed = New(0, 2);
        PutData(failed, 2, 3); Check(!(bool)Load.Invoke(failed.Comp, null)!, "original mismatched-height load fails");
        CleanupPrefix(keeper); Check(Deleted.Count == 0 && Kept(failed), "failed original load invalidates old healthy receipt");

        Reset(); keeper = New(0, 100); var fresh = New(0, 0, load: false);
        Check(!(bool)Load.Invoke(fresh.Comp, null)!, "original fresh compiler has no saved TCData");
        CleanupPrefix(keeper); Check(Kept(keeper) && !Kept(fresh), "known fresh empty compiler can lose to loaded edits");

        Reset(); keeper = New(0, 100); var changed = New(0, 2);
        PutData(changed, 200); CleanupPrefix(keeper);
        Check(Deleted.Count == 0, "unconsumed newer ZDO revision blocks deletion");
        Check((bool)Load.Invoke(changed.Comp, null)!, "original newer terrain payload loads");
        CleanupPrefix(changed); Check(Kept(changed) && !Kept(keeper), "newly loaded highest operation count is preserved");

        Reset(); keeper = New(0, 100); var saved = New(0, 2);
        uint previousRevision = saved.Zdo.DataRevision;
        Set(saved.Comp, "m_operations", 200);
        // Avoid the native server sector dirty queue only; execute the actual
        // original Save serialization and its revision update without a hook.
        saved.Zdo.Persistent = false;
        try { AccessTools.DeclaredMethod(typeof(TerrainComp), "Save", new[] { typeof(bool) }).Invoke(saved.Comp, new object[] { false }); }
        finally { saved.Zdo.Persistent = true; }
        Check(saved.Zdo.DataRevision > previousRevision && Get<uint>(saved.Comp, "m_lastDataRevision") == saved.Zdo.DataRevision,
            "original owner Save advances the consumed terrain revision");
        CleanupPrefix(saved);
        Check(Kept(saved) && !Kept(keeper), "healthy load receipt remains valid through a legitimate original owner Save");
    }
    private static void IdentityCases()
    {
        var mutations = new Dictionary<string, Action<Fixture>>
        {
            ["view detached"] = f => Set(f.View, "m_zdo", null),
            ["not initialized"] = f => Set(f.Comp, "m_initialized", false),
            ["missing heightmap"] = f => Set(f.Comp, "m_hmap", null),
            ["manager identity replaced"] = f => ManagerZdos[f.Zdo.m_uid] = Raw<ZDO>(),
            ["scene view replaced"] = f => SceneViews[f.Zdo] = Alive<ZNetView>(),
            ["position differs from ZDO"] = f => Positions[Transforms[f.Comp]] = new Vector3(8f, 0f, 0f),
            ["not current saved revision"] = f => f.Zdo.DataRevision++,
        };
        foreach (var item in mutations)
        {
            Reset(); var keeper = New(0, 100); var spare = New(0, 2); item.Value(spare);
            CleanupPrefix(keeper); Check(Deleted.Count == 0 && Instances.Contains(keeper.Comp) && Instances.Contains(spare.Comp), item.Key + " preserves ambiguous zone");
        }
    }
    private static void OwnershipCases()
    {
        Reset(); var keeper = New(0, 100); var remote = New(0, 2); Owner(remote.Zdo, 0x40);
        CleanupPrefix(keeper);
        Check(claims == 0 && ManagerZdos.ContainsKey(remote.Zdo.m_uid), "remote-owned duplicate is not stolen or globally deleted");
        Check(Kept(keeper), "remote duplicate cleanup never consumes keeper");

        Reset(); keeper = New(0, 100); var unowned = New(0, 2); Owner(unowned.Zdo, 0);
        CleanupPrefix(keeper);
        Check(claims == 1 && !ManagerZdos.ContainsKey(unowned.Zdo.m_uid) && Kept(keeper), "unowned loser claimed and removed following original ownership policy");
    }
    private static void RevalidationCases()
    {
        Reset(); var keeper = New(0, 100); var low = New(0, 1); var middle = New(0, 2);
        afterDestroy = _ => { keeper.Zdo.DataRevision++; afterDestroy = null; };
        CleanupPrefix(keeper);
        Check(Deleted.Count == 1 && Kept(keeper) && (Kept(low) || Kept(middle)), "keeper changed by destruction callback stops subsequent deletes");

        Reset(); keeper = New(0, 100); low = New(0, 1); middle = New(0, 2);
        afterDestroy = _ => { Owner(keeper.Zdo, 0x40); afterDestroy = null; };
        CleanupPrefix(keeper);
        Check(Deleted.Count == 1 && Kept(keeper) && (Kept(low) || Kept(middle)), "keeper ownership change stops subsequent deletes");

        Reset(); keeper = New(0, 100); low = New(0, 1); middle = New(0, 2); Fixture? incoming = null;
        afterDestroy = _ => { afterDestroy = null; incoming = New(0, 200); };
        CleanupPrefix(keeper);
        Check(Deleted.Count == 1 && Kept(keeper) && incoming != null && Kept(incoming) && Duplicates.Contains(keeper.Comp),
            "new duplicate from destruction callback cancels the snapshot and keeps winner pending");

        Reset(); keeper = New(0, 100); low = New(0, 1); middle = New(0, 2);
        afterDestroy = dead => { afterDestroy = null; AccessTools.DeclaredMethod(typeof(TerrainComp), "OnDestroy").Invoke(dead.Comp, null); };
        CleanupPrefix(keeper);
        Check(Deleted.Count == 1 && Kept(keeper) && Duplicates.Contains(keeper.Comp),
            "synchronous registry mutation is conservatively deferred until the next natural call");

        Reset(); keeper = New(0, 100); low = New(0, 1); middle = New(0, 2);
        afterDestroy = _ => { AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, Raw<ZDOMan>()); afterDestroy = null; };
        CleanupPrefix(keeper);
        Check(Deleted.Count == 1 && Instances.Contains(keeper.Comp), "world manager replacement aborts remaining writes");

        Reset(); keeper = New(0, 100); low = New(0, 1); throwDestroy = true;
        Check(!CleanupPrefix(keeper), "destruction exception never falls back to unsafe global cleanup");
        Check(Deleted.Count == 0 && Kept(keeper) && Kept(low), "failed deletion preserves live records");
        throwDestroy = false; CleanupPrefix(keeper);
        Check(Deleted.Count == 1 && Kept(keeper), "reentrancy guard is released after exception");
    }
    private static void RebuildCases()
    {
        foreach (int mode in new[] { 0, 1, 2 })
        {
            Reset(); var f = New(0, 1);
            Set(f.Hmap, "m_doLateUpdate", mode);
            FieldInfo request = AccessTools.Field(typeof(Heightmap), "m_regenRequest");
            request.SetValue(f.Hmap, Enum.Parse(request.FieldType, "PaintOnly"));
            Set(f.Hmap, "m_lastRebuildRequestFrame", frame);
            Call("RequestRebuild", f.Hmap);
            Check(Get<int>(f.Hmap, "m_doLateUpdate") == (mode == 0 ? 1 : mode), "preserve pending rebuild update path " + mode);
            Check(request.GetValue(f.Hmap)!.ToString() == "Full", "paint-only pending request upgraded to full " + mode);
            Check(rebuilds == 0, "no synchronous native rebuild " + mode);
        }
    }
    private static void LifecycleCases(Harmony ours, Harmony native)
    {
        Reset(); var f = New(0, 100); var spare = New(0, 1);
        Call("SceneShutdownPrefix"); CleanupPrefix(f);
        Check(Deleted.Count == 0 && Kept(f) && Kept(spare), "scene teardown discards load receipts before new world");
        Call("Stop"); Check(CleanupPrefix(f), "stopped module yields without mutation");
        Check(Deleted.Count == 0, "stop does not delete pending terrain");
        ours.UnpatchSelf();
        Check(!Harmony.GetAllPatchedMethods().Any(m => Harmony.GetPatchInfo(m).Owners.Contains(ours.Id)), "module hooks removed");
        Check(Harmony.GetPatchInfo(AccessTools.DeclaredMethod(typeof(ZNetScene), "Destroy", new[] { typeof(GameObject) })).Owners.Contains(native.Id),
            "module removal preserves unrelated hooks");
    }
}
