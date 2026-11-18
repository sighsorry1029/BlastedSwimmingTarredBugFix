using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace BlastedSwimmingTarredBugFix;

/// <summary>
/// Keeps UpdateModifiers' live field list, eight slot branches and summation order.
/// Only its float reflection reads use cached typed accessors instead of boxing.
/// </summary>
internal static class EquipmentModifierOptimization
{
    private const int MaxReaders = 128;
    private static readonly Dictionary<FieldInfo, AccessTools.FieldRef<ItemDrop.ItemData.SharedData, float>?> Readers = new(new FieldIdentity());
    private static bool _enabled;

    private sealed class FieldIdentity : IEqualityComparer<FieldInfo>
    {
        public bool Equals(FieldInfo? left, FieldInfo? right) => ReferenceEquals(left, right);
        public int GetHashCode(FieldInfo field) => RuntimeHelpers.GetHashCode(field);
    }

    internal static void Install(Harmony harmony)
    {
        if (_enabled) return;
        MethodInfo? target = null;
        MethodInfo patch = AccessTools.DeclaredMethod(typeof(EquipmentModifierOptimization), nameof(Transpile));
        try
        {
            target = AccessTools.DeclaredMethod(typeof(Player), "UpdateModifiers", Type.EmptyTypes)
                ?? throw new MissingMethodException("Player.UpdateModifiers");
            // Stop disables helpers before the owning Harmony instance is unpatched.
            // If cleanup failed, a subsequent install must not duplicate this hook.
            if (Harmony.GetPatchInfo(target)?.Transpilers.Any(p => p.PatchMethod == patch) != true)
                harmony.Patch(target, transpiler: new HarmonyMethod(patch) { priority = Priority.Last });
            _enabled = true;
            LiquidStuckFixPlugin.Log.LogInfo("Installed equipment modifier float reads.");
        }
        catch (Exception exception)
        {
            Stop();
            if (target != null)
            {
                try { harmony.Unpatch(target, patch); }
                catch (Exception cleanup)
                {
                    LiquidStuckFixPlugin.Log.LogError("Could not roll back equipment modifier reads: " + cleanup.Message);
                }
            }
            LiquidStuckFixPlugin.Log.LogWarning("Equipment modifier reads skipped: " + exception.Message);
        }
    }

    internal static void Stop()
    {
        _enabled = false;
        Readers.Clear();
    }

    internal static float ReadFloat(FieldInfo field, object target)
    {
        if (!_enabled || !(target is ItemDrop.ItemData.SharedData shared) || field == null)
            return (float)field!.GetValue(target);

        if (!Readers.TryGetValue(field, out var reader))
        {
            // A custom FieldInfo can implement a different GetValue contract. Only
            // runtime fields declared by this game's SharedData use direct access.
            if (field.GetType().Assembly != typeof(FieldInfo).Assembly || field.IsStatic ||
                field.DeclaringType != typeof(ItemDrop.ItemData.SharedData) || field.FieldType != typeof(float) ||
                Readers.Count >= MaxReaders)
                return (float)field.GetValue(target);
            try { reader = AccessTools.FieldRefAccess<ItemDrop.ItemData.SharedData, float>(field); }
            catch (Exception) { reader = null; }
            Readers.Add(field, reader);
        }
        return reader != null ? reader(shared) : (float)field.GetValue(target);
    }

    internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        if (__originalMethod.DeclaringType != typeof(Player) || __originalMethod.Name != "UpdateModifiers" ||
            __originalMethod.IsStatic || __originalMethod.GetParameters().Length != 0 ||
            !TryRewrite(instructions.ToList(), __originalMethod, out var output))
            throw new InvalidOperationException("Player.UpdateModifiers no longer has the eight supported live float reads.");
        return output;
    }

    internal static bool TryRewrite(IReadOnlyList<CodeInstruction> input, MethodBase original, out List<CodeInstruction> output)
    {
        output = input.Select(code => new CodeInstruction(code)).ToList();
        FieldInfo fields = AccessTools.DeclaredField(typeof(Player), "s_equipmentModifierSourceFields");
        FieldInfo shared = AccessTools.DeclaredField(typeof(ItemDrop.ItemData), "m_shared");
        MethodInfo getValue = AccessTools.DeclaredMethod(typeof(FieldInfo), nameof(FieldInfo.GetValue), new[] { typeof(object) });
        MethodInfo helper = AccessTools.DeclaredMethod(typeof(EquipmentModifierOptimization), nameof(ReadFloat));
        string[] slots = { "m_rightItem", "m_leftItem", "m_chestItem", "m_legItem", "m_helmetItem", "m_shoulderItem", "m_utilityItem", "m_trinketItem" };
        var locals = original.GetMethodBody()?.LocalVariables;
        if (fields == null || !fields.IsStatic || fields.FieldType != typeof(FieldInfo[]) ||
            shared == null || shared.FieldType != typeof(ItemDrop.ItemData.SharedData) || locals == null)
            return false;
        int matched = 0;
        for (int i = 0; i < output.Count; ++i)
        {
            if (!output[i].Calls(getValue)) continue;
            if (matched >= slots.Length || i < 6 || i + 1 >= output.Count) return false;
            FieldInfo slot = AccessTools.Field(typeof(Humanoid), slots[matched]);
            if (slot == null || slot.FieldType != typeof(ItemDrop.ItemData) ||
                !output[i - 6].LoadsField(fields) || !LoadsIntLocal(output[i - 5], locals) ||
                output[i - 4].opcode != OpCodes.Ldelem_Ref || output[i - 3].opcode != OpCodes.Ldarg_0 ||
                !output[i - 2].LoadsField(slot) || !output[i - 1].LoadsField(shared) ||
                output[i].opcode != OpCodes.Callvirt || output[i + 1].opcode != OpCodes.Unbox_Any ||
                !Equals(output[i + 1].operand, typeof(float)) ||
                output[i + 1].labels.Count != 0 || output[i].blocks.Count != 0 || output[i + 1].blocks.Count != 0)
                return false;
            output[i].opcode = OpCodes.Call;
            output[i].operand = helper;
            output[i + 1].opcode = OpCodes.Nop;
            output[i + 1].operand = null;
            matched++;
        }
        return matched == slots.Length;
    }

    private static bool LoadsIntLocal(CodeInstruction code, IList<LocalVariableInfo> locals)
    {
        int index;
        if (code.opcode == OpCodes.Ldloc_0) index = 0;
        else if (code.opcode == OpCodes.Ldloc_1) index = 1;
        else if (code.opcode == OpCodes.Ldloc_2) index = 2;
        else if (code.opcode == OpCodes.Ldloc_3) index = 3;
        else if (code.opcode == OpCodes.Ldloc || code.opcode == OpCodes.Ldloc_S)
        {
            if (code.operand is LocalVariableInfo variable) return variable.LocalType == typeof(int);
            if (code.operand is byte small) index = small;
            else if (code.operand is int full) index = full;
            else if (code.operand is short medium) index = medium;
            else return false;
        }
        else return false;
        return index >= 0 && index < locals.Count && locals[index].LocalType == typeof(int);
    }
}
