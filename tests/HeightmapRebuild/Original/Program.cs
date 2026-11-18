using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using BepInEx.Logging;
using HarmonyLib;
using HarmonyLib.Public.Patching;

internal static class Program
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static int _checks;
    private static object? _tile;
    private static int _fastEntries;
    private static void Check(bool value, string message) { _checks++; if (!value) throw new Exception(message); }
    private static void Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("mod DLL, original Managed directory, BepInEx core directory required");
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string root in new[] { args[1], args[2], Path.GetDirectoryName(args[0])! })
            {
                string path = Path.Combine(root, name);
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        string sandbox = Path.Combine(Path.GetTempPath(), "BlastedHeightmapOriginal", Guid.NewGuid().ToString("N"));
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", Flags)!.Invoke(null,
            new object[] { Path.Combine(sandbox, "valheim.exe"), Path.Combine(sandbox, "BepInEx"), args[2], new[] { args[1], args[2] } });
        Assembly game = Assembly.LoadFrom(Path.Combine(args[1], "assembly_valheim.dll"));
        Assembly mod = Assembly.LoadFrom(args[0]);
        Type module = mod.GetType("BlastedSwimmingTarredBugFix.HeightmapRebuildLookup", true)!;
        Type hmap = game.GetType("Heightmap", true)!;
        Type vector = Assembly.LoadFrom(Path.Combine(args[1], "UnityEngine.CoreModule.dll")).GetType("UnityEngine.Vector3", true)!;
        Type listType = typeof(List<>).MakeGenericType(hmap);
        MethodInfo query = hmap.GetMethod("HaveQueuedRebuild", new[] { vector, typeof(float) })!;
        MethodInfo range = hmap.GetMethod("FindHeightmap", new[] { vector, typeof(float), listType })!;
        MethodInfo validateQuery = module.GetMethod("ValidateQuery", Flags)!;
        MethodInfo validateRange = module.GetMethod("ValidateRange", Flags)!;
        module.GetMethod("ValidateDependencies", Flags)!.Invoke(null, null);
        Check(true, "Original dependency metadata/IL accepted");
        var original = PatchProcessor.GetOriginalInstructions(query);
        validateQuery.Invoke(null, new object[] { original }); Check(true, "Original query accepted");
        var dm = new DynamicMethod("originalShape", typeof(bool), new[] { vector, typeof(float) }, true);
        var emitted = ((IEnumerable<CodeInstruction>)module.GetMethod("Transpile", Flags)!.Invoke(null, new object[] { original, dm.GetILGenerator() })!).ToList();
        Check(emitted.Count == original.Count + 7, "Final DLL adds guarded fast path only");
        Check(original.Zip(emitted.Skip(7), (a, b) => a.opcode == b.opcode && Equals(a.operand, b.operand) && a.blocks.Count == b.blocks.Count).All(x => x), "Original fallback instructions preserved");
        foreach (int i in new[] { 0, 5, 12, 14, 18, 23 })
        {
            var bad = original.Select(x => new CodeInstruction(x)).ToList();
            bad[i].opcode = OpCodes.Nop; bad[i].operand = null;
            Reject(validateQuery, bad);
        }
        var originalRange = PatchProcessor.GetOriginalInstructions(range);
        foreach (int i in new[] { 0, 10, 14, 16, 21 })
        {
            var bad = originalRange.Select(x => new CodeInstruction(x)).ToList();
            bad[i].opcode = OpCodes.Nop; bad[i].operand = null;
            Reject(validateRange, bad);
        }
        // No native Transform access is used: the normal registry stays empty.
        // A foreign range hook supplies a managed uninitialized wrapper to prove
        // that the installed fast entry yields to real late filtering changes.
        IList registry = (IList)hmap.GetMethod("GetAllHeightmaps")!.Invoke(null, null)!;
        Check(registry.Count == 0, "Unexpected preexisting game registry");
        object point = Activator.CreateInstance(vector)!;
        Check(!(bool)query.Invoke(null, new[] { point, (object)0f })!, "Original empty query failed");
        var harmony = new Harmony("blasted.tests.heightmap.original");
        // Plugin startup also initializes merged ServerSync and needs the live
        // BepInEx chainloader. Supply only this module's proven fixture state here;
        // the linked-source fixture separately executes automatic Install/Stop/reinstall.
        MethodBase[] dependencies = (MethodBase[])module.GetField("Dependencies", Flags)!.GetValue(null)!;
        PatchInfo[] states = dependencies.Select(PatchManager.ToPatchInfo).ToArray();
        MethodInfo rewrite = module.GetMethod("Transpile", Flags)!;
        module.GetField("_states", Flags)!.SetValue(null, states);
        module.GetField("_scratch", Flags)!.SetValue(null, hmap.GetField("s_tempHmaps", Flags)!.GetValue(null));
        module.GetField("_owner", Flags)!.SetValue(null, harmony.Id);
        harmony.Patch(query, transpiler: new HarmonyMethod(rewrite) { priority = Priority.Last });
        module.GetField("_ownQueryPatch", Flags)!.SetValue(null, states[0].transpilers.Single(p => p.owner == harmony.Id));
        module.GetField("_warned", Flags)!.SetValue(null, true); // no host Plugin/ServerSync logging initializer
        module.GetField("_enabled", Flags)!.SetValue(null, true);
        harmony.Patch(module.GetMethod("TryQuery", Flags), prefix: new HarmonyMethod(typeof(Program), nameof(CountFastEntry)));
        Check((bool)module.GetField("_enabled", Flags)!.GetValue(null)!, "Merged helper not enabled");
        Check(Harmony.GetPatchInfo(query)?.Transpilers.Count == 1, "Actual original target not patched");
        Check(!(bool)query.Invoke(null, new[] { point, (object)0f })!, "Patched empty query failed");
        Check(_fastEntries > 0, "Actual original detour did not enter production helper");
        IList scratch = (IList)hmap.GetField("s_tempHmaps", Flags)!.GetValue(null)!;
        _tile = FormatterServices.GetUninitializedObject(hmap);
        hmap.GetField("m_doLateUpdate", Flags)!.SetValue(_tile, 2);
        scratch.Add(_tile);
        query.Invoke(null, new[] { point, (object)0f });
        Check(scratch.Count == 0, "Private original scratch was not cleared");
        var foreign = new Harmony("blasted.tests.heightmap.original.foreign");
        PatchInfo live = PatchManager.GetPatchInfo(range);
        foreign.Patch(range, prefix: new HarmonyMethod(typeof(Program), nameof(SubstituteRange)));
        Check(ReferenceEquals(live, PatchManager.GetPatchInfo(range)), "PatchInfo identity changed");
        Check((bool)query.Invoke(null, new[] { point, (object)0f })!, "Original range hook was bypassed");
        Check(scratch.Count == 1, "Fallback did not use original scratch/population behavior");
        foreign.UnpatchSelf();
        Check(ReferenceEquals(live, PatchManager.GetPatchInfo(range)), "Unpatch replaced live state");
        Check(!(bool)query.Invoke(null, new[] { point, (object)0f })! && scratch.Count == 0, "Fast path did not resume/clear prior fallback references");
        foreign.Patch(query, prefix: new HarmonyMethod(typeof(Program), nameof(SkipQuery)));
        Check((bool)query.Invoke(null, new[] { point, (object)0f })!, "Earlier prefix original-skip was not preserved");
        foreign.UnpatchSelf();
        module.GetMethod("Stop", Flags)!.Invoke(null, null);
        Check(!(bool)module.GetField("_enabled", Flags)!.GetValue(null)!, "Stop did not disable helper");
        Check(!(bool)query.Invoke(null, new[] { point, (object)0f })!, "Stopped original fallback failed");
        harmony.UnpatchSelf();
        Check(Harmony.GetPatchInfo(query)?.Transpilers.Count == 0, "Own detour not removed");
        Console.WriteLine($"PASS: {_checks} original Heightmap metadata/IL/private scratch and merged-DLL detour checks. No Unity terrain/native rendering run.");
    }
    private static bool SubstituteRange(object __2) { ((IList)__2).Add(_tile); return false; }
    private static void CountFastEntry() { _fastEntries++; }
    private static bool SkipQuery(ref bool __result) { __result = true; return false; }
    private static void Reject(MethodInfo validation, List<CodeInstruction> bad)
    {
        try { validation.Invoke(null, new object[] { bad }); }
        catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { Check(true, "Changed contract rejected"); return; }
        Check(false, "Changed contract accepted");
    }
}
