using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BepInEx.Bootstrap;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

// A local observation of the current high-detail geometry. No hooks, draw calls or material instances.
internal sealed class BuildingBatchSurvey
{
    private readonly MonoBehaviour _owner;
    private Coroutine? _scan;
    private Action<bool>? _benchmarkFinished;

    internal BuildingBatchSurvey(MonoBehaviour owner) => _owner = owner;

    internal void CancelBenchmark()
    {
        var finished = _benchmarkFinished;
        _benchmarkFinished = null;
        if (_scan != null) _owner.StopCoroutine(_scan);
        _scan = null;
        finished?.Invoke(false);
    }

    internal bool TryStartBenchmark(Action<bool> completed)
    {
        var scene = ZNetScene.instance;
        var player = Player.m_localPlayer;
        if (_scan != null || BuildingBatchRenderer.IsMerging || !_owner.isActiveAndEnabled || !scene || !player) return false;
        _scan = _owner.StartCoroutine(Scan(scene!, player!));
        // Scan yields once before invoking its callback. A failed start retains no ownership.
        if (_scan == null) return false;
        _benchmarkFinished = completed;
        return true;
    }

    private IEnumerator Scan(ZNetScene scene, Player player)
    {
        // Also ensures StartCoroutine has returned its handle before any completion path.
        yield return null;
        bool completed = false;
        try
        {
            if (!scene || scene != ZNetScene.instance || !player || player != Player.m_localPlayer || BuildingBatchRenderer.IsMerging)
                yield break;
            // The game removes by swapping the last element. Do not hold an enumerator over its live list across frames.
            var snapshot = WearNTear.GetAllInstances().ToArray();
            var survey = new Sample();
            survey.Selection.PreviewVisibleFragments = BuildingFragmentVisibility.CanPreview();
            var slice = Stopwatch.StartNew();
            int failures = 0;
            foreach (var piece in snapshot)
            {
                try
                {
                    if (piece && piece.isActiveAndEnabled) survey.Visit(piece, scene);
                }
                catch (Exception ex)
                {
                    if (++failures == 1) LiquidStuckFixPlugin.Log.LogWarning($"Building survey could not read a piece: {ex.Message}");
                }
                if (slice.Elapsed.TotalMilliseconds < 2.0) continue;
                yield return null;
                if (!scene || scene != ZNetScene.instance || !player || player != Player.m_localPlayer || BuildingBatchRenderer.IsMerging)
                {
                    Report("Cancelled: the local world, player or render mode changed.");
                    yield break;
                }
                slice.Restart();
            }
            foreach (string result in survey.Results()) Report(result);
            if (failures > 0) Report($"Partial counts: {failures} pieces could not be fully inspected.");
            string[] owners = { "kg.BatchRenderer", "com.Fire.FiresEasyBakeMeshes", "MidnightsFX.ValheimCommunityPatch" };
            foreach (string id in owners)
                if (Chainloader.PluginInfos.ContainsKey(id))
                    Report($"Detected {id}. Counts reflect the current modded scene and may omit hidden or unspawned pieces.");
            completed = true;
        }
        finally
        {
            _scan = null;
            var finished = _benchmarkFinished;
            _benchmarkFinished = null;
            finished?.Invoke(completed);
        }
    }

    private static void Report(string message) => LiquidStuckFixPlugin.Log.LogInfo($"blasted_batchbench survey: {message}");

    private sealed class Sample
    {
        private sealed class Counts
        {
            internal int Pieces, Eligible, Always, SingleLod, TwoLod, MixedBody;
            internal readonly Dictionary<string, int> Blockers = new();
        }

        internal BuildingRenderSelection Selection { get; } = new();
        private readonly List<BuildingRenderSelection.Unit> _units = new();
        private readonly List<GameObject> _inactive = new();
        private readonly List<MeshRenderer> _unavailable = new();
        private readonly Dictionary<string, Counts> _byPrefab = new(StringComparer.Ordinal);
        private int _placed;

        internal void Visit(WearNTear wear, ZNetScene scene)
        {
            if (!wear.TryGetComponent<ZNetView>(out var view) || !BuildingRenderSelection.IsWorldView(view, scene)) return;

            _placed++;
            int hash = view.GetZDO().GetPrefab();
            var prefab = scene.GetPrefab(hash);
            string name = prefab ? prefab.name : hash.ToString();
            if (!_byPrefab.TryGetValue(name, out var counts)) _byPrefab.Add(name, counts = new Counts());
            counts.Pieces++;
            _units.Clear();
            _inactive.Clear();
            _unavailable.Clear();
            string? reason = Selection.Collect(wear, _units, _inactive, _unavailable, scene: scene);
            if (reason != null)
            {
                counts.Blockers.TryGetValue(reason, out int count);
                counts.Blockers[reason] = count + 1;
                return;
            }
            counts.Eligible++;
            foreach (var unit in _units)
            {
                int slots = unit.Stages[0].Length;
                if (unit.Heights.Length == 0) counts.Always += slots;
                else if (unit.Heights.Length == 1) counts.SingleLod += slots;
                else counts.TwoLod += slots;
                if (unit.MixedLod) counts.MixedBody += slots;
            }
        }

        internal IEnumerable<string> Results()
        {
            yield return $"Building survey: {_placed} world structures, {_byPrefab.Values.Sum(row => row.Eligible)} with eligible geometry. " +
                "Per-prefab source counts use the near stage, before cell density and vertex limits.";
            foreach (var pair in _byPrefab.OrderByDescending(p => p.Value.Eligible).ThenBy(p => p.Key, StringComparer.Ordinal))
            {
                var row = pair.Value;
                var reasons = string.Join(", ", row.Blockers.OrderByDescending(p => p.Value).Select(p => $"{p.Key}={p.Value}"));
                yield return $"{pair.Key}: eligible={row.Eligible}/{row.Pieces} near slots(nonLOD/singleLOD/twoLOD)=" +
                    $"{row.Always}/{row.SingleLod}/{row.TwoLod} mixedBodyNearSlots={row.MixedBody}" +
                    (reasons.Length == 0 ? "" : $" excluded: {reasons}");
            }
        }
    }
}
