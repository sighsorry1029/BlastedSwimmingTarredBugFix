using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

// Keep every original terrain write and Save. Only omit an unnecessary *main tile*
// Poke after an exact unchanged interior snow operation with no pending rebuild.
internal static class SnowRebuildOptimization
{
    internal sealed class Frame
    {
        internal TerrainComp? Comp;
        internal Heightmap? Heightmap;
        internal bool[]? Modified, Settled;
        internal Color[]? Paint;
        internal int Width, Pitch, InputIndex, FlagIndex, Inputs, Writes;
        internal bool Eligible, DeepNorth, HasInput, HasFlag, OldFlag;
        internal Color Input;
        internal Frame? Next;

        internal void Clear()
        {
            Comp = null; Heightmap = null; Modified = null; Settled = null; Paint = null;
            Eligible = DeepNorth = HasInput = HasFlag = OldFlag = false;
            Inputs = Writes = 0;
            Next = null;
        }
    }

    internal struct Scope
    {
        internal Frame? Parent;
        internal Frame? Frame;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct FloatBits
    {
        [FieldOffset(0)] internal float Value;
        [FieldOffset(0)] internal int Bits;
    }

    private static readonly List<(MethodBase Original, MethodInfo Patch)> Installed = new();
    [ThreadStatic] private static Frame? _current;
    [ThreadStatic] private static Frame? _free;
    private static bool _enabled;
    private static MethodBase[] _dependencies = Array.Empty<MethodBase>();
    private static PatchInfo[] _livePatches = Array.Empty<PatchInfo>();
    private static string? _owner;
    private static AccessTools.FieldRef<TerrainComp, Heightmap> _heightmap = null!;
    private static AccessTools.FieldRef<TerrainComp, bool[]> _modified = null!;
    private static readonly FieldInfo? SnowSettledField = typeof(TerrainComp).GetField("m_snowSettled",
        BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic);
    private static AccessTools.FieldRef<TerrainComp, bool[]>? _snowSettled;
    private static AccessTools.FieldRef<TerrainComp, Color[]> _paint = null!;
    private static AccessTools.FieldRef<TerrainComp, int> _width = null!;
    private static AccessTools.FieldRef<TerrainComp, int> _pitch = null!;

    // Normalized contracts of the original client and server methods. The two layouts
    // have different paint writes and different grass-reset gates in DoOperation.
    // No assembly hash/MVID/token/branch offset is a runtime allow condition.
    internal const string OperationContract = "4AB8C27D78D50C00087066653D7B4754BBA3BCD1BEA2D1CCD90F3270BAA921E9";
    internal const string InternalOperationContract = "876A2330A4ED8C0B5C25EBDF650CB71EE18E249043EA087AA5207A664AD0026D";
    internal const string MaskContract = "5AC335255A27488D4768449C07CA20323363D9D1FD2F54FE612BA1F07AAB18B1";
    internal const string PaintContract = "7CF23038D613CA1ABAC53079BCE953ACBC75124E1A5E59FE924055E6F93F4392";
    internal const string SettledPaintContract = "806B7F67F0B99A94CF0C602A5CD93F66CB6EAF45033732520F1C3D3EB2511AE9";
    internal const string SettledOperationContract = "5F6C4B4940AD9ED254DE4A9470D579D8EECCA1CC028E3FDB47B8D4F6E1FDC9AA";
    private static string ExpectedPaint => SnowSettledField == null ? PaintContract : SettledPaintContract;
    private static string ExpectedOperation => SnowSettledField == null ? OperationContract : SettledOperationContract;
    internal const string PokeContract = "514713BC0E2FF0913FDC7DFBC759C3747E0EA71FF3E343429A66BCC109EB45AA";
    internal const string RequestContract = "5857E456D196418F588DFC9DC5777604932E91F13323FE3B980CF07E98524DC4";

    internal static void Install(Harmony harmony)
    {
        if (_enabled || Installed.Count != 0) return;
        try
        {
            PrepareAccessors();
            _owner = harmony.Id;
            MethodInfo operation = Method("DoOperation");
            MethodInfo paint = Method("PaintCleared");
            RequireContract(Method("InternalDoOperation"), InternalOperationContract);
            RequireContract(MaskMethod(), MaskContract);
            RequireContract(PokeMethod(), PokeContract);
            RequireContract(RequestMethod(), RequestContract);
            Patch(harmony, paint, nameof(PaintTranspile), HarmonyPatchType.Transpiler);
            Patch(harmony, operation, nameof(OperationTranspile), HarmonyPatchType.Transpiler);
            Patch(harmony, operation, nameof(Begin), HarmonyPatchType.Prefix);
            Patch(harmony, operation, nameof(Finish), HarmonyPatchType.Finalizer);
            _enabled = true;
            LiquidStuckFixPlugin.Log.LogInfo("Installed exact unchanged snow rebuild suppression (original saves retained).");
        }
        catch (Exception ex)
        {
            Stop();
            foreach (var hook in Installed.AsEnumerable().Reverse())
            {
                try { harmony.Unpatch(hook.Original, hook.Patch); }
                catch (Exception cleanup) { LiquidStuckFixPlugin.Log.LogWarning("Snow hook rollback: " + cleanup.Message); }
            }
            Installed.Clear();
            LiquidStuckFixPlugin.Log.LogWarning("Unchanged snow rebuild optimization skipped: " + ex.Message);
        }
    }

    internal static void Stop()
    {
        _enabled = false;
        if (_current != null) _current.Eligible = false;
        _free = null;
    }

    internal static void PrepareAccessors()
    {
        // Check the pair before installing either hook. Transpilers also check their
        // actual input, which can include another mod's rewrite.
        RequireContract(Method("PaintCleared"), ExpectedPaint);
        RequireContract(Method("DoOperation"), ExpectedOperation);
        _snowSettled = SnowSettledField == null ? null : AccessTools.FieldRefAccess<TerrainComp, bool[]>(SnowSettledField);
        _heightmap = AccessTools.FieldRefAccess<TerrainComp, Heightmap>("m_hmap");
        _modified = AccessTools.FieldRefAccess<TerrainComp, bool[]>("m_modifiedPaint");
        _paint = AccessTools.FieldRefAccess<TerrainComp, Color[]>("m_paintMask");
        _width = AccessTools.FieldRefAccess<TerrainComp, int>("m_width");
        _pitch = AccessTools.FieldRefAccess<TerrainComp, int>("m_pitch");
        _dependencies = new MethodBase[]
        {
            Method("DoOperation"), Method("InternalDoOperation"), Method("PaintCleared"), MaskMethod(),
            AccessTools.DeclaredMethod(typeof(TerrainComp), "Save", new[] { typeof(bool) }), PokeMethod(), RequestMethod()
        };
        _livePatches = _dependencies.Select(PatchManager.ToPatchInfo).ToArray();
    }

    internal static void Begin(TerrainComp __instance, TerrainOp.Settings __2, bool __runOriginal, out Scope __state)
    {
        __state = new Scope { Parent = _current };
        if (_current != null) _current.Eligible = false; // Nested work cannot certify its caller unchanged.
        _current = null;
        if (!_enabled || !__runOriginal || __2 == null || !__2.m_paintCleared ||
            __2.m_level || __2.m_raise || __2.m_smooth || __2.m_paintType != TerrainModifier.PaintType.Cultivate || !ContractUnpatched())
            return;
        try
        {
            Heightmap heightmap = _heightmap(__instance);
            if (ReferenceEquals(heightmap, null) || heightmap.m_doLateUpdate != 0) return;
            bool[] modified = _modified(__instance);
            Color[] paint = _paint(__instance);
            bool[]? settled = _snowSettled?.Invoke(__instance);
            int width = _width(__instance), pitch = _pitch(__instance);
            if (width < 2 || pitch != width + 1 || modified == null || paint == null ||
                modified.Length != paint.Length || (long)pitch * pitch != paint.Length ||
                (_snowSettled != null && (settled == null || settled.Length != paint.Length))) return;
            Frame frame = _free ?? new Frame();
            _free = frame.Next;
            frame.Clear();
            frame.Comp = __instance; frame.Heightmap = heightmap;
            frame.Modified = modified; frame.Paint = paint; frame.Settled = settled;
            frame.Width = width; frame.Pitch = pitch; frame.Eligible = true;
            __state.Frame = _current = frame;
        }
        catch { /* Optional proof unavailable: the original request remains. */ }
    }

    internal static Exception? Finish(Exception? __exception, Scope __state)
    {
        _current = __state.Parent;
        Frame? frame = __state.Frame;
        if (frame != null)
        {
            frame.Clear();
            if (_enabled) { frame.Next = _free; _free = frame; }
        }
        return __exception;
    }

    internal static void ObserveRegion(bool deepNorth)
    {
        if (_current != null)
        {
            _current.DeepNorth = deepNorth;
            if (!deepNorth) _current.Eligible = false;
        }
    }

    internal static void ObserveIndex(int index)
    {
        Frame? frame = _current;
        if (frame == null || !frame.Eligible) return;
        if (frame.HasInput || frame.HasFlag) frame.Eligible = false;
        frame.InputIndex = index;
    }

    internal static void ObserveInput(Color input)
    {
        Frame? frame = _current;
        if (frame == null || !frame.Eligible) return;
        frame.Input = input; frame.HasInput = true; frame.Inputs++;
    }

    internal static void WriteModified(bool[] array, int index, bool value)
    {
        Frame? frame = _current;
        if (frame != null && frame.Eligible)
        {
            if (!ReferenceEquals(array, frame.Modified) || !value || (uint)index >= array.Length ||
                !frame.HasInput || frame.InputIndex != index || frame.HasFlag)
                frame.Eligible = false;
            else
            {
                frame.OldFlag = array[index]; frame.FlagIndex = index; frame.HasFlag = true;
                // The verified new paint loop clears this cell's settled flag immediately
                // after the modified write. Leave that native store in place for snow recovery.
                if (!frame.OldFlag || (frame.Settled != null && frame.Settled[index])) frame.Eligible = false;
            }
        }
        array[index] = value;
    }

    internal static void WritePaint(Color[] array, int index, Color value)
    {
        Frame? frame = _current;
        if (frame != null && frame.Eligible)
        {
            if (!ReferenceEquals(array, frame.Paint) || (uint)index >= array.Length ||
                !frame.DeepNorth || !frame.HasInput || !frame.HasFlag || frame.FlagIndex != index || frame.InputIndex != index ||
                !frame.OldFlag || !SameColor(frame.Input, value) || !SameColor(array[index], value) ||
                index % frame.Pitch == 0 || index % frame.Pitch == frame.Width ||
                index / frame.Pitch == 0 || index / frame.Pitch == frame.Width)
                frame.Eligible = false;
            else frame.Writes++;
            frame.HasInput = frame.HasFlag = false;
        }
        array[index] = value;
    }

    internal static bool SameColor(Color a, Color b) => SameFloat(a.r, b.r) && SameFloat(a.g, b.g) &&
        SameFloat(a.b, b.b) && SameFloat(a.a, b.a);

    private static bool SameFloat(float a, float b) => !float.IsNaN(a) && !float.IsInfinity(a) &&
        !float.IsNaN(b) && !float.IsInfinity(b) && new FloatBits { Value = a }.Bits == new FloatBits { Value = b }.Bits;

    internal static bool CanSkip(Heightmap heightmap, int delayed, bool paintOnly)
    {
        Frame? frame = _current;
        if (!_enabled || frame == null || !frame.Eligible || !frame.DeepNorth || frame.Writes == 0 ||
            frame.Writes != frame.Inputs || frame.HasInput || frame.HasFlag || delayed != 1 || !paintOnly ||
            !ReferenceEquals(frame.Heightmap, heightmap) || heightmap.m_doLateUpdate != 0 || !ContractUnpatched()) return false;
        try
        {
            return ReferenceEquals(_heightmap(frame.Comp!), heightmap) && ReferenceEquals(_paint(frame.Comp!), frame.Paint) &&
                   ReferenceEquals(_modified(frame.Comp!), frame.Modified) && ReferenceEquals(_snowSettled?.Invoke(frame.Comp!), frame.Settled) &&
                   _width(frame.Comp!) == frame.Width && _pitch(frame.Comp!) == frame.Pitch;
        }
        catch { return false; }
    }

    internal static void PokeIfChanged(Heightmap heightmap, int delayed, bool paintOnly)
    {
        if (!CanSkip(heightmap, delayed, paintOnly)) heightmap.Poke(delayed, paintOnly);
    }

    private static bool ContractUnpatched()
    {
        // HarmonyX retains the public live PatchInfo and replaces its arrays on
        // registration/removal. Cache those objects once: no per-operation lookup,
        // dictionary lock, reflection/IL scan or allocating Patches wrapper.
        for (int index = 0; index < _dependencies.Length; index++)
        {
            MethodBase method = _dependencies[index];
            PatchInfo info = _livePatches[index];
            if (info.ilmanipulators.Length != 0 || !OnlyOurs(method, info.prefixes) ||
                !OnlyOurs(method, info.postfixes) || !OnlyOurs(method, info.transpilers) || !OnlyOurs(method, info.finalizers))
                return false;
        }
        return true;
    }

    private static bool OnlyOurs(MethodBase target, Patch[] patches)
    {
        foreach (Patch patch in patches)
        {
            if (patch.owner != _owner) return false;
            bool known = false;
            foreach (var installed in Installed)
                if (installed.Original == target && installed.Patch == patch.PatchMethod) { known = true; break; }
            if (!known) return false;
        }
        return true;
    }

    internal static IEnumerable<CodeInstruction> OperationTranspile(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> codes = instructions.Select(c => new CodeInstruction(c)).ToList();
        if (Fingerprint(codes) != ExpectedOperation) throw new InvalidOperationException("TerrainComp.DoOperation contract changed.");
        MethodInfo poke = AccessTools.Method(typeof(Heightmap), nameof(Heightmap.Poke), new[] { typeof(int), typeof(bool) });
        CodeInstruction site = codes.Single(c => c.Calls(poke));
        site.opcode = OpCodes.Call;
        site.operand = AccessTools.Method(typeof(SnowRebuildOptimization), nameof(PokeIfChanged));
        return codes;
    }

    internal static IEnumerable<CodeInstruction> PaintTranspile(IEnumerable<CodeInstruction> instructions)
    {
        var source = instructions.ToList();
        if (Fingerprint(source) != ExpectedPaint) throw new InvalidOperationException("TerrainComp.PaintCleared behavior contract changed.");
        var nonNops = source.Where(c => c.opcode != OpCodes.Nop).ToList();
        MethodInfo mask = MaskMethod();
        RequireContract(mask, MaskContract);
        FieldInfo modified = AccessTools.Field(typeof(TerrainComp), "m_modifiedPaint");
        FieldInfo paint = AccessTools.Field(typeof(TerrainComp), "m_paintMask");
        MethodInfo region = AccessTools.Method(typeof(WorldGenerator), "IsDeepnorth", new[] { typeof(float), typeof(float) });
        int regionIndex = nonNops.FindIndex(c => c.Calls(region));
        int[] masks = Enumerable.Range(0, nonNops.Count).Where(i => nonNops[i].Calls(mask)).ToArray();
        int[] flagStores = Enumerable.Range(0, nonNops.Count).Where(i => nonNops[i].opcode == OpCodes.Stelem_I1).ToArray();
        int[] colorStores = Enumerable.Range(0, nonNops.Count).Where(i => nonNops[i].opcode == OpCodes.Stelem && Equals(nonNops[i].operand, typeof(Color))).ToArray();
        if (regionIndex < 0 || nonNops.Count(c => c.Calls(region)) != 1 || masks.Length != 3 ||
            flagStores.Length != (SnowSettledField == null ? 1 : 2) || colorStores.Length != 1 || nonNops.Any(c => c.blocks.Count != 0))
            throw new InvalidOperationException("TerrainComp.PaintCleared read/write anchors changed.");
        int input = masks[2], flag = flagStores[0], color = colorStores[0];
        int lastFlag = flagStores[flagStores.Length - 1];
        if (SnowSettledField != null && (lastFlag != flag + 5 || nonNops[flag + 1].opcode != OpCodes.Ldarg_0 ||
            !nonNops[flag + 2].LoadsField(SnowSettledField) || LocalIndex(nonNops[flag + 3]) != LocalIndex(nonNops[flag - 2]) ||
            !nonNops[flag + 4].LoadsConstant(0)))
            throw new InvalidOperationException("TerrainComp.PaintCleared snow-settled write changed.");
        if (input >= flag || lastFlag + 6 != color || flag < 4 ||
            nonNops[input + 1].opcode != OpCodes.Stfld || !(nonNops[input + 1].operand is FieldInfo inputField) || inputField.FieldType != typeof(Color) ||
            !nonNops[flag - 1].LoadsConstant(1) || !nonNops[flag - 3].LoadsField(modified) ||
            nonNops[flag - 4].opcode != OpCodes.Ldarg_0 || nonNops[lastFlag + 1].opcode != OpCodes.Ldarg_0 ||
            !nonNops[lastFlag + 2].LoadsField(paint) || nonNops[color - 1].opcode != OpCodes.Ldfld || !Equals(nonNops[color - 1].operand, inputField) ||
            LocalIndex(nonNops[input - 1]) < 0 || LocalIndex(nonNops[input - 1]) != LocalIndex(nonNops[flag - 2]) ||
            LocalIndex(nonNops[input - 1]) != LocalIndex(nonNops[lastFlag + 3]))
            throw new InvalidOperationException("TerrainComp.PaintCleared main-cell store shape changed.");
        // Validate the actual Deep North/Cultivate gate immediately following IsDeepnorth.
        if (!IsBranch(nonNops[regionIndex + 1], OpCodes.Brfalse) || nonNops[regionIndex + 4].opcode != OpCodes.Ldfld ||
            !Equals(nonNops[regionIndex + 4].operand, AccessTools.Field(typeof(TerrainOp.Settings), "m_paintType")) ||
            !nonNops[regionIndex + 5].LoadsConstant((int)TerrainModifier.PaintType.Cultivate) || nonNops[regionIndex + 6].opcode != OpCodes.Ceq)
            throw new InvalidOperationException("Snow paint eligibility gate changed.");
        var result = new List<CodeInstruction>();
        foreach (CodeInstruction original in source)
        {
            CodeInstruction code = new(original);
            if (ReferenceEquals(original, nonNops[input]))
            {
                var first = new CodeInstruction(OpCodes.Dup);
                first.labels.AddRange(code.labels); code.labels.Clear();
                result.Add(first);
                result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SnowRebuildOptimization), nameof(ObserveIndex))));
            }
            if (ReferenceEquals(original, nonNops[flag])) { code.opcode = OpCodes.Call; code.operand = AccessTools.Method(typeof(SnowRebuildOptimization), nameof(WriteModified)); }
            if (ReferenceEquals(original, nonNops[color])) { code.opcode = OpCodes.Call; code.operand = AccessTools.Method(typeof(SnowRebuildOptimization), nameof(WritePaint)); }
            result.Add(code);
            if (ReferenceEquals(original, nonNops[input]) || ReferenceEquals(original, nonNops[regionIndex]))
            {
                result.Add(new CodeInstruction(OpCodes.Dup));
                result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SnowRebuildOptimization),
                    ReferenceEquals(original, nonNops[input]) ? nameof(ObserveInput) : nameof(ObserveRegion))));
            }
        }
        return result;
    }

    private static bool IsBranch(CodeInstruction code, OpCode op) => code.opcode == op || code.opcode.Name == op.Name + ".s";
    private static int LocalIndex(CodeInstruction c)
    {
        if (c.opcode == OpCodes.Ldloc_0) return 0;
        if (c.opcode == OpCodes.Ldloc_1) return 1;
        if (c.opcode == OpCodes.Ldloc_2) return 2;
        if (c.opcode == OpCodes.Ldloc_3) return 3;
        if (c.opcode != OpCodes.Ldloc && c.opcode != OpCodes.Ldloc_S) return -1;
        return c.operand is LocalVariableInfo l ? l.LocalIndex : Convert.ToInt32(c.operand, CultureInfo.InvariantCulture);
    }

    internal static MethodInfo Method(string name) => AccessTools.DeclaredMethod(typeof(TerrainComp), name,
        new[] { typeof(Vector3), typeof(Vector3), typeof(TerrainOp.Settings) }) ?? throw new MissingMethodException(name);
    internal static MethodInfo MaskMethod() => typeof(TerrainComp).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
        .Single(m => m.Name.Contains("g__getMask|") && m.ReturnType == typeof(Color) && m.GetParameters().Select(p => p.ParameterType)
            .SequenceEqual(new[] { typeof(Heightmap), typeof(TerrainComp), typeof(int), typeof(int), typeof(int) }));
    internal static MethodInfo PokeMethod() => AccessTools.DeclaredMethod(typeof(Heightmap), "Poke", new[] { typeof(int), typeof(bool) });
    internal static MethodInfo RequestMethod() => AccessTools.DeclaredMethod(typeof(Heightmap), "TrySetPaintOnlyRequest", new[] { typeof(bool) });

    private static void RequireContract(MethodInfo method, string expected)
    {
        if (Fingerprint(PatchProcessor.GetOriginalInstructions(method)) != expected)
            throw new InvalidOperationException(method.Name + " original behavior contract changed.");
    }

    internal static string Fingerprint(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> all = instructions.ToList();
        List<CodeInstruction> codes = all.Where(c => c.opcode != OpCodes.Nop).ToList();
        var labels = new Dictionary<Label, int>();
        int cursor = 0;
        foreach (CodeInstruction code in all)
        {
            foreach (Label label in code.labels) labels[label] = cursor;
            if (code.opcode != OpCodes.Nop) cursor++;
        }
        var text = new StringBuilder();
        foreach (CodeInstruction code in codes)
        {
            if (code.blocks.Count != 0)
                throw new InvalidOperationException("Unexpected exception region in snow behavior contract.");
            string op = code.opcode.Name!;
            if (code.opcode.FlowControl == FlowControl.Branch || code.opcode.FlowControl == FlowControl.Cond_Branch)
                op = op.EndsWith(".s", StringComparison.Ordinal) ? op.Substring(0, op.Length - 2) : op;
            object? operand = code.operand;
            string value = operand switch
            {
                Label label => labels[label].ToString(CultureInfo.InvariantCulture),
                Label[] targets => string.Join(",", targets.Select(t => labels[t])),
                FieldInfo field => field.DeclaringType!.FullName + "." + field.Name + ":" + field.FieldType.FullName,
                MethodBase method => method.DeclaringType!.FullName + "::" + method.Name + "(" + string.Join(",", method.GetParameters().Select(p => p.ParameterType.FullName)) + ")",
                LocalVariableInfo local => local.LocalIndex.ToString(CultureInfo.InvariantCulture),
                Type type => type.FullName!,
                null => "",
                _ => Convert.ToString(operand, CultureInfo.InvariantCulture) ?? ""
            };
            // Ignore compiler-generated enclosing method ordinals; retain helper
            // names, closure roles and actual member/parameter types.
            value = Regex.Replace(value, @"<>c__DisplayClass\d+_", "<>c__DisplayClass_");
            value = Regex.Replace(value, @"(g__[^|]+)\|\d+_\d+", "$1");
            text.Append(op).Append('|').Append(value).Append('\n');
        }
        using SHA256 hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()))).Replace("-", "");
    }

    private static void Patch(Harmony harmony, MethodInfo target, string name, HarmonyPatchType kind)
    {
        MethodInfo patch = AccessTools.DeclaredMethod(typeof(SnowRebuildOptimization), name);
        Installed.Add((target, patch));
        HarmonyMethod hm = new(patch) { priority = Priority.Last };
        switch (kind)
        {
            case HarmonyPatchType.Prefix: harmony.Patch(target, prefix: hm); break;
            case HarmonyPatchType.Transpiler: harmony.Patch(target, transpiler: hm); break;
            case HarmonyPatchType.Finalizer: harmony.Patch(target, finalizer: hm); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }
}
