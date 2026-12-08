// SPDX-License-Identifier: MPL-2.0

namespace NINA.GuideEngine.Guiding;

/// <summary>
/// One guide cycle, ms, from the start of one capture to the start of the next.
/// </summary>
/// <param name="CycleMs">The whole cycle.</param>
/// <param name="ExposureMs">The exposure that was asked for.</param>
/// <param name="CameraMs">The capture beyond the exposure: starting it, reading out and transferring the frame. The
/// engine sees only when the frame arrives, not when the exposure ended.</param>
/// <param name="ProcessingMs">Frame arrived to frame processed (preprocessing, stars, algorithms).</param>
/// <param name="FrameToPulseMs">Frame arrived to the first pulse handed to the guide output; null without pulses.
/// It overlaps <paramref name="ProcessingMs"/> and <paramref name="OtherMs"/>, so it is not one of the parts that add up
/// to the cycle. The command still has to reach the mount (about 9 ms on a 9600 baud serial line).</param>
/// <param name="PulseMs">Pulses handed over to the output reporting them done (0 without pulses).</param>
/// <param name="OtherMs">The rest of the cycle: between processing and the pulses, then events, logs and the mount
/// check before the next capture. Exposure, camera, processing, pulses and this add up to the cycle.</param>
public sealed record CycleTimes(
    double CycleMs,
    double ExposureMs,
    double CameraMs,
    double ProcessingMs,
    double? FrameToPulseMs,
    double PulseMs,
    double OtherMs);

/// <summary>The guide loop's timing: the last cycle, medians of recent cycles and the frame rate they give.</summary>
/// <param name="Last">The last complete cycle.</param>
/// <param name="Median">Medians over the last <see cref="Cycles"/> cycles, each field on its own;
/// <see cref="CycleTimes.FrameToPulseMs"/> and <see cref="CycleTimes.PulseMs"/> over the cycles that sent pulses.</param>
/// <param name="FramesPerSecond">1000 / median cycle.</param>
/// <param name="Cycles">How many cycles the medians cover.</param>
public sealed record GuideTiming(CycleTimes Last, CycleTimes Median, double FramesPerSecond, int Cycles);

/// <summary>
/// Which cycles count as slow, and which of them are reported: the first <see cref="InFull"/> of a loop each, later
/// ones at most once per <see cref="Interval"/>, with how many were left out since the last report and the longest of
/// them. A camera or a frame processing that is slow on every frame would otherwise report every cycle of a night.
/// Used by the guide loop only, so it has no lock.
/// </summary>
internal sealed class SlowCycleReports
{
    /// <summary>A cycle is slow when it takes this much longer than its exposure and pulses, ms.</summary>
    public const double OverheadMs = 1000;

    /// <summary>Slow cycles of a loop that are reported each.</summary>
    public const int InFull = 3;

    /// <summary>After the first ones: the shortest time between two reports.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private long lastReportMs;

    /// <summary>Slow cycles since the loop started.</summary>
    public int Count { get; private set; }

    /// <summary>Slow cycles not reported since the last report.</summary>
    public int LeftOut { get; private set; }

    /// <summary>The longest cycle among <see cref="LeftOut"/>, ms; 0 without one.</summary>
    public double LongestLeftOutMs { get; private set; }

    public static bool IsSlow(CycleTimes cycle) => cycle.CycleMs - cycle.ExposureMs - cycle.PulseMs >= OverheadMs;

    /// <summary>A loop starts.</summary>
    public void Reset()
    {
        Count = 0;
        LeftOut = 0;
        LongestLeftOutMs = 0;
        lastReportMs = 0;
    }

    /// <summary>
    /// Counts a slow cycle. True when it is to be reported: <see cref="LeftOut"/> and <see cref="LongestLeftOutMs"/>
    /// then belong into the report, and <see cref="Reported"/> clears them.
    /// </summary>
    /// <param name="cycle">The slow cycle.</param>
    /// <param name="nowMs">The clock's <see cref="NINA.GuideEngine.Core.IClock.ElapsedMs"/>.</param>
    public bool Note(CycleTimes cycle, long nowMs)
    {
        Count++;
        if (Count <= InFull || nowMs - lastReportMs >= Interval.TotalMilliseconds)
        {
            lastReportMs = nowMs;
            return true;
        }

        LeftOut++;
        LongestLeftOutMs = Math.Max(LongestLeftOutMs, cycle.CycleMs);
        return false;
    }

    /// <summary>The cycles left out went into a report.</summary>
    public void Reported()
    {
        LeftOut = 0;
        LongestLeftOutMs = 0;
    }
}

/// <summary>
/// Measures the guide loop from timestamps the loop sets: a cycle is complete when the next capture starts. A cycle
/// broken off (a failed capture, a pause, the loop stopping) is dropped, so it never shows as one long cycle.
/// </summary>
internal sealed class CycleTimer
{
    /// <summary>Cycles the medians cover.</summary>
    public const int Window = 20;

    private readonly object sync = new();
    private readonly Queue<CycleTimes> recent = new();
    private DateTimeOffset? captureStart;
    private DateTimeOffset? frameReady;
    private DateTimeOffset? processed;
    private DateTimeOffset? pulsesStart;
    private DateTimeOffset? pulsesDone;
    private double exposureMs;
    private GuideTiming? timing;

    public GuideTiming? Timing
    {
        get
        {
            lock (sync)
            {
                return timing;
            }
        }
    }

    /// <summary>
    /// A capture starts: completes the cycle before it, if it got as far as a frame, and returns that cycle (null
    /// when there was none to complete).
    /// </summary>
    public CycleTimes? CaptureStarting(DateTimeOffset now, double requestedExposureMs)
    {
        lock (sync)
        {
            CycleTimes? completed = null;
            if (captureStart is { } start && frameReady is { } ready)
            {
                completed = Complete(start, ready, now);
            }

            captureStart = now;
            exposureMs = requestedExposureMs;
            frameReady = processed = pulsesStart = pulsesDone = null;
            return completed;
        }
    }

    public void FrameReady(DateTimeOffset now) => Mark(ref frameReady, now);

    public void Processed(DateTimeOffset now) => Mark(ref processed, now);

    public void PulsesStarting(DateTimeOffset now) => Mark(ref pulsesStart, now);

    public void PulsesDone(DateTimeOffset now) => Mark(ref pulsesDone, now);

    /// <summary>Drops the cycle in progress; the last timing stays.</summary>
    public void Discard()
    {
        lock (sync)
        {
            captureStart = frameReady = processed = pulsesStart = pulsesDone = null;
        }
    }

    private void Mark(ref DateTimeOffset? field, DateTimeOffset now)
    {
        lock (sync)
        {
            if (captureStart is not null)
            {
                field = now;
            }
        }
    }

    // Caller holds sync.
    private CycleTimes Complete(DateTimeOffset start, DateTimeOffset ready, DateTimeOffset next)
    {
        var processedAt = processed ?? ready;
        double cycle = Ms(next - start);
        double camera = Math.Max(0, Ms(ready - start) - exposureMs);
        double processing = Ms(processedAt - ready);
        double? frameToPulse = pulsesStart is { } ps ? Ms(ps - ready) : null;
        double pulse = pulsesStart is { } p && pulsesDone is { } pd ? Ms(pd - p) : 0;
        var lastMark = pulsesDone ?? pulsesStart ?? processedAt;
        double beforePulses = pulsesStart is { } pulsesAt && pulsesAt > processedAt ? Ms(pulsesAt - processedAt) : 0;
        double other = Ms(next - lastMark) + beforePulses;
        var times = new CycleTimes(cycle, exposureMs, camera, processing, frameToPulse, pulse, other);

        recent.Enqueue(times);
        while (recent.Count > Window)
        {
            recent.Dequeue();
        }

        var median = new CycleTimes(
            Median(recent.Select(t => t.CycleMs)),
            Median(recent.Select(t => t.ExposureMs)),
            Median(recent.Select(t => t.CameraMs)),
            Median(recent.Select(t => t.ProcessingMs)),
            recent.Any(t => t.FrameToPulseMs is not null) ? Median(recent.Where(t => t.FrameToPulseMs is not null).Select(t => t.FrameToPulseMs!.Value)) : null,
            Median(recent.Where(t => t.FrameToPulseMs is not null).Select(t => t.PulseMs).DefaultIfEmpty(0)),
            Median(recent.Select(t => t.OtherMs)));
        timing = new GuideTiming(times, median, median.CycleMs > 0 ? 1000.0 / median.CycleMs : 0, recent.Count);
        return times;
    }

    private static double Ms(TimeSpan span) => span.TotalMilliseconds;

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0)
        {
            return 0;
        }

        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}
