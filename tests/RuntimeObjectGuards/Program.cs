using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx.Logging;
using BlastedSwimmingTarredBugFix;
using HarmonyLib;
using UnityEngine;
using Valheim.SettingsGui;

internal static class Program
{
    [DllImport("mono-2.0-sgen.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int OffsetCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HashCall(IntPtr text);
    private static readonly OffsetCall Offset = () => 0;
    private static readonly HashCall Hash = _ => 0;
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static int Main(string[] args)
    {
        if (args.Length != 2 && args.Length != 3) throw new ArgumentException("original Managed, BepInEx core, optional final mod DLL");
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            foreach (string dir in args.Take(2))
            {
                string path = Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        string sandbox = Path.Combine(Path.GetTempPath(), "BlastedObjectGuards", Guid.NewGuid().ToString("N"));
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", F)!.Invoke(null, new object[] { Path.Combine(sandbox, "valheim.exe"), Path.Combine(sandbox, "BepInEx"), args[0], args.Take(2).ToArray() });
        Type helperType = typeof(BepInEx.Paths).Assembly.GetType("BepInEx.ThreadingHelper", true)!;
        object helper = FormatterServices.GetUninitializedObject(helperType);
        helperType.GetField("_invokeLock", F)!.SetValue(helper, new object());
        helperType.GetProperty("Instance", F)!.SetValue(null, helper);
        mono_add_internal_call("UnityEngine.Object::GetOffsetOfInstanceIDInCPlusPlusObject", Marshal.GetFunctionPointerForDelegate(Offset));
        mono_add_internal_call("UnityEngine.Animator::StringToHash_Injected", Marshal.GetFunctionPointerForDelegate(Hash));
        try { return (int)typeof(Program).Assembly.GetType("Checks", true)!.GetMethod("Run", F)!.Invoke(null, new object[] { args })!; }
        finally { helperType.GetProperty("Instance", F)!.SetValue(null, null); }
    }
}

internal static class Checks
{
    private const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static int _checks, _messages;
    private static readonly List<IntPtr> Tokens = new();
    private static Type Module = typeof(RuntimeObjectGuards);
    private static string _message = "";
    private static void Check(bool condition, string message) { ++_checks; if (!condition) throw new Exception(message); }
    private static T Raw<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));
    private static T Live<T>() where T : UnityEngine.Object
    {
        T value = Raw<T>(); IntPtr token = Marshal.AllocHGlobal(4); Marshal.WriteInt32(token, Tokens.Count + 1); Tokens.Add(token);
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(value, token); return value;
    }
    private static MethodInfo Method(Type type, string name) => AccessTools.DeclaredMethod(type, name);
    private static object? Call(object value, string name, params object[] args) => Method(value.GetType(), name).Invoke(value, args);
    private static void Put(object value, string name, object? data) => AccessTools.Field(value.GetType(), name).SetValue(value, data);
    private static object? Get(object value, string name) => AccessTools.Field(value.GetType(), name).GetValue(value);
    private static object? Guard(string name, params object?[] args)
    {
        try { return Module.GetMethod(name, F)!.Invoke(null, args); }
        catch (TargetInvocationException exception) when (exception.InnerException != null) { throw exception.InnerException; }
    }
    private static void Install(Harmony harmony) => Guard("Install", harmony);
    private static void Stop() => Guard("Stop");
    private static void EffectPrefix(List<Character> characters, int collisions, bool run) => Guard("EffectAreaPrefix", characters, collisions, run);
    private static void SettingsPrefix(List<ISettingsTab> tabs, bool run) => Guard("SettingsDestroyPrefix", tabs, run);
    private static bool Sign(ZNetView view, bool run) => (bool)Guard("SignPrefix", view, run)!;
    private static bool ShowSummary() => (bool)Guard("CanShowUnlockSummary")!;
    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> code, ILGenerator generator) =>
        (IEnumerable<CodeInstruction>)Guard("UnlockTranspile", code, generator)!;

    internal static int Run(string[] args)
    {
        if (args.Length == 3)
        {
            Assembly product = Assembly.LoadFrom(args[2]);
            Module = product.GetType("BlastedSwimmingTarredBugFix.RuntimeObjectGuards", true)!;
            product.GetType("BlastedSwimmingTarredBugFix.LiquidStuckFixPlugin", true)!.GetProperty("Log", F)!
                .SetValue(null, BepInEx.Logging.Logger.CreateLogSource("FinalObjectGuardTests"));
        }
        var ours = new Harmony("blasted.tests.objectguards");
        var environment = new Harmony("blasted.tests.objectguards.environment");
        var foreign = new Harmony("blasted.tests.objectguards.foreign");
        try
        {
            Install(ours);
            Check(Harmony.GetAllPatchedMethods().Count(m => Harmony.GetPatchInfo(m).Owners.Contains(ours.Id)) == 4, "all four production guards install against original DLL");
            EffectAreas(); Signs(); SettingsEvents(); UnlockMessages(environment); RewriteContracts();
            foreign.Patch(Method(typeof(Sign), "UpdateText"), prefix: new HarmonyMethod(typeof(Checks), nameof(Skip)));
            Stop();
            Check(!Harmony.GetAllPatchedMethods().Any(m => Harmony.GetPatchInfo(m).Owners.Contains(ours.Id)), "Stop removes only owned hooks");
            Check(Harmony.GetPatchInfo(Method(typeof(Sign), "UpdateText")).Owners.Contains(foreign.Id), "foreign hook preserved");
            MethodInfo unlock = Method(typeof(MessageHud), "UpdateUnlockMsg");
            MethodInfo change = Method(typeof(Checks), nameof(ChangedSummary));
            foreign.Patch(unlock, transpiler: new HarmonyMethod(change) { priority = Priority.First });
            Install(ours);
            Check(Harmony.GetAllPatchedMethods().Count(m => Harmony.GetPatchInfo(m).Owners.Contains(ours.Id)) == 3, "incompatible summary disables only its feature");
            Check(Harmony.GetPatchInfo(unlock).Owners.Contains(foreign.Id), "failed own transpiler preserves foreign patch");
            Check(ShowSummary(), "failed summary helper is inactive");
            Stop(); foreign.Unpatch(unlock, change);
            Install(ours);
            Check(Harmony.GetAllPatchedMethods().Count(m => Harmony.GetPatchInfo(m).Owners.Contains(ours.Id)) == 4, "reinstall works");
            Stop();
            Check(Sign(null!, true), "disabled sign helper leaves original");
            Check(ShowSummary(), "disabled summary helper leaves original");
            System.Console.WriteLine($"PASS: {_checks} original-DLL lifetime assertions; Unity native gameplay not executed.");
            return 0;
        }
        finally { Player.m_localPlayer = null; Stop(); ours.UnpatchSelf(); environment.UnpatchSelf(); foreign.UnpatchSelf(); foreach (IntPtr token in Tokens) Marshal.FreeHGlobal(token); }
    }

    private static void EffectAreas()
    {
        Character first = Live<Character>(), second = Live<Character>(), dead = Raw<Character>();
        var chars = new List<Character> { dead, first, null!, second, dead };
        var area = Raw<EffectArea>(); Put(area, "m_collisions", 8); Put(area, "m_collidedWithCharacter", chars);
        Call(area, "CustomFixedUpdate", 0.02f);
        Check(chars.Count == 2 && ReferenceEquals(chars[0], first) && ReferenceEquals(chars[1], second), "destroyed wrapper/null removed and live order preserved");
        Check((int)Get(area, "m_collisions")! == 8, "collider collision count unchanged");
        chars.Add(dead); EffectPrefix(chars, 8, false);
        Check(chars.Count == 3, "earlier prefix skip does not mutate list");
        EffectPrefix(chars, 0, true);
        Check(chars.Count == 3, "inactive collision area unchanged");
        EffectPrefix(null!, 3, true);
        chars.Clear(); chars.Add(dead); EffectPrefix(chars, 2, true);
        Check(chars.Count == 0, "all-stale list becomes empty");
    }

    private static void Signs()
    {
        var sign = Raw<Sign>(); Call(sign, "UpdateText");
        Check(true, "patched original UpdateText tolerates absent cached view");
        var view = Live<ZNetView>(); Put(sign, "m_nview", view); Call(sign, "UpdateText");
        Check(true, "patched original UpdateText tolerates absent ZDO");
        var data = Raw<ZDO>(); Put(view, "m_zdo", data);
        Check(Sign(view, true), "valid view keeps original logic");
        Check(!Sign(view, false), "earlier skip respected");
        Put(data, "m_prefab", -1);
        Check(!Sign(view, true), "invalid ZDO guarded");
        Put(data, "m_prefab", 0); Put(view, "m_CachedPtr", IntPtr.Zero);
        Check(!Sign(view, true), "destroyed cached view guarded");
    }

    private static void SettingsEvents()
    {
        FieldInfo evt = AccessTools.Field(typeof(GraphicsSettingsManager), "GraphicsSettingsChanged");
        object? before = evt.GetValue(null);
        try
        {
            var ours = Raw<GraphicsSettings>(); var other = Raw<GraphicsSettings>();
            MethodInfo update = Method(typeof(GraphicsSettings), "UpdateUI");
            Action first = (Action)Delegate.CreateDelegate(typeof(Action), ours, update);
            Action second = (Action)Delegate.CreateDelegate(typeof(Action), other, update);
            Action differentMethod = (Action)Delegate.CreateDelegate(typeof(Action), ours, Method(typeof(GraphicsSettings), "Terminate"));
            evt.SetValue(null, null); GraphicsSettingsManager.GraphicsSettingsChanged += first;
            GraphicsSettingsManager.GraphicsSettingsChanged += second; GraphicsSettingsManager.GraphicsSettingsChanged += differentMethod;
            SettingsPrefix(new List<ISettingsTab> { ours }, false);
            Check(((Delegate)evt.GetValue(null)!).GetInvocationList().Length == 3, "earlier skip leaves subscriptions");
            SettingsPrefix(new List<ISettingsTab> { ours }, true);
            Delegate[] remain = ((Delegate)evt.GetValue(null)!).GetInvocationList();
            Check(remain.Length == 2 && remain.Contains(second) && remain.Contains(differentMethod), "only exact destroyed tab UpdateUI removed");
            SettingsPrefix(new List<ISettingsTab> { ours }, true);
            Check(((Delegate)evt.GetValue(null)!).GetInvocationList().Length == 2, "normal-close/already removed handler remains harmless");
            SettingsPrefix(new List<ISettingsTab> { null!, other }, true);
            Check(((Delegate)evt.GetValue(null)!).GetInvocationList().Length == 1, "null tabs tolerated and next window independently removed");
        }
        finally { evt.SetValue(null, before); }
    }

    private static bool RecordMessage(string msg) { ++_messages; _message = msg; return false; }
    private static bool Skip() => false;
    private static IEnumerable<CodeInstruction> ChangedSummary(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction original in instructions)
        {
            CodeInstruction code = new(original);
            if (code.opcode == OpCodes.Ldstr && code.operand is string text && text.Contains("$inventory_logs_new"))
                code.operand = text.Replace("$inventory_logs_new", "$other_summary");
            yield return code;
        }
    }

    private static void UnlockMessages(Harmony environment)
    {
        environment.Patch(Method(typeof(Player), "Message"), prefix: new HarmonyMethod(typeof(Checks), nameof(RecordMessage)));
        var hud = Raw<MessageHud>();
        Put(hud, "m_unlockMessages", new List<GameObject> { null! });
        FieldInfo queueField = AccessTools.Field(typeof(MessageHud), "m_unlockMsgQueue");
        object queue = Activator.CreateInstance(queueField.FieldType)!; queueField.SetValue(hud, queue);
        Put(hud, "m_unlockMsgCount", 7); Player.m_localPlayer = null;
        Call(hud, "UpdateUnlockMsg", 0.02f);
        Check((int)Get(hud, "m_unlockMsgCount")! == 7 && _messages == 0, "absent player defers summary and preserves count");
        Player.m_localPlayer = Raw<Player>(); Call(hud, "UpdateUnlockMsg", 0.02f);
        Check((int)Get(hud, "m_unlockMsgCount")! == 7, "destroyed player wrapper defers summary");
        Player.m_localPlayer = Live<Player>(); Call(hud, "UpdateUnlockMsg", 0.02f);
        Check((int)Get(hud, "m_unlockMsgCount")! == 0 && _messages == 1 && _message == "7 $inventory_logs_new", "player return sends original summary exactly once");
        Call(hud, "UpdateUnlockMsg", 0.02f); Check(_messages == 1, "no duplicate summary");
        Put(hud, "m_unlockMsgCount", 2); Player.m_localPlayer = null;
        // Existing queue processing still executes: with no free display slot it must keep the entry/count.
        Type element = queueField.FieldType.GetGenericArguments()[0];
        queueField.FieldType.GetMethod("Enqueue")!.Invoke(queue, new[] { FormatterServices.GetUninitializedObject(element) });
        Put(hud, "m_unlockMessages", new List<GameObject>()); Call(hud, "UpdateUnlockMsg", 0.02f);
        Check(((ICollection)queue).Count == 1 && (int)Get(hud, "m_unlockMsgCount")! == 2, "pending queued unlock remains before summary branch");
        Player.m_localPlayer = null;
    }

    private static void RewriteContracts()
    {
        MethodInfo target = Method(typeof(MessageHud), "UpdateUnlockMsg");
        var original = PatchProcessor.GetOriginalInstructions(target);
        ILGenerator generator = new DynamicMethod("Fixture", typeof(void), Type.EmptyTypes).GetILGenerator();
        var transformed = Transpile(original, generator).ToList();
        Check(transformed.Count == original.Count + 2, "only boolean guard and branch inserted");
        int start = original.FindIndex(c => c.LoadsField(AccessTools.Field(typeof(Player), "m_localPlayer")));
        Check(original.Take(start).Select(c => c.opcode).SequenceEqual(transformed.Take(start).Select(c => c.opcode)), "earlier cleanup/queue instructions unchanged");
        Check(transformed.Skip(start + 2).Select(c => (c.opcode, c.operand)).SequenceEqual(original.Skip(start).Select(c => (c.opcode, c.operand))), "summary formatting, call and count reset remain original");
        foreach (string change in new[] { "load", "reset", "branch", "message" })
        {
            var changed = original.Select(c => new CodeInstruction(c)).ToList();
            int at = change == "load" ? start : change == "reset" ? changed.FindIndex(c => c.StoresField(AccessTools.Field(typeof(MessageHud), "m_unlockMsgCount"))) : change == "branch" ? start - 1 : changed.FindIndex(c => c.opcode == OpCodes.Ldstr && c.operand is string text && text.Contains("$inventory_logs_new"));
            changed[at].opcode = OpCodes.Nop; changed[at].operand = null;
            bool rejected = false;
            try { Transpile(changed, generator).ToList(); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "changed " + change + " contract rejects rewrite");
        }
    }
}

namespace BlastedSwimmingTarredBugFix
{
    internal static class LiquidStuckFixPlugin
    {
        internal static ManualLogSource Log { get; } = BepInEx.Logging.Logger.CreateLogSource("ObjectGuardTests");
    }
}

