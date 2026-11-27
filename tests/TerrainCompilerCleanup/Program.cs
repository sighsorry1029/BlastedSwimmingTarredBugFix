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
    [StructLayout(LayoutKind.Sequential)] private struct Rotation { public float X, Y, Z, W; }
    [StructLayout(LayoutKind.Sequential)] private struct Angles { public float X, Y, Z; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EulerCall(ref Rotation input, out Angles output);
    private static readonly EulerCall Euler = IdentityEuler;
    private static bool unexpectedRotation;
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    // 1.0.30 initializes ZDO's identity Euler constant through a Unity native call.
    private static void IdentityEuler(ref Rotation input, out Angles output)
    {
        if (input.X != 0f || input.Y != 0f || input.Z != 0f || input.W != 1f) unexpectedRotation = true;
        output = default;
    }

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
        mono_add_internal_call("UnityEngine.Quaternion::Internal_ToEulerRad_Injected", Marshal.GetFunctionPointerForDelegate(Euler));
        try
        {
            int result = (int)typeof(Program).Assembly.GetType("Checks", true)!.GetMethod("Run", F)!.Invoke(null, new object[] { args })!;
            if (unexpectedRotation) throw new InvalidOperationException("The fixture only supports the ZDO identity rotation.");
            return result;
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
    private static Action? afterClaim;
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
    private static readonly FieldInfo? SnowSettled = typeof(TerrainComp).GetField("m_snowSettled", F);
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
            if (SnowSettled != null) SnowCases();
            RevalidationCases(); RebuildCases(); LifecycleCases(ours, native);
            System.Console.WriteLine($"PASS: {assertions} final merged terrain cleanup checks; original game {typeof(TerrainComp).Assembly.ManifestModule.ModuleVersionId}. Native Unity terrain/network execution was substituted.");
            return 0;
        }
        finally
        {
            throwDestroy = false; afterDestroy = null; afterClaim = null;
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
        claims++; Owner(__instance.GetZDO(), 0x60); afterClaim?.Invoke(); return false;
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
        claims = rebuilds = 0; throwDestroy = false; afterDestroy = null; afterClaim = null; frame++;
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
    private static Fixture New(int zone, int operations, long user = 71, uint? id = null, bool load = true, int width = 1)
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
        int cells = (width + 1) * (width + 1);
        Set(f.Comp, "m_initialized", true); Set(f.Comp, "m_operations", operations); Set(f.Comp, "m_width", width);
        Set(f.Comp, "m_pitch", width + 1); Set(f.Comp, "m_size", 64f);
        Set(f.Comp, "m_modifiedHeight", new bool[cells]); Set(f.Comp, "m_levelDelta", new float[cells]); Set(f.Comp, "m_smoothDelta", new float[cells]);
        Set(f.Comp, "m_modifiedPaint", new bool[cells]); Set(f.Comp, "m_paintMask", new Color[cells]);
        SnowSettled?.SetValue(f.Comp, new bool[cells]);
        Map(f.Comp, f.Object, position); Map(f.View, f.Object, position);
        Fixtures.Add(f.Object, f); SceneViews.Add(f.Zdo, f.View); ManagerZdos.Add(f.Zdo.m_uid, f.Zdo);
        Instances.Add(f.Comp); Duplicates.Add(f.Comp);
        if (load) { PutData(f, operations, cells); Check((bool)Load.Invoke(f.Comp, null)!, "original terrain payload loaded"); }
        else Set(f.Comp, "m_lastDataRevision", f.Zdo.DataRevision);
        return f;
    }
    private static void PutData(Fixture f, int operations, int heightLength = 4, int version = 1, float?[]? green = null)
    {
        var package = new ZPackage(); package.Write(version); package.Write(operations); package.Write(Vector3.zero); package.Write(0f);
        package.Write(heightLength); for (int i = 0; i < heightLength; i++) package.Write(false);
        int paintLength = green?.Length ?? heightLength;
        package.Write(paintLength);
        for (int i = 0; i < paintLength; i++)
        {
            float? value = green?[i];
            package.Write(value.HasValue);
            if (!value.HasValue) continue;
            package.Write(0f); package.Write(value.Value); package.Write(0f); package.Write(0f);
        }
        if (version >= 2) package.Write(0d);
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

    private static void SaveAndLoadSnow(Fixture f, double time, float green)
    {
        bool[] modified = Get<bool[]>(f.Comp, "m_modifiedPaint");
        Color[] mask = Get<Color[]>(f.Comp, "m_paintMask");
        modified[1] = true;
        mask[1] = new Color(0f, green, 0f, 0f);
        Set(f.Comp, "m_lastSnowTimerIncrement", time);
        uint previousRevision = f.Zdo.DataRevision;
        f.Zdo.Persistent = false;
        try { AccessTools.DeclaredMethod(typeof(TerrainComp), "Save", new[] { typeof(bool) }).Invoke(f.Comp, new object[] { true }); }
        finally { f.Zdo.Persistent = true; }
        modified[1] = false;
        mask[1] = default;
        Set(f.Comp, "m_lastSnowTimerIncrement", 0d);
        Check(f.Zdo.DataRevision > previousRevision && (bool)Load.Invoke(f.Comp, null)! &&
            modified[1] && mask[1].g == green && Get<double>(f.Comp, "m_lastSnowTimerIncrement") == time,
            "original Save(true) and Load round-trip the v2 snow record");
    }

    private static void SnowCases()
    {
        foreach (var data in new (int operations, double time, float green)[]
                 { (7, 500d, .625f), (6, 500d, .625f), (7, 100d, .625f), (6, 500d, .125f) })
        {
            Reset();
            var keeper = New(0, 7, 71, 3);
            var matching = New(0, 1);
            var divergent = New(0, data.operations, 71, 8);
            SaveAndLoadSnow(keeper, 100d, .125f);
            SaveAndLoadSnow(matching, 100d, .125f);
            SaveAndLoadSnow(divergent, data.time, data.green);
            Owner(matching.Zdo, 0);
            var otherKeeper = New(1, 8);
            var otherSpare = New(1, 2);
            SaveAndLoadSnow(otherKeeper, 200d, .375f);
            SaveAndLoadSnow(otherSpare, 200d, .375f);

            Check(!CleanupPrefix(divergent), "snow conflict keeps deletion under per-zone control");
            Check(Kept(keeper) && Kept(matching) && Kept(divergent) &&
                Duplicates.Contains(keeper.Comp) && Duplicates.Contains(matching.Comp) && Duplicates.Contains(divergent.Comp),
                "divergent snow defers every candidate in its zone, including a matching spare");
            Check(claims == 0 && matching.Zdo.GetOwner() == 0 && Get<int>(keeper.Hmap, "m_doLateUpdate") == 0,
                "snow conflict is found before ownership claim or terrain rebuild");
            Check(Kept(otherKeeper) && !Kept(otherSpare) && Deleted.Count == 1 && Get<int>(otherKeeper.Hmap, "m_doLateUpdate") > 0,
                "another zone with equivalent v2 snow completes normal operation-count selection");
        }

        Reset();
        var first = New(0, 7);
        var second = New(0, 2);
        SaveAndLoadSnow(first, 100d, .125f);
        SaveAndLoadSnow(second, 500d, .625f);
        Set(first.Comp, "m_lastSnowTimerIncrement", 500d);
        Get<Color[]>(first.Comp, "m_paintMask")[1].g = .625f;
        CleanupPrefix(first);
        Check(Kept(first) && Kept(second) && Deleted.Count == 0,
            "matching live snow cannot hide divergent saved records");

        Reset();
        first = New(0, 7); second = New(0, 2);
        SaveAndLoadSnow(first, 100d, .125f);
        SaveAndLoadSnow(second, 100d, .125f);
        Get<bool[]>(second.Comp, "m_snowSettled")[1] = true;
        CleanupPrefix(first);
        Check(Kept(first) && Kept(second) && Deleted.Count == 0,
            "modified cells with different live settled state are retained");
        Get<bool[]>(second.Comp, "m_snowSettled")[1] = false;
        Owner(second.Zdo, 0);
        afterClaim = () => Get<Color[]>(second.Comp, "m_paintMask")[1].g = .625f;
        CleanupPrefix(first);
        Check(claims == 1 && Kept(first) && Kept(second) && Deleted.Count == 0,
            "unsaved snow change during ownership claim blocks the subsequent destroy");

        Reset();
        first = New(0, 7); second = New(0, 2); var third = New(0, 1);
        foreach (var record in new[] { first, second, third }) SaveAndLoadSnow(record, 100d, .125f);
        afterDestroy = _ => Set(first.Comp, "m_lastSnowTimerIncrement", 500d);
        CleanupPrefix(first);
        Check(Deleted.Count == 1 && Kept(first) && (Kept(second) || Kept(third)) && Duplicates.Contains(first.Comp),
            "unsaved keeper timer change in a destroy callback stops further deletions");

        Reset();
        first = New(0, 7); second = New(0, 2);
        PutData(second, 2, version: 3);
        Check((bool)Load.Invoke(second.Comp, null)!, "original reader accepts an unrecognized version with a v2-shaped body");
        CleanupPrefix(first);
        Check(Kept(first) && Kept(second) && Deleted.Count == 0, "unknown saved format defers cleanup");
        PutData(second, 2);
        Check((bool)Load.Invoke(second.Comp, null)!, "original reader loads a recognized v1 replacement");
        Set(second.Comp, "m_lastSnowTimerIncrement", double.NaN);
        CleanupPrefix(first);
        Check(Kept(first) && Kept(second) && Deleted.Count == 0, "nonfinite live timer defers cleanup");

        Reset();
        first = New(0, 7); second = New(0, 2);
        SaveAndLoadSnow(first, 0d, .125f);
        SaveAndLoadSnow(second, 0d, .625f);
        var corners = new[] { BiomeSector.EmptyMeadows, BiomeSector.EmptyMeadows, BiomeSector.EmptyMeadows, BiomeSector.EmptyEdge };
        Set(first.Hmap, "m_cornerBiomes", corners);
        FieldInfo generator = AccessTools.Field(typeof(WorldGenerator), "m_instance");
        object? previous = generator.GetValue(null);
        generator.SetValue(null, Raw<WorldGenerator>());
        try
        {
            CleanupPrefix(first);
            Check(Kept(first) && Kept(second), "a Deep North corner protects snow before the first timer tick");
            corners[3] = BiomeSector.EmptyMeadows;
            CleanupPrefix(first);
            Check(Kept(first) && !Kept(second), "ordinary green terrain paint in the Meadows preserves operation-count selection");
        }
        finally { generator.SetValue(null, previous); }

        Reset();
        first = New(0, 7, load: false, width: 2);
        second = New(0, 2, load: false, width: 2);
        PutData(first, 7, 9, green: new float?[] { null, .25f, .5f, .75f });
        PutData(second, 2, 9, 2, new float?[] { null, .25f, .25f, .5f, .75f, .75f, .5f, .75f, .75f });
        Check((bool)Load.Invoke(first.Comp, null)! && (bool)Load.Invoke(second.Comp, null)!,
            "original reader loads legacy width-squared and current pitch-squared masks");
        Get<Color[]>(first.Comp, "m_paintMask")[0].g = .875f; // inactive in both saved records
        Get<Color[]>(second.Comp, "m_paintMask")[1].r = .5f; // active cell's snow channel still matches
        CleanupPrefix(first);
        Check(Kept(first) && !Kept(second),
            "legacy edge expansion, inactive green and an unrelated active red channel preserve equivalent snow");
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
