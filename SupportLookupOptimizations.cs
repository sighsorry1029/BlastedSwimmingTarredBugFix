using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

/// <summary>
/// Narrow lookup reductions; the original support cache, hierarchy search, update
/// frequency and support arithmetic remain in the original method bodies.
/// </summary>
internal static class SupportLookupOptimizations
{
    private static readonly List<(MethodBase Original, MethodInfo Patch)> Installed = new();
    private static bool _enabled;

    internal static void Install(Harmony harmony)
    {
        if (_enabled || Installed.Count != 0)
            return;
        _enabled = true;
        InstallPatch(harmony, "own-collider lookup", Required(typeof(WearNTear), "UpdateSupport"), nameof(SupportTranspile));
        InstallPatch(harmony, "support center Transform lookup", Required(typeof(WearNTear), "GetCOM"), nameof(CenterTranspile));
    }

    internal static void Stop() => _enabled = false;

    // Call only after verifying that the dedicated Harmony instance owns no patches.
    internal static void ResetInstallationState()
    {
        Stop();
        Installed.Clear();
    }

    internal static bool IsOwnCollider(IEnumerable<Collider> colliders, Collider candidate)
    {
        // Array.IndexOf uses the same default comparer as Enumerable.Contains(array,
        // item), including Unity Object.Equals behavior. Do not substitute == or an
        // instance-ID-only set, and do not snapshot a mutable collider array.
        return _enabled && colliders is Collider[] array
            ? Array.IndexOf(array, candidate) >= 0
            : colliders.Contains(candidate);
    }

    internal static IEnumerable<CodeInstruction> SupportTranspile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        if (__originalMethod.DeclaringType != typeof(WearNTear) || __originalMethod.Name != "UpdateSupport" ||
            __originalMethod.GetParameters().Length != 0)
            throw new InvalidOperationException("Unexpected support lookup target.");
        IList<LocalVariableInfo> locals = __originalMethod.GetMethodBody()?.LocalVariables ??
            throw new InvalidOperationException("Support lookup target has no managed body.");
        MethodInfo contains = typeof(Enumerable).GetMethods().Single(method => method.Name == "Contains" &&
            method.GetParameters().Length == 2).MakeGenericMethod(typeof(Collider));
        MethodInfo own = Required(typeof(SupportLookupOptimizations), nameof(IsOwnCollider),
            typeof(IEnumerable<Collider>), typeof(Collider));
        FieldInfo colliders = AccessTools.Field(typeof(WearNTear), "m_colliders");
        if (colliders?.FieldType != typeof(Collider[]))
            throw new MissingFieldException("WearNTear.m_colliders is not a Collider array.");
        List<CodeInstruction> result = Copy(instructions);
        int matches = 0;
        for (int index = 0; index < result.Count; ++index)
        {
            CodeInstruction code = result[index];
            if (!code.Calls(contains))
                continue;
            if (index < 3 || result[index - 3].opcode != OpCodes.Ldarg_0 ||
                !result[index - 2].LoadsField(colliders) || !LoadsCollider(result[index - 1], locals))
                throw new InvalidOperationException("Support own-collider check no longer reads this piece's collider array.");
            code.opcode = OpCodes.Call;
            code.operand = own;
            ++matches;
        }
        if (matches != 2)
            throw new InvalidOperationException($"WearNTear.UpdateSupport requires two own-collider checks; found {matches}.");
        return result;
    }

    internal static IEnumerable<CodeInstruction> CenterTranspile(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        List<CodeInstruction> result = Copy(instructions);
        int[] sites = Enumerable.Range(0, result.Count).Where(index => result[index].opcode != OpCodes.Nop).ToArray();
        MethodInfo transform = AccessTools.PropertyGetter(typeof(Component), "transform");
        MethodInfo position = AccessTools.PropertyGetter(typeof(Transform), "position");
        MethodInfo rotation = AccessTools.PropertyGetter(typeof(Transform), "rotation");
        FieldInfo offset = AccessTools.Field(typeof(WearNTear), "m_comOffset");
        MethodInfo multiply = Required(typeof(Quaternion), "op_Multiply", typeof(Quaternion), typeof(Vector3));
        MethodInfo add = Required(typeof(Vector3), "op_Addition", typeof(Vector3), typeof(Vector3));
        bool sameExpression = sites.Length == 11 && offset?.FieldType == typeof(Vector3) &&
            result[sites[0]].opcode == OpCodes.Ldarg_0 && result[sites[1]].Calls(transform) &&
            result[sites[2]].Calls(position) && result[sites[3]].opcode == OpCodes.Ldarg_0 &&
            result[sites[4]].Calls(transform) && result[sites[5]].Calls(rotation) &&
            result[sites[6]].opcode == OpCodes.Ldarg_0 && result[sites[7]].LoadsField(offset) &&
            result[sites[8]].Calls(multiply) && result[sites[9]].Calls(add) &&
            result[sites[10]].opcode == OpCodes.Ret &&
            result.All(code => code.labels.Count == 0 && code.blocks.Count == 0);
        if (!sameExpression)
            throw new InvalidOperationException("WearNTear.GetCOM is no longer the supported position + rotation * offset expression.");

        LocalBuilder cachedTransform = generator.DeclareLocal(typeof(Transform));
        result[sites[3]].opcode = OpCodes.Ldloc;
        result[sites[3]].operand = cachedTransform;
        result[sites[4]].opcode = OpCodes.Nop;
        result[sites[4]].operand = null;
        // Preserve the original position/rotation getter order. Keep one Transform
        // reference on the stack for get_position and one in a local for get_rotation.
        result.InsertRange(sites[1] + 1, new[]
        {
            new CodeInstruction(OpCodes.Dup), new CodeInstruction(OpCodes.Stloc, cachedTransform)
        });
        return result;
    }

    private static List<CodeInstruction> Copy(IEnumerable<CodeInstruction> input) =>
        input.Select(code => new CodeInstruction(code)).ToList();

    private static bool LoadsCollider(CodeInstruction code, IList<LocalVariableInfo> locals)
    {
        int index;
        if (code.opcode == OpCodes.Ldloc_0) index = 0;
        else if (code.opcode == OpCodes.Ldloc_1) index = 1;
        else if (code.opcode == OpCodes.Ldloc_2) index = 2;
        else if (code.opcode == OpCodes.Ldloc_3) index = 3;
        else if (code.opcode == OpCodes.Ldloc || code.opcode == OpCodes.Ldloc_S)
        {
            if (code.operand is LocalVariableInfo variable)
                return variable.LocalType == typeof(Collider);
            if (code.operand is int i) index = i;
            else if (code.operand is byte b) index = b;
            else if (code.operand is short s) index = s;
            else return false;
        }
        else return false;
        return index >= 0 && index < locals.Count && locals[index].LocalType == typeof(Collider);
    }

    private static MethodInfo Required(Type type, string name, params Type[] arguments) =>
        AccessTools.DeclaredMethod(type, name, arguments) ?? throw new MissingMethodException(type.FullName, name);

    private static void InstallPatch(Harmony harmony, string feature, MethodBase original, string name)
    {
        MethodInfo patch = AccessTools.DeclaredMethod(typeof(SupportLookupOptimizations), name);
        Installed.Add((original, patch));
        try
        {
            harmony.Patch(original, transpiler: new HarmonyMethod(patch) { priority = Priority.Last });
            LiquidStuckFixPlugin.Log.LogInfo("Installed " + feature + " optimization.");
        }
        catch (Exception exception)
        {
            try
            {
                harmony.Unpatch(original, patch);
                Installed.Remove((original, patch));
            }
            catch (Exception cleanup)
            {
                LiquidStuckFixPlugin.Log.LogError("Could not remove a support lookup hook: " + cleanup.Message);
            }
            LiquidStuckFixPlugin.Log.LogWarning("Skipped " + feature + " optimization: " + exception.Message);
        }
    }
}
