using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

// Destructible uses Renderer.isVisible to choose the original meshes for local debris.
// A material-free renderer participates in Unity culling without drawing the mesh.
internal static class BuildingFragmentVisibility
{
    private static readonly Dictionary<Renderer, (GameObject Root, GameObject Proxy, MeshRenderer Witness)> Witnesses = new();
    private static readonly Dictionary<Renderer, GameObject> LastVisible = new();
    private static readonly List<Renderer> Culled = new();
    internal static bool Available { get; private set; }

    internal static bool UsesVisibleFragments(WearNTear wear) =>
        wear.m_autoCreateFragments && (wear.m_fragmentRoots == null || wear.m_fragmentRoots.Length == 0);

    private static MethodInfo? NativeRoutine => AccessTools.DeclaredMethod(typeof(Destructible), nameof(Destructible.CreateFragments),
        new[] { typeof(GameObject), typeof(bool) });

    // A scan with merging off owns no Harmony hooks. Inspect the unmodified original
    // only when no third-party transpiler makes its eventual call shape uncertain.
    internal static bool CanPreview()
    {
        try
        {
            var target = NativeRoutine;
            return target != null && (Harmony.GetPatchInfo(target)?.Transpilers.Count ?? 0) == 0 &&
                FindVisibility(PatchProcessor.GetOriginalInstructions(target)) >= 0;
        }
        catch (Exception) { return false; }
    }

    internal static void Install(Harmony hooks)
    {
        Available = false;
        try
        {
            var target = NativeRoutine;
            if (target != null)
                hooks.Patch(target, transpiler: new HarmonyMethod(typeof(BuildingFragmentVisibility), nameof(ReplaceVisibility)));
        }
        catch (Exception ex)
        {
            Available = false;
            LiquidStuckFixPlugin.Log.LogWarning($"Unable to observe building fragment visibility: {ex.Message}");
        }
        if (!Available) LiquidStuckFixPlugin.Log.LogWarning("Keeping buildings with visibility-dependent destruction fragments native.");
    }

    private static int FindVisibility(List<CodeInstruction> code)
    {
        var getter = AccessTools.PropertyGetter(typeof(Renderer), nameof(Renderer.isVisible));
        int index = code.FindIndex(i => i.Calls(getter));
        if (index < 7 || index + 4 >= code.Count || code.FindLastIndex(i => i.Calls(getter)) != index) return -1;
        static bool IsFalseBranch(CodeInstruction i) => i.opcode == OpCodes.Brfalse || i.opcode == OpCodes.Brfalse_S;
        bool SameRenderer(int offset) => code[index + offset].opcode == code[index - 1].opcode &&
            Equals(code[index + offset].operand, code[index - 1].operand);
        var gameObject = AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject));
        // The two early exits must skip to the same next renderer. visibleOnly=false
        // must bypass just the visibility test and enter the original MeshFilter lookup.
        return code[index - 1].IsLdloc() && SameRenderer(-7) && SameRenderer(2) &&
            code[index - 6].Calls(gameObject) &&
            code[index - 5].Calls(AccessTools.PropertyGetter(typeof(GameObject), nameof(GameObject.activeInHierarchy))) &&
            IsFalseBranch(code[index - 4]) && code[index - 3].opcode == OpCodes.Ldarg_1 &&
            IsFalseBranch(code[index - 2]) && IsFalseBranch(code[index + 1]) &&
            code[index - 4].operand is Label inactive && code[index + 1].operand is Label invisible &&
            code.Any(i => i.labels.Contains(inactive) && i.labels.Contains(invisible)) &&
            code[index - 2].operand is Label enter && code[index + 2].labels.Contains(enter) &&
            code[index + 3].Calls(gameObject) && code[index + 4].operand is MethodInfo next &&
            next.DeclaringType == typeof(GameObject) && next.Name == nameof(GameObject.GetComponent) &&
            next.IsGenericMethod && next.ReturnType == typeof(MeshFilter) ? index : -1;
    }

    private static IEnumerable<CodeInstruction> ReplaceVisibility(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int index = FindVisibility(code);
        Available = index >= 0;
        if (!Available) return code;
        // Preserve labels on the first instruction. The original caller still checks
        // visibleOnly, active hierarchy and MeshFilter, and constructs all debris once.
        code[index].opcode = OpCodes.Ldarg_0;
        code[index].operand = null;
        code.Insert(index + 1, new CodeInstruction(OpCodes.Call,
            AccessTools.DeclaredMethod(typeof(BuildingFragmentVisibility), nameof(IsVisible))));
        return code;
    }

    private static bool IsVisible(Renderer source, GameObject root) =>
        source.isVisible || (Witnesses.TryGetValue(source, out var entry) && entry.Root == root && entry.Witness && entry.Witness.isVisible) ||
        (LastVisible.TryGetValue(source, out var previousRoot) && previousRoot == root);

    internal static void Attach(GameObject proxy, GameObject root, MeshRenderer source)
    {
        var child = new GameObject("Blasted fragment visibility") { hideFlags = HideFlags.HideAndDontSave, layer = source.gameObject.layer };
        child.transform.SetParent(proxy.transform, false);
        var bounds = source.bounds;
        child.transform.position = bounds.center;
        child.AddComponent<MeshFilter>().sharedMesh = source.GetComponent<MeshFilter>().sharedMesh;
        var witness = child.AddComponent<MeshRenderer>();
        witness.sharedMaterials = Array.Empty<Material>();
        witness.shadowCastingMode = source.shadowCastingMode;
        witness.renderingLayerMask = source.renderingLayerMask;
        witness.allowOcclusionWhenDynamic = source.allowOcclusionWhenDynamic;
        witness.staticShadowCaster = source.staticShadowCaster;
        witness.bounds = bounds;
        Witnesses.Add(source, (root, proxy, witness));
    }

    internal static bool BoundsMatch(Renderer source) =>
        !Witnesses.TryGetValue(source, out var entry) || (entry.Witness && entry.Witness.bounds.Equals(source.bounds));

    internal static bool HasWitness(Renderer source, GameObject root, GameObject proxy) =>
        Witnesses.TryGetValue(source, out var entry) && entry.Root == root && entry.Proxy == proxy && entry.Witness;

    // A reset from damage, highlights, another member breaking or a camera change
    // can retire a whole group before Unity culls the restored originals again.
    internal static void Transfer(Renderer source, GameObject proxy, bool wasDrawingProxy)
    {
        if (!Witnesses.TryGetValue(source, out var entry) || entry.Proxy != proxy) return;
        if (wasDrawingProxy ? entry.Witness && entry.Witness.isVisible : source && source.isVisible)
        {
            if (LastVisible.Count == 0) Camera.onPostRender += AfterCull;
            LastVisible[source] = entry.Root;
        }
    }

    internal static void Remove(Renderer source, GameObject proxy, bool wasDrawingProxy, bool transfer)
    {
        if (!Witnesses.TryGetValue(source, out var entry) || entry.Proxy != proxy) return;
        if (transfer) Transfer(source, proxy, wasDrawingProxy);
        Witnesses.Remove(source);
    }

    private static void AfterCull(Camera camera)
    {
        foreach (var item in LastVisible)
            if (!item.Key || (camera.cullingMask & (1 << item.Key.gameObject.layer)) != 0)
                Culled.Add(item.Key!);
        foreach (var source in Culled) LastVisible.Remove(source);
        Culled.Clear();
        if (LastVisible.Count == 0) Camera.onPostRender -= AfterCull;
    }

    internal static void Clear()
    {
        Camera.onPostRender -= AfterCull;
        Witnesses.Clear();
        LastVisible.Clear();
        Culled.Clear();
        Available = false;
    }
}
