using System;
using System.Collections.Generic;
using System.Globalization;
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
    internal static class LiquidStuckFixPlugin
    {
        internal static ManualLogSource Log { get; } = new("Equipment tests");
    }
}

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
        if (args.Length != 3) throw new ArgumentException("linked or final DLL, original Managed, BepInEx core");
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string root in new[] { args[1], args[2], AppDomain.CurrentDomain.BaseDirectory })
            { string path = Path.Combine(root, name); if (File.Exists(path)) return Assembly.LoadFrom(path); }
            return null;
        };
        string sandbox = Path.Combine(Path.GetTempPath(), "BlastedEquipment", Guid.NewGuid().ToString("N"));
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", F)!.Invoke(null, new object[]
        { Path.Combine(sandbox,"valheim.exe"), Path.Combine(sandbox,"BepInEx"), args[1], new[]{args[1],args[2]} });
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
    private static Type Module = null!;
    private static int assertions;
    private static float sink;
    private static int prefixCalls, postfixCalls;
    private static Func<FieldInfo, object, float> Read = null!;
    private static readonly string[] SlotNames = { "m_rightItem", "m_leftItem", "m_chestItem", "m_legItem", "m_helmetItem", "m_shoulderItem", "m_utilityItem", "m_trinketItem" };
    private static readonly MethodInfo Original = AccessTools.DeclaredMethod(typeof(Player), "UpdateModifiers");
    private static readonly FieldInfo Fields = AccessTools.DeclaredField(typeof(Player), "s_equipmentModifierSourceFields");
    private static readonly FieldInfo Values = AccessTools.DeclaredField(typeof(Player), "m_equipmentModifierValues");
    private static readonly FieldInfo[] Slots = SlotNames.Select(name => AccessTools.Field(typeof(Humanoid), name)).ToArray();
    private static T Raw<T>() where T : class => (T)FormatterServices.GetUninitializedObject(typeof(T));
    private static object? Call(string name, params object[] args) => Module.GetMethod(name, F)!.Invoke(null, args);
    private static void Check(bool ok, string label) { assertions++; if (!ok) throw new Exception(label); }
    private static int Bits(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
    private static void Enabled(bool value) => Module.GetField("_enabled", F)!.SetValue(null, value);
    private static Type? ExceptionType(Action action)
    {
        try { action(); return null; }
        catch (TargetInvocationException e) { return e.InnerException?.GetType(); }
        catch (Exception e) { return e.GetType(); }
    }

    internal static int Run(string[] args)
    {
        Assembly mod = args[0] == "linked" ? typeof(Checks).Assembly : Assembly.LoadFrom(args[0]);
        Module = mod.GetType("BlastedSwimmingTarredBugFix.EquipmentModifierOptimization", true)!;
        if (args[0] != "linked") mod.GetType("BlastedSwimmingTarredBugFix.LiquidStuckFixPlugin", true)!
            .GetProperty("Log", F)!.SetValue(null, BepInEx.Logging.Logger.CreateLogSource("Equipment tests"));
        Read = (Func<FieldInfo, object, float>)Delegate.CreateDelegate(typeof(Func<FieldInfo, object, float>), Module.GetMethod("ReadFloat", F)!);
        Check(Original.IsPrivate && Fields.IsPrivate && Values.IsPrivate, "original private declarations remain private");
        using (var hash = SHA256.Create())
            System.Console.WriteLine("Original game SHA-256: " + BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(typeof(Player).Assembly.Location))).Replace("-", ""));
        RewriteChecks();
        IsolationChecks();
        var harmony = new Harmony("blasted.tests.equipment");
        var foreign = new Harmony("blasted.tests.equipment.foreign");
        object originalFields = Fields.GetValue(null)!;
        try
        {
            foreign.Patch(Original, prefix: new HarmonyMethod(typeof(Checks), nameof(Prefix)), postfix: new HarmonyMethod(typeof(Checks), nameof(Postfix)));
            Call("Install", harmony);
            Check(Harmony.GetPatchInfo(Original).Transpilers.Any(p => p.PatchMethod.DeclaringType == Module), "original method patched under Mono");
            Differential();
            Fallbacks();
            Allocations();
            Call("Stop");
            Check(!(bool)Module.GetField("_enabled", F)!.GetValue(null)!, "Stop disables fast path");
            Check(((System.Collections.IDictionary)Module.GetField("Readers", F)!.GetValue(null)!).Count == 0, "Stop releases cached accessors");
            Call("Install", harmony);
            Check(Harmony.GetPatchInfo(Original).Transpilers.Count(p => p.PatchMethod.DeclaringType == Module) == 1, "reinstall does not duplicate retained hook");
            Call("Stop"); harmony.UnpatchSelf();
            Check(Harmony.GetPatchInfo(Original).Owners.Contains(foreign.Id), "own removal preserves foreign patches");
            Call("Install", harmony);
            Check(Harmony.GetPatchInfo(Original).Transpilers.Count(p => p.PatchMethod.DeclaringType == Module) == 1, "clean reinstall works after unpatch");
        }
        finally { Call("Stop"); harmony.UnpatchSelf(); foreign.UnpatchSelf(); Fields.SetValue(null, originalFields); }
        System.Console.WriteLine($"PASS: {assertions} checks, original DLLs and x64 Mono. Only engine object-offset/hash services substituted; no Unity gameplay run.");
        return 0;
    }

    private static void Prefix() => prefixCalls++;
    private static void Postfix() => postfixCalls++;
    private static object ReflectionRead(FieldInfo field, object target) => field.GetValue(target);
    private static IEnumerable<CodeInstruction> ChangedRead(IEnumerable<CodeInstruction> instructions)
    {
        bool first = true;
        foreach (var source in instructions)
        {
            var code = new CodeInstruction(source);
            if (first && code.operand is MethodInfo method && method.DeclaringType == typeof(FieldInfo) && method.Name == "GetValue")
            {
                code.opcode = OpCodes.Call;
                code.operand = AccessTools.DeclaredMethod(typeof(Checks), nameof(ReflectionRead));
                first = false;
            }
            yield return code;
        }
    }

    private static void IsolationChecks()
    {
        var ours = new Harmony("blasted.tests.equipment.failed");
        var foreign = new Harmony("blasted.tests.equipment.shape");
        try
        {
            foreign.Patch(Original, transpiler: new HarmonyMethod(typeof(Checks), nameof(ChangedRead)) { priority = Priority.First });
            Call("Install", ours);
            Check(!(bool)Module.GetField("_enabled", F)!.GetValue(null)!, "changed live read contract disables optimization");
            Check(Harmony.GetPatchInfo(Original).Transpilers.All(p => p.PatchMethod.DeclaringType != Module), "failed installation removes own hook");
            Check(Harmony.GetPatchInfo(Original).Owners.Contains(foreign.Id), "failed installation preserves foreign hook");
        }
        finally { Call("Stop"); ours.UnpatchSelf(); foreign.UnpatchSelf(); }
    }
    private static bool Rewrite(List<CodeInstruction> input, out List<CodeInstruction> output)
    {
        object[] args = { input, Original, null! };
        bool result = (bool)Module.GetMethod("TryRewrite", F)!.Invoke(null, args)!;
        output = (List<CodeInstruction>)args[2];
        return result;
    }

    private static void RewriteChecks()
    {
        var input = PatchProcessor.GetOriginalInstructions(Original);
        Check(Rewrite(input, out var output), "original eight reads accepted");
        Check(input.Count(c => c.opcode == OpCodes.Unbox_Any && Equals(c.operand, typeof(float))) == 8, "input instructions unmodified");
        Check(output.Count(c => c.operand is MethodInfo m && m.DeclaringType == Module && m.Name == "ReadFloat") == 8, "exactly eight reads replaced");
        Check(output.Count == input.Count, "instruction positions preserved");
        Check(Enumerable.Range(0, input.Count).Count(i => input[i].opcode != output[i].opcode || !Equals(input[i].operand, output[i].operand)) == 16, "only call and unbox pairs changed");
        int call = input.FindIndex(c => c.operand is MethodInfo m && m.DeclaringType == typeof(FieldInfo) && m.Name == "GetValue");
        List<CodeInstruction> Clone() => input.Select(c => new CodeInstruction(c)).ToList();
        var wrong = Clone(); wrong[call + 1].operand = typeof(int);
        Check(!Rewrite(wrong, out _), "changed unbox type rejected");
        wrong = Clone(); wrong[call - 2].operand = Slots[1];
        Check(!Rewrite(wrong, out _), "changed slot order rejected");
        wrong = Clone(); wrong[call].opcode = OpCodes.Nop; wrong[call].operand = null;
        Check(!Rewrite(wrong, out _), "partial read set rejected");
        wrong = Clone(); wrong[call + 1].labels.Add(new DynamicMethod("label", typeof(void), Type.EmptyTypes).GetILGenerator().DefineLabel());
        Check(!Rewrite(wrong, out _), "branch into changed stack boundary rejected");
        wrong = Clone(); wrong.Insert(0, new CodeInstruction(OpCodes.Nop));
        Check(Rewrite(wrong, out _), "unrelated leading no-op allowed");
    }

    private static void Differential()
    {
        FieldInfo[] fields = typeof(ItemDrop.ItemData.SharedData).GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(f => f.FieldType == typeof(float)).Take(3).ToArray();
        Check(fields.Length == 3, "original float fields available");
        Player player = Raw<Player>();
        var items = new ItemDrop.ItemData[8];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = Raw<ItemDrop.ItemData>(); items[i].m_shared = Raw<ItemDrop.ItemData.SharedData>();
            foreach (var f in fields) f.SetValue(items[i].m_shared, (float)(i * 2 - 7));
        }
        float[] boundary = { 0f, -0f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1e20f, -1e20f, 0.125f };
        foreach (int mask in new[] { 0, 1, 128, 85, 170, 255 })
        foreach (float value in boundary)
        {
            for (int i = 0; i < 8; i++) Slots[i].SetValue(player, (mask & (1 << i)) != 0 ? items[i] : null);
            fields[0].SetValue(items[0].m_shared, value);
            Compare(player, fields, 3, "slots/boundaries");
        }
        for (int i = 0; i < 8; i++) Slots[i].SetValue(player, items[i]);
        Compare(player, fields.Reverse().ToArray(), 3, "replaced and reordered field list");
        var mutable = (FieldInfo[])fields.Clone();
        Compare(player, mutable, 3, "initial mutable field list");
        mutable[0] = fields[2];
        Compare(player, mutable, 3, "in-place field entry replacement");
        Compare(player, fields, 4, "short field list throws at same point");
        Compare(player, null!, 3, "null field list preserves prior result");
        var nullEntry = (FieldInfo[])fields.Clone(); nullEntry[1] = null!;
        Compare(player, nullEntry, 3, "null field preserves exception");
        items[2].m_shared = null!;
        Compare(player, fields, 3, "null shared data preserves exception");
        Check(prefixCalls > 0 && postfixCalls > 0, "foreign prefix/postfix both exercised");
    }

    private static void Compare(Player player, FieldInfo[] fields, int length, string label)
    {
        int previousPrefix = prefixCalls, previousPostfix = postfixCalls;
        Fields.SetValue(null, fields);
        float[] before = Enumerable.Repeat(31f, length).ToArray(); Values.SetValue(player, before);
        Enabled(false);
        Type? expectedError = ExceptionType(() => Original.Invoke(player, null));
        float[] expected = (float[])before.Clone();
        float[] after = Enumerable.Repeat(31f, length).ToArray(); Values.SetValue(player, after);
        Enabled(true);
        Type? actualError = ExceptionType(() => Original.Invoke(player, null));
        Check(actualError == expectedError, label + " exception type");
        Check(expected.Select(Bits).SequenceEqual(after.Select(Bits)), label + " values/partial writes");
        Check(prefixCalls - previousPrefix == 2 && postfixCalls - previousPostfix == (expectedError == null ? 2 : 0), label + " foreign callbacks");
    }

    private static void Fallbacks()
    {
        var shared = Raw<ItemDrop.ItemData.SharedData>();
        FieldInfo f = typeof(ItemDrop.ItemData.SharedData).GetFields().First(x => x.FieldType == typeof(float) && !x.IsStatic);
        f.SetValue(shared, 12.5f);
        Check(Read(f, shared) == 12.5f, "typed reader reads original float");
        f.SetValue(shared, -3.25f);
        Check(Read(f, shared) == -3.25f, "field value never cached");
        FieldInfo foreign = typeof(Other).GetField(nameof(Other.Value))!;
        Check(Read(foreign, new Other()) == 8f, "unrelated target fallback");
        Check(Read(typeof(Other).GetField(nameof(Other.Static))!, shared) == 9f, "static field fallback");
        Check(Read(new OverrideField(f), shared) == 123f, "custom FieldInfo.GetValue preserved");
        Check(ExceptionType(() => Read(f, new object())) == ExceptionType(() => sink = (float)f.GetValue(new object())), "wrong target exception preserved");
        Check(ExceptionType(() => Read(f, null!)) == ExceptionType(() => sink = (float)f.GetValue(null)), "null target exception preserved");
        Check(ExceptionType(() => Read(null!, shared)) == typeof(NullReferenceException), "null field exception preserved");
    }

    private static void Allocations()
    {
        var method = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", BindingFlags.Static | BindingFlags.Public);
        if (method == null) { System.Console.WriteLine("Allocation counter unavailable; no allocation measurement claimed."); return; }
        var bytes = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), method);
        var shared = Raw<ItemDrop.ItemData.SharedData>();
        var field = typeof(ItemDrop.ItemData.SharedData).GetFields().First(f => f.FieldType == typeof(float) && !f.IsStatic);
        for (int i = 0; i < 1000; i++) sink = Read(field, shared);
        long start = bytes(); for (int i = 0; i < 10000; i++) sink = (float)field.GetValue(shared); long boxed = bytes() - start;
        start = bytes(); for (int i = 0; i < 10000; i++) sink = Read(field, shared); long typed = bytes() - start;
        Check(typed < boxed, "warmed typed float reader allocates less than reflection");
        System.Console.WriteLine($"10,000 warmed float reads: reflection={boxed} B, typed={typed} B; not a gameplay benchmark.");
    }

    private sealed class Other { public float Value = 8f; public static float Static = 9f; }
    private sealed class OverrideField(FieldInfo inner) : FieldInfo
    {
        public override object GetValue(object? obj) => 123f;
        public override FieldAttributes Attributes => inner.Attributes;
        public override RuntimeFieldHandle FieldHandle => inner.FieldHandle;
        public override Type FieldType => inner.FieldType;
        public override Type DeclaringType => inner.DeclaringType!;
        public override string Name => inner.Name;
        public override Type ReflectedType => inner.ReflectedType!;
        public override object[] GetCustomAttributes(bool inherit) => inner.GetCustomAttributes(inherit);
        public override object[] GetCustomAttributes(Type attributeType, bool inherit) => inner.GetCustomAttributes(attributeType, inherit);
        public override bool IsDefined(Type attributeType, bool inherit) => inner.IsDefined(attributeType, inherit);
        public override void SetValue(object? obj, object? value, BindingFlags invokeAttr, Binder? binder, CultureInfo? culture) => inner.SetValue(obj, value, invokeAttr, binder, culture);
    }
}

