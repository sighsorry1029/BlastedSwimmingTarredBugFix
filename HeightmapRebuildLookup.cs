using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

/// <summary>One live scan for the queued-rebuild question; no terrain index or retained tile cache.</summary>
internal static class HeightmapRebuildLookup
{
    private static readonly MethodInfo Query = Required("HaveQueuedRebuild", typeof(Vector3), typeof(float));
    private static readonly MethodInfo Range = Required("FindHeightmap", typeof(Vector3), typeof(float), typeof(List<Heightmap>));
    private static readonly MethodInfo All = Required("GetAllHeightmaps");
    private static readonly MethodInfo Inside = Required("IsPointInside", typeof(Vector3), typeof(float));
    private static readonly MethodInfo Queued = Required("HaveQueuedRebuild");
    private static readonly MethodInfo Rewrite = AccessTools.DeclaredMethod(typeof(HeightmapRebuildLookup), nameof(Transpile));
    private static readonly MethodBase[] Dependencies = { Query, Range, All, Inside, Queued };
    private static PatchInfo[] _states = Array.Empty<PatchInfo>();
    private static Patch? _ownQueryPatch;
    private static List<Heightmap>? _scratch;
    private static bool _enabled, _installed, _warned;
    private static string? _owner;

    internal static void Install(Harmony harmony)
    {
        if (_installed) return;
        try
        {
            ValidateDependencies();
            _scratch = (List<Heightmap>)AccessTools.DeclaredField(typeof(Heightmap), "s_tempHmaps").GetValue(null);
            _owner = harmony.Id;
            // HarmonyX's public get-or-create API returns the live PatchInfo. The
            // installed implementation retains it while patch/unpatch replaces its
            // arrays. Creating an empty record does not install a detour.
            _states = Dependencies.Select(PatchManager.ToPatchInfo).ToArray();
            harmony.Patch(Query, transpiler: new HarmonyMethod(Rewrite) { priority = Priority.Last });
            _ownQueryPatch = _states[0].transpilers.Single(patch => patch.owner == _owner && patch.PatchMethod == Rewrite);
            _installed = true;
            _enabled = true;
            _warned = false;
            LiquidStuckFixPlugin.Log.LogInfo("Installed live Heightmap queued-rebuild lookup optimization.");
        }
        catch (Exception ex)
        {
            _enabled = false;
            try { harmony.Unpatch(Query, Rewrite); }
            catch (Exception cleanup) { LiquidStuckFixPlugin.Log.LogError("Could not roll back terrain lookup: " + cleanup.Message); }
            LiquidStuckFixPlugin.Log.LogWarning("Skipped terrain lookup optimization: " + ex.Message);
        }
    }

    // The plugin removes this module's dedicated Harmony patches after Stop.
    internal static void Stop()
    {
        _enabled = false; _installed = false; _owner = null; _warned = false;
        _states = Array.Empty<PatchInfo>(); _ownQueryPatch = null; _scratch = null;
    }

    internal static bool TryQuery(Vector3 point, float radius, out bool result)
    {
        result = false;
        if (!_enabled || !ContractUnpatched()) return false;
        // A preceding original/fallback query may have left old tiles here. Keep
        // its original Clear so the unused scratch list cannot retain past worlds.
        _scratch!.Clear();
        // GetAllHeightmaps exposes the ORIGINAL live list. foreach retains List's
        // version checks and original ordering; boundary/radius rules remain game code.
        foreach (Heightmap heightmap in Heightmap.GetAllHeightmaps())
        {
            if (heightmap.IsPointInside(point, radius) && heightmap.HaveQueuedRebuild())
            {
                result = true;
                return true;
            }
        }
        return true;
    }

    private static bool ContractUnpatched()
    {
        // Read the live public arrays, not Harmony.GetPatchInfo's allocating wrapper
        // or five locked dictionary lookups per query. Late registrations immediately
        // fall back; no polling window, private Harmony field, or runtime IL scan.
        for (int i = 0; i < _states.Length; i++)
        {
            PatchInfo info = _states[i];
            bool foreign = info.prefixes.Length != 0 || info.postfixes.Length != 0 ||
                           info.finalizers.Length != 0 || info.ilmanipulators.Length != 0;
            foreach (Patch patch in info.transpilers)
                if (i != 0 || !ReferenceEquals(patch, _ownQueryPatch)) foreign = true;
            if (!foreign) continue;
            if (!_warned)
            {
                _warned = true;
                LiquidStuckFixPlugin.Log.LogInfo("Terrain queued-rebuild lookup uses the original path while related Harmony hooks are present.");
            }
            return false;
        }
        return true;
    }

    internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var original = instructions.ToList();
        ValidateQuery(original);
        var result = original.Select(code => new CodeInstruction(code)).ToList();
        LocalBuilder answer = generator.DeclareLocal(typeof(bool));
        Label fallback = generator.DefineLabel();
        result[0].labels.Add(fallback);
        result.InsertRange(0, new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(OpCodes.Ldloca, answer),
            new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(HeightmapRebuildLookup), nameof(TryQuery))),
            new CodeInstruction(OpCodes.Brfalse, fallback), new CodeInstruction(OpCodes.Ldloc, answer),
            new CodeInstruction(OpCodes.Ret)
        });
        // Original instructions and exception regions remain the fallback body.
        // Harmony prefixes/postfixes still wrap this body; a skipped original never enters it.
        return result;
    }

    internal static void ValidateDependencies()
    {
        ValidateRange(PatchProcessor.GetOriginalInstructions(Range));
        var all = Compact(PatchProcessor.GetOriginalInstructions(All));
        FieldInfo registry = AccessTools.DeclaredField(typeof(Heightmap), "s_heightmaps");
        Require(registry?.FieldType == typeof(List<Heightmap>) && all.Count == 2 && all[0].LoadsField(registry) && all[1].opcode == OpCodes.Ret,
            "GetAllHeightmaps no longer exposes the original registry.");
        var queued = Compact(PatchProcessor.GetOriginalInstructions(Queued));
        FieldInfo pending = AccessTools.DeclaredField(typeof(Heightmap), "m_doLateUpdate");
        Require(pending?.FieldType == typeof(int) && queued.Count == 5 && queued[0].opcode == OpCodes.Ldarg_0 &&
            queued[1].LoadsField(pending) && queued[2].LoadsConstant(2) && queued[3].opcode == OpCodes.Ceq && queued[4].opcode == OpCodes.Ret,
            "HaveQueuedRebuild no longer reads the original pending flag.");
    }

    internal static void ValidateQuery(IEnumerable<CodeInstruction> instructions)
    {
        var c = Compact(instructions);
        // Some C# compilers keep the foreach item in a local instead of leaving
        // Current on the stack. Accept only that exact, side-effect-free copy.
        if (c.Count == 31)
        {
            Require(c[12].opcode == OpCodes.Stloc_1 && c[13].opcode == OpCodes.Ldloc_1 &&
                c[12].labels.Count == 0 && c[13].labels.Count == 0 && c[12].blocks.Count == 0 && c[13].blocks.Count == 0 &&
                c[17].opcode == OpCodes.Stloc_2 && c[29].opcode == OpCodes.Ldloc_2, "Unexpected terrain temporary locals.");
            c.RemoveRange(12, 2);
            c[15] = new CodeInstruction(c[15]) { opcode = OpCodes.Stloc_1 };
            c[27] = new CodeInstruction(c[27]) { opcode = OpCodes.Ldloc_1 };
        }
        FieldInfo scratch = AccessTools.DeclaredField(typeof(Heightmap), "s_tempHmaps");
        Require(c.Count == 29 && scratch?.FieldType == typeof(List<Heightmap>) && scratch.IsStatic && scratch.IsInitOnly, "Queued-rebuild body changed.");
        CheckOps(c, new[] { OpCodes.Ldsfld, OpCodes.Callvirt, OpCodes.Ldarg_0, OpCodes.Ldarg_1, OpCodes.Ldsfld, OpCodes.Call,
            OpCodes.Ldsfld, OpCodes.Callvirt, OpCodes.Stloc_0, OpCodes.Br, OpCodes.Ldloca_S, OpCodes.Call, OpCodes.Callvirt,
            OpCodes.Brfalse, OpCodes.Ldc_I4_1, OpCodes.Stloc_1, OpCodes.Leave, OpCodes.Ldloca_S, OpCodes.Call,
            OpCodes.Brtrue, OpCodes.Leave, OpCodes.Ldloca_S, OpCodes.Constrained, OpCodes.Callvirt, OpCodes.Endfinally,
            OpCodes.Ldc_I4_0, OpCodes.Ret, OpCodes.Ldloc_1, OpCodes.Ret });
        Require(c[0].LoadsField(scratch) && c[4].LoadsField(scratch) && c[6].LoadsField(scratch) &&
            c[1].Calls(AccessTools.DeclaredMethod(typeof(List<Heightmap>), "Clear")) && c[5].Calls(Range) && c[12].Calls(Queued), "Queued-rebuild calls changed.");
        CheckEnumerator(c, 7, 11, 18, 22, 23, new[] { 10, 17, 21 });
        CheckBranch(c, 9, 17); CheckBranch(c, 13, 17); CheckBranch(c, 16, 27); CheckBranch(c, 19, 10); CheckBranch(c, 20, 25);
        CheckRegions(c, 9, 21, 24);
    }

    internal static void ValidateRange(IEnumerable<CodeInstruction> instructions)
    {
        var c = Compact(instructions);
        FieldInfo registry = AccessTools.DeclaredField(typeof(Heightmap), "s_heightmaps");
        Require(c.Count == 24 && registry?.FieldType == typeof(List<Heightmap>), "Heightmap range body changed.");
        CheckOps(c, new[] { OpCodes.Ldsfld, OpCodes.Callvirt, OpCodes.Stloc_0, OpCodes.Br, OpCodes.Ldloca_S, OpCodes.Call,
            OpCodes.Stloc_1, OpCodes.Ldloc_1, OpCodes.Ldarg_0, OpCodes.Ldarg_1, OpCodes.Callvirt, OpCodes.Brfalse,
            OpCodes.Ldarg_2, OpCodes.Ldloc_1, OpCodes.Callvirt, OpCodes.Ldloca_S, OpCodes.Call, OpCodes.Brtrue,
            OpCodes.Leave, OpCodes.Ldloca_S, OpCodes.Constrained, OpCodes.Callvirt, OpCodes.Endfinally, OpCodes.Ret });
        Require(c[0].LoadsField(registry) && c[10].Calls(Inside) &&
            c[14].Calls(AccessTools.DeclaredMethod(typeof(List<Heightmap>), "Add")), "Heightmap range calls changed.");
        CheckEnumerator(c, 1, 5, 16, 20, 21, new[] { 4, 15, 19 });
        CheckBranch(c, 3, 15); CheckBranch(c, 11, 15); CheckBranch(c, 17, 4); CheckBranch(c, 18, 23);
        CheckRegions(c, 3, 19, 22);
    }

    private static void CheckEnumerator(List<CodeInstruction> c, int get, int current, int next, int constrained, int dispose, int[] addresses)
    {
        Type enumerator = typeof(List<Heightmap>.Enumerator);
        Require(c[get].Calls(AccessTools.DeclaredMethod(typeof(List<Heightmap>), "GetEnumerator")) &&
            c[current].Calls(AccessTools.PropertyGetter(enumerator, "Current")) && c[next].Calls(AccessTools.DeclaredMethod(enumerator, "MoveNext")) &&
            Equals(c[constrained].operand, enumerator) && c[dispose].Calls(AccessTools.DeclaredMethod(typeof(IDisposable), "Dispose")), "Terrain enumeration changed.");
        foreach (int address in addresses)
        {
            object operand = c[address].operand;
            int index = operand is LocalVariableInfo local ? local.LocalIndex : Convert.ToInt32(operand);
            Require(index == 0, "Terrain enumerator local changed.");
        }
    }

    private static void CheckRegions(List<CodeInstruction> c, int begin, int finallyStart, int end)
    {
        for (int i = 0; i < c.Count; i++)
        {
            ExceptionBlockType? expected = i == begin ? ExceptionBlockType.BeginExceptionBlock : i == finallyStart ? ExceptionBlockType.BeginFinallyBlock : i == end ? ExceptionBlockType.EndExceptionBlock : null;
            Require(c[i].blocks.Count == (expected.HasValue ? 1 : 0) && (!expected.HasValue || c[i].blocks[0].blockType == expected.Value), "Terrain exception region changed.");
        }
    }

    private static void CheckOps(List<CodeInstruction> c, OpCode[] expected)
    {
        for (int i = 0; i < c.Count; i++) Require(LongBranch(c[i].opcode) == expected[i], "Terrain instruction changed at " + i + ".");
    }

    private static OpCode LongBranch(OpCode op)
    {
        if (op == OpCodes.Br_S) return OpCodes.Br;
        if (op == OpCodes.Brtrue_S) return OpCodes.Brtrue;
        if (op == OpCodes.Brfalse_S) return OpCodes.Brfalse;
        if (op == OpCodes.Leave_S) return OpCodes.Leave;
        return op;
    }

    private static void CheckBranch(List<CodeInstruction> c, int at, int target) =>
        Require(c[at].operand is Label label && c[target].labels.Contains(label), "Terrain branch changed.");
    private static List<CodeInstruction> Compact(IEnumerable<CodeInstruction> codes) => codes.Where(c => c.opcode != OpCodes.Nop).ToList();
    private static MethodInfo Required(string name, params Type[] args) => AccessTools.DeclaredMethod(typeof(Heightmap), name, args) ?? throw new MissingMethodException(typeof(Heightmap).FullName, name);
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
