using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace BlastedSwimmingTarredBugFix;

/// <summary>Reserve the size that Initialize will fill, without replacing its loop or native work.</summary>
internal static class HeightmapInitializeCapacity
{
    private static bool _enabled;

    internal static void Install(Harmony harmony)
    {
        if (_enabled) return;
        MethodInfo? target = null;
        MethodInfo prefix = AccessTools.DeclaredMethod(typeof(HeightmapInitializeCapacity), nameof(Prefix));
        try
        {
            target = AccessTools.DeclaredMethod(typeof(Heightmap), "Initialize", Type.EmptyTypes)
                ?? throw new MissingMethodException("Heightmap.Initialize");
            Validate(target);
            harmony.Patch(target, prefix: new HarmonyMethod(prefix) { priority = Priority.Last });
            _enabled = true;
            LiquidStuckFixPlugin.Log.LogInfo("Installed Heightmap initialization capacity reservation.");
        }
        catch (Exception ex)
        {
            _enabled = false;
            if (target != null)
            {
                try { harmony.Unpatch(target, prefix); }
                catch (Exception cleanup) { LiquidStuckFixPlugin.Log.LogError("Could not roll back Heightmap capacity reservation: " + cleanup.Message); }
            }
            LiquidStuckFixPlugin.Log.LogWarning("Skipped Heightmap capacity reservation: " + ex.Message);
        }
    }

    internal static void Stop() => _enabled = false;

    internal static void Validate(MethodInfo target)
    {
        FieldInfo? width = AccessTools.DeclaredField(typeof(Heightmap), "m_width");
        FieldInfo? heights = AccessTools.DeclaredField(typeof(Heightmap), "m_heights");
        if (target.IsStatic || target.ReturnType != typeof(void) || target.GetParameters().Length != 0 ||
            width == null || width.IsStatic || width.FieldType != typeof(int) ||
            heights == null || heights.IsStatic || heights.FieldType != typeof(List<float>))
            throw new InvalidOperationException("Heightmap initialization fields changed.");

        // These accesses establish that this is still the list initialized by the
        // original method. No native calls, list contents or counts are replaced.
        var body = PatchProcessor.GetOriginalInstructions(target);
        if (!body.Any(c => c.LoadsField(width)) || !body.Any(c => c.LoadsField(heights)) ||
            !body.Any(c => c.Calls(AccessTools.PropertyGetter(typeof(List<float>), nameof(List<float>.Count)))) ||
            !body.Any(c => c.Calls(AccessTools.Method(typeof(List<float>), nameof(List<float>.Clear)))) ||
            !body.Any(c => c.Calls(AccessTools.Method(typeof(List<float>), nameof(List<float>.Add)))))
            throw new InvalidOperationException("Heightmap.Initialize no longer fills the expected height list.");
    }

    private static void Prefix(bool __runOriginal, int ___m_width, List<float> ___m_heights)
    {
        if (_enabled && __runOriginal)
            Reserve(___m_width, ___m_heights);
    }

    internal static void Reserve(int width, List<float>? heights)
    {
        // Malformed dimensions keep the original failure/overflow path. Already
        // initialized lists do not allocate, shrink or lose their current data.
        if (heights == null || width < 0) return;
        long side = (long)width + 1;
        long required = side * side;
        if (required > int.MaxValue || heights.Count == required || heights.Capacity >= required) return;
        heights.Capacity = (int)required;
    }
}
