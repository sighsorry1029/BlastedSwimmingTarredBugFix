using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using UnityEngine;
using UnityEngine.Rendering;

namespace BlastedSwimmingTarredBugFix;

// A Unit owns static geometry from one piece. Native effects and alternate wear models keep their renderers.
internal sealed class BuildingRenderSelection
{
    internal readonly struct Unit
    {
        internal readonly WearNTear Piece;
        internal readonly MeshRenderer[][] Stages;
        internal readonly LODGroup? Lod;
        internal readonly float WorldSize;
        internal readonly float[] Heights;
        internal readonly Vector3 ReferencePoint;
        internal readonly bool MixedLod;
        internal readonly bool NativeFarStage;
        internal readonly bool NeedsCameraRange;
        internal readonly bool UsesColorVariation;
        internal readonly float WornNoise;
        internal readonly Material? PoleBodyMaterial;
        internal readonly Material? StaticBodyMaterial;
        internal readonly LOD[]? LayoutWithEmptySlots;
        internal readonly int InstancedPrefab;

        internal bool IsCornerTimber => InstancedPrefab == RoofCornerHash && Lod is null;

        internal Unit(Unit original, int instancedPrefab)
        {
            this = original;
            InstancedPrefab = instancedPrefab;
        }

        internal Unit(WearNTear piece, MeshRenderer[][] stages, LODGroup? lod, float size, float[] heights, Vector3 reference,
            bool mixedLod = false, LOD[]? layoutWithEmptySlots = null, Material? poleBodyMaterial = null,
            bool nativeFarStage = false, Material? staticBodyMaterial = null, bool usesColorVariation = false, float wornNoise = 0f)
        {
            Piece = piece;
            Stages = stages;
            Lod = lod;
            WorldSize = size;
            Heights = heights;
            ReferencePoint = reference;
            MixedLod = mixedLod;
            NativeFarStage = nativeFarStage;
            UsesColorVariation = usesColorVariation;
            WornNoise = wornNoise;
            NeedsCameraRange = lod && (usesColorVariation || NeedsNativeLod(piece, mixedLod, nativeFarStage, poleBodyMaterial));
            PoleBodyMaterial = poleBodyMaterial;
            StaticBodyMaterial = staticBodyMaterial;
            LayoutWithEmptySlots = layoutWithEmptySlots;
        }
    }

    // This optional editor-authored component has no game lifecycle callbacks. Bind to its
    // precise declared type without adding the assembly to the plugin's compile references.
    private static readonly Type? MeshCombineAuthoring = Type.GetType("SimpleMeshCombine, assembly_simplemeshcombine", false);
    private static readonly Type? WetParticles = Type.GetType("UnityEngine.ParticleSystem, UnityEngine.ParticleSystemModule", false);
    private static readonly Type? WetRenderer = Type.GetType("UnityEngine.ParticleSystemRenderer, UnityEngine.ParticleSystemModule", false);
    private Type? _checkedHarnessMarker;
    private bool _isEmptyHarnessMarker;
    private Type? _checkedEspHover;
    private bool _isHoverOnly;
    private const string LongPole = "wood_pole_log_4";
    private static readonly int LongPoleHash = LongPole.GetStableHashCode();
    private static readonly int RoofCornerHash = "wood_roof_icorner_67".GetStableHashCode();
    private static readonly int RoofWallHash = "wood_wall_roof".GetStableHashCode();
    private static readonly int SteepRoofWallHash = "wood_wall_roof_45".GetStableHashCode();
    private static readonly int IronStackHash = "bar_iron_stack".GetStableHashCode();
    private static readonly int StoneFenceHash = "stone_fence".GetStableHashCode();
    private static readonly int WoodWallHash = "woodwall".GetStableHashCode(), BlackMarbleHash = "blackmarble_1x1".GetStableHashCode();
    private readonly Dictionary<int, (GameObject Prefab, int ModifierRevision, string? Blocker)> _prefabs = new();
    private readonly List<Component> _components = new();
    private readonly List<LODGroup> _lods = new();
    private readonly List<(LOD[] Levels, bool MissingMember)> _levels = new();
    private readonly HashSet<Renderer> _members = new(), _sharedMembers = new();
    private readonly List<MeshRenderer> _renderers = new();
    private readonly List<Material> _materials = new(1);
    private MaterialPropertyBlock? _overrideScratch;

    internal bool PreviewVisibleFragments { get; set; }
    internal bool CanTrack(WearNTear wear, ZNetScene? scene) => UntrackableReason(wear, scene) == null;

    private bool IsHarnessFixupMarker(Type type)
    {
        if (type == _checkedHarnessMarker) return _isEmptyHarnessMarker;
        if (type.FullName != "HarnessPrefabs.HarnessPrefabsMvbpFixupMarker") return false;
        // HarnessPrefabs tags the root after fixing its snap points. Admit only the
        // empty marker, checking the loaded component so plugin load order is immaterial.
        const BindingFlags declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static | BindingFlags.Instance;
        _checkedHarnessMarker = type;
        _isEmptyHarnessMarker = type.Assembly.GetName().Name == "HarnessPrefabs" && type.BaseType == typeof(MonoBehaviour) &&
            type.IsSealed && type.TypeInitializer == null && type.GetFields(declared).Length == 0 && type.GetMethods(declared).Length == 0;
        return _isEmptyHarnessMarker;
    }

    private bool IsEspHoverText(Type type)
    {
        if (type == _checkedEspHover) return _isHoverOnly;
        if (type.FullName != "ESP.CustomHoverText" || !Chainloader.PluginInfos.TryGetValue("esp", out var plugin) ||
            !plugin.Instance || type.Assembly != plugin.Instance.GetType().Assembly) return false;

        // ESP adds this component to the original collider root for tooltips. A new Unity
        // callback or another declared method would need its rendering effects reviewed.
        _checkedEspHover = type;
        _isHoverOnly = false;
        if (type.BaseType != typeof(MonoBehaviour) || !typeof(Hoverable).IsAssignableFrom(type) || type.TypeInitializer != null)
            return false;
        const BindingFlags declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static | BindingFlags.Instance;
        var hoverMethods = type.GetInterfaceMap(typeof(Hoverable)).TargetMethods;
        var methods = type.GetMethods(declared);
        _isHoverOnly = methods.Length == hoverMethods.Length && Array.TrueForAll(methods, m => Array.IndexOf(hoverMethods, m) >= 0);
        return _isHoverOnly;
    }

    // A world-generation ghost can already have a valid ZDO. ZNetView.Awake registers
    // only the live instance, independently of its creator and current network owner.
    internal static bool IsWorldView(ZNetView view, ZNetScene? scene) =>
        scene && view && view.IsValid() && scene!.FindInstance(view.GetZDO()) == view;

    internal string? UntrackableReason(WearNTear wear, ZNetScene? scene)
    {
        if (!wear || !wear.TryGetComponent<ZNetView>(out var view) || !IsWorldView(view, scene)) return "not a live world instance";
        var parent = wear.transform.parent;
        if (!wear.m_staticPosition || wear.GetComponentInParent<Rigidbody>() ||
            parent && parent.GetComponentInParent<LODGroup>()) return "moving or external LOD";
        if (parent && parent.GetComponentInParent<ZNetView>()) return "nested network object";
        if (BuildingFragmentVisibility.UsesVisibleFragments(wear) && !(BuildingFragmentVisibility.Available || PreviewVisibleFragments))
            return "visibility-dependent fragments";
        int hash = view.GetZDO().GetPrefab();
        var prefab = scene!.GetPrefab(hash);
        if (prefab)
        {
            int revision = BuildingRenderCompatibility.Revision;
            if (!_prefabs.TryGetValue(hash, out var entry) || entry.Prefab != prefab || entry.ModifierRevision != revision)
                _prefabs[hash] = entry = (prefab, revision, prefab.TryGetComponent<WearNTear>(out var template)
                    ? ComponentBlocker(template) : "missing prefab WearNTear");
            return entry.Blocker;
        }
        return null; // The live hierarchy is always checked at collection time.
    }

    private string? ComponentBlocker(WearNTear wear)
    {
        var root = wear.gameObject;
        root.GetComponentsInChildren(true, _components);
        foreach (var c in _components)
        {
            if (!c) return "missing component";
            if (c is Transform || c is Collider || c is MeshRenderer || c is MeshFilter || c is LODGroup) continue;
            var type = c.GetType();
            // The built-in rain particle system changes its own wet effect only. User
            // scripts (even beneath wet/snow) can change arbitrary renderers and remain blockers.
            if (wear.m_wet && c.transform.IsChildOf(wear.m_wet.transform) &&
                (type == WetParticles || type == WetRenderer)) continue;
            if (type == typeof(Piece) || type == typeof(WearNTear) || type == typeof(ZNetView))
            {
                if (c.gameObject != root) return "nested building";
                continue;
            }
            if (type == typeof(MaterialManNotifier) || type == typeof(RandomMaterialValues) ||
                type == typeof(RandomPieceRotation) || type == typeof(HoverText) || type == typeof(DropOnDestroyed) ||
                type == MeshCombineAuthoring) continue;
            if (c.gameObject == root && (BuildingRenderCompatibility.IsRegistered(type) || IsHarnessFixupMarker(type) || IsEspHoverText(type))) continue;
            return "component " + type.Name;
        }
        return null;
    }

    internal string? Collect(WearNTear wear, List<Unit> units, List<GameObject> inactiveRoots,
        List<MeshRenderer> unavailablePanels, List<WearNTear>? waitingDry = null, ZNetScene? scene = null)
    {
        var blocker = UntrackableReason(wear, scene);
        if (blocker != null) return blocker;
        if (!wear.isActiveAndEnabled)
        {
            inactiveRoots.Add(wear.gameObject);
            return "inactive piece";
        }
        var model = ActiveBody(wear);
        if (!model)
        {
            // A prefab may configure two health stages with the same GameObject. More
            // than one distinct active stage is ambiguous and stays entirely native.
            inactiveRoots.Add(wear.gameObject);
            return "no unique active wear model";
        }
        if (!model!.transform.IsChildOf(wear.transform)) return "external wear model";
        blocker = ComponentBlocker(wear);
        if (blocker != null) return blocker;

        _members.Clear();
        _sharedMembers.Clear();
        _levels.Clear();
        wear.GetComponentsInChildren(true, _lods);
        // Include disabled groups and all levels. An unsupported member must never fall
        // through into the independent-renderer branch or be hidden by two replacements.
        foreach (var lod in _lods)
        {
            var levels = lod.GetLODs();
            bool missingMember = false;
            foreach (var level in levels)
                foreach (var r in level.renderers)
                {
                    if (!r) missingMember = true;
                    else if (!_members.Add(r)) _sharedMembers.Add(r);
                }
            _levels.Add((levels, missingMember));
        }
        int initial = units.Count;
        string? firstBlocker = null;
        bool uncertainMembership = false;
        int prefabHash = wear.GetComponent<ZNetView>().GetZDO().GetPrefab();
        var staticPrefab = scene && (prefabHash == IronStackHash || prefabHash == StoneFenceHash)
            ? scene!.GetPrefab(prefabHash) : null;
        var wornPrefab = scene && model == wear.m_worn && model != wear.m_new && (prefabHash == WoodWallHash || prefabHash == BlackMarbleHash)
            ? scene!.GetPrefab(prefabHash) : null;
        for (int i = 0; i < _lods.Count; i++)
        {
            if (!_lods[i].gameObject.activeInHierarchy) continue;
            var (levels, missing) = _levels[i];
            var lod = _lods[i];
            GameObject? prefab = null;
            bool pole = false;
            if (scene && (missing || (levels.Length == 1 && lod.gameObject == wear.gameObject)))
            {
                pole = prefabHash == LongPoleHash && levels.Length == 1 && lod.gameObject == wear.gameObject && !missing;
                if (missing || pole) prefab = scene!.GetPrefab(prefabHash);
            }
            var canonical = prefab ? MatchingPrefabSlots(wear, lod, levels, prefab!) : null;
            if (missing && canonical == null)
            {
                uncertainMembership = true;
                firstBlocker ??= "unverified empty LOD slot";
                continue;
            }
            var poleMaterial = pole && model == wear.m_new && canonical != null && prefab!.name == LongPole
                ? GetPoleBodyMaterial(wear, levels[0], prefab, canonical[0]) : null;
            // The fence keeps its unreadable low mesh and per-piece culling under the original LOD.
            var stoneMaterial = staticPrefab && staticPrefab!.name == "stone_fence" && levels.Length == 2 &&
                levels[0].renderers.Length == 1 && levels[1].renderers.Length == 1 &&
                levels[0].renderers[0] is MeshRenderer near && MatchingPrefabSlots(wear, lod, levels, staticPrefab) != null
                ? OriginalBodyMaterial(wear, near, staticPrefab, "stone_hgih", "default", "stonefence_mat") : null;
            float wornNoise = wornPrefab ? OriginalWornNoise(wear, model.transform, lod, levels, wornPrefab!) : 0f;
            string? reason = CollectLod(wear, model.transform, lod, levels, units, unavailablePanels, waitingDry, missing, poleMaterial, stoneMaterial, wornNoise);
            firstBlocker ??= reason;
        }

        // A removed LOD member may still be alive under the intact model. It must not be
        // rediscovered as an always-visible, independent renderer during a rebuild.
        if (uncertainMembership) return units.Count == initial ? firstBlocker : null;
        model.GetComponentsInChildren(false, _renderers);
        foreach (var renderer in _renderers)
        {
            if (_members.Contains(renderer)) continue;
            var ironMaterial = staticPrefab && staticPrefab!.name == "bar_iron_stack"
                ? OriginalBodyMaterial(wear, renderer, staticPrefab, "pile", "bar_gold_stack", "iron") : null;
            string? reason = PanelBlocker(wear, model.transform, renderer, unavailablePanels, out bool usesColorVariation,
                allowColorVariation: true, staticBodyMaterial: ironMaterial);
            if (reason != null) { firstBlocker ??= reason; continue; }
            units.Add(new Unit(wear, new[] { new[] { renderer } }, null, 0f, Array.Empty<float>(), Vector3.zero,
                staticBodyMaterial: ironMaterial, usesColorVariation: usesColorVariation));
        }
        if (units.Count == initial) return firstBlocker ?? "no eligible renderer";
        if (model == wear.m_new && (prefabHash == LongPoleHash || prefabHash == RoofCornerHash || prefabHash == RoofWallHash || prefabHash == SteepRoofWallHash))
            MarkInstancedGeometry(wear, scene!.GetPrefab(prefabHash), prefabHash, units, initial, waitingDry);
        return null;
    }

    // The mixed-base ablation used dry, intact, instanced originals without property blocks.
    // Keep alternative materials, wear models and modified geometry on the usual selection path.
    private static void MarkInstancedGeometry(WearNTear wear, GameObject prefab, int hash, List<Unit> units, int initial,
        List<WearNTear>? waitingDry)
    {
        if (!prefab) return;
        bool pole = hash == LongPoleHash, corner = hash == RoofCornerHash;
        bool dry = IsDryIntact(wear);
        if (!dry && (!corner || waitingDry == null)) return;
        string prefabName = pole ? LongPole : corner ? "wood_roof_icorner_67" :
            hash == RoofWallHash ? "wood_wall_roof" : "wood_wall_roof_45";
        if (prefab.name != prefabName || units.Count - initial != (corner ? 8 : 1)) return;
        for (int i = initial; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit.Stages.Length != 1 || unit.Stages[0].Length != (pole ? 2 : 1) || (corner && unit.Lod)) return;
            foreach (var source in unit.Stages[0])
            {
                if (source.HasPropertyBlock() || !source.TryGetComponent<MeshFilter>(out var filter)) return;
                var mesh = filter.sharedMesh;
                var material = source.sharedMaterial;
                if (!mesh || mesh.subMeshCount != 1 || !material || !material.enableInstancing ||
                    !material.shader || material.shader.name != "Custom/Piece") return;
                if (pole)
                {
                    // GetPoleBodyMaterial already matched both source meshes and their material to the prefab.
                    if (unit.PoleBodyMaterial != material || mesh.name is not ("VerticalLog" or "VerticalLog_lod")) return;
                }
                else
                {
                    string meshName = corner ? "Cube_Cube_Material" : hash == RoofWallHash ? "wood_wall_roof_new" : "wood_wall_roof_45_new";
                    if (!OriginalBodyMaterial(wear, source, prefab, null, meshName, "woodwall")) return;
                }
            }
        }
        if (!dry)
        {
            // A snowy intact corner can form an ordinary group. Rebuild once it is dry again.
            waitingDry!.Add(wear);
            return;
        }
        for (int i = initial; i < units.Count; i++) units[i] = new Unit(units[i], hash);
    }

    internal static bool KeepNativeCohort(List<(Unit Unit, int Vertices)> cohort)
    {
        if (cohort.Count == 0) return false;
        int hash = cohort[0].Unit.InstancedPrefab;
        // Corners supply eight independent timber renderers each; poles and gables supply one unit.
        // Stay within the measured densities. The repeated base benefits from its 24–64 corner cohorts.
        if (hash == 0) return false;
        var (minimum, maximum) = hash == RoofCornerHash ? (6 * 8, 16 * 8) : hash == LongPoleHash ? (6, 64) : (8, 16);
        if (cohort.Count < minimum || cohort.Count > maximum) return false;
        foreach (var entry in cohort)
            if (entry.Unit.InstancedPrefab != hash) return false;
        return true;
    }

    private string? CollectLod(WearNTear wear, Transform model, LODGroup lod, LOD[] levels,
        List<Unit> units, List<MeshRenderer> unavailablePanels, List<WearNTear>? waitingDry, bool verifiedEmptySlots, Material? poleMaterial,
        Material? staticBodyMaterial, float wornNoise)
    {
        if (!lod.enabled || lod.fadeMode != LODFadeMode.None || levels.Length is < 1 or > 2)
            return "unsupported LOD";
        var scale = lod.transform.lossyScale;
        float size = lod.size * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        var reference = lod.transform.TransformPoint(lod.localReferencePoint);
        if (!(size > 0f) || float.IsInfinity(size) || !Finite(reference)) return "invalid LOD bounds";

        var stages = new MeshRenderer[levels.Length][];
        var heights = new float[levels.Length];
        bool mixed = false, nativeFarStage = false, usesColorVariation = false;
        for (int i = 0; i < levels.Length; i++)
        {
            float height = levels[i].screenRelativeTransitionHeight;
            if (!(height >= 0f && height <= 1f) || i > 0 && height >= heights[i - 1]) return "invalid LOD thresholds";
            heights[i] = height;
            var renderers = levels[i].renderers;
            if (renderers.Length == 0) return "empty LOD stage";
            var stage = new MeshRenderer[renderers.Length];
            int count = 0;
            foreach (var source in renderers)
            {
                if (source is null && verifiedEmptySlots) continue;
                if (!source || !source.transform.IsChildOf(lod.transform)) return "external or missing LOD member";
                if (IsNativeOnly(wear, model, source))
                {
                    // A snow cap may occur in both levels. It stays entirely under the native LOD.
                    mixed = true;
                    continue;
                }
                if (source is not MeshRenderer r || _sharedMembers.Contains(r)) return "shared or unsupported LOD member";
                if (i == 1 && (staticBodyMaterial || BuildingFragmentVisibility.UsesVisibleFragments(wear)))
                {
                    nativeFarStage = true;
                    continue;
                }
                bool colorFar = i == 1 && usesColorVariation;
                string? blocker = PanelBlocker(wear, model, r, unavailablePanels, out bool approximateColor,
                    i == 0 || colorFar, poleMaterial, staticBodyMaterial, wornNoise);
                // A far-only renderer can remain completely native. Its CPU mesh/material
                // is never needed to draw the intact near stage inside its camera range.
                if (blocker != null && (colorFar || i == 1 && blocker is ("mesh or transform" or "unsupported material") &&
                    r.TryGetComponent<MeshFilter>(out _) && r.localToWorldMatrix.determinant > 0f))
                {
                    nativeFarStage = true;
                    continue;
                }
                if (blocker != null) return blocker;
                usesColorVariation |= approximateColor;
                stage[count++] = r;
            }
            if (count == 0 && !(i == 1 && nativeFarStage)) return "no body geometry in LOD stage";
            if (count != stage.Length) Array.Resize(ref stage, count);
            stages[i] = stage;
        }
        if (mixed && !HasSeparateBody(wear, model)) return "unsupported mixed LOD";
        if (poleMaterial && !IsDryIntact(wear))
        {
            // The per-object logwall material exception was verified on this dry, intact pole.
            if (waitingDry != null && (waitingDry.Count == 0 || waitingDry[waitingDry.Count - 1] != wear)) waitingDry.Add(wear);
            return "wet or snowy long pole";
        }
        if (nativeFarStage)
        {
            Array.Resize(ref stages, 1);
            Array.Resize(ref heights, 1);
        }
        units.Add(new Unit(wear, stages, lod, size, heights, reference, mixed,
            verifiedEmptySlots || nativeFarStage ? levels : null, poleMaterial, nativeFarStage, staticBodyMaterial, usesColorVariation, wornNoise));
        return null;
    }

    // Match every slot before trusting an authored hole or a prefab-specific material.
    private static LOD[]? MatchingPrefabSlots(WearNTear wear, LODGroup group, LOD[] levels, GameObject prefab)
    {
        if (prefab == wear.gameObject) return null;
        var mapped = PrefabTransform(group.transform, wear.transform, prefab.transform);
        if (!mapped || !mapped!.TryGetComponent<LODGroup>(out var template) ||
            group.transform.GetComponent<LODGroup>() != group || !template.enabled || template.fadeMode != group.fadeMode) return null;
        var canonical = template.GetLODs();
        if (canonical.Length != levels.Length) return null;
        for (int i = 0; i < levels.Length; i++)
        {
            var expected = canonical[i].renderers;
            var actual = levels[i].renderers;
            if (expected.Length != actual.Length || canonical[i].screenRelativeTransitionHeight != levels[i].screenRelativeTransitionHeight) return null;
            for (int j = 0; j < actual.Length; j++)
            {
                var a = actual[j];
                var e = expected[j];
                if (a is null && e is null) continue;
                if (!a || !e || a.GetType() != e.GetType() ||
                    PrefabTransform(a.transform, group.transform, mapped) != e.transform ||
                    a.transform.GetComponent(a.GetType()) != a || e.transform.GetComponent(e.GetType()) != e) return null;
            }
        }
        return canonical;
    }

    // Both intact pole meshes render in the same level. Only their original shared logwall
    // material may use per-object noise in a batch; the damage and snow renderers stay native.
    private static Material? GetPoleBodyMaterial(WearNTear wear, LOD live, GameObject prefab, LOD canonical)
    {
        if (!prefab.TryGetComponent<WearNTear>(out var template) || !wear.m_new || !template.m_new ||
            !wear.m_worn || wear.m_worn != wear.m_broken || !template.m_worn || template.m_worn != template.m_broken ||
            !wear.m_snow || !template.m_snow || live.renderers.Length != 5) return null;

        Material? material = null;
        int body = 0, damaged = 0, snow = 0;
        for (int i = 0; i < live.renderers.Length; i++)
        {
            var source = live.renderers[i];
            var original = canonical.renderers[i];
            if (source == wear.m_snow && original == template.m_snow) { snow++; continue; }
            if (source.transform.IsChildOf(wear.m_worn.transform) && original.transform.IsChildOf(template.m_worn.transform))
            { damaged++; continue; }
            if (!source.transform.IsChildOf(wear.m_new.transform) || !original.transform.IsChildOf(template.m_new.transform) ||
                !source.TryGetComponent<MeshFilter>(out var filter) || !original.TryGetComponent<MeshFilter>(out var authored) ||
                !filter.sharedMesh || filter.sharedMesh != authored.sharedMesh) return null;
            var shared = original.sharedMaterial;
            if (!shared || shared.name != "logwall" || shared != source.sharedMaterial || (material && shared != material))
                return null;
            material = shared;
            body++;
        }
        return body == 2 && damaged == 2 && snow == 1 ? material : null;
    }

    private static Transform? PrefabTransform(Transform live, Transform root, Transform template)
    {
        if (live == root) return template;
        if (!live.parent) return null;
        var parent = PrefabTransform(live.parent, root, template);
        int index = live.GetSiblingIndex();
        if (!parent || index >= parent!.childCount) return null;
        var candidate = parent.GetChild(index);
        return candidate.name == live.name ? candidate : null;
    }

    internal static float OriginalWornNoise(WearNTear wear, Transform body, LODGroup lod, LOD[] levels, GameObject prefab)
    {
        bool wood = prefab.name == "woodwall";
        if ((!wood && prefab.name != "blackmarble_1x1") || levels.Length != 2 || MatchingPrefabSlots(wear, lod, levels, prefab) == null) return 0f;
        foreach (var level in levels)
            foreach (var source in level.renderers)
            {
                if (!source || IsNativeOnly(wear, body, source)) continue;
                if (source is not MeshRenderer r || !r.TryGetComponent<MeshFilter>(out var filter) || !filter.sharedMesh ||
                    filter.sharedMesh.subMeshCount != 1 || !r.sharedMaterial) return 0f;
                string materialName = r.sharedMaterial.name;
                if ((wood ? materialName is not ("woodwall_worn" or "woodwall_worn_lowlod") : materialName != "blackmarble_worn") ||
                    !OriginalBodyMaterial(wear, r, prefab, null, filter.sharedMesh.name, materialName)) return 0f;
            }
        return wood ? 1.25f : 1.5f;
    }

    private static Material? OriginalBodyMaterial(WearNTear wear, MeshRenderer renderer, GameObject prefab,
        string? rendererName, string meshName, string materialName)
    {
        if (wear.gameObject == prefab || rendererName != null && renderer.name != rendererName) return null;
        var mapped = PrefabTransform(renderer.transform, wear.transform, prefab.transform);
        if (!mapped || mapped!.GetComponent<MeshRenderer>() is not { } original ||
            renderer.GetComponent<MeshRenderer>() != renderer || !renderer.TryGetComponent<MeshFilter>(out var live) ||
            !original.TryGetComponent<MeshFilter>(out var authored) || !live.sharedMesh ||
            live.sharedMesh != authored.sharedMesh || live.sharedMesh.name != meshName) return null;
        var material = original.sharedMaterial;
        return material && material.name == materialName && material == renderer.sharedMaterial ? material : null;
    }

    internal static GameObject? ActiveBody(WearNTear wear)
    {
        if (!wear) return null;
        var intact = wear.m_new;
        var worn = wear.m_worn;
        var broken = wear.m_broken;
        if (!intact && !worn && !broken) return wear.gameObject;
        GameObject? body = intact && intact.activeInHierarchy ? intact : null;
        if (worn && worn.activeInHierarchy)
        {
            if (body && body != worn) return null;
            body = worn;
        }
        if (broken && broken.activeInHierarchy)
        {
            if (body && body != broken) return null;
            body = broken;
        }
        return body;
    }

    private static bool NeedsNativeLod(WearNTear wear, bool mixed, bool nativeFarStage, Material? poleMaterial) =>
        nativeFarStage || mixed && poleMaterial is null || BuildingFragmentVisibility.UsesVisibleFragments(wear) ||
        (wear.m_new || wear.m_worn || wear.m_broken) && ActiveBody(wear) != wear.m_new;

    private static bool HasSeparateBody(WearNTear wear, Transform body)
    {
        if (body == wear.transform || !body.IsChildOf(wear.transform)) return false;
        bool Separate(GameObject other) => !other || other.transform == body ||
            other.transform.IsChildOf(wear.transform) && !body.IsChildOf(other.transform) && !other.transform.IsChildOf(body);
        return Separate(wear.m_new) && Separate(wear.m_worn) && Separate(wear.m_broken);
    }

    internal static bool IsDryIntact(WearNTear wear) =>
        wear && wear.m_new && wear.m_new.activeInHierarchy &&
        !(wear.m_worn && wear.m_worn.activeInHierarchy) && !(wear.m_broken && wear.m_broken.activeInHierarchy) &&
        !(wear.m_wet && wear.m_wet.activeInHierarchy) && !(wear.m_snow && wear.m_snow.gameObject.activeInHierarchy) &&
        !(wear.m_snowWorn && wear.m_snowWorn.gameObject.activeInHierarchy) &&
        !(wear.m_snowBroken && wear.m_snowBroken.gameObject.activeInHierarchy);

    // These are the only recognized omissions from a mixed native group. Nothing changes their
    // LOD assignments or forceRenderingOff flags. Arbitrary siblings and unknown effects block it.
    internal static bool IsNativeOnly(WearNTear wear, Transform model, Renderer source)
    {
        if (!source || !source.transform.IsChildOf(wear.transform)) return false;
        if (source == wear.m_snow || source == wear.m_snowWorn || source == wear.m_snowBroken) return true;
        if (wear.m_wet && wear.m_wet.transform.IsChildOf(wear.transform) &&
            source.transform.IsChildOf(wear.m_wet.transform)) return source is MeshRenderer || source.GetType() == WetRenderer;
        if (source is not MeshRenderer || source.transform.IsChildOf(model)) return false;
        bool InOtherModel(GameObject other) => other && other.transform != model && !other.activeInHierarchy && other.transform.IsChildOf(wear.transform) &&
            source.transform.IsChildOf(other.transform);
        return InOtherModel(wear.m_new) || InOtherModel(wear.m_worn) || InOtherModel(wear.m_broken);
    }

    private static bool Finite(Vector3 v) =>
        float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

    private string? PanelBlocker(WearNTear wear, Transform model, MeshRenderer r, List<MeshRenderer> unavailablePanels,
        out bool usesColorVariation, bool allowColorVariation, Material? poleMaterial = null, Material? staticBodyMaterial = null, float wornNoise = 0f)
    {
        usesColorVariation = false;
        if (!r.transform.IsChildOf(model) || r == wear.m_snow || r == wear.m_snowWorn || r == wear.m_snowBroken ||
            wear.m_wet && r.transform.IsChildOf(wear.m_wet.transform)) return "overlay or external wear model";
        if (r.lightProbeUsage is not (LightProbeUsage.Off or LightProbeUsage.BlendProbes) ||
            !BuildingRenderGroup.SupportsRenderer(r)) return "renderer state";
        if (!r.TryGetComponent<MeshFilter>(out var filter) || !BuildingRenderGroup.SupportsMesh(filter.sharedMesh) ||
            !(r.localToWorldMatrix.determinant > 0f)) return "mesh or transform";
        r.GetSharedMaterials(_materials);
        if (!BuildingRenderGroup.SupportsMaterials(_materials, filter.sharedMesh.subMeshCount, poleMaterial, staticBodyMaterial, allowColorVariation, wornNoise))
            return "unsupported material";
        if (allowColorVariation && !poleMaterial && !staticBodyMaterial)
            foreach (var material in _materials) usesColorVariation |= BuildingRenderGroup.HasObjectNoise(material);
        if (!r.enabled || !r.gameObject.activeInHierarchy || r.forceRenderingOff ||
            !BuildingMaterialOverrides.TryRead(r, ref _overrideScratch, _materials, out _, materialsAlreadyRead: true))
        {
            unavailablePanels.Add(r);
            return "hidden renderer or material override";
        }
        return null;
    }

    internal void Clear()
    {
        _checkedEspHover = null;
        _prefabs.Clear();
        _components.Clear(); _lods.Clear(); _levels.Clear(); _members.Clear(); _sharedMembers.Clear();
        _renderers.Clear(); _materials.Clear(); _overrideScratch = null;
    }
}
