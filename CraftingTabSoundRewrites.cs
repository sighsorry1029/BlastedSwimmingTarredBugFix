using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

internal static class CraftingTabSoundRewrites
{
    internal static IEnumerable<CodeInstruction> Group(IEnumerable<CodeInstruction> input)
    {
        var code = input.Select(i => new CodeInstruction(i)).ToList();
        var sites = code.Where(i => IsCall(i) && i.operand is MethodInfo m &&
            m.DeclaringType == typeof(EffectList) && m.Name == "Create").ToList();
        var signature = new[] { typeof(Vector3), typeof(Quaternion), typeof(Transform), typeof(float), typeof(int), typeof(ZDOID) };
        if (sites.Count != 1 || ((MethodInfo)sites[0].operand).ReturnType != typeof(GameObject[]) ||
            !((MethodInfo)sites[0].operand).GetParameters().Select(p => p.ParameterType).SequenceEqual(signature))
            throw new InvalidOperationException("SetActiveGroup effect call changed.");
        return Replace(code, sites, nameof(CraftingTabSound.CreateGroupEffects));
    }

    internal static IEnumerable<CodeInstruction> ButtonSound(IEnumerable<CodeInstruction> input)
    {
        var code = input.Select(i => new CodeInstruction(i)).ToList();
        var sites = code.Where(i => IsCall(i) && i.operand is MethodInfo m &&
            m.DeclaringType == typeof(UnityEngine.Object) && m.Name == "Instantiate").ToList();
        if (sites.Count != 2) throw new InvalidOperationException("ButtonSfx effect call count changed.");
        for (int n = 0; n < sites.Count; n++)
        {
            var method = (MethodInfo)sites[n].operand;
            int previous = code.IndexOf(sites[n]) - 1;
            while (previous >= 0 && code[previous].opcode == OpCodes.Nop) previous--;
            if (!method.IsGenericMethod || method.ReturnType != typeof(GameObject) ||
                !method.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(GameObject) }) ||
                previous < 0 || code[previous].opcode != (n == 0 ? OpCodes.Ldarg_1 : OpCodes.Ldarg_2))
                throw new InvalidOperationException("ButtonSfx sound/vibration call signature or argument order changed.");
        }
        return Replace(code, sites, nameof(CraftingTabSound.CreateButtonEffect));
    }

    private static bool IsCall(CodeInstruction i) => i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt;

    private static IEnumerable<CodeInstruction> Replace(List<CodeInstruction> code, List<CodeInstruction> sites, string helper)
    {
        if (sites.Any(i => i.blocks.Count != 0))
            throw new InvalidOperationException("An effect call is on an altered exception boundary.");
        foreach (var instruction in code)
        {
            if (sites.Contains(instruction))
            {
                var receiver = new CodeInstruction(OpCodes.Ldarg_0);
                receiver.labels.AddRange(instruction.labels);
                instruction.labels.Clear();
                yield return receiver;
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(CraftingTabSound), helper);
            }
            yield return instruction;
        }
    }
}
