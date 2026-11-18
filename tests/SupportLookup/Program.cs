using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BlastedSwimmingTarredBugFix;
using HarmonyLib;
using UnityEngine;

internal static class Program
{
    private static int _assertions;
    private static readonly FieldInfo Enabled = typeof(SupportLookupOptimizations).GetField("_enabled", BindingFlags.NonPublic | BindingFlags.Static)!;

    private static void Check(bool condition, string message)
    {
        ++_assertions;
        if (!condition) throw new Exception(message);
    }

    private static void Main()
    {
        Enabled.SetValue(null, true);
        var collider = new Collider { Identity = 10 };
        var reusedId = new Collider { Identity = 10 };
        var absent = new Collider { Identity = 30 };
        Collider[] own = { collider, absent };
        foreach (Collider candidate in new[] { collider, reusedId, absent, new Collider { Identity = 99 }, null! })
            Check(SupportLookupOptimizations.IsOwnCollider(own, candidate) == own.Contains(candidate), "Array equality differs from original");
        var ownList = own.ToList();
        Check(SupportLookupOptimizations.IsOwnCollider(ownList, collider) == ownList.Contains(collider), "Non-array fallback changed semantics");
        CheckThrows<ArgumentNullException>(() => SupportLookupOptimizations.IsOwnCollider(null!, collider), "Null collection exception must be preserved");
        own[0] = new Collider { Identity = 100 };
        Check(!SupportLookupOptimizations.IsOwnCollider(own, collider), "In-place collider array edits must be immediately visible");
        own = new[] { collider };
        Check(SupportLookupOptimizations.IsOwnCollider(own, collider), "Replacing the array must be immediately visible");
        collider.Alive = false;
        Check(SupportLookupOptimizations.IsOwnCollider(own, collider) == own.Contains(collider), "Destroyed-wrapper equality must retain default comparer behavior");
        SupportLookupOptimizations.Stop();
        Check(SupportLookupOptimizations.IsOwnCollider(own, collider) == own.Contains(collider), "Stopped helper must use the original lookup");
        SupportLookupOptimizations.ResetInstallationState();
        var ledger = typeof(SupportLookupOptimizations).GetField("Installed", BindingFlags.Static | BindingFlags.NonPublic)!;
        Check(((System.Collections.ICollection)ledger.GetValue(null)!).Count == 0, "Reset after successful unpatch must permit reinstall");

        MethodInfo target = AccessTools.DeclaredMethod(typeof(WearNTear), "UpdateSupport");
        List<CodeInstruction> original = PatchProcessor.GetOriginalInstructions(target);
        var result = SupportLookupOptimizations.SupportTranspile(original, target).ToList();
        Check(result.Count == original.Count, "Support body must retain all instruction positions");
        Check(result.Count(c => c.Calls(AccessTools.DeclaredMethod(typeof(SupportLookupOptimizations), "IsOwnCollider"))) == 2,
            "Exactly two own-collider calls must be replaced");
        Check(original.Where((code, i) => code.opcode != result[i].opcode || !Equals(code.operand, result[i].operand)).Count() == 2,
            "Only the two contains operations may change; hierarchy queries and support logic must remain original");
        Check(result.Count(c => c.operand is MethodInfo method && method.Name == "GetComponentInParent") == 2,
            "Both live hierarchy lookups must remain intact");
        var missing = original.Select(code => new CodeInstruction(code)).ToList();
        int site = missing.FindIndex(code => code.operand is MethodInfo method && method.Name == "Contains");
        missing[site].opcode = OpCodes.Nop; missing[site].operand = null;
        CheckThrows<InvalidOperationException>(() => SupportLookupOptimizations.SupportTranspile(missing, target).ToList(), "Missing site must reject the whole rewrite");
        var changed = original.Select(code => new CodeInstruction(code)).ToList();
        changed[site - 1].opcode = OpCodes.Ldarg_0; changed[site - 1].operand = null;
        CheckThrows<InvalidOperationException>(() => SupportLookupOptimizations.SupportTranspile(changed, target).ToList(), "Changed argument type must reject rewrite");

        MethodInfo center = AccessTools.DeclaredMethod(typeof(WearNTear), "GetCOM");
        var centerOriginal = PatchProcessor.GetOriginalInstructions(center);
        var dynamic = new DynamicMethod("CenterFixture", typeof(Vector3), new[] { typeof(WearNTear) }, typeof(WearNTear), true);
        ILGenerator generator = dynamic.GetILGenerator();
        var centerChanged = SupportLookupOptimizations.CenterTranspile(centerOriginal, generator).ToList();
        Check(centerOriginal.Count(c => c.Calls(AccessTools.PropertyGetter(typeof(Component), "transform"))) == 2,
            "Fixture must match original two-transform-getter contract");
        Check(centerChanged.Count(c => c.Calls(AccessTools.PropertyGetter(typeof(Component), "transform"))) == 1,
            "One invocation must fetch Transform once");
        Check(centerChanged.Count(c => c.Calls(AccessTools.PropertyGetter(typeof(Transform), "position"))) == 1 &&
            centerChanged.Count(c => c.Calls(AccessTools.PropertyGetter(typeof(Transform), "rotation"))) == 1,
            "Position and rotation reads must remain original");
        foreach (CodeInstruction code in centerChanged) Emit(generator, code);
        var calculate = (Func<WearNTear, Vector3>)dynamic.CreateDelegate(typeof(Func<WearNTear, Vector3>));
        var piece = new WearNTear();
        foreach (float value in new[] { 0f, -0f, 1f, -4f, float.PositiveInfinity, float.NaN })
        {
            piece.TransformValue.Position = new Vector3(value, 3f, -5f);
            piece.TransformValue.Rotation = new Quaternion { Scale = value };
            piece.TransformReads = 0;
            var expected = (Vector3)center.Invoke(piece, null);
            Check(piece.TransformReads == 2, "Original expression must fetch twice");
            piece.TransformReads = 0;
            Vector3 actual = calculate(piece);
            Check(piece.TransformReads == 1, "Emitted transformed method must fetch once");
            Check(SameBits(expected.x, actual.x) && SameBits(expected.y, actual.y) && SameBits(expected.z, actual.z),
                "COM expression or floating-point evaluation order changed");
        }
        var modifiedCenter = centerOriginal.Select(code => new CodeInstruction(code)).ToList();
        int multiplication = modifiedCenter.FindIndex(code => code.operand is MethodInfo method && method.Name == "op_Multiply");
        modifiedCenter[multiplication].opcode = OpCodes.Add; modifiedCenter[multiplication].operand = null;
        CheckThrows<InvalidOperationException>(() => SupportLookupOptimizations.CenterTranspile(modifiedCenter, generator).ToList(),
            "Changed center arithmetic must retain the foreign/original method");
        Console.WriteLine($"PASS: {_assertions} support lookup assertions; linked production transforms and managed fixtures, not Unity native execution.");
    }

    private static bool SameBits(float a, float b) => BitConverter.ToInt32(BitConverter.GetBytes(a), 0) == BitConverter.ToInt32(BitConverter.GetBytes(b), 0);

    private static void Emit(ILGenerator generator, CodeInstruction code)
    {
        if (code.operand == null) generator.Emit(code.opcode);
        else if (code.operand is MethodInfo method) generator.Emit(code.opcode, method);
        else if (code.operand is FieldInfo field) generator.Emit(code.opcode, field);
        else if (code.operand is LocalBuilder local) generator.Emit(code.opcode, local);
        else throw new InvalidOperationException("Unexpected center fixture operand");
    }

    private static void CheckThrows<T>(Action action, string message) where T : Exception
    {
        bool thrown = false;
        try { action(); } catch (T) { thrown = true; }
        Check(thrown, message);
    }
}
