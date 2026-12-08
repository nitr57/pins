// SPDX-License-Identifier: MPL-2.0

using FluentAssertions;
using NUnit.Framework;
using NINA.GuideEngine.Guiding;
using NINA.GuideEngine.Simulation;
using NINA.GuideEngine.Test.TestSupport;

namespace NINA.GuideEngine.Test.Guiding;

[TestFixture]
public class CycleTimerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 10, 22, 0, 0, TimeSpan.Zero);

    // ticks, so fractions of a millisecond survive on every runtime
    private static DateTimeOffset At(double ms) => T0 + TimeSpan.FromTicks((long)Math.Round(ms * TimeSpan.TicksPerMillisecond));

    /// <summary>A 500 ms exposure, the frame 52 ms after it, 1 ms processing, a 300 ms pulse done after 347 ms.</summary>
    private static void PulsedCycle(CycleTimer timer, double start)
    {
        timer.CaptureStarting(At(start), 500);
        timer.FrameReady(At(start + 552));
        timer.Processed(At(start + 553));
        timer.PulsesStarting(At(start + 553.8));
        timer.PulsesDone(At(start + 900.8));
    }

    [Test]
    public void A_cycle_is_complete_when_the_next_capture_starts()
    {
        var timer = new CycleTimer();
        PulsedCycle(timer, 0);
        timer.Timing.Should().BeNull();

        timer.CaptureStarting(At(912.8), 500);

        var last = timer.Timing!.Last;
        last.CycleMs.Should().BeApproximately(912.8, 1e-6);
        last.ExposureMs.Should().Be(500);
        last.CameraMs.Should().BeApproximately(52, 1e-6);
        last.ProcessingMs.Should().BeApproximately(1, 1e-6);
        last.FrameToPulseMs!.Value.Should().BeApproximately(1.8, 1e-6);
        last.PulseMs.Should().BeApproximately(347, 1e-6);
        // 12 ms after the pulses and 0.8 ms between processing and the pulses
        last.OtherMs.Should().BeApproximately(12.8, 1e-6);
        (last.ExposureMs + last.CameraMs + last.ProcessingMs + last.PulseMs + last.OtherMs).Should().BeApproximately(last.CycleMs, 1e-6);
        timer.Timing.FramesPerSecond.Should().BeApproximately(1000 / 912.8, 1e-9);
        timer.Timing.Cycles.Should().Be(1);
    }

    [Test]
    public void A_cycle_without_pulses_has_no_frame_to_pulse_time()
    {
        var timer = new CycleTimer();
        timer.CaptureStarting(At(0), 500);
        timer.FrameReady(At(552));
        timer.Processed(At(553));
        timer.CaptureStarting(At(564), 500);

        var last = timer.Timing!.Last;
        last.FrameToPulseMs.Should().BeNull();
        last.PulseMs.Should().Be(0);
        last.OtherMs.Should().BeApproximately(11, 1e-6);
        timer.Timing.Median.FrameToPulseMs.Should().BeNull();
    }

    [Test]
    public void Medians_cover_the_last_twenty_cycles_and_pulse_times_only_cycles_with_pulses()
    {
        var timer = new CycleTimer();
        double t = 0;
        for (int i = 0; i < 30; i++)
        {
            if (i % 2 == 0)
            {
                PulsedCycle(timer, t);
                t += 912.8;
            }
            else
            {
                timer.CaptureStarting(At(t), 500);
                timer.FrameReady(At(t + 552));
                timer.Processed(At(t + 553));
                t += 564;
            }
        }
        timer.CaptureStarting(At(t), 500);

        var timing = timer.Timing!;
        timing.Cycles.Should().Be(CycleTimer.Window);
        timing.Median.CycleMs.Should().BeApproximately((564 + 912.8) / 2, 1e-6);
        timing.Median.PulseMs.Should().BeApproximately(347, 1e-6);
        timing.Median.FrameToPulseMs!.Value.Should().BeApproximately(1.8, 1e-6);
    }

    [Test]
    public void A_broken_off_cycle_is_dropped()
    {
        var timer = new CycleTimer();
        PulsedCycle(timer, 0);
        timer.CaptureStarting(At(912.8), 500);

        // the capture fails: no frame, so the next start must not complete a 5 s cycle
        timer.CaptureStarting(At(1000), 500);
        timer.Discard();
        timer.CaptureStarting(At(6000), 500);

        timer.Timing!.Cycles.Should().Be(1);
        timer.Timing.Last.CycleMs.Should().BeApproximately(912.8, 1e-6);
    }

    [Test]
    public void Marks_without_a_capture_in_progress_are_ignored()
    {
        var timer = new CycleTimer();
        timer.FrameReady(At(10));
        timer.PulsesStarting(At(20));
        timer.CaptureStarting(At(30), 500);

        timer.Timing.Should().BeNull();
    }

    private static CycleTimes Cycle(double cycleMs, double exposureMs = 500, double pulseMs = 0) =>
        new(cycleMs, exposureMs, cycleMs - exposureMs - pulseMs, 0, null, pulseMs, 0);

    [Test]
    public void A_cycle_is_slow_when_it_takes_a_second_longer_than_its_exposure_and_pulses()
    {
        SlowCycleReports.IsSlow(Cycle(1499)).Should().BeFalse();
        SlowCycleReports.IsSlow(Cycle(1500)).Should().BeTrue();
        SlowCycleReports.IsSlow(Cycle(2400, exposureMs: 500, pulseMs: 1000)).Should().BeFalse("a long pulse is not a stall");
        SlowCycleReports.IsSlow(Cycle(4999, exposureMs: 4000)).Should().BeFalse("nor is a long exposure");
        SlowCycleReports.IsSlow(Cycle(5000, exposureMs: 4000)).Should().BeTrue();
    }

    [Test]
    public void The_first_slow_cycles_of_a_loop_are_reported_each_then_one_per_interval()
    {
        var reports = new SlowCycleReports();
        long interval = (long)SlowCycleReports.Interval.TotalMilliseconds;
        long now = 60_000;

        for (int i = 0; i < SlowCycleReports.InFull; i++)
        {
            reports.Note(Cycle(2000), now).Should().BeTrue();
            reports.LeftOut.Should().Be(0);
            reports.Reported();
            now += 2000;
        }

        // a camera that is slow on every frame: nothing more until the interval is over
        long lastReport = now - 2000;
        reports.Note(Cycle(2000), now).Should().BeFalse();
        reports.Note(Cycle(9000), now + 2000).Should().BeFalse();
        reports.Note(Cycle(3000), lastReport + interval - 1).Should().BeFalse();

        reports.Note(Cycle(2000), lastReport + interval).Should().BeTrue();
        reports.Count.Should().Be(SlowCycleReports.InFull + 4);
        reports.LeftOut.Should().Be(3, "the report says how many it stands for");
        reports.LongestLeftOutMs.Should().Be(9000);

        reports.Reported();
        reports.LeftOut.Should().Be(0);
        reports.LongestLeftOutMs.Should().Be(0);
        reports.Note(Cycle(2000), lastReport + interval + 2000).Should().BeFalse("the interval starts again with every report");
    }

    [Test]
    public void A_new_loop_reports_its_first_slow_cycles_again()
    {
        var reports = new SlowCycleReports();
        for (int i = 0; i < SlowCycleReports.InFull + 2; i++)
        {
            reports.Note(Cycle(2000), 1000 + i);
        }

        reports.LeftOut.Should().Be(2);

        reports.Reset();

        reports.Count.Should().Be(0);
        reports.LeftOut.Should().Be(0);
        reports.Note(Cycle(2000), 2000).Should().BeTrue();
    }

    [Test]
    public void The_capture_that_completes_a_cycle_gets_that_cycle()
    {
        var timer = new CycleTimer();
        timer.CaptureStarting(At(0), 500).Should().BeNull("there is no cycle before the first capture");
        timer.FrameReady(At(552));

        var completed = timer.CaptureStarting(At(912.8), 500);

        completed.Should().BeSameAs(timer.Timing!.Last);
        completed!.CycleMs.Should().BeApproximately(912.8, 1e-6);

        timer.Discard();
        timer.CaptureStarting(At(2000), 500).Should().BeNull("a cycle broken off completes nothing");
    }

    [Test]
    public async Task The_guider_reports_slow_cycles_within_the_limit_and_the_rest_when_the_loop_ends()
    {
        // a camera that takes 2 s to deliver each frame: every cycle is slow
        var scenario = SimulatorScenario.GoodMount with { Camera = SimulatorScenario.GoodMount.Camera with { DownloadMs = 2000 } };
        var clock = new VirtualClock();
        var sim = new Simulator(scenario, clock);
        var settings = new GuiderSettings { FocalLengthMm = scenario.Camera.FocalLengthMm, ExposureMs = 2000 };
        var guider = new Guider(sim.Camera, sim.Mount, sim.Mount, clock, settings, ditherSeed: 5) { AutoStartLoop = false };
        var events = new List<GuiderEvent>();
        guider.EventRaised += (_, e) =>
        {
            if (e is SlowCycleEvent or SlowCyclesLeftOutEvent or LoopingExposuresStoppedEvent)
            {
                lock (events)
                {
                    events.Add(e);
                }
            }
        };

        var duration = TimeSpan.FromMinutes(12);
        guider.StartLooping(clock.CancelAt(clock.Elapsed + duration));
        await guider.WaitForLoopAsync().Within(duration);

        List<GuiderEvent> seen;
        lock (events)
        {
            seen = [.. events];
        }

        var slow = seen.OfType<SlowCycleEvent>().ToList();
        slow.Count.Should().BeInRange(SlowCycleReports.InFull + 1, SlowCycleReports.InFull + 2, "about 180 slow cycles, but two interval reports at most in 12 minutes");
        slow.Take(SlowCycleReports.InFull).Select(s => s.Count).Should().Equal(1, 2, 3);
        slow.Take(SlowCycleReports.InFull).Should().OnlyContain(s => s.LeftOut == 0 && s.LongestLeftOutMs == 0);
        slow.Should().OnlyContain(s => s.Cycle.CameraMs >= 1900);

        for (int i = SlowCycleReports.InFull; i < slow.Count; i++)
        {
            (slow[i].Timestamp - slow[i - 1].Timestamp).Should().BeGreaterThanOrEqualTo(SlowCycleReports.Interval);
            slow[i].LeftOut.Should().BeGreaterThan(50, "a slow cycle every 4 s for 5 minutes");
            slow[i].LongestLeftOutMs.Should().BeGreaterThanOrEqualTo(3900);
            slow[i].Count.Should().Be(slow[i - 1].Count + slow[i].LeftOut + 1, "no slow cycle is lost or counted twice");
        }

        seen[^1].Should().BeOfType<LoopingExposuresStoppedEvent>();
        var rest = seen[^2].Should().BeOfType<SlowCyclesLeftOutEvent>().Subject;
        rest.LeftOut.Should().BeGreaterThan(0);
        rest.Count.Should().Be(slow[^1].Count + rest.LeftOut, "the end of the loop accounts for those no report had counted");
    }
}
