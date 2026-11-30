using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using RenderState = (UnityEngine.Material Material, int Layer, uint Mask, UnityEngine.Rendering.ShadowCastingMode Shadows,
    bool Receive, UnityEngine.Rendering.LightProbeUsage Light, UnityEngine.Rendering.ReflectionProbeUsage Reflection,
    UnityEngine.MotionVectorGenerationMode Motion, int Priority, bool AllowOcclusion, bool StaticShadowCaster, UnityEngine.SceneManagement.Scene Scene);

namespace BlastedSwimmingTarredBugFix;

// Owns only its visual proxies and source visibility flags. The original LODGroups keep their settings.
internal sealed class BuildingRenderGroup : IDisposable
{
    private const float WideBatchDiagonal = 12f;
    private const int DetailedBatchTriangles = 512;
    private const float NativeCloseDistance = 8f, ResumeMergeDistance = 10f;
    private static readonly int Noise = Shader.PropertyToID("_ValueNoise"), VertexNoise = Shader.PropertyToID("_ValueNoiseVertex");
    private static readonly int Mode = Shader.PropertyToID("_Mode"), ZWrite = Shader.PropertyToID("_ZWrite"),
        SrcBlend = Shader.PropertyToID("_SrcBlend"), DstBlend = Shader.PropertyToID("_DstBlend");
    private static readonly int Moveable = Shader.PropertyToID("_MoveableObject"), Triplanar = Shader.PropertyToID("_TriplanarMap"),
        LocalTriplanar = Shader.PropertyToID("_TriplanarLocalPos");

    // A cell can share a proxy only across matching render state, LOD bands and appearance policies.
    internal readonly record struct Cohort
    {
        private readonly RenderState _state;
        private readonly int _sizeMillimeters;
        private readonly float _wornNoise;
        private readonly float _near, _far;
        private readonly bool _mixedLod, _nativeFar, _cameraRange, _colorVariation;
        private readonly Material? _pole, _staticBody;

        internal Cohort(BuildingRenderSelection.Unit unit)
        {
            _state = State(unit.Stages[0][0]);
            _wornNoise = unit.WornNoise;
            _sizeMillimeters = Mathf.RoundToInt(unit.WorldSize * 1000f);
            _near = unit.Heights.Length > 0 ? unit.Heights[0] : -1f;
            _far = unit.Heights.Length > 1 ? unit.Heights[1] : -1f;
            _mixedLod = unit.MixedLod;
            _nativeFar = unit.NativeFarStage;
            _cameraRange = unit.NeedsCameraRange;
            _colorVariation = unit.UsesColorVariation;
            _pole = unit.PoleBodyMaterial;
            _staticBody = unit.StaticBodyMaterial;
        }
    }

    private readonly struct SourceSlot
    {
        internal readonly MeshRenderer Renderer;
        internal readonly GameObject Owner;
        internal readonly MeshFilter Filter;
        internal readonly Mesh Mesh;
        internal readonly Matrix4x4 World;
        internal readonly int Lod;
        internal readonly RenderState State;
        internal readonly BuildingMaterialOverrides.Values Properties;
        internal readonly Material[]? MultipleMaterials;

        internal SourceSlot(MeshRenderer renderer, MeshFilter filter, List<Material> materials, int lod, BuildingMaterialOverrides.Values properties)
        {
            Renderer = renderer;
            Owner = renderer.gameObject;
            Filter = filter;
            Mesh = filter.sharedMesh;
            World = renderer.localToWorldMatrix;
            Lod = lod;
            State = ReadState(renderer, Owner, materials[0]);
            Properties = properties;
            MultipleMaterials = materials.Count > 1 ? materials.ToArray() : null;
        }
    }

    private sealed class OriginalLod
    {
        internal readonly LODGroup Owner;
        internal readonly LOD[] Levels;
        internal readonly WearNTear? MixedPiece;
        internal readonly GameObject? Body;
        private readonly bool _requiresDryIntact;
        private readonly Vector3 _localReferencePoint;
        private readonly Matrix4x4 _world;
        private readonly float _size;

        internal OriginalLod(BuildingRenderSelection.Unit unit)
        {
            var owner = unit.Lod!;
            Owner = owner;
            MixedPiece = unit.MixedLod ? unit.Piece : null;
            Body = unit.MixedLod ? BuildingRenderSelection.ActiveBody(unit.Piece) : null;
            _requiresDryIntact = unit.PoleBodyMaterial is not null;
            Levels = owner.GetLODs();
            _size = owner.size;
            _localReferencePoint = owner.localReferencePoint;
            _world = owner.transform.localToWorldMatrix;
        }

        // GetLODs allocates; normal source checks use only nonallocating properties.
        internal bool Matches() => Owner && Owner.enabled && Owner.gameObject.activeInHierarchy && Owner.fadeMode == LODFadeMode.None &&
            Owner.lodCount == Levels.Length && Owner.size == _size && Owner.localReferencePoint.Equals(_localReferencePoint) &&
            Owner.transform.localToWorldMatrix.Equals(_world) &&
            (MixedPiece is null || Body && BuildingRenderSelection.ActiveBody(MixedPiece) == Body &&
                (!_requiresDryIntact || BuildingRenderSelection.IsDryIntact(MixedPiece)));

        internal bool MatchesLayout()
        {
            if (!Matches()) return false;
            return SameLayout(Levels, Owner.GetLODs());
        }

        internal static bool SameLayout(LOD[] before, LOD[] after)
        {
            if (before.Length != after.Length) return false;
            for (int i = 0; i < before.Length; i++)
            {
                var expected = before[i].renderers;
                var current = after[i].renderers;
                if (before[i].screenRelativeTransitionHeight != after[i].screenRelativeTransitionHeight || expected.Length != current.Length)
                    return false;
                for (int j = 0; j < expected.Length; j++)
                {
                    if (expected[j] is null && current[j] is null) continue;
                    if (!expected[j] || !current[j] || expected[j] != current[j]) return false;
                }
            }
            return true;
        }
    }

    private readonly SourceSlot[] _sources;
    private readonly OriginalLod[] _originalLods;
    private readonly Material? _poleBodyMaterial;
    private readonly bool? _standardBody;
    private readonly bool _usesColorVariation;
    private readonly float _wornNoise;
    private readonly List<(RenderState State, Shader Shader, Mesh Mesh, MeshRenderer Renderer)> _batches = new();
    private readonly List<Material> _sharedMaterials = new(1);
    private MaterialPropertyBlock? _overrideScratch;
    private GameObject? _proxy;
    private LODGroup? _proxyLod;
    private bool _hidden, _disposed, _committed;
    private bool _sourceRejected;
    private bool _hasFragmentWitnesses;
    private readonly Vector3 _lodCenter;
    private readonly bool _limitLodRange;
    private readonly bool _cornerTimbers;
    private Bounds _lodCenters, _nearBounds, _batchBounds;
    private float _lodRadius, _nearDistanceScale;
    private float _farStartScale, _farEndScale;
    private bool _preferNativeClose;
    private Camera? _lastCamera;
    private bool _lastCloseAllowed;
    private Camera? _nativeCamera;
    private Vector3 _nativePosition;
    private float _nativeFactor, _nativeRadiusSquared;
    private bool _outsideFrustum;

    internal int SourceCount => _sources.Length;
    internal bool NeedsCameraRange => _limitLodRange || _preferNativeClose || _cornerTimbers;
    internal bool StableForView => _hidden ? _cornerTimbers : _nativeCamera is not null || _outsideFrustum;
    internal bool DrawingProxy => _hidden;
    internal bool RestingClose => _preferNativeClose && _lastCamera && !_lastCloseAllowed && !_hidden;
    internal int NearRendererCount { get; private set; }
    internal int OriginalNearDrawCount { get; private set; }
    internal bool MixedLod { get; }
    internal bool RequiresDryIntact => _poleBodyMaterial is not null || _cornerTimbers;
    internal MeshRenderer Source(int index) => _sources[index].Renderer;
    internal int ProxyRendererCount => _batches.Count;
    internal int OriginalLodCount => _originalLods.Length;
    internal bool ValidateLodLayout(int index) => _originalLods[index].MatchesLayout();

    private static RenderState State(MeshRenderer r) => ReadState(r, r.gameObject, r.sharedMaterial);

    private static RenderState ReadState(MeshRenderer r, GameObject owner, Material material) =>
        (material, owner.layer, r.renderingLayerMask, r.shadowCastingMode, r.receiveShadows,
            r.lightProbeUsage, r.reflectionProbeUsage, r.motionVectorGenerationMode, r.rendererPriority,
            r.allowOcclusionWhenDynamic, r.staticShadowCaster, owner.scene);

    private static bool NoLightmap(int index) => index == -1 || index == 0xffff;

    internal static bool SupportsRenderer(MeshRenderer r) =>
        !r.isPartOfStaticBatch && !r.additionalVertexStreams && !r.probeAnchor && !r.lightProbeProxyVolumeOverride &&
        NoLightmap(r.lightmapIndex) && NoLightmap(r.realtimeLightmapIndex) && r.sortingOrder == 0 && r.sortingLayerID == 0;

    internal static bool SupportsMesh(Mesh mesh)
    {
        if (!mesh || !mesh.isReadable || mesh.vertexCount == 0 || mesh.subMeshCount == 0) return false;
        for (int i = 0; i < mesh.subMeshCount; i++)
            if (mesh.GetTopology(i) != MeshTopology.Triangles || mesh.GetIndexCount(i) == 0) return false;
        return true;
    }

    internal static bool SupportsMaterials(List<Material> materials, int subMeshes, Material? poleMaterial = null, Material? staticBodyMaterial = null,
        bool allowColorVariation = false, float wornNoise = 0f)
    {
        if (materials.Count != subMeshes || ((poleMaterial is not null || staticBodyMaterial is not null) && subMeshes != 1)) return false;
        foreach (var material in materials)
            if (!AllowsMaterial(material, poleMaterial, staticBodyMaterial, allowColorVariation, wornNoise)) return false;
        return true;
    }

    private static bool AllowsMaterial(Material m, Material? poleMaterial, Material? staticBodyMaterial, bool allowColorVariation, float wornNoise)
    {
        if (!m || !m.shader) return false;
        if (staticBodyMaterial is null)
            return m.shader.name == "Custom/Piece" && AllowsMaterialValues(m, poleMaterial, allowColorVariation: allowColorVariation, wornNoise: wornNoise);
        bool iron = m.name == "iron";
        return m == staticBodyMaterial && (iron ? m.shader.name == "Standard" : m.name == "stonefence_mat" && m.shader.name == "Custom/StaticRock") &&
            AllowsMaterialValues(m, poleMaterial, iron);
    }

    internal static bool HasObjectNoise(Material material) => material.HasProperty(Noise) && material.GetFloat(Noise) != 0f;

    private static bool AllowsMaterialValues(Material m, Material? poleMaterial = null, bool? standardBody = null, bool allowColorVariation = false,
        Dictionary<Material, bool>? frameColorChecks = null, float wornNoise = 0f)
    {
        if (standardBody.HasValue)
        {
            if (m.renderQueue != (int)RenderQueue.Geometry || HasObjectNoise(m)) return false;
            return !standardBody.Value || m.HasProperty(Mode) && m.GetFloat(Mode) == 0f &&
                m.HasProperty(ZWrite) && m.GetFloat(ZWrite) == 1f && m.HasProperty(SrcBlend) && m.GetFloat(SrcBlend) == (int)BlendMode.One &&
                m.HasProperty(DstBlend) && m.GetFloat(DstBlend) == (int)BlendMode.Zero &&
                !m.IsKeywordEnabled("_ALPHATEST_ON") && !m.IsKeywordEnabled("_ALPHABLEND_ON") &&
                !m.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON");
        }
        if (poleMaterial is not null)
            return m == poleMaterial && m.renderQueue == (int)RenderQueue.Geometry &&
                m.HasProperty(Noise) && m.GetFloat(Noise) == 0.5f &&
                m.HasProperty(VertexNoise) && m.GetFloat(VertexNoise) == 0f;
        if (!HasObjectNoise(m)) return m.renderQueue < 2500;
        if (!allowColorVariation) return false;
        float noise = m.GetFloat(Noise);
        if (!(noise is > 0f and <= 1f || noise == wornNoise)) return false;
        if (frameColorChecks != null && frameColorChecks.TryGetValue(m, out bool known)) return known;
        // Combining rotated bodies changes their shader's object origin. Only the opaque
        // vertex-noise variant can merge when color variation is allowed.
        bool accepted = m.renderQueue == (int)RenderQueue.Geometry &&
            m.HasProperty(VertexNoise) && m.GetFloat(VertexNoise) is > 0.5f and <= 1f &&
            (!m.HasProperty(Moveable) || m.GetFloat(Moveable) == 0f) &&
            (!m.HasProperty(Triplanar) || m.GetFloat(Triplanar) == 0f || !m.HasProperty(LocalTriplanar) || m.GetFloat(LocalTriplanar) == 0f) &&
            (!m.HasProperty(Mode) || m.GetFloat(Mode) == 0f) && (!m.HasProperty(ZWrite) || m.GetFloat(ZWrite) == 1f) &&
            (!m.HasProperty(SrcBlend) || m.GetFloat(SrcBlend) == (int)BlendMode.One) &&
            (!m.HasProperty(DstBlend) || m.GetFloat(DstBlend) == (int)BlendMode.Zero) &&
            !m.IsKeywordEnabled("_ALPHATEST_ON") && !m.IsKeywordEnabled("_ALPHABLEND_ON") && !m.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON") &&
            m.GetTag("RenderType", false) == "Opaque";
        // Unity exposes effective material tags as strings. Read a shared material only
        // once per validation pass, including any runtime SetOverrideTag change.
        if (frameColorChecks != null) frameColorChecks[m] = accepted;
        return accepted;
    }

    internal bool PropertiesMatch(int slot, bool materialsAlreadyRead = false) =>
        BuildingMaterialOverrides.TryRead(_sources[slot].Renderer, ref _overrideScratch, _sharedMaterials, out var values, materialsAlreadyRead) &&
        values == _sources[slot].Properties;

    internal BuildingRenderGroup(MeshRenderer[][] stages, Vector3 referencePoint, List<BuildingRenderSelection.Unit> units)
    {
        var first = units[0];
        bool hasLod = first.Heights.Length != 0;
        MixedLod = first.MixedLod;
        _usesColorVariation = first.UsesColorVariation;
        _wornNoise = first.WornNoise;
        // Replacing small native instancing batches cost frame time in the mixed base.
        // Each intact corner contributes eight independent struts; the thatch keeps its own LOD.
        _cornerTimbers = units.Count > 64 * 8 && first.IsCornerTimber && units.All(unit => unit.IsCornerTimber);
        _poleBodyMaterial = first.PoleBodyMaterial;
        var staticBodyMaterial = first.StaticBodyMaterial;
        _standardBody = staticBodyMaterial ? staticBodyMaterial!.name == "iron" : null;
        _sources = new SourceSlot[stages.Sum(stage => stage.Length)];
        _originalLods = new OriginalLod[hasLod ? units.Count : 0];
        _limitLodRange = first.NeedsCameraRange ||
            (hasLod && _poleBodyMaterial is null && stages[0].Length < BuildingBatchRenderer.MinimumSlots);
        _lodCenter = referencePoint;
        _lodCenters = new Bounds(referencePoint, Vector3.zero);
    }

    // The parent stays inactive until the original LODs and sources pass a final check together.
    internal IEnumerable<bool> Prepare(MeshRenderer[][] stages, float worldSize, float[] transitionHeights,
        Vector3 referencePoint, List<BuildingRenderSelection.Unit> units)
    {
        bool hasLod = transitionHeights.Length != 0;
        var staticBodyMaterial = units[0].StaticBodyMaterial;
        if (stages.Length < 1 || stages.Length > 2 || stages.Any(stage => stage.Length == 0) ||
            (hasLod ? stages.Length != transitionHeights.Length : stages.Length != 1) ||
            units.Count == 0 || (_poleBodyMaterial is not null && (!MixedLod || stages.Length != 1)) ||
            units.Any(unit => hasLod != (bool)unit.Lod || unit.MixedLod != MixedLod || unit.UsesColorVariation != _usesColorVariation ||
                unit.PoleBodyMaterial != _poleBodyMaterial || unit.StaticBodyMaterial != staticBodyMaterial || unit.WornNoise != _wornNoise))
            throw new ArgumentException("Incomplete building LOD stages.");
        if (hasLod && (!(worldSize > 0f) || float.IsInfinity(worldSize)))
            throw new ArgumentException("Invalid world size for building LOD.");
        for (int i = 0; i < transitionHeights.Length; i++)
            if (!(transitionHeights[i] >= 0f && transitionHeights[i] <= 1f) ||
                (i > 0 && transitionHeights[i] >= transitionHeights[i - 1]))
                throw new ArgumentException("Invalid building LOD transition.");

        var owners = new Dictionary<MeshRenderer, (int Owner, int Stage)>();
        float minSize = worldSize, maxSize = worldSize;
        for (int i = 0; i < _originalLods.Length; i++)
        {
            if (!units[i].Lod || !units[i].Piece)
                throw new ArgumentException("Building owner disappeared during selection.");
            var original = new OriginalLod(units[i]);
            var verifiedLayout = units[i].LayoutWithEmptySlots;
            if (verifiedLayout != null && !OriginalLod.SameLayout(verifiedLayout, original.Levels))
                throw new ArgumentException("Building LOD slots changed during selection.");
            _originalLods[i] = original;
            var scale = original.Owner.transform.lossyScale;
            float size = original.Owner.size * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            if (_limitLodRange)
            {
                minSize = Mathf.Min(minSize, size);
                maxSize = Mathf.Max(maxSize, size);
                _lodCenters.Encapsulate(units[i].ReferencePoint);
                _lodRadius = Mathf.Max(_lodRadius, Vector3.Distance(referencePoint, units[i].ReferencePoint));
            }
            // Ignore sub-millimetre differences from rotating equally scaled prefab instances.
            if (!original.Matches() || !original.Owner.transform.TransformPoint(original.Owner.localReferencePoint).Equals(units[i].ReferencePoint) ||
                original.Levels.Length != (units[i].NativeFarStage ? 2 : stages.Length) ||
                Mathf.Abs(size - worldSize) > 0.001f)
                throw new ArgumentException("Building LOD changed during selection.");
            for (int level = 0; level < stages.Length; level++)
            {
                var native = original.Levels[level];
                if (!Mathf.Approximately(native.screenRelativeTransitionHeight, transitionHeights[level]))
                    throw new ArgumentException("Building LOD thresholds differ.");
                foreach (var renderer in native.renderers)
                {
                    if (renderer is null && verifiedLayout != null) continue;
                    if (!renderer || !renderer.transform.IsChildOf(original.Owner.transform))
                        throw new ArgumentException("Building LOD has a missing or external source.");
                    if (original.MixedPiece is { } piece)
                    {
                        var body = original.Body!.transform;
                        if (BuildingRenderSelection.IsNativeOnly(piece, body, renderer)) continue;
                        if (!renderer.transform.IsChildOf(body))
                            throw new ArgumentException("Unrecognized source in a mixed building LOD.");
                    }
                    if (renderer is not MeshRenderer source || !owners.TryAdd(source, (i, level)))
                        throw new ArgumentException("Building LOD has a missing or shared source.");
                }
            }
            yield return true;
        }

        if (_limitLodRange)
        {
            _nearDistanceScale = transitionHeights[0] > 0f ? minSize / transitionHeights[0] : float.PositiveInfinity;
            if (stages.Length == 2)
            {
                _farStartScale = maxSize / transitionHeights[0];
                _farEndScale = transitionHeights[1] > 0f ? minSize / transitionHeights[1] : float.PositiveInfinity;
            }
        }
        if (!stages[0][0]) throw new ArgumentException("Building render sources changed during selection.");
        Scene scene = stages[0][0].gameObject.scene;
        _proxy = new GameObject("Blasted building cell") { hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave };
        _proxy.SetActive(false);
        if (_proxy.scene != scene) SceneManager.MoveGameObjectToScene(_proxy, scene);
        _proxy.transform.position = hasLod ? referencePoint : stages[0][0].bounds.center;
        var levels = new LOD[transitionHeights.Length];
        int slot = 0;
        var unique = new HashSet<MeshRenderer>();
        var meshLayouts = new Dictionary<Mesh, int>();
        var layouts = new List<VertexAttributeDescriptor[]>();
        int LayoutOf(Mesh mesh)
        {
            if (meshLayouts.TryGetValue(mesh, out int known)) return known;
            var attributes = mesh.GetVertexAttributes();
            int layout = layouts.FindIndex(other => other.SequenceEqual(attributes));
            if (layout < 0) { layout = layouts.Count; layouts.Add(attributes); }
            meshLayouts.Add(mesh, layout);
            return layout;
        }
        for (int level = 0; level < stages.Length; level++)
        {
            var proxies = new List<Renderer>();
            var cohorts = new Dictionary<(RenderState State, int Layout, Mesh? PoleModel, BuildingMaterialOverrides.Values Properties, Vector3Int Region), List<(int Slot, int SubMesh)>>();
            foreach (var renderer in stages[level])
            {
                if (!renderer || !unique.Add(renderer) || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                    renderer.forceRenderingOff || renderer.gameObject.scene != scene ||
                    !renderer.TryGetComponent(out MeshFilter filter) || !SupportsMesh(filter.sharedMesh))
                    throw new ArgumentException("Building render sources changed during selection.");
                renderer.GetSharedMaterials(_sharedMaterials);
                if (!SupportsMaterials(_sharedMaterials, filter.sharedMesh.subMeshCount, _poleBodyMaterial, staticBodyMaterial, _usesColorVariation, _wornNoise) ||
                    !BuildingMaterialOverrides.TryRead(renderer, ref _overrideScratch, _sharedMaterials, out var properties, materialsAlreadyRead: true))
                    throw new ArgumentException("Building material slots changed during selection.");
                int lod = -1;
                if (hasLod)
                {
                    if (!owners.TryGetValue(renderer, out var owner) || owner.Stage != level)
                        throw new ArgumentException("Source does not belong to the declared LOD stage.");
                    lod = owner.Owner;
                }
                var source = new SourceSlot(renderer, filter, _sharedMaterials, lod, properties);
                _sources[slot] = source;
                int layout = LayoutOf(source.Mesh);
                var state = source.State;
                var bounds = level == 0 ? renderer.bounds : default;
                // Keep one ownership group. Smaller mesh bounds let Unity cull dense roof timbers independently.
                var region = _cornerTimbers ? Vector3Int.FloorToInt(bounds.center / 16f) : default;
                for (int subMesh = 0; subMesh < _sharedMaterials.Count; subMesh++)
                {
                    state.Material = _sharedMaterials[subMesh];
                    var key = (state, layout, _poleBodyMaterial is null ? null : source.Mesh, properties, region);
                    if (!cohorts.TryGetValue(key, out var parts))
                        cohorts.Add(key, parts = new());
                    parts.Add((slot, subMesh));
                }
                if (level == 0)
                {
                    OriginalNearDrawCount += _sharedMaterials.Count;
                    if (slot == 0) _nearBounds = bounds;
                    else _nearBounds.Encapsulate(bounds);
                }
                slot++;
                yield return true;
            }
            foreach (var cohort in cohorts)
            {
                proxies.Add(BuildBatch(cohort.Key.State, cohort.Key.Properties, cohort.Value));
                yield return true;
            }
            if (level == 0)
            {
                NearRendererCount = proxies.Count;
                long triangles = 0;
                foreach (var batch in _batches)
                    triangles += (long)batch.Mesh.GetIndexCount(0) / 3;
                // Wide, detailed batches submit the whole mesh when a nearby camera sees just one end.
                _preferNativeClose = !_cornerTimbers && _nearBounds.size.sqrMagnitude >= WideBatchDiagonal * WideBatchDiagonal &&
                    triangles >= DetailedBatchTriangles;
            }
            if (hasLod) levels[level] = new LOD(transitionHeights[level], proxies.ToArray());
        }
        if (hasLod)
        {
            if (owners.Count != unique.Count) throw new ArgumentException("Partial ownership of a native LOD group.");
            _proxyLod = _proxy.AddComponent<LODGroup>();
            _proxyLod.fadeMode = LODFadeMode.None;
            _proxyLod.SetLODs(levels);
            // Unity applies camera FOV, quality and lodBias. Keep the source object's effective
            // size and center the transition on this cohort, independent of the cell mesh bounds.
            _proxyLod.localReferencePoint = Vector3.zero;
            _proxyLod.size = worldSize;
        }
        if (NearRendererCount >= OriginalNearDrawCount) yield break;
        foreach (var unit in units)
        {
            if (!unit.Piece) throw new ArgumentException("Building owner disappeared during selection.");
            if (!BuildingFragmentVisibility.UsesVisibleFragments(unit.Piece)) continue;
            if (!BuildingFragmentVisibility.Available || (unit.Lod && !NeedsCameraRange))
                throw new InvalidOperationException("Native fragment visibility is unavailable.");
            _hasFragmentWitnesses = true;
            // While preparing, the witness is inactive and normal fragment selection still sees the original.
            foreach (var source in unit.Stages[0])
            {
                if (!source) throw new ArgumentException("Building fragment source disappeared during selection.");
                BuildingFragmentVisibility.Attach(_proxy, unit.Piece.gameObject, source);
                yield return true;
            }
        }
    }

    private MeshRenderer BuildBatch(RenderState state, BuildingMaterialOverrides.Values properties, List<(int Slot, int SubMesh)> inputs)
    {
        Bounds bounds = _sources[inputs[0].Slot].Renderer.bounds;
        for (int i = 1; i < inputs.Count; i++) bounds.Encapsulate(_sources[inputs[i].Slot].Renderer.bounds);
        if (_batches.Count == 0) _batchBounds = bounds;
        else _batchBounds.Encapsulate(bounds);
        var local = Matrix4x4.Translate(-bounds.center);
        var parts = new CombineInstance[inputs.Count];
        int vertices = 0;
        long indices = 0;
        for (int i = 0; i < inputs.Count; i++)
        {
            var (slot, subMesh) = inputs[i];
            var source = _sources[slot];
            vertices = checked(vertices + source.Mesh.vertexCount);
            indices += source.Mesh.GetIndexCount(subMesh);
            parts[i] = new CombineInstance { mesh = source.Mesh, subMeshIndex = subMesh, transform = local * source.World };
        }

        var child = new GameObject("Blasted building mesh");
        child.transform.SetParent(_proxy!.transform, false);
        child.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;
        child.transform.position = bounds.center;
        child.layer = state.Layer;
        var filter = child.AddComponent<MeshFilter>();
        var renderer = child.AddComponent<MeshRenderer>();
        var mesh = new Mesh { name = "Blasted building mesh", hideFlags = HideFlags.DontSave };
        _batches.Add((state, state.Material.shader, mesh, renderer));
        if (vertices > 65535) mesh.indexFormat = IndexFormat.UInt32;
        mesh.CombineMeshes(parts, true, true, false);
        if (mesh.vertexCount == 0 || mesh.vertexCount > vertices || mesh.subMeshCount != 1 || mesh.GetIndexCount(0) != indices)
            throw new InvalidOperationException("Combined building mesh is incomplete.");
        mesh.UploadMeshData(true);
        filter.sharedMesh = mesh;
        renderer.sharedMaterial = state.Material;
        if (properties != default)
        {
            _overrideScratch ??= new MaterialPropertyBlock();
            properties.Apply(_overrideScratch);
            renderer.SetPropertyBlock(_overrideScratch);
        }
        renderer.renderingLayerMask = state.Mask;
        renderer.shadowCastingMode = state.Shadows;
        renderer.receiveShadows = state.Receive;
        renderer.lightProbeUsage = state.Light;
        renderer.reflectionProbeUsage = state.Reflection;
        renderer.motionVectorGenerationMode = state.Motion;
        renderer.rendererPriority = state.Priority;
        renderer.allowOcclusionWhenDynamic = state.AllowOcclusion;
        renderer.staticShadowCaster = state.StaticShadowCaster;
        renderer.localBounds = new Bounds(Vector3.zero, bounds.size);
        return renderer;
    }

    internal bool ValidateState() => ValidateFrameState(null);

    internal bool ValidateFrameState(Dictionary<Material, bool>? frameColorChecks)
    {
        if (_sourceRejected || _disposed || (_hasFragmentWitnesses && !BuildingFragmentVisibility.Available) || !_proxy || _proxy!.activeSelf != _hidden ||
            (_originalLods.Length > 0 && (!_proxyLod || !_proxyLod!.enabled))) return false;
        foreach (var batch in _batches)
            if (!batch.Mesh || !batch.Renderer || !batch.Renderer.enabled || !batch.State.Material ||
                batch.State.Material.shader != batch.Shader ||
                !AllowsMaterialValues(batch.State.Material, _poleBodyMaterial, _standardBody, _usesColorVariation, frameColorChecks, _wornNoise))
                return false;
        return true;
    }

    internal bool TryActivate(List<BuildingRenderSelection.Unit> units, BuildingRenderSelection selection, ZNetScene? scene)
    {
        if (!ValidateState()) return false;
        WearNTear? previous = null;
        foreach (var unit in units)
        {
            if (!unit.Piece || !unit.Piece.isActiveAndEnabled ||
                (unit.Piece != previous && (!selection.CanTrack(unit.Piece, scene) ||
                    (RequiresDryIntact && !BuildingRenderSelection.IsDryIntact(unit.Piece))))) return false;
            previous = unit.Piece;
            var body = BuildingRenderSelection.ActiveBody(unit.Piece);
            if (!body || !body!.transform.IsChildOf(unit.Piece.transform)) return false;
            if (_wornNoise != 0f)
            {
                var prefab = scene ? scene!.GetPrefab(unit.Piece.GetComponent<ZNetView>().GetZDO().GetPrefab()) : null;
                if (!prefab || body != unit.Piece.m_worn || !unit.Lod ||
                    BuildingRenderSelection.OriginalWornNoise(unit.Piece, body.transform, unit.Lod!, unit.Lod!.GetLODs(), prefab!) != _wornNoise)
                    return false;
            }
            foreach (var stage in unit.Stages)
                foreach (var source in stage)
                    if (!source || !source.transform.IsChildOf(body.transform)) return false;
            bool needsWitness = BuildingFragmentVisibility.UsesVisibleFragments(unit.Piece);
            if (_hasFragmentWitnesses || needsWitness)
                foreach (var source in unit.Stages[0])
                    if (BuildingFragmentVisibility.HasWitness(source, unit.Piece.gameObject, _proxy!) != needsWitness)
                        return false;
        }
        if (!ValidateAllSources()) return false;
        _committed = true;
        if (!NeedsCameraRange) SetDrawingProxy(true);
        return true;
    }

    // Only a distance rejection certifies a radius where the originals remain in use.
    // A frustum miss is valid only for the exact culling matrix. Deferred wake budgets always retry.
    internal void ApplyCameraRange(Camera camera, Vector3 cameraPosition, float distanceFactor, bool outerCamera, bool sameView,
        ref int wakeBudget, in Matrix4x4 cullingMatrix, Plane[] planes, ref bool planesReady)
    {
        // These independent timbers always use the same mesh. Wake them when a camera first
        // sees their bounds; subsequent cameras can use the proxy at any distance.
        if (_cornerTimbers && _hidden) return;
        if (sameView && _outsideFrustum) return;
        _outsideFrustum = false;
        if (outerCamera && !_hidden && ReferenceEquals(camera, _nativeCamera) && distanceFactor == _nativeFactor &&
            (cameraPosition - _nativePosition).sqrMagnitude < _nativeRadiusSquared) return;
        _nativeCamera = null;
        bool merge = distanceFactor > 0f;
        float clearance = merge ? 0f : float.PositiveInfinity;
        float closeClearance = float.PositiveInfinity;
        if (merge && _preferNativeClose)
        {
            // For the same camera, leave a 2m gap between release and re-entry.
            float distance = outerCamera && _lastCamera == camera && _lastCloseAllowed ? NativeCloseDistance : ResumeMergeDistance;
            float squared = _nearBounds.SqrDistance(cameraPosition);
            merge = squared > distance * distance;
            if (!merge) clearance = distance - Mathf.Sqrt(squared);
            else closeClearance = Mathf.Sqrt(squared) - NativeCloseDistance;
            if (outerCamera)
            {
                _lastCamera = camera;
                _lastCloseAllowed = merge;
            }
        }
        if (merge && _limitLodRange)
        {
            const float margin = 0.8f;
            float near = _nearDistanceScale * distanceFactor * margin - _lodRadius;
            float centerSquared = (cameraPosition - _lodCenter).sqrMagnitude;
            merge = near > 0f && centerSquared < near * near;
            if (!merge) clearance = near > 0f ? Mathf.Sqrt(centerSquared) - near : float.PositiveInfinity;
            if (!merge && _farEndScale > 0f)
            {
                // Use the actual low meshes only when every original center (and the proxy)
                // is past the first transition and still inside the last culling distance.
                float start = _farStartScale * distanceFactor / margin;
                float end = _farEndScale * distanceFactor * margin;
                var delta = cameraPosition - _lodCenters.center;
                var farthest = new Vector3(Mathf.Abs(delta.x), Mathf.Abs(delta.y), Mathf.Abs(delta.z)) + _lodCenters.extents;
                float closestSquared = _lodCenters.SqrDistance(cameraPosition);
                float farthestSquared = farthest.sqrMagnitude;
                merge = closestSquared > start * start && farthestSquared < end * end;
                if (!merge) clearance = Mathf.Min(clearance, Mathf.Max(start - Mathf.Sqrt(closestSquared), Mathf.Sqrt(farthestSquared) - end));
            }
        }
        clearance = Mathf.Min(clearance, closeClearance);
        if (!merge && outerCamera && clearance > 0.001f)
        {
            _nativeCamera = camera;
            _nativePosition = cameraPosition;
            _nativeFactor = distanceFactor;
            float radius = clearance - 0.001f;
            _nativeRadiusSquared = radius * radius;
        }
        if (_hidden == merge || _disposed || _sourceRejected) return;
        if (merge)
        {
            // Offscreen originals still cast shadows. Validate and hide them when their group enters view.
            if (!planesReady)
            {
                GeometryUtility.CalculateFrustumPlanes(cullingMatrix, planes);
                planesReady = true;
            }
            if (!GeometryUtility.TestPlanesAABB(planes, _batchBounds))
            {
                _outsideFrustum = outerCamera;
                return;
            }
            // Several cameras can cross the same bands in one frame. Keep deferred groups
            // entirely native. A group larger than a fresh budget can still wake atomically.
            if (wakeBudget >= 0)
            {
                if (_sources.Length > wakeBudget && wakeBudget != BuildingBatchRenderer.WakeSlotsPerFrame) return;
                wakeBudget = Math.Max(0, wakeBudget - _sources.Length);
            }
            if (!ValidateFrameState(null) || !ValidateAllSources())
            {
                // Leave originals visible until the manager releases and rebuilds this group.
                _sourceRejected = true;
                return;
            }
        }
        SetDrawingProxy(merge);
    }

    private void SetDrawingProxy(bool value)
    {
        if (_hidden == value) return;
        try
        {
            if (_hasFragmentWitnesses)
                foreach (var source in _sources)
                    BuildingFragmentVisibility.Transfer(source.Renderer, _proxy!, _hidden);
            _hidden = value;
            _proxy!.SetActive(value);
            foreach (var source in _sources)
                if (source.Renderer) source.Renderer.forceRenderingOff = value;
        }
        catch { Dispose(); throw; }
    }

    private bool ValidateAllSources()
    {
        // This pass runs synchronously. A layout check includes the owner's live state,
        // including its transform and active body, which can be shared by many source slots.
        foreach (var lod in _originalLods)
            if (!lod.MatchesLayout()) return false;
        AuditSlice slice = default;
        for (int i = 0; i < _sources.Length; i++)
            if (!ValidateRenderer(i, ref slice)) return false;
        return true;
    }

    // Lives on the stack for a single group's uninterrupted sequence of property reads.
    // A camera reactivation, later frame, or another group always starts with an empty slice.
    internal struct AuditSlice
    {
        internal int LastLodPlusOne;
        private Mesh? _mesh;
        private int _subMeshes;

        internal bool MatchesMesh(Mesh mesh, int materialCount)
        {
            if (!ReferenceEquals(mesh, _mesh))
            {
                if (!mesh) return false;
                _mesh = mesh;
                _subMeshes = mesh.subMeshCount;
            }
            return _subMeshes == materialCount;
        }
    }

    internal bool ValidateSource(int i, ref AuditSlice slice)
    {
        int lod = _sources[i].Lod;
        if (lod >= 0 && lod + 1 != slice.LastLodPlusOne)
        {
            if (!_originalLods[lod].Matches()) return false;
            slice.LastLodPlusOne = lod + 1;
        }
        return ValidateRenderer(i, ref slice);
    }

    private bool ValidateRenderer(int i, ref AuditSlice slice)
    {
        ref readonly var source = ref _sources[i];
        var r = source.Renderer;
        if (!r || !r.enabled || r.forceRenderingOff != _hidden) return false;
        var owner = source.Owner;
        if (!owner.activeInHierarchy ||
            !source.Filter || source.Filter.sharedMesh != source.Mesh || !r.localToWorldMatrix.Equals(source.World)) return false;
        r.GetSharedMaterials(_sharedMaterials);
        int count = source.MultipleMaterials?.Length ?? 1;
        if (_sharedMaterials.Count != count || !slice.MatchesMesh(source.Mesh, count) || ReadState(r, owner, _sharedMaterials[0]) != source.State) return false;
        for (int j = 1; j < count; j++)
            if (_sharedMaterials[j] != source.MultipleMaterials![j]) return false;
        return (!_hasFragmentWitnesses || BuildingFragmentVisibility.BoundsMatch(r)) &&
            PropertiesMatch(i, materialsAlreadyRead: true) && SupportsRenderer(r);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hasFragmentWitnesses)
            foreach (var source in _sources)
                BuildingFragmentVisibility.Remove(source.Renderer, _proxy!, _hidden, _committed);
        if (_proxy) _proxy!.SetActive(false);
        if (_hidden)
            foreach (var source in _sources)
                if (source.Renderer) source.Renderer.forceRenderingOff = false;
        if (_proxy) Object.Destroy(_proxy);
        foreach (var batch in _batches)
            if (batch.Mesh) Object.Destroy(batch.Mesh);
        _batches.Clear();
    }
}
