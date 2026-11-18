using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BlastedSwimmingTarredBugFix;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using UnityEngine;

internal static class Program
{
    private static int _checks;
    private static readonly MethodInfo Query = AccessTools.Method(typeof(Heightmap), "HaveQueuedRebuild", new[] { typeof(Vector3), typeof(float) });
    private static readonly MethodInfo Range = AccessTools.Method(typeof(Heightmap), "FindHeightmap");
    private static readonly MethodInfo Inside = AccessTools.Method(typeof(Heightmap), "IsPointInside");
    private static readonly MethodInfo Queued = AccessTools.Method(typeof(Heightmap), "HaveQueuedRebuild", Type.EmptyTypes);
    private static readonly MethodInfo All = AccessTools.Method(typeof(Heightmap), "GetAllHeightmaps");
    private static void Check(bool value, string message) { _checks++; if (!value) throw new Exception(message); }

    private static void Main()
    {
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null,
            new object[] { Path.Combine(Path.GetTempPath(), "HeightmapRebuildFixture", "valheim.exe"), null!, null!, null! });
        HeightmapRebuildLookup.ValidateDependencies();
        var original = PatchProcessor.GetOriginalInstructions(Query);
        HeightmapRebuildLookup.ValidateQuery(original);
        var dm = new DynamicMethod("shape", typeof(bool), new[] { typeof(Vector3), typeof(float) }, true);
        var changed = HeightmapRebuildLookup.Transpile(original, dm.GetILGenerator()).ToList();
        Check(changed.Count == original.Count + 7, "Fallback body must be retained");
        Check(original.Zip(changed.Skip(7), (left, right) => left.opcode == right.opcode && Equals(left.operand, right.operand) && left.blocks.Count == right.blocks.Count).All(x => x), "Original instructions/exception regions changed");
        Check(!original[0].labels.Any(), "Input labels mutated");
        Reject(original, 5, OpCodes.Nop, null, false);
        Reject(original, 14, OpCodes.Ldc_I4_0, null, false);
        Reject(original, 13, OpCodes.Brtrue_S, original[13].operand, false);
        var range = PatchProcessor.GetOriginalInstructions(Range);
        Reject(range, 10, OpCodes.Callvirt, Queued, true);
        Reject(range, 11, OpCodes.Brtrue_S, range[11].operand, true);
        var moved = original.Select(x => new CodeInstruction(x)).ToList();
        moved[9].blocks.Clear();
        CheckThrows(() => HeightmapRebuildLookup.ValidateQuery(moved), "Unknown exception region accepted");

        var harmony = new Harmony("blasted.tests.heightmap");
        HeightmapRebuildLookup.Install(harmony);
        Check(Harmony.GetPatchInfo(Query)?.Transpilers.Count == 1, "Actual fixture detour not installed");
        var tiles = Heightmap.GetAllHeightmaps();
        var scratch = (List<Heightmap>)AccessTools.Field(typeof(Heightmap), "s_tempHmaps").GetValue(null)!;
        scratch.Add(new Heightmap());
        Check(HeightmapRebuildLookup.TryQuery(default, 0, out bool empty) && !empty, "Empty registry failed");
        Check(scratch.Count == 0, "Fast path retained old fallback scratch tiles");
        var a = new Heightmap { X = 0, Z = 0, m_doLateUpdate = 2 };
        var b = new Heightmap { X = 64, Z = 0, m_doLateUpdate = 0 };
        var c = new Heightmap { X = -64, Z = -64, m_doLateUpdate = 1 };
        tiles.AddRange(new[] { a, b, c });
        foreach (Vector3 p in new[] { default(Vector3), new Vector3(32, 0, 0), new Vector3(32, 0, 32), new Vector3(-32, 0, -32), new Vector3(500, 0, 500), new Vector3(float.NaN, 0, 0) })
        foreach (float radius in new[] { 0f, 8f, -2f, 80f, float.NaN })
        {
            bool expected = Reference(p, radius);
            Check(Heightmap.HaveQueuedRebuild(p, radius) == expected, "Patched result differs at a boundary/radius");
        }
        a.BoundsReads = b.BoundsReads = c.BoundsReads = 0;
        Check(Heightmap.HaveQueuedRebuild(default, 0), "Queued first tile missing");
        Check(a.BoundsReads == 1 && b.BoundsReads == 0 && c.BoundsReads == 0, "Expected early return did not happen");
        a.m_doLateUpdate = 1;
        Check(!Heightmap.HaveQueuedRebuild(default, 0), "Paint-only pending state changed original queued meaning");
        b.X = 0; b.m_doLateUpdate = 2;
        Check(Heightmap.HaveQueuedRebuild(default, 0), "Movement/current state was cached");
        b.Width = 1; b.Scale = .1f;
        Check(!Heightmap.HaveQueuedRebuild(new Vector3(1, 0, 0), 0), "Current size was cached");
        b.IsDistantLod = true;
        Check(!Heightmap.HaveQueuedRebuild(default, 0), "Distant removal was missed");
        b.IsDistantLod = false;
        Check(Heightmap.HaveQueuedRebuild(default, 0), "Registry re-add was missed");
        tiles.Reverse();
        Check(Heightmap.HaveQueuedRebuild(default, 0) == Reference(default, 0), "Reordered registry differed");

        var foreign = new Harmony("blasted.tests.heightmap.foreign");
        foreach (var pair in new[] { (Range, nameof(EmptyRange)), (Inside, nameof(FalseInstance)), (Queued, nameof(FalseInstance)), (All, nameof(EmptyAll)), (Query, nameof(FalseQuery)) })
        {
            PatchInfo live = PatchManager.GetPatchInfo(pair.Item1);
            Check(live != null, "Install did not establish a live dependency record");
            foreign.Patch(pair.Item1, prefix: new HarmonyMethod(typeof(Program), pair.Item2));
            Check(ReferenceEquals(live, PatchManager.GetPatchInfo(pair.Item1)), "Harmony replaced live PatchInfo while patching");
            Check(!HeightmapRebuildLookup.TryQuery(default, 0, out _), "Late related hook failed to disable fast path: " + pair.Item1.Name);
            bool expected = pair.Item1 == All;
            Check(Heightmap.HaveQueuedRebuild(default, 0) == expected, "Fallback bypassed late helper/prefix: " + pair.Item1.Name);
            foreign.UnpatchSelf();
            Check(ReferenceEquals(live, PatchManager.GetPatchInfo(pair.Item1)), "Harmony replaced live PatchInfo while unpatching");
            Check(HeightmapRebuildLookup.TryQuery(default, 0, out bool value) && value, "Removing foreign hook failed to restore fast path");
        }
        Measure();
        Benchmark();
        HeightmapRebuildLookup.Stop();
        Check(!HeightmapRebuildLookup.TryQuery(default, 0, out _), "Stop did not restore fallback");
        Check(Heightmap.HaveQueuedRebuild(default, 0) == Reference(default, 0), "Stopped detour failed original behavior");
        harmony.UnpatchSelf();
        HeightmapRebuildLookup.Install(harmony);
        Check(Harmony.GetPatchInfo(Query)?.Transpilers.Count == 1, "Automatic reinstall did not restore the patch");
        HeightmapRebuildLookup.Stop();
        harmony.UnpatchSelf();
        tiles.Clear();
        Console.WriteLine($"PASS: {_checks} Heightmap fixture checks; managed detours, not Unity gameplay.");
    }

    private static bool Reference(Vector3 point, float radius)
    {
        var found = new List<Heightmap>();
        foreach (Heightmap item in Heightmap.GetAllHeightmaps()) if (item.IsPointInside(point, radius)) found.Add(item);
        foreach (Heightmap item in found) if (item.HaveQueuedRebuild()) return true;
        return false;
    }
    private static void Reject(List<CodeInstruction> input, int index, OpCode op, object? operand, bool range)
    {
        var bad = input.Select(x => new CodeInstruction(x)).ToList();
        bad[index].opcode = op; bad[index].operand = operand;
        CheckThrows(() => { if (range) HeightmapRebuildLookup.ValidateRange(bad); else HeightmapRebuildLookup.ValidateQuery(bad); }, "Changed contract accepted");
        Check(input[index].opcode != op || !Equals(input[index].operand, operand), "Negative test altered original");
    }
    private static void CheckThrows(Action action, string message)
    {
        try { action(); } catch (InvalidOperationException) { Check(true, message); return; }
        Check(false, message);
    }
    private static bool EmptyRange() => false;
    private static bool FalseInstance(ref bool __result) { __result = false; return false; }
    private static bool FalseQuery(ref bool __result) { __result = false; return false; }
    private static bool EmptyAll(ref List<Heightmap> __result) { __result = new List<Heightmap>(); return false; }
    private static void Measure()
    {
        MethodInfo? allocated = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread");
        if (allocated == null) { Console.WriteLine("Allocation counter unavailable on this host."); return; }
        var bytes = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), allocated);
        for (int i = 0; i < 2000; i++) HeightmapRebuildLookup.TryQuery(default, 0, out _);
        long before = bytes();
        for (int i = 0; i < 10000; i++) HeightmapRebuildLookup.TryQuery(default, 0, out _);
        long delta = bytes() - before;
        Check(delta == 0, "Steady-state fast helper allocated " + delta + " bytes");
        Console.WriteLine("Steady-state helper: 0 allocated bytes / 10000 fixture queries.");
    }

    private static readonly List<Heightmap> BenchScratch = new();
    private static bool OriginalReusable(Vector3 point, float radius)
    {
        BenchScratch.Clear();
        Heightmap.FindHeightmap(point, radius, BenchScratch);
        foreach (Heightmap item in BenchScratch) if (item.HaveQueuedRebuild()) return true;
        return false;
    }
    private static void Benchmark()
    {
        var tiles = Heightmap.GetAllHeightmaps();
        foreach (int count in new[] { 0, 1, 16, 64, 256 })
        foreach (int queued in new[] { -1, 0, count / 2 }.Distinct())
        foreach (bool allOverlap in new[] { false, true })
        {
            tiles.Clear();
            for (int i = 0; i < count; i++) tiles.Add(new Heightmap { X = i * 64, m_doLateUpdate = i == queued ? 2 : 0 });
            float radius = allOverlap ? count * 64 : 0;
            for (int i = 0; i < 2000; i++) { OriginalReusable(default, radius); HeightmapRebuildLookup.TryQuery(default, radius, out _); }
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 20000; i++) OriginalReusable(default, radius);
            watch.Stop(); double old = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            for (int i = 0; i < 20000; i++) HeightmapRebuildLookup.TryQuery(default, radius, out _);
            watch.Stop();
            Console.WriteLine($"Synthetic N={count} queued={queued} radius={radius}: reusable-list={old:F3} ms live-guard+single-pass={watch.Elapsed.TotalMilliseconds:F3} ms /20000");
        }
    }
}
