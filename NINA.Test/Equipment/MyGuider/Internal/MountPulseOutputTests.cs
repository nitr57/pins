// SPDX-License-Identifier: MPL-2.0

using System.Diagnostics;
using System.Reflection;
using FluentAssertions;
using Moq;
using NINA.Core.Enum;
using NINA.Equipment.Equipment.MyCamera;
using NINA.Equipment.Equipment.MyGuider.Internal;
using NINA.Equipment.Equipment.MyTelescope;
using NINA.Equipment.Interfaces.Mediator;
using NINA.GuideEngine.Core;
using NINA.Image.Interfaces;
using NINA.INDI;
using NINA.INDI.Enums;
using NINA.INDI.Interfaces;
using NINA.Profile.Interfaces;
using NUnit.Framework;

namespace NINA.Test.Equipment.MyGuider.Internal;

/// <summary>
/// The guider waits for the end of every pulse before the next pulse or exposure, so an INDI mount's end of pulse
/// must reach it at once: <see cref="IndiTelescope.IsPulseGuiding"/> is read without the property cache, and
/// <see cref="MountPulseOutput"/> polls it every few ms.
/// </summary>
[TestFixture]
public class MountPulseOutputTests
{
    [Test]
    public void IndiTelescope_reports_the_end_of_a_pulse_without_the_property_cache()
    {
        var telescope = new ConnectedIndiTelescope();
        telescope.Pulsing = true;
        telescope.IsPulseGuiding.Should().BeTrue();

        telescope.Pulsing = false;

        telescope.IsPulseGuiding.Should().BeFalse("a cached value would still say guiding for up to 100 ms");
    }

    [Test]
    public async Task On_an_indi_mount_the_pulse_counts_as_done_right_after_the_driver_reports_its_end()
    {
        const int pulseMs = 100;
        const int driverLateMs = 40;
        var telescope = new ConnectedIndiTelescope();
        var mediator = new Mock<ITelescopeMediator>();
        mediator.Setup(m => m.GetInfo()).Returns(new TelescopeInfo { Connected = true, CanPulseGuide = true });
        mediator.Setup(m => m.GetDevice()).Returns(telescope);
        var clock = Stopwatch.StartNew();
        long endedAtMs = -1;
        // the internal guider pulses an INDI mount through IndiTelescope itself (errors reach it), not the mediator
        telescope.OnPulse = () =>
        {
            telescope.Pulsing = true;
            // the driver reports the end of the pulse a little after it
            _ = Task.Delay(pulseMs + driverLateMs).ContinueWith(_ =>
            {
                Interlocked.Exchange(ref endedAtMs, clock.ElapsedMilliseconds);
                telescope.Pulsing = false;
            });
        };

        await new MountPulseOutput(mediator.Object).PulseAsync(GuideDirection.North, pulseMs, CancellationToken.None);
        long doneAtMs = clock.ElapsedMilliseconds;

        long endedAt = Interlocked.Read(ref endedAtMs);
        endedAt.Should().BeGreaterThanOrEqualTo(0, "it waits for the driver");
        // measured from the moment the driver reported the end, so the test's own timer jitter does not count; the old
        // property cache with a 25 ms poll noticed it up to 125 ms late, a 5 ms poll within a timer tick or two
        (doneAtMs - endedAt).Should().BeLessThan(60, "the guider notices the end of the pulse within a few ms");
    }

    [Test]
    public async Task On_an_indi_mount_the_pulse_is_sent_and_awaited_on_the_guide_loops_thread()
    {
        var telescope = new ConnectedIndiTelescope();
        var mediator = IndiMount(telescope);
        Thread? loopThread = null;
        Thread? sentOn = null;
        Thread? continuedOn = null;
        telescope.OnPulse = () => sentOn = Thread.CurrentThread;

        await LoopThread.Run(
            async () =>
            {
                loopThread = Thread.CurrentThread;
                await new MountPulseOutput(mediator.Object).PulseAsync(GuideDirection.North, 30, CancellationToken.None).ConfigureAwait(true);
                continuedOn = Thread.CurrentThread;
            },
            "test guide loop");

        sentOn.Should().BeSameAs(loopThread, "the pulse does not wait for a thread pool thread");
        continuedOn.Should().BeSameAs(loopThread, "neither do the waits for its end");
    }

    [Test]
    public async Task On_an_indi_cameras_st4_port_the_pulse_is_sent_and_awaited_on_the_guide_loops_thread()
    {
        var camera = new ConnectedIndiCamera();
        Thread? loopThread = null;
        Thread? sentOn = null;
        Thread? continuedOn = null;
        camera.OnPulse = () => sentOn = Thread.CurrentThread;

        await LoopThread.Run(
            async () =>
            {
                loopThread = Thread.CurrentThread;
                await new CameraSt4PulseOutput(() => camera).PulseAsync(GuideDirection.North, 30, CancellationToken.None).ConfigureAwait(true);
                continuedOn = Thread.CurrentThread;
            },
            "test guide loop");

        sentOn.Should().BeSameAs(loopThread, "the pulse does not wait for a thread pool thread");
        continuedOn.Should().BeSameAs(loopThread, "neither do the waits for its end");
    }

    [Test]
    public async Task An_st4_pulse_with_a_cancelled_token_is_not_sent()
    {
        var camera = new ConnectedIndiCamera();
        bool sent = false;
        camera.OnPulse = () => sent = true;
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => new CameraSt4PulseOutput(() => camera).PulseAsync(GuideDirection.North, 30, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        sent.Should().BeFalse();
    }

    [Test]
    public async Task The_waits_for_the_end_of_an_st4_pulse_run_on_the_clock()
    {
        var camera = new ConnectedIndiCamera { Pulsing = true };
        var clock = new SteppingClock { EndPulseAtMs = 240, OnPulseEnd = () => camera.Pulsing = false };

        await new CameraSt4PulseOutput(() => camera, clock).PulseAsync(GuideDirection.North, 200, CancellationToken.None);

        clock.Delays[0].Should().Be(TimeSpan.FromMilliseconds(200), "the pulse's own time first");
        clock.Delays.Skip(1).Should().OnlyContain(d => d == MountPulseOutput.IndiBusyPollInterval, "then the driver's flag is polled");
        clock.ElapsedMs.Should().BeInRange(240, 245, "the wait ends with the driver's flag");
    }

    [Test]
    public async Task A_pulse_with_a_cancelled_token_is_not_sent()
    {
        var telescope = new ConnectedIndiTelescope();
        var mediator = IndiMount(telescope);
        int sent = 0;
        telescope.OnPulse = () => sent++;
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> pulse = () => new MountPulseOutput(mediator.Object).PulseAsync(GuideDirection.North, 30, cts.Token);

        await pulse.Should().ThrowAsync<OperationCanceledException>();
        sent.Should().Be(0);
    }

    [Test]
    public async Task The_waits_for_the_end_of_a_pulse_run_on_the_clock_not_on_the_date()
    {
        // a box without a clock chip sets its date while it runs: the waits must not follow that jump
        var telescope = new ConnectedIndiTelescope();
        var mediator = IndiMount(telescope);
        var clock = new SteppingClock();
        telescope.OnPulse = () =>
        {
            telescope.Pulsing = true;
            clock.EndPulseAtMs = clock.ElapsedMs + 130;
            clock.OnPulseEnd = () => telescope.Pulsing = false;
        };

        await new MountPulseOutput(mediator.Object, clock).PulseAsync(GuideDirection.North, 100, CancellationToken.None);

        clock.Delays[0].Should().Be(TimeSpan.FromMilliseconds(100), "first the nominal duration");
        clock.Delays.Skip(1).Should().OnlyContain(d => d == MountPulseOutput.IndiBusyPollInterval, "then the poll of the driver's flag");
        clock.ElapsedMs.Should().BeInRange(130, 135, "it ends with the driver's end of the pulse");
    }

    [Test]
    public async Task A_mount_that_is_neither_indi_nor_onstepx_is_pulsed_on_the_thread_pool()
    {
        // an ASCOM or Alpaca call can block for the whole pulse: it stays off the guide loop's thread
        var mediator = new Mock<ITelescopeMediator>();
        mediator.Setup(m => m.GetInfo()).Returns(new TelescopeInfo { Connected = true, CanPulseGuide = true });
        Thread? loopThread = null;
        Thread? sentOn = null;
        Thread? continuedOn = null;
        mediator.Setup(m => m.PulseGuide(It.IsAny<GuideDirections>(), It.IsAny<int>())).Callback(() => sentOn = Thread.CurrentThread);

        await LoopThread.Run(
            async () =>
            {
                loopThread = Thread.CurrentThread;
                await new MountPulseOutput(mediator.Object).PulseAsync(GuideDirection.North, 30, CancellationToken.None).ConfigureAwait(true);
                continuedOn = Thread.CurrentThread;
            },
            "test guide loop");

        sentOn.Should().NotBeNull();
        sentOn.Should().NotBeSameAs(loopThread);
        continuedOn.Should().BeSameAs(loopThread, "the loop goes on on its own thread after the call");
    }

    [TestCase(null, false)]
    [TestCase("the driver rejected the 300 ms pulse on TELESCOPE_TIMED_GUIDE_NS", true)]
    public async Task A_pulse_the_indi_driver_rejected_throws_once_it_is_over(string? rejection, bool throws)
    {
        var telescope = new ConnectedIndiTelescope { Rejection = rejection };
        var mediator = new Mock<ITelescopeMediator>();
        mediator.Setup(m => m.GetInfo()).Returns(new TelescopeInfo { Connected = true, CanPulseGuide = true });
        mediator.Setup(m => m.GetDevice()).Returns(telescope);

        Func<Task> pulse = () => new MountPulseOutput(mediator.Object).PulseAsync(GuideDirection.South, 20, CancellationToken.None);

        if (throws)
        {
            (await pulse.Should().ThrowAsync<PulseRejectedException>()).WithMessage(rejection);
        }
        else
        {
            await pulse.Should().NotThrowAsync();
        }
    }

    private static Mock<ITelescopeMediator> IndiMount(ConnectedIndiTelescope telescope)
    {
        var mediator = new Mock<ITelescopeMediator>();
        mediator.Setup(m => m.GetInfo()).Returns(new TelescopeInfo { Connected = true, CanPulseGuide = true });
        mediator.Setup(m => m.GetDevice()).Returns(telescope);
        return mediator;
    }

    /// <summary>A clock whose waits are over at once and move its time on; its date stands still.</summary>
    private sealed class SteppingClock : IClock
    {
        public List<TimeSpan> Delays { get; } = [];

        public long EndPulseAtMs { get; set; } = long.MaxValue;

        public Action? OnPulseEnd { get; set; }

        public DateTimeOffset UtcNow => new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public long ElapsedMs { get; private set; }

        public Task Delay(TimeSpan delay, CancellationToken ct)
        {
            Delays.Add(delay);
            ElapsedMs += (long)delay.TotalMilliseconds;
            if (ElapsedMs >= EndPulseAtMs)
            {
                OnPulseEnd?.Invoke();
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>An INDI camera without a server: its device is a fake whose ST4 pulse flag the test sets.</summary>
    private sealed class ConnectedIndiCamera : IndiCamera
    {
        private readonly Mock<IINDICamera> fake = new();

        public ConnectedIndiCamera()
            : base(
                new INDIDeviceInfo { Id = "Guide camera", Name = "Guide camera", Interface = DeviceInterface.CCD_INTERFACE | DeviceInterface.GUIDER_INTERFACE },
                Mock.Of<IProfileService>(),
                Mock.Of<IExposureDataFactory>(),
                Mock.Of<IImageDataFactory>())
        {
            fake.SetupGet(d => d.IsSt4PulseGuiding).Returns(() => Pulsing);
            fake.Setup(d => d.St4PulseGuide(It.IsAny<GuideDirections>(), It.IsAny<int>())).Callback(() => OnPulse?.Invoke());
            device = fake.Object;
            // connectedExpectation is set only by a real Connect; the ST4 port refuses a pulse without it
            typeof(NINA.Equipment.Equipment.IndiDevice<IINDICamera>).GetField("connectedExpectation", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(this, true);
        }

        public volatile bool Pulsing;

        public Action? OnPulse;
    }

    /// <summary>An INDI mount without a server: its device is a fake whose pulse flag the test sets.</summary>
    private sealed class ConnectedIndiTelescope : IndiTelescope
    {
        private readonly Mock<IINDITelescope> fake = new();

        public ConnectedIndiTelescope()
            : base(new INDIDeviceInfo { Id = "Mount", Name = "Mount", Interface = DeviceInterface.TELESCOPE_INTERFACE }, Mock.Of<IProfileService>())
        {
            fake.SetupGet(d => d.IsPulseGuiding).Returns(() => Pulsing);
            fake.Setup(d => d.TakeRejectedPulse(It.IsAny<GuideDirections>())).Returns(() => Rejection);
            fake.Setup(d => d.PulseGuide(It.IsAny<GuideDirections>(), It.IsAny<int>())).Callback(() => OnPulse?.Invoke());
            device = fake.Object;
            // connectedExpectation is set only by a real Connect; properties read as defaults without it
            typeof(NINA.Equipment.Equipment.IndiDevice<IINDITelescope>).GetField("connectedExpectation", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(this, true);
        }

        public volatile bool Pulsing;

        public volatile string? Rejection;

        public Action? OnPulse;
    }
}
