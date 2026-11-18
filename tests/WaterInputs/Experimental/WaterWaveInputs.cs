using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx.Configuration;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

// Rejected performance experiment, deliberately excluded from the production
// mod by Compile Remove="tests/**/*.cs". No BepInPlugin entry point.
/// <summary>Exact wind-direction inputs only. No surface, time, depth or wave-result cache.</summary>
internal static class WaterWaveInputs
{
    private static readonly MethodInfo Wave = AccessTools.DeclaredMethod(typeof(WaterVolume), "CalcWave",
        new[] { typeof(Vector3), typeof(float), typeof(Vector4), typeof(float), typeof(float), typeof(float) });
    private static readonly FieldInfo Directions = AccessTools.DeclaredField(typeof(WaterVolume), "s_createWaveDirections");
    private static readonly FieldInfo Tangents = AccessTools.DeclaredField(typeof(WaterVolume), "s_createWaveTangents");
    private static readonly MethodInfo Normalize = AccessTools.DeclaredMethod(typeof(Vector2), "Normalize");
    private static readonly MethodInfo Magnitude = AccessTools.PropertyGetter(typeof(Vector2), "magnitude");
    private static readonly MethodInfo Divide = AccessTools.DeclaredMethod(typeof(Vector2), "op_Division", new[] { typeof(Vector2), typeof(float) });
    private static readonly MethodInfo Zero = AccessTools.PropertyGetter(typeof(Vector2), "zero");
    private static readonly ConstructorInfo Constructor = AccessTools.Constructor(typeof(Vector2), new[] { typeof(float), typeof(float) });
    private static readonly MethodInfo Sqrt = AccessTools.DeclaredMethod(typeof(Math), "Sqrt", new[] { typeof(double) });
    private static readonly MethodBase[] Dependencies = { Normalize, Magnitude, Divide, Zero, Constructor, Sqrt };
    private static readonly MethodInfo Rewrite = AccessTools.DeclaredMethod(typeof(WaterWaveInputs), nameof(Transpile));
    private static PatchInfo[] _states = Array.Empty<PatchInfo>();
    private static bool _enabled, _installed, _replaceFirst;
    private static int _thread;
    private static Entry _first, _second;

    private struct Entry
    {
        internal int X, Z;
        internal bool Present;
        internal Vector2 Direction, Tangent;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct FloatBits
    {
        [FieldOffset(0)] internal float Value;
        [FieldOffset(0)] internal int Bits;
    }

    internal static void Install(Harmony harmony, ConfigFile config)
    {
        if (_installed) return;
        if (!config.Bind("Runtime optimizations", "WaterWaveInputs", true,
            "Reuse exact wind-direction normalization inputs while keeping the original water heights, wave formulas and liquid callbacks. " +
            "No frame/time/depth or water-surface cache. Unknown normalization hooks keep the original path. Local setting; restart after changing it.").Value) return;
        try
        {
            ValidateDependencies();
            ValidateWave(PatchProcessor.GetOriginalInstructions(Wave));
            _states = Dependencies.Select(PatchManager.ToPatchInfo).ToArray();
            if (!Unpatched()) throw new InvalidOperationException("Another patch changes wind normalization.");
            _thread = Thread.CurrentThread.ManagedThreadId;
            harmony.Patch(Wave, transpiler: new HarmonyMethod(Rewrite) { priority = Priority.Last });
            _installed = _enabled = true;
            LiquidStuckFixPlugin.Log.LogInfo("Installed exact water wind-input reuse; wave formulas and liquid callbacks remain original.");
        }
        catch (Exception ex)
        {
            Stop();
            try { harmony.Unpatch(Wave, Rewrite); }
            catch (Exception cleanup) { LiquidStuckFixPlugin.Log.LogError("Could not roll back water wind inputs: " + cleanup.Message); }
            LiquidStuckFixPlugin.Log.LogWarning("Skipped water wind-input reuse: " + ex.Message);
        }
    }

    internal static void Stop()
    {
        _enabled = _installed = false;
        _first = _second = default;
        _replaceFirst = false;
        _states = Array.Empty<PatchInfo>();
    }

    private static bool Unpatched()
    {
        // These are live public HarmonyX records. No dictionary lookup/allocation or
        // deferred polling when a related normalization hook is registered later.
        foreach (PatchInfo info in _states)
            if ((info.prefixes.Length | info.postfixes.Length | info.transpilers.Length |
                 info.finalizers.Length | info.ilmanipulators.Length) != 0) return false;
        return true;
    }

    internal static bool TryApply(Vector4 wind, Vector2[] directions, Vector2[] tangents)
    {
        if (!_enabled || Thread.CurrentThread.ManagedThreadId != _thread || !Unpatched() ||
            directions == null || tangents == null || directions.Length == 0 || tangents.Length == 0 ||
            ReferenceEquals(directions, tangents)) return false;
        int x = new FloatBits { Value = wind.x }.Bits;
        int z = new FloatBits { Value = wind.z }.Bits;
        // NaN payloads and infinity keep every original operation. Exact bits also
        // distinguish signed zero; Unity's approximate vector equality is not used.
        if ((x & 0x7f800000) == 0x7f800000 || (z & 0x7f800000) == 0x7f800000) return false;
        Entry entry;
        if (_first.Present && _first.X == x && _first.Z == z) entry = _first;
        else if (_second.Present && _second.X == x && _second.Z == z) entry = _second;
        else
        {
            Vector2 direction = new(wind.x, wind.z);
            direction.Normalize();
            entry = new Entry { X = x, Z = z, Present = true, Direction = direction, Tangent = new Vector2(-direction.y, direction.x) };
            if (_replaceFirst) _first = entry; else _second = entry;
            _replaceFirst = !_replaceFirst;
        }
        // Only the pure, checked initial block is coalesced. Both static array writes
        // still precede the original amplitude and CreateWave calls. Related hooks or
        // malformed/aliased arrays take the untouched block, preserving its side
        // effects, ref aliasing, partial writes and exceptions.
        directions[0] = entry.Direction;
        tangents[0] = entry.Tangent;
        return true;
    }

    internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var original = instructions.ToList();
        int continuation;
        try { continuation = ValidateWave(original); }
        catch (Exception ex)
        {
            LiquidStuckFixPlugin.Log.LogWarning("Water wind-input call-site changed; keeping the current wave body: " + ex.Message);
            return original;
        }
        var result = original.Select(code => new CodeInstruction(code)).ToList();
        Label after = generator.DefineLabel();
        result[continuation].labels.Add(after);
        // Preserve the original block as the fallback, including exact array access
        // order. Prefixes/postfixes and every other CalcWave instruction still run.
        result.InsertRange(0, new[]
        {
            new CodeInstruction(OpCodes.Ldarg_3), new CodeInstruction(OpCodes.Ldsfld, Directions),
            new CodeInstruction(OpCodes.Ldsfld, Tangents),
            new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(WaterWaveInputs), nameof(TryApply))),
            new CodeInstruction(OpCodes.Brtrue, after)
        });
        return result;
    }

    internal static int ValidateWave(IEnumerable<CodeInstruction> instructions)
    {
        var original = instructions.ToList();
        var c = Compact(original);
        Require(Wave != null && Wave.IsPrivate && !Wave.IsStatic && Wave.ReturnType == typeof(float) &&
            Directions?.FieldType == typeof(Vector2[]) && Directions.IsStatic && Directions.IsPrivate &&
            Tangents?.FieldType == typeof(Vector2[]) && Tangents.IsStatic && Tangents.IsPrivate && c.Count > 35, "Water wave metadata changed.");
        OpCode[] expected = { OpCodes.Ldsfld, OpCodes.Ldc_I4_0, OpCodes.Ldelema, OpCodes.Ldarg_3, OpCodes.Ldfld, OpCodes.Stfld,
            OpCodes.Ldsfld, OpCodes.Ldc_I4_0, OpCodes.Ldelema, OpCodes.Ldarg_3, OpCodes.Ldfld, OpCodes.Stfld,
            OpCodes.Ldsfld, OpCodes.Ldc_I4_0, OpCodes.Ldelema, OpCodes.Call,
            OpCodes.Ldsfld, OpCodes.Ldc_I4_0, OpCodes.Ldelema, OpCodes.Ldsfld, OpCodes.Ldc_I4_0, OpCodes.Ldelema,
            OpCodes.Ldfld, OpCodes.Neg, OpCodes.Stfld, OpCodes.Ldsfld, OpCodes.Ldc_I4_0, OpCodes.Ldelema,
            OpCodes.Ldsfld, OpCodes.Ldc_I4_0, OpCodes.Ldelema, OpCodes.Ldfld, OpCodes.Stfld, OpCodes.Ldarg_3, OpCodes.Ldfld };
        for (int i = 0; i < expected.Length; i++) Require(c[i].opcode == expected[i], "Wind-input instruction changed at " + i + ".");
        foreach (int i in new[] { 0, 6, 12, 19, 28 }) Require(c[i].LoadsField(Directions), "Direction source changed.");
        foreach (int i in new[] { 16, 25 }) Require(c[i].LoadsField(Tangents), "Tangent source changed.");
        foreach (int i in new[] { 2, 8, 14, 18, 21, 27, 30 }) Require(Equals(c[i].operand, typeof(Vector2)), "Vector element type changed.");
        Require(c[4].LoadsField(AccessTools.Field(typeof(Vector4), "x")) && c[10].LoadsField(AccessTools.Field(typeof(Vector4), "z")) &&
            c[34].LoadsField(AccessTools.Field(typeof(Vector4), "w")) && c[15].Calls(Normalize), "Wind inputs or normalization changed.");
        foreach (int i in new[] { 5, 24, 31 }) Require(Equals(c[i].operand, AccessTools.Field(typeof(Vector2), "x")), "Direction X changed.");
        foreach (int i in new[] { 11, 22, 32 }) Require(Equals(c[i].operand, AccessTools.Field(typeof(Vector2), "y")), "Direction Y changed.");
        int continuation = original.IndexOf(c[33]);
        Require(original.Take(continuation).All(code => code.blocks.Count == 0 && code.labels.Count == 0), "Branch/exception enters wind-input block.");
        return continuation;
    }

    internal static void ValidateDependencies()
    {
        CheckOps(Compact(PatchProcessor.GetOriginalInstructions(Normalize)), new[] { OpCodes.Ldarg_0, OpCodes.Call, OpCodes.Stloc_0,
            OpCodes.Ldloc_0, OpCodes.Ldc_R4, OpCodes.Cgt, OpCodes.Stloc_1, OpCodes.Ldloc_1, OpCodes.Brfalse, OpCodes.Ldarg_0,
            OpCodes.Ldarg_0, OpCodes.Ldobj, OpCodes.Ldloc_0, OpCodes.Call, OpCodes.Stobj, OpCodes.Br, OpCodes.Ldarg_0, OpCodes.Call, OpCodes.Stobj, OpCodes.Ret });
        var n = Compact(PatchProcessor.GetOriginalInstructions(Normalize));
        Require(n[1].Calls(Magnitude) && n[13].Calls(Divide) && n[17].Calls(Zero) && n[4].LoadsConstant(1E-05f) &&
            Equals(n[11].operand, typeof(Vector2)) && Equals(n[14].operand, typeof(Vector2)) && Equals(n[18].operand, typeof(Vector2)), "Normalize operands changed.");
        Branch(n, 8, 16); Branch(n, 15, 19);
        var m = Compact(PatchProcessor.GetOriginalInstructions(Magnitude));
        CheckOps(m, new[] { OpCodes.Ldarg_0, OpCodes.Ldfld, OpCodes.Ldarg_0, OpCodes.Ldfld, OpCodes.Mul, OpCodes.Ldarg_0, OpCodes.Ldfld,
            OpCodes.Ldarg_0, OpCodes.Ldfld, OpCodes.Mul, OpCodes.Add, OpCodes.Conv_R8, OpCodes.Call, OpCodes.Conv_R4, OpCodes.Stloc_0, OpCodes.Br, OpCodes.Ldloc_0, OpCodes.Ret });
        Require(m[1].LoadsField(AccessTools.Field(typeof(Vector2), "x")) && m[3].LoadsField(AccessTools.Field(typeof(Vector2), "x")) &&
            m[6].LoadsField(AccessTools.Field(typeof(Vector2), "y")) && m[8].LoadsField(AccessTools.Field(typeof(Vector2), "y")) && m[12].Calls(Sqrt), "Magnitude operands changed.");
        Branch(m, 15, 16);
        var d = Compact(PatchProcessor.GetOriginalInstructions(Divide));
        CheckOps(d, new[] { OpCodes.Ldarg_0, OpCodes.Ldfld, OpCodes.Ldarg_1, OpCodes.Div, OpCodes.Ldarg_0, OpCodes.Ldfld, OpCodes.Ldarg_1,
            OpCodes.Div, OpCodes.Newobj, OpCodes.Stloc_0, OpCodes.Br, OpCodes.Ldloc_0, OpCodes.Ret });
        Require(d[1].LoadsField(AccessTools.Field(typeof(Vector2), "x")) && d[5].LoadsField(AccessTools.Field(typeof(Vector2), "y")) && Equals(d[8].operand, Constructor), "Division operands changed.");
        Branch(d, 10, 11);
        var z = Compact(PatchProcessor.GetOriginalInstructions(Zero));
        CheckOps(z, new[] { OpCodes.Ldsfld, OpCodes.Stloc_0, OpCodes.Br, OpCodes.Ldloc_0, OpCodes.Ret });
        FieldInfo zero = AccessTools.DeclaredField(typeof(Vector2), "zeroVector");
        Require(zero.IsStatic && zero.IsInitOnly && zero.FieldType == typeof(Vector2) && z[0].LoadsField(zero), "Zero vector changed.");
        Branch(z, 2, 3);
        var ctor = Compact(PatchProcessor.GetOriginalInstructions(Constructor));
        CheckOps(ctor, new[] { OpCodes.Ldarg_0, OpCodes.Ldarg_1, OpCodes.Stfld, OpCodes.Ldarg_0, OpCodes.Ldarg_2, OpCodes.Stfld, OpCodes.Ret });
        Require(Equals(ctor[2].operand, AccessTools.Field(typeof(Vector2), "x")) && Equals(ctor[5].operand, AccessTools.Field(typeof(Vector2), "y")), "Vector constructor changed.");
    }

    private static List<CodeInstruction> Compact(IEnumerable<CodeInstruction> instructions) => instructions.Where(c => c.opcode != OpCodes.Nop).ToList();
    private static void CheckOps(List<CodeInstruction> codes, OpCode[] ops)
    {
        Require(codes.Count == ops.Length && codes.All(c => c.blocks.Count == 0), "Normalization helper body changed.");
        for (int i = 0; i < ops.Length; i++) Require(Long(codes[i].opcode) == ops[i], "Normalization helper instruction changed at " + i + ".");
    }
    private static OpCode Long(OpCode op) => op == OpCodes.Br_S ? OpCodes.Br : op == OpCodes.Brfalse_S ? OpCodes.Brfalse : op;
    private static void Branch(List<CodeInstruction> code, int from, int to) => Require(code[from].operand is Label label && code[to].labels.Contains(label), "Normalization branch changed.");
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
