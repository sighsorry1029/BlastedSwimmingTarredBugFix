using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace BlastedSwimmingTarredBugFix;

// Rewrite only key construction and the corresponding public ZDO overload.
// Validity checks, outputs, cheated and sender/playerID writes stay in the game method.
internal static class CookingSlotKeys
{
    private const int CachedSlots = 64;
    private static readonly int[] Slots = Build("slot");
    private static readonly int[] Statuses = Build("slotstatus");
    private static readonly MethodInfo IntString = typeof(int).GetMethod(nameof(int.ToString), Type.EmptyTypes)!;
    private static readonly MethodInfo Concat = typeof(string).GetMethod(nameof(string.Concat), new[] { typeof(string), typeof(string) })!;
    private static readonly MethodInfo SlotMethod = typeof(CookingSlotKeys).GetMethod(nameof(Slot), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo StatusMethod = typeof(CookingSlotKeys).GetMethod(nameof(Status), BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo SetIntMethod = typeof(CookingSlotKeys).GetMethod(nameof(SetInt), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static int[] Build(string prefix)
    {
        int[] keys = new int[CachedSlots];
        for (int i = 0; i < keys.Length; ++i)
            keys[i] = (prefix + i.ToString(CultureInfo.InvariantCulture)).GetStableHashCode();
        return keys;
    }

    internal static int Slot(int slot) => (uint)slot < CachedSlots ? Slots[slot] : ("slot" + slot).GetStableHashCode();
    internal static int Status(int slot) => (uint)slot < CachedSlots ? Statuses[slot] : ("slotstatus" + slot).GetStableHashCode();

    // The original Set(string,int) forwards with okForNotOwner=false.
    private static void SetInt(ZDO zdo, int key, int value) => zdo.Set(key, value, false);

    internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        bool setter = __originalMethod.Name == "SetSlot";
        if ((!setter && __originalMethod.Name != "GetSlot") ||
            !TryRewrite(instructions.ToList(), setter, out List<CodeInstruction> result))
            throw new InvalidOperationException("CookingStation slot keys no longer match the supported string-key writes/reads.");
        return result;
    }

    internal static bool TryRewrite(IReadOnlyList<CodeInstruction> input, bool setter, out List<CodeInstruction> result)
    {
        result = input.Select(code => new CodeInstruction(code)).ToList();
        int item = 0, time = 0, status = 0;
        for (int i = 0; i < result.Count; ++i)
        {
            CodeInstruction first = result[i];
            if (first.opcode != OpCodes.Ldstr || first.operand is not string key || (key != "slot" && key != "slotstatus"))
                continue;
            // Five following instructions: &slot, ToString, Concat, value/default, ZDO call.
            if (i + 5 >= result.Count || !SlotAddress(result[i + 1]) ||
                !result[i + 2].Calls(IntString) || !result[i + 3].Calls(Concat))
                return false;
            // A branch into the middle could require the original string/int stack shape.
            for (int n = i + 1; n <= i + 5; ++n)
                if (result[n].labels.Count != 0 || result[n].blocks.Count != 0) return false;

            if (result[i + 5].operand is not MethodInfo original || original.DeclaringType != typeof(ZDO) ||
                (result[i + 5].opcode != OpCodes.Call && result[i + 5].opcode != OpCodes.Callvirt))
                return false;
            ParameterInfo[] parameters = original.GetParameters();
            if (parameters.Length != 2 || parameters[0].ParameterType != typeof(string))
                return false;
            Type valueType = parameters[1].ParameterType;
            string expectedName;
            if (key == "slotstatus")
            {
                if (valueType != typeof(int)) return false;
                expectedName = setter ? "Set" : "GetInt";
                status++;
            }
            else if (valueType == typeof(string))
            {
                expectedName = setter ? "Set" : "GetString";
                item++;
            }
            else if (valueType == typeof(float))
            {
                expectedName = setter ? "Set" : "GetFloat";
                time++;
            }
            else return false;
            if (original.Name != expectedName) return false;

            MethodInfo? replacement = setter && valueType == typeof(int) ? SetIntMethod :
                typeof(ZDO).GetMethod(expectedName, new[] { typeof(int), valueType });
            if (replacement == null || replacement.ReturnType != original.ReturnType) return false;

            first.opcode = OpCodes.Ldarg_1;
            first.operand = null;
            result[i + 1].opcode = OpCodes.Call;
            result[i + 1].operand = key == "slot" ? SlotMethod : StatusMethod;
            result[i + 2].opcode = OpCodes.Nop;
            result[i + 2].operand = null;
            result[i + 3].opcode = OpCodes.Nop;
            result[i + 3].operand = null;
            result[i + 5].operand = replacement;
            if (replacement.IsStatic) result[i + 5].opcode = OpCodes.Call;
            i += 5;
        }
        return item == 1 && time == 1 && status == 1;
    }

    private static bool SlotAddress(CodeInstruction instruction)
    {
        if (instruction.opcode != OpCodes.Ldarga && instruction.opcode != OpCodes.Ldarga_S) return false;
        return instruction.operand switch
        {
            byte index => index == 1,
            short index => index == 1,
            int index => index == 1,
            ParameterInfo parameter => parameter.Position == 0 && parameter.ParameterType == typeof(int),
            _ => false
        };
    }
}
