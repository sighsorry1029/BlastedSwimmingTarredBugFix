using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Runtime = BlastedSwimmingTarredBugFix.RuntimeOptimizations;

namespace BlastedSwimmingTarredBugFix
{
    internal static class LiquidStuckFixPlugin
    {
        internal static ManualLogSource Log { get; } = new("Runtime optimization tests");
    }
}

internal static class Program
{
    private static int _checks;
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        _checks++;
    }

    private static MethodInfo Method(Type type, string name, params Type[] args) =>
        AccessTools.DeclaredMethod(type, name, args) ?? throw new Exception(type.Name + "." + name + " missing");

    private static List<CodeInstruction> Body(Type type, string name, params Type[] args) =>
        PatchProcessor.GetOriginalInstructions(Method(type, name, args));

    private static DynamicMethod Dynamic(string name, Type result, Type[] args) => new(name, result, args, typeof(Program).Module, true);

    private static void Main(string[] args)
    {
        string phase = args.Length == 0 ? "all" : args[0];
        if (phase == "all" || phase == "distance") Distance();
        if (phase == "all" || phase == "hotbar") Hotbar();
        if (phase == "all" || phase == "contacts") Contacts();
        if (phase == "all" || phase == "fades") Fades();
        if (phase == "all" || phase == "scene") SceneContracts();
        if (phase == "all" || phase == "merged") MergedAssembly();
        if (phase == "all" || phase == "followup") FollowUp();
        System.Console.WriteLine($"PASS: {_checks} assertions against original Valheim metadata/IL and pure managed paths. Unity gameplay was not run.");
    }

    private static void Distance()
    {
        var input = Body(typeof(Utils), "ChebyshevDistance", typeof(Vector3), typeof(Vector3));
        Check(Runtime.Distance.TryRewrite(input, out var result), "Original distance IL rejected");
        Check(input.Any(c => c.opcode == OpCodes.Newarr), "Original distance instructions were mutated");
        Check(!result.Any(c => c.opcode == OpCodes.Newarr || c.opcode == OpCodes.Stelem_R4), "Distance allocation remains");
        var changed = input.Select(c => new CodeInstruction(c)).ToList();
        changed[0].opcode = OpCodes.Ldc_I4_4;
        Check(!Runtime.Distance.TryRewrite(changed, out _), "Changed distance array length accepted");
        changed = input.Select(c => new CodeInstruction(c)).ToList();
        changed.First(c => c.opcode == OpCodes.Sub).opcode = OpCodes.Add;
        Check(!Runtime.Distance.TryRewrite(changed, out _), "Changed distance arithmetic accepted");
        float[] values = { 0f, -0f, -10f, 8f, float.NaN, float.PositiveInfinity, float.NegativeInfinity };
        foreach (float a in values) foreach (float b in values) foreach (float c in values)
        {
            float expected = Mathf.Max(new[] { a, b, c });
            float actual = Runtime.Distance.Max3(a, b, c);
            Check(BitConverter.ToInt32(BitConverter.GetBytes(expected), 0) == BitConverter.ToInt32(BitConverter.GetBytes(actual), 0), "Max comparison order differs");
        }
    }

    private static void FollowUp()
    {
        foreach (bool setter in new[] { false, true })
        {
            MethodInfo method = AccessTools.DeclaredMethod(typeof(CookingStation), setter ? "SetSlot" : "GetSlot");
            List<CodeInstruction> input = PatchProcessor.GetOriginalInstructions(method);
            Check(BlastedSwimmingTarredBugFix.CookingSlotKeys.TryRewrite(input, setter, out var output), "Original cooking slot method rejected");
            Check(input.Count(c => c.opcode == OpCodes.Ldstr && (Equals(c.operand, "slot") || Equals(c.operand, "slotstatus"))) == 3,
                "Original cooking instructions changed");
            Check(output.Count(c => c.operand is MethodInfo m && m.DeclaringType == typeof(BlastedSwimmingTarredBugFix.CookingSlotKeys) &&
                (m.Name == "Slot" || m.Name == "Status")) == 3, "Cooking key calls missing");
            Check(!output.Any(c => c.operand is MethodInfo m && m.DeclaringType == typeof(ZDO) && m.GetParameters().Length > 0 &&
                m.GetParameters()[0].ParameterType == typeof(string)), "String-key ZDO access remains");
            Check(output.Count == input.Count, "Non-key instruction positions changed");
            int[] changed = Enumerable.Range(0, input.Count).Where(i => input[i].opcode != output[i].opcode || !Equals(input[i].operand, output[i].operand)).ToArray();
            Check(changed.Length == 15, "Unexpected instructions changed outside three key scaffolds");
            // The only modified instructions are key creation and corresponding overload calls.
            foreach (int start in Enumerable.Range(0, input.Count).Where(i => input[i].opcode == OpCodes.Ldstr &&
                (Equals(input[i].operand, "slot") || Equals(input[i].operand, "slotstatus"))))
                Check(changed.Contains(start) && changed.Contains(start + 1) && changed.Contains(start + 2) &&
                    changed.Contains(start + 3) && changed.Contains(start + 5), "Key rewrite modified unexpected positions");
            var missing = input.Select(c => new CodeInstruction(c)).ToList();
            missing.First(c => Equals(c.operand, "slotstatus")).operand = "changed-status-key";
            Check(!BlastedSwimmingTarredBugFix.CookingSlotKeys.TryRewrite(missing, setter, out _), "Partial cooking method accepted");
            var wrongArgument = input.Select(c => new CodeInstruction(c)).ToList();
            int slot = wrongArgument.FindIndex(c => Equals(c.operand, "slot"));
            wrongArgument[slot + 1].operand = (byte)2;
            Check(!BlastedSwimmingTarredBugFix.CookingSlotKeys.TryRewrite(wrongArgument, setter, out _), "Changed slot argument accepted");
            var branch = input.Select(c => new CodeInstruction(c)).ToList();
            branch[slot + 3].labels.Add(Dynamic("CookingLabel", typeof(void), Type.EmptyTypes).GetILGenerator().DefineLabel());
            Check(!BlastedSwimmingTarredBugFix.CookingSlotKeys.TryRewrite(branch, setter, out _), "Branch into key expression accepted");
        }
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "en-US", "ko-KR", "ar-SA" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                foreach (int slot in new[] { int.MinValue, -1, 0, 1, 63, 64, int.MaxValue })
                {
                    Check(BlastedSwimmingTarredBugFix.CookingSlotKeys.Slot(slot) == ("slot" + slot).GetStableHashCode(), "Slot hash mismatch");
                    Check(BlastedSwimmingTarredBugFix.CookingSlotKeys.Status(slot) == ("slotstatus" + slot).GetStableHashCode(), "Status hash mismatch");
                }
            }
            var custom = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            custom.NumberFormat.NegativeSign = "minus";
            CultureInfo.CurrentCulture = custom;
            Check(BlastedSwimmingTarredBugFix.CookingSlotKeys.Slot(-1) == ("slot" + -1).GetStableHashCode(), "Uncached custom negative slot formatting changed");
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }

        BlastedSwimmingTarredBugFix.LoopingSoundRegistration.Prepare(Method(typeof(AudioMan), "RegisterLoopingSound", typeof(ZSFX)));
        ZSFX first = (ZSFX)FormatterServices.GetUninitializedObject(typeof(ZSFX));
        ZSFX second = (ZSFX)FormatterServices.GetUninitializedObject(typeof(ZSFX));
        var registered = new List<ZSFX> { first };
        Check(BlastedSwimmingTarredBugFix.LoopingSoundRegistration.AlreadyRegistered(registered, first), "Duplicate looping sound not detected");
        Check(!BlastedSwimmingTarredBugFix.LoopingSoundRegistration.AlreadyRegistered(registered, second), "Distinct Unity wrappers incorrectly treated as duplicates");
        Check(registered.Count == 1, "Registration guard changed game list");
        FieldInfo running = AccessTools.Field(typeof(Runtime), "_running");
        running.SetValue(null, true);
        try
        {
            Check(!BlastedSwimmingTarredBugFix.LoopingSoundRegistration.Prefix(first, registered, true), "Duplicate registration allowed");
            Check(BlastedSwimmingTarredBugFix.LoopingSoundRegistration.Prefix(second, registered, true), "New registration blocked");
            Check(!BlastedSwimmingTarredBugFix.LoopingSoundRegistration.Prefix(second, registered, false), "Earlier prefix skip not respected");
            registered.Clear();
            Check(BlastedSwimmingTarredBugFix.LoopingSoundRegistration.Prefix(first, registered, true), "Re-registration after original removal blocked");
        }
        finally { running.SetValue(null, false); }
        registered.Add(first);
        Check(BlastedSwimmingTarredBugFix.LoopingSoundRegistration.Prefix(first, registered, true), "Stopped module still suppresses original");
    }

    private static void Hotbar()
    {
        var input = Body(typeof(Player), "Update");
        Check(Runtime.Hotbar.TryRewrite(input, out var result), "Original hotbar IL rejected");
        Check(result.Count(c => c.operand is MethodInfo m && m.DeclaringType == typeof(Runtime.Hotbar)) == 2, "Two hotbar sites not replaced");
        var changed = input.Select(c => new CodeInstruction(c)).ToList();
        changed.First(c => Equals(c.operand, "Hotbar{0}Alt")).operand = "SomethingElse{0}";
        Check(!Runtime.Hotbar.TryRewrite(changed, out _), "Partially missing hotbar sites accepted");
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            foreach (string language in new[] { "en-US", "ko-KR", "ar-SA" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(language);
                foreach (int slot in new[] { -100, -1, 0, 1, 15, 16, int.MaxValue })
                {
                    Check(Runtime.Hotbar.KeyName(slot) == string.Format("Hotbar{0}", slot), "Hotbar format changed");
                    Check(Runtime.Hotbar.AltKeyName(slot) == string.Format("Hotbar{0}Alt", slot), "Alt hotbar format changed");
                }
            }
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    private static void Contacts()
    {
        foreach (Type type in new[] { typeof(ImpactEffect), typeof(FloatingTerrain) })
        {
            var input = Body(type, type == typeof(ImpactEffect) ? "OnCollisionEnter" : "OnCollisionStay", typeof(Collision));
            bool impact = type == typeof(ImpactEffect);
            Check(Runtime.Contacts.TryRewriteDirect(input, impact, out var output), type.Name + " contact IL rejected");
            Check(!output.Any(c => c.Calls(AccessTools.PropertyGetter(typeof(Collision), "contacts"))), "contacts getter remains");
            var changed = input.Select(c => new CodeInstruction(c)).ToList();
            int getter = changed.FindLastIndex(c => c.Calls(AccessTools.PropertyGetter(typeof(Collision), "contacts")));
            changed[getter + 1].opcode = OpCodes.Ldc_I4_1;
            Check(!Runtime.Contacts.TryRewriteDirect(changed, impact, out _), "Unsupported contact index accepted");
        }
        var character = Body(typeof(Character), "OnCollisionStay", typeof(Collision));
        var method = Dynamic("ContactShape", typeof(void), new[] { typeof(Character), typeof(Collision) });
        Check(Runtime.Contacts.TryRewriteCharacter(character, method.GetILGenerator(), out var transformed), "Character contact loop rejected");
        Check(!transformed.Any(c => c.Calls(AccessTools.PropertyGetter(typeof(Collision), "contacts"))), "Character still allocates array");
        var escaping = character.Select(c => new CodeInstruction(c)).ToList();
        escaping.Insert(escaping.Count - 1, new CodeInstruction(OpCodes.Ldloc_0));
        escaping.Insert(escaping.Count - 1, new CodeInstruction(OpCodes.Pop));
        Check(!Runtime.Contacts.TryRewriteCharacter(escaping, method.GetILGenerator(), out _), "Escaping contact array accepted");
        var collision = new Collision();
        try { Runtime.Contacts.ContactAt(collision, 0); throw new Exception("Missing zero-contact error"); }
        catch (IndexOutOfRangeException) { _checks++; }
    }

    private static void Fades()
    {
        Runtime.Fades.Prepare(Method(typeof(MaterialFader), "Update"));
        var fade = (MaterialFader.FadeProperty)FormatterServices.GetUninitializedObject(typeof(MaterialFader.FadeProperty));
        var values = new List<MaterialFader.FadeProperty> { fade };
        FieldInfo finished = AccessTools.Field(typeof(MaterialFader.FadeProperty), "m_finished");
        Check(finished.IsPrivate, "Fade completion field is not the expected private field");
        Check(!Runtime.Fades.AllFinished(values), "Unfinished curve considered complete");
        AccessTools.Field(typeof(MaterialFader.FadeProperty), "m_fadeTimer").SetValue(fade, 10000f);
        Check(!Runtime.Fades.AllFinished(values), "Elapsed time alone incorrectly skips an unfinished animation curve");
        finished.SetValue(fade, true);
        Check(Runtime.Fades.AllFinished(values), "Finished fade not detected");
        fade.Reset();
        Check(!Runtime.Fades.AllFinished(values), "Reset/retrigger did not resume fade");
        Check(!Runtime.Fades.AllFinished(new()), "Empty fade list unexpectedly skipped");
    }

    private static void SceneContracts()
    {
        void Field(Type type, string name, Type expected)
        {
            FieldInfo? field = AccessTools.DeclaredField(type, name);
            Check(field != null && field.FieldType == expected && field.IsPrivate, type.Name + "." + name + " private field contract");
        }
        Field(typeof(ZNetScene), "m_instances", typeof(Dictionary<ZDO, ZNetView>));
        Field(typeof(ZNetScene), "m_tempCurrentObjects", typeof(List<ZDO>));
        Field(typeof(ZNetView), "m_zdo", typeof(ZDO));
        Field(typeof(ZNetView), "m_ghost", typeof(bool));
        Check(Method(typeof(ZNetScene), "RemoveObjects", typeof(List<ZDO>), typeof(List<ZDO>)).IsPrivate, "RemoveObjects access");
        Check(Method(typeof(ZNetScene), "IsAreaReady", typeof(Vector3)).ReturnType == typeof(bool), "IsAreaReady signature");
        Check(Method(typeof(ZNetView), "OnDestroy").IsPrivate, "ZNetView.OnDestroy access");
        Check(Method(typeof(ZNetScene), "OnDestroy").IsPrivate, "ZNetScene.OnDestroy access");
    }

    private static void MergedAssembly()
    {
        string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "../../../../.."));
        string path = Path.Combine(root, "bin/Debug/netstandard2.1/BlastedSwimmingTarredBugFix.dll");
        Assembly built = Assembly.LoadFrom(path);
        Type module = built.GetType("BlastedSwimmingTarredBugFix.RuntimeOptimizations", true)!;
        foreach (Type nested in module.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
        {
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(nested.TypeHandle);
            _checks++;
        }
        Type Nested(string name) => module.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public)!;
        object? Invoke(Type type, string name, params object?[] args) =>
            type.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(null, args);
        var distance = Body(typeof(Utils), "ChebyshevDistance", typeof(Vector3), typeof(Vector3));
        var distanceOut = ((IEnumerable<CodeInstruction>)Invoke(Nested("Distance"), "Transpile", distance)!).ToList();
        Check(!distanceOut.Any(c => c.opcode == OpCodes.Newarr), "Merged DLL distance transpiler did not remove allocation");
        var hotbar = ((IEnumerable<CodeInstruction>)Invoke(Nested("Hotbar"), "Transpile", Body(typeof(Player), "Update"))!).ToList();
        Check(hotbar.Count(c => c.operand is MethodInfo m && m.DeclaringType == Nested("Hotbar")) == 2,
            "Merged DLL hotbar replacement count");
        foreach (Type owner in new[] { typeof(ImpactEffect), typeof(FloatingTerrain) })
        {
            MethodInfo target = Method(owner, owner == typeof(ImpactEffect) ? "OnCollisionEnter" : "OnCollisionStay", typeof(Collision));
            var output = ((IEnumerable<CodeInstruction>)Invoke(Nested("Contacts"), "DirectTranspile", PatchProcessor.GetOriginalInstructions(target), target)!).ToList();
            Check(!output.Any(c => c.Calls(AccessTools.PropertyGetter(typeof(Collision), "contacts"))), "Merged DLL direct contacts getter remains");
        }
        var dynamic = Dynamic("MergedContactShape", typeof(void), new[] { typeof(Character), typeof(Collision) });
        var contacts = ((IEnumerable<CodeInstruction>)Invoke(Nested("Contacts"), "CharacterTranspile",
            Body(typeof(Character), "OnCollisionStay", typeof(Collision)), dynamic.GetILGenerator())!).ToList();
        Check(!contacts.Any(c => c.Calls(AccessTools.PropertyGetter(typeof(Collision), "contacts"))), "Merged DLL character contacts getter remains");
        Invoke(Nested("Fades"), "Prepare", Method(typeof(MaterialFader), "Update"));
        Check(Nested("Fades").GetField("_finished", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) != null,
            "Merged DLL fade private field accessor initialization");
        Check(module.GetNestedType("IdleSounds", BindingFlags.NonPublic | BindingFlags.Public) == null,
            "Merged DLL still contains retired idle sound suspension");
        var material = (MaterialFader)FormatterServices.GetUninitializedObject(typeof(MaterialFader));
        var completed = (MaterialFader.FadeProperty)FormatterServices.GetUninitializedObject(typeof(MaterialFader.FadeProperty));
        AccessTools.Field(typeof(MaterialFader), "m_started").SetValue(material, true);
        AccessTools.Field(typeof(MaterialFader.FadeProperty), "m_finished").SetValue(completed, true);
        material.m_fadeProperties = new List<MaterialFader.FadeProperty> { completed };
        material.m_renderers = new List<Renderer>();
        FieldInfo running = module.GetField("_running", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? wasRunning = running.GetValue(null);
        running.SetValue(null, true);
        try
        {
            // Exercise the managed cache contract without constructing native renderers.
            Invoke(Nested("Fades"), "Postfix", material, true);
            Check(!(bool)Invoke(Nested("Fades"), "Prefix", material, true)!,
                "Merged DLL did not retain the completed fade application");
            Invoke(Nested("Fades"), "SceneShutdownPrefix");
            Check((bool)Invoke(Nested("Fades"), "Prefix", material, true)!,
                "Scene shutdown retained a completed fade application from the old scene");
        }
        finally
        {
            Invoke(Nested("Fades"), "Clear");
            running.SetValue(null, wasRunning);
        }
        Type cooking = built.GetType("BlastedSwimmingTarredBugFix.CookingSlotKeys", true)!;
        foreach (string name in new[] { "GetSlot", "SetSlot" })
        {
            MethodInfo target = typeof(CookingStation).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single(method => method.Name == name);
            var result = ((IEnumerable<CodeInstruction>)Invoke(cooking, "Transpile", PatchProcessor.GetOriginalInstructions(target), target)!).ToList();
            Check(result.Count(code => code.operand is MethodInfo method && method.DeclaringType == cooking &&
                (method.Name == "Slot" || method.Name == "Status")) == 3, "Merged cooking key helper count: " + name);
        }
        Type looping = built.GetType("BlastedSwimmingTarredBugFix.LoopingSoundRegistration", true)!;
        Invoke(looping, "Prepare", Method(typeof(AudioMan), "RegisterLoopingSound", typeof(ZSFX)));
        var sameSound = (ZSFX)FormatterServices.GetUninitializedObject(typeof(ZSFX));
        Check((bool)Invoke(looping, "AlreadyRegistered", new List<ZSFX> { sameSound }, sameSound)!, "Merged looping registration identity");
        Type support = built.GetType("BlastedSwimmingTarredBugFix.SupportLookupOptimizations", true)!;
        MethodInfo supportTarget = Method(typeof(WearNTear), "UpdateSupport");
        var supportResult = ((IEnumerable<CodeInstruction>)Invoke(support, "SupportTranspile", PatchProcessor.GetOriginalInstructions(supportTarget), supportTarget)!).ToList();
        Check(supportResult.Count(code => code.operand is MethodInfo method && method.DeclaringType == support && method.Name == "IsOwnCollider") == 2,
            "Merged support own-collider replacement count");
        var centerDynamic = Dynamic("MergedSupportCenter", typeof(Vector3), new[] { typeof(WearNTear) });
        var center = ((IEnumerable<CodeInstruction>)Invoke(support, "CenterTranspile", Body(typeof(WearNTear), "GetCOM"), centerDynamic.GetILGenerator())!).ToList();
        Check(center.Count(code => code.Calls(AccessTools.PropertyGetter(typeof(Component), "transform"))) == 1,
            "Merged support center transform lookup count");
        Type sceneType = built.GetType("BlastedSwimmingTarredBugFix.SceneObjectLifecycle", true)!;
        Invoke(sceneType, "InitializeAccessors");
        var instances = (AccessTools.FieldRef<ZNetScene, Dictionary<ZDO, ZNetView>>)sceneType.GetField("_instances", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var viewZdo = (AccessTools.FieldRef<ZNetView, ZDO>)sceneType.GetField("_viewZdo", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var scene = (ZNetScene)FormatterServices.GetUninitializedObject(typeof(ZNetScene));
        var view = (ZNetView)FormatterServices.GetUninitializedObject(typeof(ZNetView));
        var zdo = (ZDO)FormatterServices.GetUninitializedObject(typeof(ZDO));
        var dictionary = new Dictionary<ZDO, ZNetView>();
        instances(scene) = dictionary;
        viewZdo(view) = zdo;
        Check(ReferenceEquals(AccessTools.Field(typeof(ZNetScene), "m_instances").GetValue(scene), dictionary),
            "Final DLL accessor failed to write original private ZNetScene.m_instances");
        Check(ReferenceEquals(AccessTools.Field(typeof(ZNetView), "m_zdo").GetValue(view), zdo),
            "Final DLL accessor failed to write original private ZNetView.m_zdo");
    }
}
