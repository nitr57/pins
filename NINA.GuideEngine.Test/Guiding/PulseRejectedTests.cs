// SPDX-License-Identifier: MPL-2.0

using FluentAssertions;
using NUnit.Framework;
using NINA.GuideEngine.Algorithms;
using NINA.GuideEngine.Core;
using NINA.GuideEngine.Guiding;
using NINA.GuideEngine.Simulation;
using NINA.GuideEngine.Test.TestSupport;

namespace NINA.GuideEngine.Test.Guiding;

/// <summary>
/// A pulse the mount reports it did not carry out (<see cref="PulseRejectedException"/>) counts as not sent, raises a
/// rate-limited alert and does not stop guiding the way failed output does.
/// </summary>
[TestFixture]
public class PulseRejectedTests
{
    private static readonly SettleParams Settle = new(1.5, 10, 120);

    [Test]
    public async Task Rejected_Dec_pulses_alert_without_stopping_guiding()
    {
        var clock = new VirtualClock();
        var sim = new Simulator(SimulatorScenario.GoodMount, clock);
        var output = new RejectingOutput(sim.Mount, clock);
        var settings = new GuiderSettings { FocalLengthMm = SimulatorScenario.GoodMount.Camera.FocalLengthMm, ExposureMs = 2000 };
        var guider = new Guider(sim.Camera, output, sim.Mount, clock, settings, ditherSeed: 5) { AutoStartLoop = false };
        output.Active = () => guider.State == GuiderState.Guiding;
        var events = new List<GuiderEvent>();
        guider.EventRaised += (_, e) =>
        {
            if (e is AlertEvent)
            {
                lock (events)
                {
                    events.Add(e);
                }
            }
        };

        _ = guider.StartGuidingAsync(Settle);
        var duration = TimeSpan.FromMinutes(12);
        guider.StartLooping(clock.CancelAt(clock.Elapsed + duration));
        await guider.WaitForLoopAsync().Within(duration);

        List<GuiderEvent> seen;
        lock (events)
        {
            seen = [.. events];
        }

        output.Rejected.Should().BeGreaterThan(settings.MaxPulseFailures, "more rejections than the output failures that stop guiding");
        var alerts = seen.OfType<AlertEvent>().Where(a => a.Code == GuideErrorCode.PulseRejected).ToList();
        alerts.Should().NotBeEmpty();
        alerts.Count.Should().BeLessThanOrEqualTo(3, "at most one alert per 5 minutes");
        seen.OfType<AlertEvent>().Should().NotContain(a => a.Code == GuideErrorCode.PulseOutputFailed || a.Code == GuideErrorCode.MountDisconnected);
        output.LastRejectedAt.Should().BeGreaterThan(duration - TimeSpan.FromMinutes(1), "guiding went on to the end");
    }

    [Test]
    public async Task A_rejected_RA_pulse_does_not_keep_the_Dec_pulse_of_the_frame_from_being_sent()
    {
        var clock = new VirtualClock();
        var sim = new Simulator(SimulatorScenario.GoodMount, clock);
        var output = new RejectingOutput(sim.Mount, clock, GuideAxis.Ra);
        var settings = new GuiderSettings { FocalLengthMm = SimulatorScenario.GoodMount.Camera.FocalLengthMm, ExposureMs = 2000 };
        var guider = new Guider(sim.Camera, output, sim.Mount, clock, settings, ditherSeed: 5) { AutoStartLoop = false };
        output.Active = () => guider.State == GuiderState.Guiding;

        _ = guider.StartGuidingAsync(Settle);
        var duration = TimeSpan.FromMinutes(6);
        guider.StartLooping(clock.CancelAt(clock.Elapsed + duration));
        await guider.WaitForLoopAsync().Within(duration);

        // the RA pulse comes first in a frame: before, its rejection dropped the frame's Dec pulse too
        output.Rejected.Should().BeGreaterThan(0);
        output.SentAfterRejection.Should().BeGreaterThan(0, "the Dec pulse of a frame whose RA pulse was rejected went out");
    }

    [Test]
    public async Task Rejected_RA_pulses_are_not_taken_for_a_mount_that_does_not_respond()
    {
        var clock = new VirtualClock();
        var sim = new Simulator(SimulatorScenario.GoodMount, clock);
        var output = new RejectingOutput(sim.Mount, clock, GuideAxis.Ra);
        var settings = new GuiderSettings
        {
            FocalLengthMm = SimulatorScenario.GoodMount.Camera.FocalLengthMm,
            ExposureMs = 2000,

            // every RA correction counts as a large pulse for the response monitor, and the runaway monitor, which keeps
            // the corrections asked for, does not end guiding first
            Safety = new SafetySettings { NotRespondingMinExpectedPx = 0.05, RunawayMinErrorPx = 1e6, MaxPulseDuty = 1 },
        };
        var guider = new Guider(sim.Camera, output, sim.Mount, clock, settings, ditherSeed: 5) { AutoStartLoop = false };
        output.Active = () => guider.State == GuiderState.Guiding;

        _ = guider.StartGuidingAsync(Settle);
        var duration = TimeSpan.FromMinutes(6);
        guider.StartLooping(clock.CancelAt(clock.Elapsed + duration));
        await guider.WaitForLoopAsync().Within(duration);

        // before, a pulse judged although it was never sent made three frames in a row "mount not responding"
        output.Rejected.Should().BeGreaterThan(settings.Safety.NotRespondingPulses * 5);
        guider.LastError?.Code.Should().NotBe(GuideErrorCode.MountNotResponding);
        output.LastRejectedAt.Should().BeGreaterThan(duration - TimeSpan.FromMinutes(1), "guiding went on to the end");
    }

    [Test]
    public async Task An_uncertain_first_calibration_pulse_fails_the_start_and_closes_the_calibration()
    {
        var clock = new VirtualClock();
        var sim = new Simulator(SimulatorScenario.GoodMount, clock);
        var output = new UncertainOutput(GuideAxis.Ra);
        var settings = new GuiderSettings { FocalLengthMm = SimulatorScenario.GoodMount.Camera.FocalLengthMm, ExposureMs = 2000 };
        await using var guider = new Guider(sim.Camera, output, sim.Mount, clock, settings, ditherSeed: 5) { AutoStartLoop = false };
        var failures = new List<CalibrationFailedEvent>();
        guider.EventRaised += (_, e) =>
        {
            if (e is CalibrationFailedEvent failure)
            {
                failures.Add(failure);
            }
        };

        var start = guider.StartGuidingAsync(Settle, forceCalibration: true);
        var duration = TimeSpan.FromMinutes(2);
        guider.StartLooping(clock.CancelAt(clock.Elapsed + duration));
        await guider.WaitForLoopAsync().Within(duration);

        start.IsCompletedSuccessfully.Should().BeTrue();
        (await start).Code.Should().Be(GuideErrorCode.PulseOutputFailed);
        failures.Should().ContainSingle().Which.Code.Should().Be(GuideErrorCode.PulseOutputFailed);
        output.Calls.Should().Equal(GuideAxis.Ra);
        guider.Calibration.Should().BeNull();
    }

    [TestCase(GuideAxis.Dec)]
    [TestCase(GuideAxis.Ra)]
    public async Task Unknown_motion_restarts_only_the_attempted_axis_and_counts_once(GuideAxis uncertain)
    {
        var clock = new VirtualClock();
        var sim = new Simulator(SimulatorScenario.GoodMount, clock);
        var output = new UncertainOutput(uncertain);
        var settings = new GuiderSettings
        {
            RaAlgorithm = new(GuideAlgorithmKind.Predictive),
            DecAlgorithm = new(GuideAlgorithmKind.Predictive),
            MaxPulseFailures = 2,
        };
        await using var guider = new Guider(sim.Camera, output, sim.Mount, clock, settings);
        var ra = (PredictiveAlgorithm)guider.RaAlgorithm;
        var dec = (PredictiveAlgorithm)guider.DecAlgorithm;
        ra.Result(1, clock.UtcNow);
        dec.Result(1, clock.UtcNow);
        ra.IsTracking.Should().BeTrue();
        dec.IsTracking.Should().BeTrue();
        PulseCommand[] commands = [new(GuideDirection.West, 300), new(GuideDirection.North, 200)];

        var result = await guider.IssuePulsesAsync(commands, CancellationToken.None);
        guider.ApplyPulseFeedback(commands, result, (0.75, -0.5));

        // Inspect the input accumulated for the next measurement, before the next filter update consumes it.
        var pending = typeof(PredictiveAlgorithm).GetField("pendingCorrection",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        pending.GetValue(ra).Should().Be(uncertain == GuideAxis.Dec ? 0.75 : 0.0);
        pending.GetValue(dec).Should().Be(0.0);

        result.RaUnknown.Should().Be(uncertain == GuideAxis.Ra);
        result.DecUnknown.Should().Be(uncertain == GuideAxis.Dec);
        if (uncertain == GuideAxis.Dec)
        {
            result.Sent.Should().Equal(commands[0]);
            output.Calls.Should().Equal(GuideAxis.Ra, GuideAxis.Dec);
        }
        else
        {
            result.Sent.Should().BeEmpty();
            output.Calls.Should().Equal(GuideAxis.Ra);
        }

        ra.IsTracking.Should().Be(uncertain != GuideAxis.Ra);
        dec.IsTracking.Should().Be(uncertain != GuideAxis.Dec);
        guider.LastError?.Code.Should().Be(GuideErrorCode.PulseOutputFailed);
        await guider.IssuePulsesAsync(commands, CancellationToken.None);
        guider.LastError?.Code.Should().Be(GuideErrorCode.MountDisconnected);
    }

    private sealed class UncertainOutput(GuideAxis uncertain) : IPulseOutput
    {
        public List<GuideAxis> Calls { get; } = [];

        public string Name => "Lost reply";

        public bool IsConnected => true;

        public bool SupportsSimultaneousPulses => false;

        public Task PulseAsync(GuideDirection direction, int durationMs, CancellationToken ct)
        {
            Calls.Add(direction.Axis());
            return direction.Axis() == uncertain
                ? Task.FromException(new PulseOutcomeUnknownException(new IOException("Lost reply")))
                : Task.CompletedTask;
        }
    }

    /// <summary>While <see cref="Active"/>, every pulse on the axis is rejected without moving the mount.</summary>
    private sealed class RejectingOutput(SimulatedMount inner, VirtualClock clock, GuideAxis axis = GuideAxis.Dec) : IPulseOutput
    {
        public Func<bool> Active { get; set; } = () => false;

        public int Rejected { get; private set; }

        /// <summary>Pulses on the other axis sent right after a rejection, in the same frame.</summary>
        public int SentAfterRejection { get; private set; }

        public TimeSpan LastRejectedAt { get; private set; }

        public string Name => inner.Name;

        public bool IsConnected => inner.IsConnected;

        public bool SupportsSimultaneousPulses => false;

        public Task PulseAsync(GuideDirection direction, int durationMs, CancellationToken ct)
        {
            if (direction.Axis() == axis && Active())
            {
                Rejected++;
                LastRejectedAt = clock.Elapsed;
                throw new PulseRejectedException($"the driver rejected the {durationMs} ms pulse");
            }

            if (Rejected > 0 && LastRejectedAt == clock.Elapsed && direction.Axis() != axis)
            {
                SentAfterRejection++;
            }

            return inner.PulseAsync(direction, durationMs, ct);
        }
    }
}
