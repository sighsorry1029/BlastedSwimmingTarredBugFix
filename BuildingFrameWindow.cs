using System;

namespace BlastedSwimmingTarredBugFix;

// A benchmark window holds one sample per rendered frame.
internal sealed class BuildingFrameWindow
{
    internal const int Frames = 300;
    private const double WarmupSeconds = 2;
    private readonly double[] _frameMs = new double[Frames];
    private int _count;
    private double _totalMs, _managerMs, _slots;
    private double _validationMs, _checkedSlots, _nativeBatches, _meshEventMs;
    private double _warmup = WarmupSeconds;
    private bool _discardNext = true;

    internal int Count => _count;
    internal double SourceSlots => _slots;
    internal double CheckedSlots => _checkedSlots;
    internal double NativeBatches => _nativeBatches;
    internal void CopyFrameTimes(double[] destination, int offset) => _frameMs.CopyTo(destination, offset);

    internal void Reset(double warmupSeconds = WarmupSeconds)
    {
        _count = 0;
        _totalMs = _managerMs = _slots = 0;
        _validationMs = _checkedSlots = _nativeBatches = _meshEventMs = 0;
        _warmup = Math.Max(_warmup, warmupSeconds);
        _discardNext = true;
    }

    internal bool Record(double seconds, double managerMs, int slots,
        double validationMs, int checkedSlots, int nativeBatches, double meshEventMs)
    {
        if (!(seconds > 0) || double.IsInfinity(seconds))
        {
            Reset();
            return false;
        }
        if (_discardNext) { _discardNext = false; return false; }
        if (_warmup > 0) { _warmup -= seconds; return false; }
        double ms = seconds * 1000;
        _frameMs[_count++] = ms;
        _totalMs += ms;
        _managerMs += managerMs;
        _slots += slots;
        _validationMs += validationMs;
        _checkedSlots += checkedSlots;
        _nativeBatches += nativeBatches;
        _meshEventMs += meshEventMs;
        return _count == Frames;
    }

    internal string Finish()
    {
        Array.Sort(_frameMs);
        double p95 = _frameMs[Frames * 95 / 100 - 1];
        double p99 = _frameMs[Frames * 99 / 100 - 1];
        string timing = FormattableString.Invariant(
            $"frames={Frames} avgFPS={1000d * Frames / _totalMs:F1} frameMs(avg/p95/p99)={_totalMs / Frames:F2}/{p95:F2}/{p99:F2}");
        string rendering = FormattableString.Invariant(
            $"managerMs(avg)={_managerMs / Frames:F2} drawnSlots/frame={_slots / Frames:F1} modSubmissions/frame=0.0");
        string detail = FormattableString.Invariant(
            $"validationMs(avg)={_validationMs / Frames:F2} submissionMs(avg)=0.00 checkedSlots/frame={_checkedSlots / Frames:F1} nativeBatchRenderers/frame={_nativeBatches / Frames:F1} meshEventMs(avg)={_meshEventMs / Frames:F2}");
        Reset();
        // Already warm. Discard the interval containing the summary sort, formatting and log I/O.
        _warmup = 0;
        return timing + " " + rendering + " " + detail;
    }
}
