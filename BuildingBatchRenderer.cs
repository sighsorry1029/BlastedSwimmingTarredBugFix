using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

// Activate and validate persistent renderers after the game's late material and visual updates.
[DefaultExecutionOrder(32000)]
internal sealed class BuildingBatchRenderer : MonoBehaviour
{
    internal const int MinimumSlots = 8;
    private const int MaxVertices = 65535;
    private const int MergeChecksPerFrame = 256;
    internal const int WakeSlotsPerFrame = 256;
    private const float LargeSceneSweepSeconds = 0.25f;
    private const int NativeSourceAuditStride = 4;
    private const int CloseSourceAuditStride = 32;
    private const int LodChecksPerFrame = 8;
    private static readonly string[] OtherOwners = { "kg.BatchRenderer", "com.Fire.FiresEasyBakeMeshes", "MidnightsFX.ValheimCommunityPatch",
        "com.chase.valheimenhancededition", "com.chase.perfmod", "com.pup.instancecombiner.safe", "valheim.buildpieceprofiler", "ru.ivest.farlands" };

    private sealed class Cell
    {
        internal readonly HashSet<WearNTear> Pieces = new();
        internal readonly List<BuildingRenderGroup> Groups = new();
        internal readonly Dictionary<WearNTear, List<BuildingRenderGroup>> ByPiece = new();
        internal readonly List<GameObject> InactiveRoots = new();
        internal readonly List<MeshRenderer> UnavailablePanels = new();
        internal readonly List<WearNTear> WaitingDry = new();
        internal float NextRecoveryCheck;
        internal float Due = float.PositiveInfinity;
        internal IEnumerator<bool>? Rebuild;
        internal long BuildTicks;
        internal bool StaleCandidate, Retried;
        internal float NextNativeAudit;
        internal int DrawingGroups, SourceCount, LodCount, NativeSourceOffset, NativeLodOffset;
        private int _recoveryOffset;

        internal bool HasRecovered(float now, ref MaterialPropertyBlock? scratch, List<Material> materials)
        {
            int panelEnd = InactiveRoots.Count + UnavailablePanels.Count;
            int count = panelEnd + WaitingDry.Count;
            if (now < NextRecoveryCheck || count == 0) return false;
            NextRecoveryCheck = now + 1f;
            for (int i = 0; i < Math.Min(16, count); i++)
            {
                if (_recoveryOffset >= count) _recoveryOffset = 0;
                int slot = _recoveryOffset++;
                if (slot < InactiveRoots.Count)
                {
                    var root = InactiveRoots[slot];
                    if (root && root.activeInHierarchy && root.TryGetComponent<WearNTear>(out var wear) &&
                        wear.isActiveAndEnabled && BuildingRenderSelection.ActiveBody(wear)) return true;
                }
                else if (slot < panelEnd)
                {
                    var panel = UnavailablePanels[slot - InactiveRoots.Count];
                    if (panel && panel.enabled && panel.gameObject.activeInHierarchy && !panel.forceRenderingOff &&
                        BuildingMaterialOverrides.TryRead(panel, ref scratch, materials, out _)) return true;
                }
                else if (BuildingRenderSelection.IsDryIntact(WaitingDry[slot - panelEnd])) return true;
            }
            return false;
        }
    }

    private ConfigEntry<bool>? _setting;
    private ConfigEntry<bool>? _benchmarkSetting;
    private bool _settledLastFrame;
    private BuildingBatchBenchmark? _benchmark;
    private BuildingBatchSurvey? _survey;
    private ZNetScene? _scene;
    private bool _requested, _active;
    private string _reason = "";
    private Harmony? _hooks;
    private static BuildingBatchRenderer? _listener;
    private readonly Queue<WearNTear> _pending = new();
    private readonly List<WearNTear> _materialSubtree = new();
    private readonly Dictionary<Vector3Int, Cell> _cells = new();
    private readonly Dictionary<WearNTear, (Cell Cell, GameObject? Body)> _membership = new();
    private readonly Dictionary<Renderer, (Cell Cell, BuildingRenderGroup Group, int Slot)> _mergedOwners = new();
    private readonly List<(Cell Cell, BuildingRenderGroup Group)> _cameraGroups = new();
    private readonly Stack<Camera> _renderingCameras = new();
    private int _dryOnlyGroups;
    private Camera? _restingCamera;
    private Vector3 _restingCameraPosition;
    private float _restingCameraFactor;
    private Matrix4x4 _restingCullingMatrix;
    private bool _allCameraGroupsResting;
    private readonly Plane[] _cameraPlanes = new Plane[6];
    private int _cameraLayers, _cameraFrame;
    private int _wakeFrame = -1, _wakeBudget;
    private readonly List<Vector3Int> _empty = new();
    private readonly BuildingRenderSelection _selection = new();
    private MaterialPropertyBlock? _overrideScratch;
    private readonly List<Material> _sharedMaterials = new(1);
    private readonly Dictionary<Material, bool> _frameColorChecks = new();
    private int _drawn, _nativeBatches, _checkedSlots, _auditOffset, _lodAuditOffset;
    private int _nativeAuditPhase;
    private double _lastWorkMs, _lastValidationMs;
    private long _meshEventTicks;
    private double _lastMeshEventMs;
    private bool _timeMeshEvents;
    private bool _reported;
    private double _maxCellMs, _maxSliceMs;
    private int _builtCells;

    internal void Configure(ConfigFile config)
    {
        _setting = config.Bind("Client rendering", "Building render mode", true,
            "Merge compatible static building meshes on this client. Wood grain and stone color may vary on merged pieces.");
        _benchmarkSetting = config.Bind("Client rendering", "Building render benchmark", false,
            "Run one Off/On/Off comparison in a loaded world. Close settings and keep the same view. Results go to LogOutput.log. Uncheck to cancel. Clears automatically when finished.");
        _survey = new BuildingBatchSurvey(this);
    }

    private void StartBenchmark(ZNetScene scene, Player player)
    {
        if (OtherRendererOwner() is string owner)
        {
            BuildingBatchBenchmark.Report($"unavailable: {owner} handles building rendering.");
            _benchmarkSetting!.Value = false;
            return;
        }
        _benchmark = new BuildingBatchBenchmark(scene, player);
        BuildingBatchBenchmark.Report("started. Surveying structures before the Off/On/Off comparison. Close settings and keep the same view.");
    }

    private void EndBenchmark(string? reason)
    {
        var run = _benchmark;
        if (run == null) return;
        _benchmark = null;
        _survey?.CancelBenchmark();
        run.Dispose();
        _benchmarkSetting!.Value = false;
        if (reason != null) BuildingBatchBenchmark.Report($"cancelled: {reason}. Returning to configured rendering settings.");
        run.NotifyFinished(reason == null);
    }

    private void StartBenchmarkSurvey(BuildingBatchBenchmark run)
    {
        run.SurveyStarted = true;
        if (_survey!.TryStartBenchmark(success =>
        {
            if (_benchmark != run) return;
            if (!success) { EndBenchmark("survey interrupted"); return; }
            run.BeginTiming();
        })) return;
        EndBenchmark("could not start the building survey");
    }

    internal static bool IsMerging => _listener?._active == true;
    internal bool IsBenchmarking => _benchmark != null;
    private bool WantsMerge => _benchmark?.WantsMerge ?? _setting?.Value == true;

    private void LateUpdate()
    {
        if (_setting == null || _benchmarkSetting == null) return;
        if (!_setting.Value && !_requested && !_benchmarkSetting.Value && !IsBenchmarking) return;
        var player = Player.m_localPlayer;
        var localScene = player ? ZNetScene.instance : null;
        try
        {
            if (_benchmark is { } run)
            {
                if (!_benchmarkSetting.Value) EndBenchmark("disabled in settings");
                else if (!localScene || !player || localScene != run.Scene || player != run.Player)
                    EndBenchmark("local world or player changed");
            }
            else if (_benchmarkSetting.Value && localScene && player)
                StartBenchmark(localScene!, player!);

            bool wanted = WantsMerge;
            var scene = wanted ? localScene : null;
            if (_benchmark is { Stage: not BuildingBatchBenchmark.Phase.Survey } measuring &&
                wanted == _requested && ReferenceEquals(scene, _scene))
                ObservePreviousFrame(measuring);
            // Completing a window can advance the phase or return control to the saved settings.
            wanted = WantsMerge;
            scene = wanted ? localScene : null;
            _timeMeshEvents = IsBenchmarking && wanted;
            if (_requested != wanted || !ReferenceEquals(scene, _scene))
            {
                StopSession();
                _requested = wanted;
                _scene = scene;
                _reason = "";
                if (wanted && scene) StartSession();
            }
            if (_active) Frame();
            if (_benchmark is { Stage: BuildingBatchBenchmark.Phase.Survey, SurveyStarted: false } pending && !_active)
                StartBenchmarkSurvey(pending);
            else if (_benchmark != null && wanted && !_active)
                EndBenchmark(_reason);
        }
        catch (Exception ex)
        {
            DisableAfterRenderFailure(ex);
        }
    }

    private void DisableAfterRenderFailure(Exception ex)
    {
        EndBenchmark(ex.Message);
        StopSession();
        _reason = "Disabled for this mode/world following a render failure: " + ex.Message;
        LiquidStuckFixPlugin.Log.LogWarning(_reason);
    }

    internal static void FailMaterialTransition(Exception ex) => _listener?.DisableAfterRenderFailure(ex);

    private void ObservePreviousFrame(BuildingBatchBenchmark run)
    {
        if (!Application.isFocused || Time.timeScale <= 0f || global::Console.IsVisible() || Menu.IsVisible() || TextInput.IsVisible() ||
            run.WantsMerge != _active || (_active && (!_settledLastFrame || _pending.Count != 0)))
        {
            run.ResetWindow();
            return;
        }
        // The interval and render counters both describe the preceding frame.
        if (run.RecordFrame(Time.unscaledDeltaTime, _lastWorkMs, _drawn, _lastValidationMs,
                _checkedSlots, _nativeBatches, _lastMeshEventMs))
            EndBenchmark(null);
    }

    private static string? OtherRendererOwner()
    {
        foreach (string id in Chainloader.PluginInfos.Keys)
            if (OtherOwners.Contains(id, StringComparer.OrdinalIgnoreCase) ||
                id.StartsWith("com.Skarif.ValheimPerformanceOverhaul", StringComparison.OrdinalIgnoreCase))
                return id;
        return null;
    }

    private void StartSession()
    {
        if (OtherRendererOwner() is string id)
        {
            _reason = $"Building renderer ownership reserved for installed plugin {id}.";
            LiquidStuckFixPlugin.Log.LogInfo(_reason);
            return;
        }
        _hooks = new Harmony(LiquidStuckFixPlugin.ModGuid + ".ClientBuildingRendering");
        _hooks.Patch(AccessTools.DeclaredMethod(typeof(WearNTear), "Start", Type.EmptyTypes),
            postfix: new HarmonyMethod(typeof(BuildingBatchRenderer), nameof(Started)));
        _hooks.Patch(AccessTools.DeclaredMethod(typeof(WearNTear), "OnDestroy", Type.EmptyTypes),
            prefix: new HarmonyMethod(typeof(BuildingBatchRenderer), nameof(Destroying)));
        InstallMeshHooks(_hooks);
        _listener = this;
        foreach (var wear in WearNTear.GetAllInstances()) _pending.Enqueue(wear);
        _active = true;
    }

    private static void Started(WearNTear __instance) => _listener?._pending.Enqueue(__instance);
    private static void Destroying(WearNTear __instance) => _listener?.Forget(__instance);

    private static void InstallMeshHooks(Harmony hooks)
    {
        var owner = typeof(BuildingBatchRenderer);
        var weather = new HarmonyMethod(owner, nameof(WeatherUpdated));
        var snow = AccessTools.DeclaredMethod(typeof(WearNTear), "UpdateSnowVisual", Type.EmptyTypes);
        hooks.Patch(snow, postfix: weather);
        PieceSnowMaterialOptimization.MeshWeatherObserver = HarmonyLib.Public.Patching.PatchManager.ToPatchInfo(snow)
            .postfixes.Single(p => p.owner == hooks.Id && p.PatchMethod == weather.method);
        hooks.Patch(AccessTools.DeclaredMethod(typeof(WearNTear), "UpdateWear", new[] { typeof(float) }), postfix: weather);
        hooks.Patch(AccessTools.DeclaredMethod(typeof(WearNTear), "SetHealthVisual", new[] { typeof(float), typeof(bool) }),
            postfix: new HarmonyMethod(owner, nameof(HealthFinished)));
        hooks.Patch(AccessTools.DeclaredMethod(typeof(WearNTear), "RPC_CreateFragments", new[] { typeof(long) }),
            prefix: new HarmonyMethod(owner, nameof(BeforeFragments)));
        BuildingFragmentVisibility.Install(hooks);
        var container = AccessTools.Inner(typeof(MaterialMan), "PropertyContainer");
        if (AccessTools.DeclaredField(container, "m_assignedRenderers")?.FieldType != typeof(List<Renderer>))
            throw new MissingFieldException("MaterialMan.PropertyContainer", "m_assignedRenderers");
        var update = AccessTools.DeclaredMethod(container, "UpdateBlock", Type.EmptyTypes);
        BuildingMaterialOverrides.Install(hooks, update);
        hooks.Patch(update,
            postfix: new HarmonyMethod(owner, nameof(MaterialApplied)));
    }

    private static void HealthFinished(WearNTear __instance)
    {
        var listener = _listener;
        if (listener is null) return;
        long start = listener.StartEventTimer();
        if (listener._membership.TryGetValue(__instance, out var tracked))
        {
            var body = BuildingRenderSelection.ActiveBody(__instance);
            if (!ReferenceEquals(body, tracked.Body))
            {
                listener._membership[__instance] = (tracked.Cell, body);
                listener.InvalidatePiece(tracked.Cell, __instance);
            }
        }
        listener.FinishEventTimer(start);
    }

    private static void BeforeFragments(WearNTear __instance) => _listener?.InvalidatePiece(__instance);

    internal static void MaterialsChanging(Component owner)
    {
        var listener = _listener;
        if (listener is null) return;
        // A modifier may sit on a scenery root above a building, or on a newly added child.
        // Include inactive damage models. Notifications run only on material transitions.
        var parent = owner.GetComponentInParent<WearNTear>(true);
        if (parent && parent.gameObject != owner.gameObject) listener.InvalidatePiece(parent);
        owner.GetComponentsInChildren(true, listener._materialSubtree);
        foreach (var wear in listener._materialSubtree) listener.InvalidatePiece(wear);
        listener._materialSubtree.Clear();
    }

    internal static void MaterialModifierRegistrationChanged(Type type)
    {
        var listener = _listener;
        if (listener is null || !listener._scene) return;
        // Only a registration change needs this walk. An earlier prefab rejection may have
        // kept a live object entirely out of the manager. Recheck those objects as well.
        foreach (var wear in WearNTear.GetAllInstances())
        {
            if (!wear || !wear.TryGetComponent(out ZNetView view) || !BuildingRenderSelection.IsWorldView(view, listener._scene)) continue;
            if (!wear.TryGetComponent(type, out _))
            {
                var prefab = listener._scene!.GetPrefab(view.GetZDO().GetPrefab());
                if (!prefab || !prefab.TryGetComponent(type, out _)) continue;
            }
            if (listener._membership.TryGetValue(wear, out var entry)) listener.InvalidatePiece(entry.Cell, wear);
            else listener._pending.Enqueue(wear);
        }
    }

    // WearNTear has already switched the actual visuals. Restore the affected body before rendering.
    private static void WeatherUpdated(WearNTear __instance)
    {
        var listener = _listener;
        if (listener is null || listener._dryOnlyGroups == 0 || !listener._membership.TryGetValue(__instance, out var tracked) ||
            !tracked.Cell.ByPiece.TryGetValue(__instance, out var groups)) return;
        var cell = tracked.Cell;
        long start = listener.StartEventTimer();
        bool removed = false;
        for (int i = groups.Count - 1; i >= 0; i--)
        {
            if (!groups[i].RequiresDryIntact) continue;
            if (!removed && BuildingRenderSelection.IsDryIntact(__instance)) break;
            listener.RemoveGroup(cell, groups[i]);
            groups.RemoveAt(i);
            removed = true;
        }
        if (removed) listener.ScheduleRebuild(cell);
        listener.FinishEventTimer(start);
    }

    private void InvalidatePiece(WearNTear wear)
    {
        long start = StartEventTimer();
        if (_membership.TryGetValue(wear, out var tracked)) InvalidatePiece(tracked.Cell, wear);
        FinishEventTimer(start);
    }

    // Highlights, snow and fire are queued. Use the renderers actually updated by MaterialMan.
    private static void MaterialApplied(List<Renderer> ___m_assignedRenderers)
    {
        var listener = _listener;
        if (listener is null || listener._mergedOwners.Count == 0) return;
        long start = listener.StartEventTimer();
        foreach (var r in ___m_assignedRenderers)
            if (r is not null && listener._mergedOwners.TryGetValue(r, out var owner) &&
                (!r || !owner.Group.PropertiesMatch(owner.Slot)))
            {
                listener.RemoveGroup(owner.Cell, owner.Group);
                listener.ScheduleRebuild(owner.Cell);
            }
        listener.FinishEventTimer(start);
    }

    private long StartEventTimer() => _timeMeshEvents ? Stopwatch.GetTimestamp() : 0;
    private void FinishEventTimer(long start)
    {
        if (start != 0) _meshEventTicks += Stopwatch.GetTimestamp() - start;
    }

    private void ReleaseGroup(Cell cell, BuildingRenderGroup group)
    {
        _restingCamera = null;
        if (group.RequiresDryIntact) _dryOnlyGroups--;
        if (group.DrawingProxy) cell.DrawingGroups--;
        cell.SourceCount -= group.SourceCount;
        cell.LodCount -= group.OriginalLodCount;
        if (group.NeedsCameraRange && _cameraGroups.Remove((cell, group)) && _cameraGroups.Count == 0)
        {
            Camera.onPreCull -= BeforeCameraCull;
            Camera.onPostRender -= AfterCameraRender;
            _renderingCameras.Clear();
            _cameraLayers = 0;
        }
        for (int i = 0; i < group.SourceCount; i++)
        {
            var source = group.Source(i);
            if (_mergedOwners.TryGetValue(source, out var owner) && owner.Group == group)
                _mergedOwners.Remove(source);
        }
        group.Dispose();
    }

    private void BeforeCameraCull(Camera camera)
    {
        if ((camera.cullingMask & _cameraLayers) == 0) return;
        if (_cameraFrame != Time.frameCount)
        {
            _cameraFrame = Time.frameCount;
            _renderingCameras.Clear();
        }
        _renderingCameras.Push(camera);
        ApplyCameraRange(camera);
    }

    private void AfterCameraRender(Camera camera)
    {
        if (_renderingCameras.Count == 0 || _renderingCameras.Peek() != camera) return;
        _renderingCameras.Pop();
        // A reflection or manually rendered camera may have interrupted another camera.
        if (_renderingCameras.Count != 0) ApplyCameraRange(_renderingCameras.Peek());
    }

    private void ApplyCameraRange(Camera camera)
    {
        var position = Vector3.zero;
        float factor = 0f;
        Matrix4x4 cullingMatrix = default;
        bool planesReady = false;
        if (camera.cameraType == CameraType.Game && !camera.stereoEnabled && !camera.orthographic &&
            QualitySettings.maximumLODLevel == 0 && camera.TryGetCullingParameters(out var culling))
        {
            var lod = culling.lodParameters;
            position = lod.cameraPosition;
            if (!lod.isOrthographic && lod.fieldOfView > 0f && lod.fieldOfView < 180f)
            {
                factor = QualitySettings.lodBias / (2f * Mathf.Tan(lod.fieldOfView * Mathf.Deg2Rad * 0.5f));
                cullingMatrix = culling.cullingMatrix;
            }
        }
        bool outerCamera = _renderingCameras.Count == 1;
        bool sameView = outerCamera && ReferenceEquals(camera, _restingCamera) && factor == _restingCameraFactor &&
            position.Equals(_restingCameraPosition) && cullingMatrix.Equals(_restingCullingMatrix);
        if (sameView && _allCameraGroupsResting) return;
        _restingCamera = null;
        bool allResting = outerCamera;
        if (_wakeFrame != Time.frameCount)
        {
            _wakeFrame = Time.frameCount;
            _wakeBudget = _mergedOwners.Count > MergeChecksPerFrame * 4 ? WakeSlotsPerFrame : -1;
        }
        foreach (var (cell, group) in _cameraGroups)
        {
            bool wasDrawing = group.DrawingProxy;
            try { group.ApplyCameraRange(camera, position, factor, outerCamera, sameView, ref _wakeBudget, cullingMatrix, _cameraPlanes, ref planesReady); }
            finally { if (wasDrawing != group.DrawingProxy) cell.DrawingGroups += wasDrawing ? -1 : 1; }
            allResting &= group.StableForView;
        }
        if (outerCamera)
        {
            _restingCamera = camera;
            _restingCameraFactor = factor;
            _restingCameraPosition = position;
            _restingCullingMatrix = cullingMatrix;
            _allCameraGroupsResting = allResting;
        }
    }

    private void Restore(Cell cell)
    {
        CancelBuild(cell);
        foreach (var group in cell.Groups) ReleaseGroup(cell, group);
        cell.Groups.Clear();
        cell.ByPiece.Clear();
    }

    private void RemoveGroup(Cell cell, BuildingRenderGroup group)
    {
        if (cell.Groups.Remove(group)) ReleaseGroup(cell, group);
    }

    private void InvalidatePiece(Cell cell, WearNTear piece)
    {
        if (cell.ByPiece.TryGetValue(piece, out var groups))
        {
            foreach (var group in groups) RemoveGroup(cell, group);
            cell.ByPiece.Remove(piece);
        }
        ScheduleRebuild(cell);
    }

    private void ScheduleRebuild(Cell cell)
    {
        ScheduleRebuild(cell, Time.unscaledTime);
    }

    private static void CancelBuild(Cell cell)
    {
        cell.Rebuild?.Dispose();
        cell.Rebuild = null;
        cell.BuildTicks = 0;
    }

    private void ScheduleRebuild(Cell cell, float now)
    {
        if (cell.Rebuild != null)
        {
            CancelBuild(cell);
            cell.Due = now + 0.2f;
        }
        else cell.Due = Mathf.Min(cell.Due, now + 0.2f);
        cell.StaleCandidate = cell.Retried = false;
        _settledLastFrame = false;
        _reported = false;
    }

    private void Forget(WearNTear wear)
    {
        if (!_membership.TryGetValue(wear, out var tracked)) return;
        var cell = tracked.Cell;
        _membership.Remove(wear);
        cell.Pieces.Remove(wear);
        InvalidatePiece(cell, wear);
    }

    private void Track(WearNTear wear, float now)
    {
        if (!wear || _membership.ContainsKey(wear) || !_selection.CanTrack(wear, _scene)) return;
        var key = CellAt(wear.transform.position);
        if (!_cells.TryGetValue(key, out var cell)) _cells.Add(key, cell = new Cell());
        cell.Pieces.Add(wear);
        _membership.Add(wear, (cell, BuildingRenderSelection.ActiveBody(wear)));
        ScheduleRebuild(cell, now);
    }

    private void Frame()
    {
        float now = Time.unscaledTime;
        long start = Stopwatch.GetTimestamp();
        long deadline = start + Stopwatch.Frequency / 500;
        bool builtOrQueued = _pending.Count > 0;
        while (_pending.Count > 0 && Stopwatch.GetTimestamp() < deadline)
            Track(_pending.Dequeue(), now);
        _drawn = _checkedSlots = _nativeBatches = 0;
        bool settling = _pending.Count > 0;
        foreach (var pair in _cells)
        {
            var cell = pair.Value;
            if (cell.Pieces.Count == 0) { _empty.Add(pair.Key); continue; }
            if (float.IsPositiveInfinity(cell.Due) && cell.HasRecovered(now, ref _overrideScratch, _sharedMaterials))
            {
                cell.Due = now;
                cell.Retried = false;
                _reported = false;
            }
            if (cell.Due <= now && Stopwatch.GetTimestamp() < deadline)
            {
                builtOrQueued = true;
                AdvanceBuild(cell, deadline);
            }
            if (!float.IsPositiveInfinity(cell.Due)) settling = true;
        }
        foreach (var key in _empty) _cells.Remove(key);
        _empty.Clear();

        // Walk one contiguous section of the stable groups per frame. The final slice may be short.
        int slotBase = 0, lodBase = 0;
        // At high frame rates, a large world can spend more CPU auditing unchanged sources
        // than it saves in draw submission. Aim for one sweep per quarter second, retaining
        // the existing per-frame ceiling and immediate invalidation hooks.
        int sourceBudget = _mergedOwners.Count <= MergeChecksPerFrame * 4 ? MergeChecksPerFrame :
            Mathf.Clamp(Mathf.CeilToInt(_mergedOwners.Count * Mathf.Min(Time.unscaledDeltaTime, 1f) / LargeSceneSweepSeconds),
                32, MergeChecksPerFrame);
        _frameColorChecks.Clear();
        long validationTicks = 0;
        bool timing = IsBenchmarking;
        foreach (var cell in _cells.Values)
        {
            // Native cells have independent cursors: a busy neighbouring cell cannot
            // starve them. Activation always validates every source before hiding it.
            bool resting = cell.DrawingGroups == 0;
            int sourceStart = _auditOffset, lodStart = _lodAuditOffset;
            if (resting)
            {
                if (now < cell.NextNativeAudit)
                {
                    slotBase += cell.SourceCount;
                    lodBase += cell.LodCount;
                    continue;
                }
                cell.NextNativeAudit = now + 0.05f;
                sourceStart = slotBase + cell.NativeSourceOffset;
                lodStart = lodBase + cell.NativeLodOffset;
                cell.NativeSourceOffset = cell.NativeSourceOffset + 8 < cell.SourceCount ? cell.NativeSourceOffset + 8 : 0;
                cell.NativeLodOffset = cell.NativeLodOffset + 1 < cell.LodCount ? cell.NativeLodOffset + 1 : 0;
            }
            for (int i = cell.Groups.Count - 1; i >= 0; i--)
            {
                var group = cell.Groups[i];
                long phaseStart = timing ? Stopwatch.GetTimestamp() : 0;
                int first = Math.Max(0, sourceStart - slotBase);
                int end = Math.Min(group.SourceCount, sourceStart + (resting ? 8 : sourceBudget) - slotBase);
                bool drawing = group.DrawingProxy;
                int nativeStride = group.RestingClose ? CloseSourceAuditStride : NativeSourceAuditStride;
                bool valid = group.ValidateFrameState(_frameColorChecks);
                BuildingRenderGroup.AuditSlice slice = default;
                for (int j = first; valid && j < end; j++)
                {
                    // Native sources remain visible. Spread their checks over successive sweeps;
                    // ApplyCameraRange checks every source before a proxy can take over.
                    if (!resting && !drawing && (slotBase + j - _nativeAuditPhase) % nativeStride != 0) continue;
                    _checkedSlots++;
                    valid = group.ValidateSource(j, ref slice);
                }
                slotBase += group.SourceCount;
                int lodEnd = Math.Min(group.OriginalLodCount, lodStart + (resting ? 1 : LodChecksPerFrame) - lodBase);
                for (int j = Math.Max(0, lodStart - lodBase); valid && j < lodEnd; j++)
                    valid = group.ValidateLodLayout(j);
                lodBase += group.OriginalLodCount;
                if (timing) validationTicks += Stopwatch.GetTimestamp() - phaseStart;
                if (!valid)
                {
                    ReleaseGroup(cell, group);
                    cell.Groups.RemoveAt(i);
                    ScheduleRebuild(cell, now);
                    settling = true;
                    continue;
                }
                if (drawing)
                {
                    _drawn += group.SourceCount;
                    _nativeBatches += group.ProxyRendererCount;
                }
            }
        }
        _auditOffset += sourceBudget;
        if (_auditOffset >= slotBase)
        {
            _auditOffset = 0;
            _nativeAuditPhase = (_nativeAuditPhase + 1) % CloseSourceAuditStride;
        }
        _lodAuditOffset = _lodAuditOffset + LodChecksPerFrame < lodBase ? _lodAuditOffset + LodChecksPerFrame : 0;
        _lastValidationMs = validationTicks * 1000d / Stopwatch.Frequency;
        _lastMeshEventMs = _meshEventTicks * 1000d / Stopwatch.Frequency;
        _meshEventTicks = 0;
        _lastWorkMs = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
        _settledLastFrame = !builtOrQueued && !settling;
        if (timing && !settling && !_reported)
        {
            _reported = true;
            if (_builtCells != 0)
                LiquidStuckFixPlugin.Log.LogInfo(FormattableString.Invariant($"blasted_batchbuild rebuiltCells={_builtCells} slowestCellMs={_maxCellMs:F2} slowestSliceMs={_maxSliceMs:F2}"));
            _builtCells = 0;
            _maxCellMs = _maxSliceMs = 0;
        }
    }

    internal static Vector3Int CellAt(Vector3 position) => new(Mathf.FloorToInt(position.x / 32f),
        Mathf.FloorToInt(position.y / 32f), Mathf.FloorToInt(position.z / 32f));

    private readonly HashSet<string> _warned = new();

    private void AdvanceBuild(Cell cell, long deadline)
    {
        long start = IsBenchmarking ? Stopwatch.GetTimestamp() : 0;
        cell.Rebuild ??= Build(cell).GetEnumerator();
        bool more;
        do { more = cell.Rebuild.MoveNext(); }
        while (more && Stopwatch.GetTimestamp() < deadline);
        if (start != 0)
        {
            long elapsed = Stopwatch.GetTimestamp() - start;
            cell.BuildTicks += elapsed;
            _maxSliceMs = Math.Max(_maxSliceMs, elapsed * 1000d / Stopwatch.Frequency);
            if (!more)
            {
                _builtCells++;
                _maxCellMs = Math.Max(_maxCellMs, cell.BuildTicks * 1000d / Stopwatch.Frequency);
            }
        }
        if (more) return;
        CancelBuild(cell);
        // A direct renderer edit can race a staged group without a WearNTear callback.
        // Recollect once after this build. A persistently unsupported group stays native.
        bool retry = cell.StaleCandidate && !cell.Retried;
        cell.StaleCandidate = false;
        cell.Retried |= retry;
        cell.Due = retry ? Time.unscaledTime + 0.2f : float.PositiveInfinity;
        cell.NextRecoveryCheck = Time.unscaledTime + 1f;
    }

    private IEnumerable<bool> Build(Cell cell)
    {
        while (cell.Groups.Count > 0)
        {
            int last = cell.Groups.Count - 1;
            var group = cell.Groups[last];
            cell.Groups.RemoveAt(last);
            ReleaseGroup(cell, group);
            yield return true;
        }
        cell.ByPiece.Clear();
        cell.InactiveRoots.Clear();
        cell.UnavailablePanels.Clear();
        cell.WaitingDry.Clear();
        var units = new List<BuildingRenderSelection.Unit>();
        var cohorts = new Dictionary<BuildingRenderGroup.Cohort, List<(BuildingRenderSelection.Unit Unit, int Vertices)>>();
        foreach (var piece in cell.Pieces)
        {
            units.Clear();
            if (piece)
            {
                // Health callbacks compare with the body used for this build. An external
                // model change between callbacks cannot leave a stale baseline here.
                _membership[piece] = (cell, BuildingRenderSelection.ActiveBody(piece));
                _selection.Collect(piece, units, cell.InactiveRoots, cell.UnavailablePanels, cell.WaitingDry, _scene);
            }
            foreach (var unit in units)
            {
                long cost = 0;
                foreach (var stage in unit.Stages)
                    foreach (var source in stage)
                    {
                        var mesh = source.GetComponent<MeshFilter>().sharedMesh;
                        // Unity may copy the same vertex buffer for more than one material batch.
                        cost += (long)mesh.vertexCount * mesh.subMeshCount;
                    }
                if (cost > MaxVertices) continue;
                var key = new BuildingRenderGroup.Cohort(unit);
                if (!cohorts.TryGetValue(key, out var entries)) cohorts.Add(key, entries = new());
                entries.Add((unit, (int)cost));
            }
            yield return true;
        }

        var chunk = new List<BuildingRenderSelection.Unit>();
        foreach (var eligible in cohorts.Values)
        {
            // Test density before splitting. Eight two-material Ashlands roof arches
            // qualify together, but only six fit within a single mesh budget.
            if (eligible.Sum(entry => entry.Unit.Stages[0].Length) < MinimumSlots ||
                BuildingRenderSelection.KeepNativeCohort(eligible)) continue;
            chunk.Clear();
            int vertices = 0;
            foreach (var entry in eligible)
            {
                if (vertices + entry.Vertices > MaxVertices)
                {
                    foreach (var step in BuildChunk(cell, chunk)) yield return step;
                    chunk.Clear();
                    vertices = 0;
                }
                chunk.Add(entry.Unit);
                vertices += entry.Vertices;
            }
            foreach (var step in BuildChunk(cell, chunk)) yield return step;
        }
    }

    private IEnumerable<bool> BuildChunk(Cell cell, List<BuildingRenderSelection.Unit> units)
    {
        if (units.Count == 0 || units.Count == 1 && units[0].Stages[0].Length < MinimumSlots) yield break;
        var first = units[0];
        var stages = new MeshRenderer[first.Stages.Length][];
        for (int level = 0; level < stages.Length; level++)
            stages[level] = units.SelectMany(unit => unit.Stages[level]).ToArray();

        Vector3 reference = Vector3.zero;
        if (first.Lod)
        {
            foreach (var unit in units) reference += unit.ReferencePoint;
            reference /= units.Count;
        }
        var group = new BuildingRenderGroup(stages, reference, units);
        bool registered = false;
        try
        {
            using var preparation = group.Prepare(stages, first.WorldSize, first.Heights, reference, units).GetEnumerator();
            while (true)
            {
                bool more;
                try
                {
                    more = preparation.MoveNext();
                    if (!more && group.NearRendererCount < group.OriginalNearDrawCount)
                    {
                        for (int i = 0; i < group.SourceCount; i++)
                            if (_mergedOwners.ContainsKey(group.Source(i)))
                                throw new InvalidOperationException("Building source already has a replacement.");
                        if (group.TryActivate(units, _selection, _scene))
                        {
                            RegisterGroup(cell, group, units);
                            registered = true;
                        }
                        else cell.StaleCandidate = true;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnityException)
                {
                    // RegisterGroup only mutates the live indices after TryActivate succeeds.
                    // Also roll back partial registration if a source vanished during activation.
                    if (cell.Groups.Remove(group))
                    {
                        ReleaseGroup(cell, group);
                        foreach (var groups in cell.ByPiece.Values) groups.Remove(group);
                    }
                    cell.StaleCandidate = true;
                    if (_warned.Add(ex.Message)) LiquidStuckFixPlugin.Log.LogWarning($"Keeping original building geometry: {ex.Message}");
                    break;
                }
                if (!more) break;
                yield return true;
            }
        }
        finally { if (!registered) group.Dispose(); }
        yield return true;
    }

    private void RegisterGroup(Cell cell, BuildingRenderGroup group, List<BuildingRenderSelection.Unit> units)
    {
        _restingCamera = null;
        cell.Groups.Add(group);
        if (group.RequiresDryIntact) _dryOnlyGroups++;
        cell.SourceCount += group.SourceCount;
        cell.LodCount += group.OriginalLodCount;
        if (group.DrawingProxy) cell.DrawingGroups++;
        cell.NextNativeAudit = 0f;
        if (group.NeedsCameraRange)
        {
            if (_cameraGroups.Count == 0)
            {
                Camera.onPreCull += BeforeCameraCull;
                Camera.onPostRender += AfterCameraRender;
            }
            _cameraGroups.Add((cell, group));
            for (int i = 0; i < group.SourceCount; i++) _cameraLayers |= 1 << group.Source(i).gameObject.layer;
        }
        for (int i = 0; i < group.SourceCount; i++) _mergedOwners.Add(group.Source(i), (cell, group, i));
        foreach (var piece in units.Select(unit => unit.Piece).Distinct())
        {
            if (!cell.ByPiece.TryGetValue(piece, out var groups)) cell.ByPiece.Add(piece, groups = new());
            groups.Add(group);
        }
    }

    private void StopSession()
    {
        _benchmark?.ResetWindow();
        _settledLastFrame = false;
        if (ReferenceEquals(_listener, this)) _listener = null;
        foreach (var cell in _cells.Values) Restore(cell);
        _mergedOwners.Clear();
        BuildingFragmentVisibility.Clear();
        BuildingMaterialOverrides.Clear();
        _overrideScratch = null;
        _sharedMaterials.Clear();
        _frameColorChecks.Clear();
        _cells.Clear(); _membership.Clear(); _pending.Clear(); _empty.Clear();
        _materialSubtree.Clear();
        _selection.Clear();
        _warned.Clear();
        _maxCellMs = _maxSliceMs = 0;
        _builtCells = 0;
        _active = false;
        _wakeFrame = -1;
        _drawn = _nativeBatches = _checkedSlots = _auditOffset = _lodAuditOffset = _nativeAuditPhase = 0;
        _lastWorkMs = _lastValidationMs = _lastMeshEventMs = 0d;
        _meshEventTicks = 0;
        _reported = false;
        if (_hooks != null)
        {
            PieceSnowMaterialOptimization.MeshWeatherObserver = null;
            _hooks.UnpatchSelf();
            _hooks = null;
        }
    }

    private void OnDisable()
    {
        EndBenchmark("building renderer disabled");
        StopSession();
        _requested = false;
        _scene = null;
    }
}
