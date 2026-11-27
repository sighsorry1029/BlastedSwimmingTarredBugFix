using System;
using Unity.Profiling;

namespace BlastedSwimmingTarredBugFix;

// A single local run owns its temporary mode, samples and optional Unity render counter.
internal sealed class BuildingBatchBenchmark : IDisposable
{
    internal enum Phase { Survey, Off1, On, Off2, Complete }
    private const int Windows = 3;
    private const int Samples = BuildingFrameWindow.Frames * Windows;
    internal readonly ZNetScene Scene;
    internal readonly Player Player;
    internal readonly BuildingFrameWindow Window = new();
    private readonly double[] _frameMs = new double[Samples];
    private readonly long[] _draws = new long[Samples];
    private readonly string[] _summaries = new string[3];
    private ProfilerRecorder _drawCounter;
    private int _windowsDone;
    private double _slots, _checkedSlots, _batches;

    internal Phase Stage { get; private set; } = Phase.Survey;
    internal bool SurveyStarted { get; set; }
    internal bool WantsMerge => Stage == Phase.On;

    internal BuildingBatchBenchmark(ZNetScene scene, Player player)
    {
        Scene = scene;
        Player = player;
    }

    internal static void Report(string message) => LiquidStuckFixPlugin.Log.LogInfo($"blasted_batchbench {message}");

    internal void BeginTiming()
    {
        try { _drawCounter = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count"); }
        catch (Exception ex) { LiquidStuckFixPlugin.Log.LogInfo($"Scene draw counter unavailable: {ex.Message}"); }
        Stage = Phase.Off1;
        Report("phase=Off1 measuring with merging off. Keep the same view.");
    }

    internal void CaptureDraw(int indexInWindow)
    {
        // Partial windows can be discarded if focus, the console or world state changes.
        // Reuse their indices until the sampler accepts a complete window.
        _draws[_windowsDone * BuildingFrameWindow.Frames + indexInWindow] =
            _drawCounter.Valid && _drawCounter.Count > 0 ? _drawCounter.LastValue : -1;
    }

    internal bool FinishWindow(BuildingFrameWindow window)
    {
        window.CopyFrameTimes(_frameMs, _windowsDone * BuildingFrameWindow.Frames);
        _slots += window.SourceSlots;
        _checkedSlots += window.CheckedSlots;
        _batches += window.NativeBatches;
        _windowsDone++;
        Report($"phase={Stage} window={_windowsDone}/{Windows} {window.Finish()}");
        if (_windowsDone < Windows) return false;

        Array.Sort(_frameMs);
        double total = 0;
        foreach (double ms in _frameMs) total += ms;
        string coverage = Stage != Phase.On ? "" : _slots > 0 ? " coverage=merged" :
            _checkedSlots > 0 ? " coverage=native-at-sampled-view" : " coverage=no-audited-sources";
        string timing = FormattableString.Invariant($"frames={Samples} frameMs(avg/p95/p99)={total / Samples:F2}/{_frameMs[Samples * 95 / 100 - 1]:F2}/{_frameMs[Samples * 99 / 100 - 1]:F2}");
        string rendering = FormattableString.Invariant($"drawnSlots/frame={_slots / Samples:F1} checkedSlots/frame={_checkedSlots / Samples:F1} nativeBatchRenderers/frame={_batches / Samples:F1}");
        _summaries[(int)Stage - 1] = $"summary phase={Stage} color={WantsMerge} {timing} {rendering} {DrawSummary()}{coverage}";
        Stage++;
        _windowsDone = 0;
        _slots = _checkedSlots = _batches = 0;
        if (Stage == Phase.Complete)
        {
            foreach (string summary in _summaries) Report(summary);
            Report("complete. Returning to configured rendering settings.");
            return true;
        }
        Report($"phase={Stage} measuring {(WantsMerge ? "On/true" : "Off/false")} after settling.");
        return false;
    }

    private string DrawSummary()
    {
        Array.Sort(_draws);
        int first = 0;
        while (first < Samples && _draws[first] < 0) first++;
        int count = Samples - first;
        if (count == 0) return "sceneDraws(avg/median)=unavailable";
        double total = 0;
        for (int i = first; i < Samples; i++) total += _draws[i];
        double median = ((double)_draws[first + (count - 1) / 2] + _draws[first + count / 2]) / 2;
        return FormattableString.Invariant($"sceneDraws(avg/median)={total / count:F1}/{median:F1} drawSamples={count}");
    }

    public void Dispose() => _drawCounter.Dispose();
}
