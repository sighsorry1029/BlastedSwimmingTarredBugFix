using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using BepInEx.Logging;
using BlastedSwimmingTarredBugFix;
using HarmonyLib;
using UnityEngine;
using Snow = BlastedSwimmingTarredBugFix.SnowRebuildOptimization;

namespace BlastedSwimmingTarredBugFix
{
    internal static class LiquidStuckFixPlugin
    {
        internal static ManualLogSource Log { get; } = new("Snow rebuild tests");
    }
}

internal static class Program
{
    private static int Main(string[] args)
    {
        string game = args.Length > 0 ? args[0] : "C:/Users/blizz/.codex/references/valheim/snapshots/client-b26870846-windows-x64-20261125T102540Z/original/valheim_Data/Managed";
        string core = "C:/Program Files (x86)/Steam/steamapps/common/Valheim/BepInEx/core";
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string dir in new[] { game, core })
            {
                string file = Path.Combine(dir, name);
                if (File.Exists(file)) return Assembly.LoadFrom(file);
            }
            return null;
        };
        try { return Tests.Run(args.Length > 1 ? args[1] : ""); }
        catch (Exception ex) { System.Console.Error.WriteLine(ex); return 1; }
    }
}

internal static class Tests
{
    private static int _checks;
    private static readonly FieldInfo Enabled = typeof(Snow).GetField("_enabled", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo Current = typeof(Snow).GetField("_current", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo? Settled = typeof(TerrainComp).GetField("m_snowSettled", BindingFlags.Instance | BindingFlags.NonPublic);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); _checks++; }
    private static List<CodeInstruction> Body(MethodInfo m) => PatchProcessor.GetOriginalInstructions(m);
    private static T Raw<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static int Run(string mode)
    {
        foreach (string name in new[] { "DoOperation", "InternalDoOperation" })
            System.Console.WriteLine(name + "=" + Snow.Fingerprint(Body(Snow.Method(name))));
        System.Console.WriteLine("getMask=" + Snow.Fingerprint(Body(Snow.MaskMethod())));
        System.Console.WriteLine("Paint=" + Snow.Fingerprint(Body(Snow.Method("PaintCleared"))));
        System.Console.WriteLine("Poke=" + Snow.Fingerprint(Body(Snow.PokeMethod())));
        System.Console.WriteLine("Request=" + Snow.Fingerprint(Body(Snow.RequestMethod())));
        if (mode == "dump") return 0;
        Contracts();
        Behavior();
        Install();
        if (File.Exists(mode)) Merged(mode);
        System.Console.WriteLine($"PASS: {_checks} snow checks on original {typeof(TerrainComp).Assembly.ManifestModule.ModuleVersionId}. No Unity world/Steam simulation.");
        return 0;
    }

    private static void Contracts()
    {
        MethodInfo operation = Snow.Method("DoOperation");
        var input = Body(operation);
        string fingerprint = Snow.Fingerprint(input);
        var output = Snow.OperationTranspile(input).ToList();
        MethodInfo save = AccessTools.DeclaredMethod(typeof(TerrainComp), "Save", new[] { typeof(bool) });
        MethodInfo grass = AccessTools.DeclaredMethod(typeof(ClutterSystem), "ResetGrass");
        Check(output.Count == input.Count && output.Count(c => c.Calls(save)) == 1 && output.Count(c => c.Calls(grass)) == 1, "Original save/grass/body retained");
        Check(Snow.Fingerprint(input) == fingerprint, "Operation input unchanged");
        Check(output.Count(c => c.Calls(AccessTools.Method(typeof(Snow), nameof(Snow.PokeIfChanged)))) == 1, "Exactly one final main Poke redirected");
        var restored = output.Select(c => new CodeInstruction(c)).ToList();
        int pokeIndex = input.FindIndex(c => c.Calls(Snow.PokeMethod()));
        restored[pokeIndex].opcode = input[pokeIndex].opcode;
        restored[pokeIndex].operand = input[pokeIndex].operand;
        Check(Snow.Fingerprint(restored) == fingerprint, "Complete operation including original grass-reset condition retained");
        var changed = input.Select(c => new CodeInstruction(c)).ToList();
        changed.First(c => c.Calls(save)).opcode = OpCodes.Nop;
        Reject(() => Snow.OperationTranspile(changed).ToList(), "Changed Save contract rejected");
        Check(Snow.Fingerprint(Body(Snow.Method("InternalDoOperation"))) == Snow.InternalOperationContract, "Original pure operation gates match");
        Check(Snow.Fingerprint(Body(Snow.MaskMethod())) == Snow.MaskContract, "Original texture/array read selection matches");
        Check(Snow.Fingerprint(Body(Snow.Method("PaintCleared"))) == (Settled == null ? Snow.PaintContract : Snow.SettledPaintContract), "Complete original paint behavior matches");
        Check(Snow.Fingerprint(Body(Snow.PokeMethod())) == Snow.PokeContract, "Poke behavior matches");
        Check(Snow.Fingerprint(Body(Snow.RequestMethod())) == Snow.RequestContract, "Pending request behavior matches");
        var paint = Body(Snow.Method("PaintCleared"));
        string before = Snow.Fingerprint(paint);
        var patched = Snow.PaintTranspile(paint).ToList();
        Check(Snow.Fingerprint(paint) == before, "Paint source instructions remain unchanged");
        Check(patched.Count(c => c.Calls(Snow.MaskMethod())) == 3, "All original getMask calls preserved");
        foreach (string helper in new[] { nameof(Snow.WriteModified), nameof(Snow.WritePaint), nameof(Snow.ObserveIndex), nameof(Snow.ObserveInput), nameof(Snow.ObserveRegion) })
            Check(patched.Count(c => c.Calls(AccessTools.Method(typeof(Snow), helper))) == 1, "Single validated " + helper);
        Check(paint.Count(c => c.operand is MethodInfo m && m.Name.Contains("g__spread|")) == patched.Count(c => c.operand is MethodInfo m && m.Name.Contains("g__spread|")), "Neighbor calls retained");
        if (Settled != null)
        {
            int settledStore = patched.FindIndex(c => c.LoadsField(Settled));
            Check(settledStore >= 0 && patched[settledStore + 2].LoadsConstant(0) && patched[settledStore + 3].opcode == OpCodes.Stelem_I1 &&
                patched.Count(c => c.opcode == OpCodes.Stelem_I1) == 1, "Original settled flag clear still executes");
            var changedSettled = paint.Select(c => new CodeInstruction(c)).ToList();
            changedSettled[changedSettled.FindIndex(c => c.LoadsField(Settled)) + 2].opcode = OpCodes.Ldc_I4_1;
            Reject(() => Snow.PaintTranspile(changedSettled).ToList(), "Different settled flag value rejected");
        }
        var bad = paint.Select(c => new CodeInstruction(c)).ToList();
        bad.First(c => c.opcode == OpCodes.Stelem_I1).opcode = OpCodes.Nop;
        Reject(() => Snow.PaintTranspile(bad).ToList(), "Missing modified flag write rejected");
        bad = paint.Select(c => new CodeInstruction(c)).ToList();
        bad.Add(new CodeInstruction(OpCodes.Stelem, typeof(Color)));
        Reject(() => Snow.PaintTranspile(bad).ToList(), "Additional Color mutation rejected");
        bad = paint.Select(c => new CodeInstruction(c)).ToList();
        bad.First(c => c.Calls(Snow.MaskMethod())).operand = save;
        Reject(() => Snow.PaintTranspile(bad).ToList(), "Different mask origin rejected");
    }

    private static void Behavior()
    {
        Snow.PrepareAccessors(); Enabled.SetValue(null, true);
        TerrainComp comp = Raw<TerrainComp>(); Heightmap hmap = Raw<Heightmap>();
        TerrainOp.Settings settings = Raw<TerrainOp.Settings>();
        settings.m_paintCleared = true; settings.m_paintType = TerrainModifier.PaintType.Cultivate;
        bool[] flags = Enumerable.Repeat(true, 25).ToArray();
        Color color = new(0.1f, 0.5f, 0.3f, 0.7f);
        Color[] colors = Enumerable.Repeat(color, 25).ToArray();
        Set(comp, "m_hmap", hmap); Set(comp, "m_width", 4); Set(comp, "m_pitch", 5);
        Set(comp, "m_modifiedPaint", flags); Set(comp, "m_paintMask", colors);
        bool[] settled = new bool[25];
        Settled?.SetValue(comp, settled);
        Snow.Begin(comp, settings, true, out Snow.Scope scope); Snow.ObserveRegion(true);
        Cell(flags, colors, 6, color, color);
        Check(Snow.CanSkip(hmap, 1, true), "Exact unchanged modified interior mask skips only final rebuild");
        Check(flags[6] && Snow.SameColor(colors[6], color), "Original writes preserved");
        Check(!Snow.CanSkip(hmap, 0, true) && !Snow.CanSkip(hmap, 1, false), "Immediate/full request retained");
        hmap.m_doLateUpdate = 2;
        Check(!Snow.CanSkip(hmap, 1, true), "New pending full rebuild retained"); hmap.m_doLateUpdate = 0;
        Snow.Finish(null, scope);
        Check(Current.GetValue(null) == null, "Context cleared after completion");
        if (Settled != null)
        {
            settled[6] = true;
            Snow.Begin(comp, settings, true, out scope); Snow.ObserveRegion(true); Cell(flags, colors, 6, color, color);
            Check(!Snow.CanSkip(hmap, 1, true), "Settled snow becoming unsettled retains Poke even with identical paint");
            Snow.Finish(null, scope);
            settled[6] = false;
            Snow.Begin(comp, settings, true, out scope); Snow.ObserveRegion(true); Cell(flags, colors, 6, color, color);
            Settled.SetValue(comp, new bool[25]);
            Check(!Snow.CanSkip(hmap, 1, true), "Replaced settled array invalidates in-flight proof");
            Snow.Finish(null, scope);
            foreach (var unavailable in new bool[]?[] { null, new bool[1] })
            {
                Settled.SetValue(comp, unavailable);
                Snow.Begin(comp, settings, true, out scope);
                Check(scope.Frame == null, "Missing or mismatched settled array keeps vanilla behavior");
                Snow.Finish(null, scope);
            }
            Settled.SetValue(comp, settled);
        }
        foreach (int index in new[] { 0, 1, 4, 5, 9, 20, 24 })
        {
            Snow.Begin(comp, settings, true, out scope); Snow.ObserveRegion(true); Cell(flags, colors, index, color, color);
            Check(!Snow.CanSkip(hmap, 1, true), "Boundary retains main and neighbor behavior " + index); Snow.Finish(null, scope);
        }
        flags[6] = false;
        Snow.Begin(comp, settings, true, out scope); Snow.ObserveRegion(true); Cell(flags, colors, 6, color, color);
        Check(flags[6] && !Snow.CanSkip(hmap, 1, true), "First modified flag transition retains rebuild"); Snow.Finish(null, scope);
        Color tiny = color; tiny.g += 0.0000001f;
        Snow.Begin(comp, settings, true, out scope); Snow.ObserveRegion(true); Cell(flags, colors, 6, color, tiny);
        Check(!Snow.CanSkip(hmap, 1, true) && Snow.SameColor(colors[6], tiny), "Tiny actual change written and rebuilt"); Snow.Finish(null, scope);
        colors[6] = tiny;
        Snow.Begin(comp, settings, true, out scope); Snow.ObserveRegion(true); Cell(flags, colors, 6, color, color);
        Check(!Snow.CanSkip(hmap, 1, true), "Texture input same but authoritative array changed retains rebuild"); Snow.Finish(null, scope);
        colors[6] = color;
        Snow.Begin(comp, settings, true, out scope); Snow.ObserveRegion(true); Cell(flags, colors, 6, tiny, color);
        Check(!Snow.CanSkip(hmap, 1, true), "Authoritative array same but texture input changed retains rebuild"); Snow.Finish(null, scope);
        Snow.Begin(comp, settings, true, out scope); Snow.ObserveRegion(false); Cell(flags, colors, 6, color, color);
        Check(!Snow.CanSkip(hmap, 1, true), "Non-Deep-North operations retained"); Snow.Finish(null, scope);
        foreach (int pending in new[] { 1, 2 })
        {
            hmap.m_doLateUpdate = pending; Snow.Begin(comp, settings, true, out scope);
            Check(scope.Frame == null, "Already queued rebuild not touched " + pending); Snow.Finish(null, scope);
        }
        hmap.m_doLateUpdate = 0;
        foreach (string flag in new[] { "m_level", "m_raise", "m_smooth" })
        {
            Set(settings, flag, true); Snow.Begin(comp, settings, true, out scope);
            Check(scope.Frame == null, "Mixed operation rejected " + flag); Snow.Finish(null, scope); Set(settings, flag, false);
        }
        Snow.Begin(comp, settings, false, out scope); Check(scope.Frame == null, "Earlier prefix skip respected"); Snow.Finish(null, scope);
        Snow.Begin(comp, settings, true, out scope); Snow.ObserveRegion(true); Cell(flags, colors, 6, color, color);
        Snow.Begin(comp, settings, true, out Snow.Scope nested); Snow.ObserveRegion(true); Cell(flags, colors, 6, color, color);
        Check(Snow.CanSkip(hmap, 1, true), "Nested own unchanged frame usable");
        var error = new InvalidOperationException("original failure");
        Check(ReferenceEquals(Snow.Finish(error, nested), error), "Original exception object preserved");
        Check(!Snow.CanSkip(hmap, 1, true), "Outer frame conservatively invalidated by nested operation"); Snow.Finish(null, scope);
        Color nan = color; nan.r = float.NaN;
        Check(!Snow.SameColor(nan, nan), "NaN proof rejected");
        Color inf = color; inf.r = float.PositiveInfinity;
        Check(!Snow.SameColor(inf, inf), "Infinite proof rejected");
        Color zero = color, negativeZero = color; zero.r = 0; negativeZero.r = BitConverter.ToSingle(BitConverter.GetBytes(int.MinValue), 0);
        Check(!Snow.SameColor(zero, negativeZero), "Signed zero difference retained");
        Snow.Begin(comp, settings, true, out scope); Snow.ObserveRegion(true); Cell(flags, colors, 6, color, color);
        Snow.Stop(); Check(!Snow.CanSkip(hmap, 1, true), "Stop immediately restores original requests"); Snow.Finish(null, scope);
        Check(Current.GetValue(null) == null, "Stop and finalizer clear context");
    }

    private static void Install()
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "blasted-snow-host-" + Guid.NewGuid().ToString("N"));
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null,
            new object[] { Path.Combine(sandbox, "valheim.exe"), Path.Combine(sandbox, "BepInEx"), AppDomain.CurrentDomain.BaseDirectory, new[] { AppDomain.CurrentDomain.BaseDirectory } });
        Harmony harmony = new("blasted.tests.snow." + Guid.NewGuid().ToString("N"));
        try
        {
            Snow.Install(harmony);
            Check((bool)Enabled.GetValue(null)!, "Full hooks install on original runtime");
            Snow.Install(harmony);
            Patches info = Harmony.GetPatchInfo(Snow.Method("DoOperation"));
            Check(info.Prefixes.Count(p => p.owner == harmony.Id) == 1 &&
                info.Finalizers.Count(p => p.owner == harmony.Id) == 1 &&
                info.Transpilers.Count(p => p.owner == harmony.Id) == 1,
                "Automatic installation is idempotent while active");
            Check(info.Prefixes.Any(p => p.owner == harmony.Id) && info.Finalizers.Any(p => p.owner == harmony.Id), "Actual prefix/finalizer install");
            Check(info.Transpilers.Any(p => p.owner == harmony.Id), "Actual operation transpiler install");
            // Uninitialized original object returns before any Unity operation. This tests
            // actual Harmony __2 binding and exception-safe scope without starting a world.
            TerrainOp.Settings settings = Raw<TerrainOp.Settings>();
            Snow.Method("DoOperation").Invoke(Raw<TerrainComp>(), new object[] { Vector3.zero, Vector3.zero, settings });
            Check(Current.GetValue(null) == null, "Actual original early return finalizes context");
            TerrainComp comp = Raw<TerrainComp>(); Heightmap hmap = Raw<Heightmap>();
            settings.m_paintCleared = true; settings.m_paintType = TerrainModifier.PaintType.Cultivate;
            bool[] flags = Enumerable.Repeat(true, 25).ToArray();
            Color color = new(0.1f, 0.5f, 0.3f, 0.7f);
            Color[] colors = Enumerable.Repeat(color, 25).ToArray();
            Set(comp, "m_hmap", hmap); Set(comp, "m_width", 4); Set(comp, "m_pitch", 5);
            Set(comp, "m_modifiedPaint", flags); Set(comp, "m_paintMask", colors);
            Settled?.SetValue(comp, new bool[25]);
            var foreign = new Harmony("blasted.tests.foreign-snow");
            var dependencies = (MethodBase[])typeof(Snow).GetField("_dependencies", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            foreach (MethodBase dependency in dependencies)
            {
                Snow.Begin(comp, settings, true, out Snow.Scope scope); Snow.ObserveRegion(true); Cell(flags, colors, 6, color, color);
                Check(Snow.CanSkip(hmap, 1, true), "Own hooks allow proof before late " + dependency.Name);
                var live = HarmonyLib.Public.Patching.PatchManager.GetPatchInfo(dependency);
                try
                {
                    foreign.Patch(dependency, prefix: new HarmonyMethod(typeof(Tests), nameof(ForeignHook)));
                    Check(ReferenceEquals(live, HarmonyLib.Public.Patching.PatchManager.GetPatchInfo(dependency)), "Cached public PatchInfo remains live after patch " + dependency.Name);
                    Check(!Snow.CanSkip(hmap, 1, true), "Late foreign hook cancels in-flight proof " + dependency.Name);
                    Snow.Finish(null, scope);
                    Snow.Begin(comp, settings, true, out scope);
                    Check(scope.Frame == null, "Foreign hook prevents new proof " + dependency.Name);
                    Snow.Finish(null, scope);
                }
                finally { foreign.UnpatchSelf(); }
                Check(ReferenceEquals(live, HarmonyLib.Public.Patching.PatchManager.GetPatchInfo(dependency)), "Live PatchInfo retained after removal " + dependency.Name);
            }
        }
        finally { Snow.Stop(); harmony.UnpatchSelf(); }
    }

    private static void ForeignHook() { }

    private static void Merged(string path)
    {
        Assembly product = Assembly.LoadFrom(Path.GetFullPath(path));
        Type module = product.GetType("BlastedSwimmingTarredBugFix.SnowRebuildOptimization", true)!;
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        foreach (string name in new[] { "OperationContract", "SettledOperationContract", "InternalOperationContract", "MaskContract", "PaintContract", "SettledPaintContract", "PokeContract", "RequestContract" })
            Check(Equals(module.GetField(name, all)!.GetRawConstantValue(), typeof(Snow).GetField(name, all)!.GetRawConstantValue()), "Merged contract " + name);
        Harmony harmony = new("blasted.tests.merged-snow");
        try
        {
            // The standalone host has no BepInEx Chainloader for Plugin/ServerSync
            // static initialization. Exercise the unchanged merged patch installer
            // helper directly; full public Install is covered by linked source above.
            module.GetMethod("PrepareAccessors", all)!.Invoke(null, null);
            module.GetField("_owner", all)!.SetValue(null, harmony.Id);
            MethodInfo patch = module.GetMethod("Patch", all)!;
            patch.Invoke(null, new object[] { harmony, Snow.Method("PaintCleared"), "PaintTranspile", HarmonyPatchType.Transpiler });
            patch.Invoke(null, new object[] { harmony, Snow.Method("DoOperation"), "OperationTranspile", HarmonyPatchType.Transpiler });
            patch.Invoke(null, new object[] { harmony, Snow.Method("DoOperation"), "Begin", HarmonyPatchType.Prefix });
            patch.Invoke(null, new object[] { harmony, Snow.Method("DoOperation"), "Finish", HarmonyPatchType.Finalizer });
            module.GetField("_enabled", all)!.SetValue(null, true);
            Check((bool)module.GetField("_enabled", all)!.GetValue(null)!, "Merged production hook installer runs on original Mono");
            Patches info = Harmony.GetPatchInfo(Snow.Method("DoOperation"));
            Check(info.Prefixes.Any(p => p.owner == harmony.Id) && info.Finalizers.Any(p => p.owner == harmony.Id), "Merged scope hooks installed");
            Snow.Method("DoOperation").Invoke(Raw<TerrainComp>(), new object[] { Vector3.zero, Vector3.zero, Raw<TerrainOp.Settings>() });
            Check(module.GetField("_current", all)!.GetValue(null) == null, "Actual merged scope finalizes original early return");
            var paint = Body(Snow.Method("PaintCleared"));
            var output = ((IEnumerable<CodeInstruction>)module.GetMethod("PaintTranspile", all)!.Invoke(null, new object[] { paint })!).ToList();
            Check(output.Count(c => c.operand is MethodInfo m && m.DeclaringType == module && m.Name == "WritePaint") == 1, "Merged main store instrumentation validated");
        }
        finally
        {
            module.GetMethod("Stop", all)!.Invoke(null, null);
            harmony.UnpatchSelf();
        }
    }

    private static void Cell(bool[] flags, Color[] colors, int index, Color input, Color result)
    {
        Snow.ObserveIndex(index); Snow.ObserveInput(input);
        Snow.WriteModified(flags, index, true); Snow.WritePaint(colors, index, result);
    }
    private static void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
    private static void Reject(Action action, string description)
    {
        bool failed = false; try { action(); } catch (InvalidOperationException) { failed = true; }
        Check(failed, description);
    }
}
