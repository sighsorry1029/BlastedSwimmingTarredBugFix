using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using HarmonyLib;
using BlastedSwimmingTarredBugFix;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Original Managed directory required.");
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        return Checks.Run();
    }
}

internal static class Checks
{
    private static int _checks;
    private static readonly MethodInfo Initialize = AccessTools.DeclaredMethod(typeof(Heightmap), "Initialize");
    private static readonly FieldInfo Heights = AccessTools.DeclaredField(typeof(Heightmap), "m_heights");

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static int Run()
    {
        System.Console.WriteLine("Original game: " + typeof(Heightmap).Assembly.Location);
        HeightmapInitializeCapacity.Validate(Initialize);
        Check(Heights.IsPrivate, "The test must retain original private field access restrictions.");
        var fixture = new Harmony("blasted.tests.heightmapcapacity.nativefixture");
        var ours = new Harmony("blasted.tests.heightmapcapacity.product");
        var foreign = new Harmony("blasted.tests.heightmapcapacity.foreign");
        try
        {
            fixture.Patch(Initialize, transpiler: new HarmonyMethod(typeof(Checks), nameof(RemoveNativeTail)));
            foreach (int width in new[] { 0, 1, 32, 64 })
            {
                var baseline = new List<float>();
                Initialize.Invoke(Tile(width, baseline), null);
                HeightmapInitializeCapacity.Install(ours);
                var optimized = new List<float>();
                Initialize.Invoke(Tile(width, optimized), null);
                Check(baseline.SequenceEqual(optimized), "Original fill result changed for width " + width);
                Check(optimized.Capacity == (width + 1) * (width + 1), "Final capacity was not reserved exactly.");
                Check(optimized.Capacity <= baseline.Capacity, "Reservation exceeded original growth capacity.");
                HeightmapInitializeCapacity.Stop(); ours.UnpatchSelf();
            }

            HeightmapInitializeCapacity.Install(ours);
            var initialized = new List<float>(Enumerable.Repeat(4.5f, 1089));
            int capacity = initialized.Capacity;
            Initialize.Invoke(Tile(32, initialized), null);
            Check(initialized.All(v => v == 4.5f) && initialized.Capacity == capacity, "Already initialized heights changed.");
            var reusable = new List<float>(4096) { 7f, 8f };
            Initialize.Invoke(Tile(32, reusable), null);
            Check(reusable.Capacity == 4096 && reusable.Count == 1089 && reusable.All(v => v == 0f), "Existing capacity or original Clear/fill changed.");
            var partial = new List<float> { 7f, 8f };
            HeightmapInitializeCapacity.Reserve(32, partial);
            Check(partial.SequenceEqual(new[] { 7f, 8f }), "Reservation changed list values/count.");
            HeightmapInitializeCapacity.Reserve(-1, partial);
            HeightmapInitializeCapacity.Reserve(int.MaxValue, partial);
            HeightmapInitializeCapacity.Reserve(32, null);
            Check(partial.Capacity == 1089, "Malformed dimensions changed the allocation.");
            foreign.Patch(Initialize, prefix: new HarmonyMethod(typeof(Checks), nameof(Skip)) { priority = Priority.First });
            var skipped = new List<float>();
            Initialize.Invoke(Tile(32, skipped), null);
            Check(skipped.Count == 0 && skipped.Capacity == 0, "Earlier original-skip was ignored.");
            foreign.UnpatchSelf();
            HeightmapInitializeCapacity.Stop();
            var stopped = new List<float>();
            Initialize.Invoke(Tile(32, stopped), null);
            Check(stopped.Count == 1089 && stopped.Capacity == 2048, "Stop did not retain original growth.");
            ours.UnpatchSelf();
            HeightmapInitializeCapacity.Install(ours);
            var reinstalled = new List<float>();
            Initialize.Invoke(Tile(32, reinstalled), null);
            Check(reinstalled.Capacity == 1089, "Reinstall failed.");
            System.Console.WriteLine($"PASS: {_checks} original Heightmap capacity, field-injection and list-fill checks. Native texture/material tail is stubbed.");
            return 0;
        }
        finally { HeightmapInitializeCapacity.Stop(); foreign.UnpatchSelf(); ours.UnpatchSelf(); fixture.UnpatchSelf(); }
    }

    private static object Tile(int width, List<float> heights)
    {
        object tile = FormatterServices.GetUninitializedObject(typeof(Heightmap));
        AccessTools.DeclaredField(typeof(Heightmap), "m_width").SetValue(tile, width);
        Heights.SetValue(tile, heights);
        return tile;
    }

    private static bool Skip() => false;
    private static void Check(bool condition, string message) { _checks++; if (!condition) throw new Exception(message); }

    private static IEnumerable<CodeInstruction> RemoveNativeTail(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.Select(c => new CodeInstruction(c)).ToList();
        int texture = codes.FindIndex(c => c.opcode == OpCodes.Newobj && c.operand is ConstructorInfo ctor && ctor.DeclaringType == typeof(UnityEngine.Texture2D));
        int tail = texture - 3;
        if (tail <= 0 || codes[tail].opcode != OpCodes.Ldarg_0 || codes.Skip(tail).Any(c => c.blocks.Count != 0))
            throw new InvalidOperationException("Unexpected native initialization tail; fixture must not replace list-fill logic.");
        var ret = new CodeInstruction(OpCodes.Ret);
        ret.labels.AddRange(codes.Skip(tail).SelectMany(c => c.labels));
        return codes.Take(tail).Concat(new[] { ret });
    }
}

namespace BlastedSwimmingTarredBugFix
{
    internal static class LiquidStuckFixPlugin
    {
        internal static TestLog Log { get; } = new();
    }
    internal sealed class TestLog
    {
        public void LogInfo(object value) => System.Console.WriteLine(value);
        public void LogWarning(object value) => throw new Exception(value.ToString());
        public void LogError(object value) => throw new Exception(value.ToString());
    }
}
