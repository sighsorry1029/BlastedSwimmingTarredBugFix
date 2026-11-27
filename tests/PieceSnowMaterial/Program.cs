using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix
{
    internal static class LiquidStuckFixPlugin { internal static ManualLogSource Log { get; } = new("Snow tests"); }
}

internal static class Program
{
    [DllImport("mono-2.0-sgen.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void mono_add_internal_call(string name, IntPtr callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IntCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HashCall(IntPtr text);
    private static readonly IntCall Offset = () => 0, Graphics = () => GraphicsType;
    private static readonly HashCall Hash = _ => 71;
    internal static int GraphicsType = (int)UnityEngine.Rendering.GraphicsDeviceType.Direct3D11;
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static int Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("linked/dump or final DLL, original Managed, BepInEx core");
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string root in new[] { args[1], args[2], AppDomain.CurrentDomain.BaseDirectory })
            { string path = Path.Combine(root, name); if (File.Exists(path)) return Assembly.LoadFrom(path); }
            return null;
        };
        string sandbox = Path.Combine(Path.GetTempPath(), "BlastedSnow", Guid.NewGuid().ToString("N"));
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", F)!.Invoke(null, new object[]
        { Path.Combine(sandbox, "valheim.exe"), Path.Combine(sandbox, "BepInEx"), args[1], new[] { args[1], args[2] } });
        Type helperType = typeof(BepInEx.Paths).Assembly.GetType("BepInEx.ThreadingHelper", true)!;
        object helper = FormatterServices.GetUninitializedObject(helperType);
        helperType.GetField("_invokeLock", F)!.SetValue(helper, new object());
        helperType.GetProperty("Instance", F)!.SetValue(null, helper);
        mono_add_internal_call("UnityEngine.Object::GetOffsetOfInstanceIDInCPlusPlusObject", Marshal.GetFunctionPointerForDelegate(Offset));
        mono_add_internal_call("UnityEngine.Shader::PropertyToID_Injected", Marshal.GetFunctionPointerForDelegate(Hash));
        mono_add_internal_call("UnityEngine.SystemInfo::GetGraphicsDeviceType", Marshal.GetFunctionPointerForDelegate(Graphics));
        try { return (int)typeof(Program).Assembly.GetType("Checks", true)!.GetMethod("Run", F)!.Invoke(null, new object[] { args })!; }
        finally { helperType.GetProperty("Instance", F)!.SetValue(null, null); }
    }
}

internal static class Checks
{
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static Type Module = null!;
    private static int count, subscriberCalls, hookCalls, refreshes, applied, matcherCalls;
    private static float appliedSnow;
    private static readonly List<IntPtr> Handles = new();
    private static readonly Type Container = typeof(MaterialMan).GetNestedType("PropertyContainer", BindingFlags.NonPublic)!;
    private static readonly Type FloatProperty = typeof(MaterialMan).GetNestedType("ShaderProperty`1", BindingFlags.NonPublic)!.MakeGenericType(typeof(float));
    private static readonly FieldInfo Blocks = AccessTools.Field(typeof(MaterialMan), "m_blocks"), Pending = AccessTools.Field(typeof(MaterialMan), "m_containersToUpdate");
    private static readonly FieldInfo Properties = AccessTools.Field(Container, "m_shaderProperties"), Dirty = AccessTools.Field(Container, "MarkDirty");
    private static readonly MethodInfo Original = AccessTools.Method(typeof(WearNTear), "UpdateSnowVisual"), Queue = AccessTools.Method(typeof(MaterialMan), "QueuePropertyUpdate");
    private static readonly MethodInfo SetFloat = typeof(MaterialMan).GetMethods().Single(m => m.Name == "SetValue").MakeGenericMethod(typeof(float));
    private static readonly MethodInfo Register = AccessTools.Method(typeof(MaterialMan), "RegisterRenderers");
    private static Action<MaterialMan, GameObject, int, float, bool> Write = null!;
    private static object? Call(string name, params object[] args) => Module.GetMethod(name, F)!.Invoke(null, args);
    private static void Check(bool ok, string label) { count++; if (!ok) throw new Exception(label); }
    private static bool Enabled => (bool)Module.GetField("_enabled", F)!.GetValue(null)!;
    private static IDictionary Registry(MaterialMan manager) => (IDictionary)Blocks.GetValue(manager)!;
    private static IList QueueList(MaterialMan manager) => (IList)Pending.GetValue(manager)!;
    private static IDictionary Props(object container) => (IDictionary)Properties.GetValue(container)!;
    private static object Raw(Type type) => FormatterServices.GetUninitializedObject(type);
    private static T Live<T>(int id) where T : UnityEngine.Object
    {
        var value = (T)Raw(typeof(T)); IntPtr pointer = Marshal.AllocHGlobal(4); Handles.Add(pointer); Marshal.WriteInt32(pointer, id);
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(value, pointer); return value;
    }
    private static MaterialMan Manager(int id)
    {
        MaterialMan manager = Live<MaterialMan>(id); Blocks.SetValue(manager, Activator.CreateInstance(Blocks.FieldType));
        Pending.SetValue(manager, Activator.CreateInstance(Pending.FieldType)); return manager;
    }
    private static object Add(MaterialMan manager, GameObject go)
    {
        object container = Raw(Container); Properties.SetValue(container, Activator.CreateInstance(Properties.FieldType));
        Dirty.SetValue(container, Delegate.CreateDelegate(Dirty.FieldType, manager, Queue)); Registry(manager).Add(go.GetInstanceID(), container); return container;
    }
    private static object Property(float value) => Activator.CreateInstance(FloatProperty, 71, value)!;

    internal static int Run(string[] args)
    {
        Assembly mod = args[0] is "linked" or "dump" ? typeof(Checks).Assembly : Assembly.LoadFrom(args[0]);
        Module = mod.GetType("BlastedSwimmingTarredBugFix.PieceSnowMaterialOptimization", true)!;
        if (args[0] is not ("linked" or "dump")) mod.GetType("BlastedSwimmingTarredBugFix.LiquidStuckFixPlugin", true)!
            .GetProperty("Log", F)!.SetValue(null, BepInEx.Logging.Logger.CreateLogSource("Snow tests"));
        Write = (Action<MaterialMan, GameObject, int, float, bool>)Delegate.CreateDelegate(typeof(Action<MaterialMan, GameObject, int, float, bool>), Module.GetMethod("SetSnowValue", F)!);
        using (var hash = SHA256.Create()) System.Console.WriteLine("Original: " + typeof(MaterialMan).Assembly.Location + " SHA256=" + BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(typeof(MaterialMan).Assembly.Location))).Replace("-", ""));
        if (args[0] == "dump")
        {
            foreach (MethodBase method in (MethodBase[])Module.GetField("Dependencies", F)!.GetValue(null)!)
            {
                if (method.ContainsGenericParameters) { System.Console.WriteLine("Open definition hook watch: " + method); continue; }
                System.Console.WriteLine(method + " => " + Call("Fingerprint", method, PatchProcessor.GetOriginalInstructions(method)));
            }
            return 0;
        }
        Harmony harmony = new("blasted.tests.snow"), foreign = new("blasted.tests.snow.foreign"), native = new("blasted.tests.snow.native");
        try
        {
            Call("ValidateContract"); Check(Container.IsNestedPrivate && Blocks.IsPrivate && Properties.IsPrivate, "original private metadata");
            RewriteChecks();
            Program.GraphicsType = (int)UnityEngine.Rendering.GraphicsDeviceType.Null;
            Call("Install", harmony); Check(!Enabled && Harmony.GetPatchInfo(Original)?.Owners.Contains(harmony.Id) != true, "dedicated Null graphics installs no hook");
            Program.GraphicsType = (int)UnityEngine.Rendering.GraphicsDeviceType.Direct3D11;
            foreign.Patch(SetFloat, prefix: new HarmonyMethod(typeof(Checks), nameof(Hook)));
            Call("Install", harmony); Check(Enabled, "rendering client/listen host installs");
            MaterialMan hooked = Manager(501); GameObject hookedGo = Live<GameObject>(502); object hookedContainer = Add(hooked, hookedGo); Props(hookedContainer).Add(71, Property(.5f));
            Write(hooked, hookedGo, 71, .5f, false); Check(hookCalls == 1 && QueueList(hooked).Count == 1, "pre-existing helper hook is preserved");
            foreign.UnpatchSelf();
            StateChecks(native);
            HookChecks(foreign);
            if (mod.GetType("BlastedSwimmingTarredBugFix.BuildingBatchRenderer") is { } building)
                MeshObserverChecks(building, native, foreign);
            AllocationChecks();
            Call("Stop"); Check(!Enabled, "Stop disables helper");
            MaterialMan manager = Manager(701); GameObject go = Live<GameObject>(702); object container = Add(manager, go); Props(container).Add(71, Property(.5f));
            Write(manager, go, 71, .5f, false); Check(QueueList(manager).Count == 1, "stopped helper uses original writer");
            harmony.UnpatchSelf(); Call("Install", harmony); Check(Enabled, "clean reinstall");
            Check(Harmony.GetPatchInfo(Original).Transpilers.Count(p => p.PatchMethod.DeclaringType == Module) == 1, "one own hook after reinstall");
            RuntimeFailureCheck(harmony);
            FailureChecks(harmony, foreign);
        }
        finally
        {
            Call("Stop"); harmony.UnpatchSelf(); foreign.UnpatchSelf(); native.UnpatchSelf();
            foreach (IntPtr pointer in Handles) Marshal.FreeHGlobal(pointer);
        }
        System.Console.WriteLine($"PASS {count} checks; original client/server managed code under x64 Mono. Engine object/hash/graphics services and renderer endpoints are fixtures; no Unity graphics run.");
        return 0;
    }

    private static List<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> codes) => ((IEnumerable<CodeInstruction>)Call("Transpile", codes)!).ToList();
    private static bool Reject(IEnumerable<CodeInstruction> codes)
    { var original = codes.ToList(); var rewritten = Rewrite(original); return original.Count == rewritten.Count && Enumerable.Range(0, original.Count).All(i => original[i].opcode == rewritten[i].opcode && Equals(original[i].operand, rewritten[i].operand)); }
    private static void RewriteChecks()
    {
        var input = PatchProcessor.GetOriginalInstructions(Original); var output = Rewrite(input);
        Check(input.Count == output.Count, "same snow method length");
        Check(Enumerable.Range(0, input.Count).Count(i => input[i].opcode != output[i].opcode || !Equals(input[i].operand, output[i].operand)) == 1, "only float write call replaced");
        Check(Enumerable.Range(0, input.Count).All(i => input[i].labels.SequenceEqual(output[i].labels) && input[i].blocks.SequenceEqual(output[i].blocks)), "all branches and exception regions retained");
        foreach (string kind in new[] { "key", "threshold", "activation", "refresh", "call" })
        {
            var changed = input.Select(c => new CodeInstruction(c)).ToList();
            int at = kind == "key" ? changed.FindIndex(c => c.operand is FieldInfo f && f.Name == "s_snowLevel") :
                kind == "threshold" ? changed.FindIndex(c => c.opcode == OpCodes.Ldc_R4) :
                kind == "activation" ? changed.FindIndex(c => c.operand is MethodInfo m && m.Name == "SetActive") :
                kind == "refresh" ? changed.FindIndex(c => c.Calls(SetFloat)) - 1 : changed.FindIndex(c => c.Calls(SetFloat));
            Check(at >= 0, "fixture position " + kind); changed[at].opcode = OpCodes.Nop; changed[at].operand = null;
            Check(Reject(changed), "changed " + kind + " rejected");
        }
        input.Insert(0, new CodeInstruction(OpCodes.Nop)); Check(Rewrite(input).Count == output.Count + 1, "irrelevant NOP allowed");
    }

    // Native renderer calls are replaced only at this boundary, keeping the
    // original SetValue, property values, dirty delegate, queue and Update loop.
    private static bool RegisterFixture(MaterialMan __instance, GameObject gameObject, bool refresh)
    { if (!Registry(__instance).Contains(gameObject.GetInstanceID())) Add(__instance, gameObject); if (refresh) refreshes++; return false; }
    private static bool ApplyFixture(object __instance)
    { applied++; if (Props(__instance).Contains(71)) appliedSnow = (float)FloatProperty.GetField("_value", F)!.GetValue(Props(__instance)[71])!; return false; }
    private static void Subscriber(object _) => subscriberCalls++;
    private static void Hook() => hookCalls++;

    private static void StateChecks(Harmony native)
    {
        MaterialMan manager = Manager(101); GameObject go = Live<GameObject>(102); object container = Add(manager, go);
        Write(manager, go, 71, .5f, false); Check(QueueList(manager).Count == 1 && Props(container).Contains(71), "first property uses original creation and dirty");
        QueueList(manager).Clear(); Write(manager, go, 71, .5f, false); Check(QueueList(manager).Count == 0, "same snow does not enqueue");
        Write(manager, go, 71, .6f, false); Check(QueueList(manager).Count == 1, "changed snow enqueues");
        QueueList(manager).Clear(); manager.SetValue(go, 72, 2f); Write(manager, go, 71, .6f, false);
        Check(QueueList(manager).Count == 1 && Props(container).Contains(72), "other property dirty survives snow skip");
        native.Patch(AccessTools.Method(Container, "UpdateBlock"), prefix: new HarmonyMethod(typeof(Checks), nameof(ApplyFixture)));
        AccessTools.Method(typeof(MaterialMan), "Update").Invoke(manager, null);
        Check(QueueList(manager).Count == 0 && applied == 1 && appliedSnow == .6f, "original Update consumes preserved work with newest snow");
        Write(manager, go, 72, 2f, false); Check(QueueList(manager).Count == 1, "other ID never skipped"); QueueList(manager).Clear();
        Write(manager, go, 71, float.NaN, false); QueueList(manager).Clear(); Write(manager, go, 71, float.NaN, false);
        Check(QueueList(manager).Count == 1, "NaN never skipped");
        Write(manager, go, 71, 0f, false); QueueList(manager).Clear(); float negativeZero = BitConverter.ToSingle(new byte[] { 0, 0, 0, 128 }, 0);
        Write(manager, go, 71, negativeZero, false); Check(QueueList(manager).Count == 1, "signed zero change retained"); QueueList(manager).Clear();
        Write(manager, go, 71, negativeZero, false); Check(QueueList(manager).Count == 0, "identical negative zero skipped");
        manager.ResetValue(go, 71); QueueList(manager).Clear(); Write(manager, go, 71, .7f, false); Check(QueueList(manager).Count == 1, "ResetValue miss uses original");
        QueueList(manager).Clear(); Delegate initial = (Delegate)Dirty.GetValue(container)!;
        Delegate extra = Delegate.CreateDelegate(Dirty.FieldType, typeof(Checks).GetMethod(nameof(Subscriber), F)!);
        Dirty.SetValue(container, Delegate.Combine(extra, initial)); Write(manager, go, 71, .7f, false);
        Check(subscriberCalls == 1 && QueueList(manager).Count == 1, "unknown subscriber before default preserved");
        QueueList(manager).Clear(); Dirty.SetValue(container, Delegate.Combine(initial, extra)); Write(manager, go, 71, .7f, false);
        Check(subscriberCalls == 2 && QueueList(manager).Count == 1, "late subscriber after default preserved");
        Dirty.SetValue(container, Delegate.Combine(initial, initial)); QueueList(manager).Clear(); Write(manager, go, 71, .7f, false);
        Check(QueueList(manager).Count == 1, "duplicate default subscription not mistaken for sole delegate");
        Dirty.SetValue(container, initial); QueueList(manager).Clear(); Write(manager, go, 71, .7f, false);
        Check(QueueList(manager).Count == 0, "removed foreign subscriber restores skip");
        // A wrong type has the original InvalidCast/null-reference failure; it is never hidden by skip.
        Props(container)[71] = Activator.CreateInstance(FloatProperty.GetGenericTypeDefinition().MakeGenericType(typeof(int)), 71, 4)!;
        bool failed = false; try { Write(manager, go, 71, .7f, false); } catch (NullReferenceException) { failed = true; }
        Check(failed, "type mismatch follows original behavior"); Props(container)[71] = Property(.7f);
        // RegisterRenderers contains Unity component APIs: fixture only this native boundary.
        native.Patch(Register, prefix: new HarmonyMethod(typeof(Checks), nameof(RegisterFixture)));
        Write(manager, go, 71, .7f, true); Check(refreshes == 1 && QueueList(manager).Count == 1, "forced refresh and dirty run");
        manager.UnregisterRenderers(go); Check(Registry(manager).Count == 0 && QueueList(manager).Count == 0, "original unregister removes current state");
        Write(manager, go, 71, .7f, false); Check(Registry(manager).Count == 1 && QueueList(manager).Count == 1, "re-register creates new current state");
        native.Unpatch(Register, typeof(Checks).GetMethod(nameof(RegisterFixture), F)!);
        QueueList(manager).Clear(); Write(manager, go, 71, .7f, false); Check(QueueList(manager).Count == 0, "current re-registered state skips again");
        MaterialMan replacement = Manager(103); object replacementContainer = Add(replacement, go); Props(replacementContainer).Add(71, Property(.4f));
        Write(replacement, go, 71, .7f, false); Check(QueueList(replacement).Count == 1, "manager replacement reads new values");
        QueueList(replacement).Clear(); Write(replacement, go, 71, .7f, false); Check(QueueList(replacement).Count == 0, "replacement manager default delegate accepted");
        native.UnpatchSelf();
    }

    private static void HookChecks(Harmony foreign)
    {
        MaterialMan manager = Manager(201); GameObject go = Live<GameObject>(202); object container = Add(manager, go); Props(container).Add(71, Property(.5f));
        foreach (MethodBase dependency in ((MethodBase[])Module.GetField("Dependencies", F)!.GetValue(null)!).Where(m => !m.ContainsGenericParameters))
        {
            foreign.Patch(dependency, prefix: new HarmonyMethod(typeof(Checks), nameof(Hook)));
            Write(manager, go, 71, .5f, false); Check(QueueList(manager).Count == 1, "late hook fallback: " + dependency);
            foreign.UnpatchSelf(); QueueList(manager).Clear(); Write(manager, go, 71, .5f, false); Check(QueueList(manager).Count == 0, "hook removal restores skip: " + dependency);
        }
        Check(hookCalls > 0, "original helper hooks were executed");
        foreign.Patch(Original, transpiler: new HarmonyMethod(typeof(Checks), nameof(ChangeThreshold)) { priority = Priority.First });
        Check(Harmony.GetPatchInfo(Original).Owners.Contains(foreign.Id), "unknown late transpiler registers successfully");
        Write(manager, go, 71, .5f, false); Check(QueueList(manager).Count == 1, "late changed visibility body falls back");
        foreign.UnpatchSelf(); QueueList(manager).Clear(); Write(manager, go, 71, .5f, false);
        Check(QueueList(manager).Count == 0, "removing late transpiler restores skip");
        foreach (int priority in new[] { Priority.First, Priority.Last })
        {
            int before = matcherCalls;
            foreign.Patch(Original, transpiler: new HarmonyMethod(typeof(Checks), nameof(MatchFloatWrite)) { priority = priority });
            Check(matcherCalls > before, "foreign SetValue matcher sees original call at priority " + priority);
            Write(manager, go, 71, .5f, false); Check(QueueList(manager).Count == 1, "foreign body writer retains original path");
            foreign.UnpatchSelf(); QueueList(manager).Clear(); Write(manager, go, 71, .5f, false);
            Check(QueueList(manager).Count == 0, "removed matcher restores skip");
        }
    }

    private static void AllocationChecks()
    {
        MaterialMan manager = Manager(301); GameObject go = Live<GameObject>(302); object container = Add(manager, go); Props(container).Add(71, Property(.5f));
        for (int i = 0; i < 1000; i++) Write(manager, go, 71, .5f, false);
        var allocated = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", F)!);
        long before = allocated(); for (int i = 0; i < 10000; i++) Write(manager, go, 71, .5f, false); long bytes = allocated() - before;
        Check(bytes == 0 && QueueList(manager).Count == 0, "warm same-value path zero allocation: " + bytes);
    }

    private static void MeshObserverChecks(Type building, Harmony mesh, Harmony foreign)
    {
        var observer = Module.GetProperty("MeshWeatherObserver", F)!;
        try
        {
            // Install the real visual observer alone. UpdateWear needs a full Unity physics runtime.
            mesh.Patch(Original, postfix: new HarmonyMethod(building.GetMethod("WeatherUpdated", F)));
            var registration = HarmonyLib.Public.Patching.PatchManager.ToPatchInfo(Original).postfixes.Single(p => p.owner == mesh.Id);
            observer.SetValue(null, registration);
            Check((bool)Call("ContractUnpatched")!, "own visual observer permits unchanged snow write skip");
            foreign.Patch(Original, postfix: new HarmonyMethod(typeof(Checks), nameof(Hook)));
            Check(!(bool)Call("ContractUnpatched")!, "another snow postfix still restores original writes");
            foreign.UnpatchSelf();
            Check((bool)Call("ContractUnpatched")!, "removing foreign postfix leaves compatible observer");
            observer.SetValue(null, null);
            Check(!(bool)Call("ContractUnpatched")!, "unregistered visual observer gets no exemption");
        }
        finally
        {
            observer.SetValue(null, null);
            foreign.UnpatchSelf();
            mesh.UnpatchSelf();
        }
        Check((bool)Call("ContractUnpatched")!, "removing mesh hooks restores the original snow contract");
    }

    private static IEnumerable<CodeInstruction> ChangeThreshold(IEnumerable<CodeInstruction> source)
    {
        bool changed = false;
        foreach (CodeInstruction instruction in source)
        { var code = new CodeInstruction(instruction); if (!changed && code.opcode == OpCodes.Ldc_R4) { code.operand = .123f; changed = true; } yield return code; }
    }
    private static IEnumerable<CodeInstruction> MatchFloatWrite(IEnumerable<CodeInstruction> source)
    {
        var codes = source.ToList();
        if (codes.Count(c => c.Calls(SetFloat)) != 1) throw new InvalidOperationException("Foreign matcher lost original float write.");
        matcherCalls++;
        return codes;
    }
    private static void RuntimeFailureCheck(Harmony harmony)
    {
        MaterialMan manager = Manager(801); GameObject go = Live<GameObject>(802); object container = Add(manager, go); Props(container).Add(71, Property(.5f));
        object registry = Blocks.GetValue(manager)!; Blocks.SetValue(manager, null);
        bool originalFailure = false; try { Write(manager, go, 71, .5f, false); } catch (NullReferenceException) { originalFailure = true; }
        Check(originalFailure && !Enabled, "unexpected reader state disables optimization but preserves original exception");
        Blocks.SetValue(manager, registry); Write(manager, go, 71, .5f, false); Check(QueueList(manager).Count == 1, "other original writes continue after reader failure");
        object cache = Module.GetField("_queueDelegates", F)!.GetValue(null)!;
        Call("Stop"); Check(!ReferenceEquals(cache, Module.GetField("_queueDelegates", F)!.GetValue(null)), "Stop releases manager delegate table");
        harmony.UnpatchSelf(); Call("Install", harmony); Check(Enabled, "reinstall after isolated reader failure");
    }
    private static void FailureChecks(Harmony harmony, Harmony foreign)
    {
        Call("Stop"); harmony.UnpatchSelf();
        foreign.Patch(Original, transpiler: new HarmonyMethod(typeof(Checks), nameof(ChangeThreshold)) { priority = Priority.First });
        Call("Install", harmony);
        Check(!Enabled, "changed live snow method disables only optimization");
        Check(Harmony.GetPatchInfo(Original).Owners.Contains(foreign.Id), "rollback preserves foreign patch");
        Check(Harmony.GetPatchInfo(Original).Transpilers.All(p => p.PatchMethod.DeclaringType != Module), "rollback removes own partial patch");
        foreign.UnpatchSelf(); Call("Install", harmony); Check(Enabled, "reinstall after contract recovery");
    }
}
