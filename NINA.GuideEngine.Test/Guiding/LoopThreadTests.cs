// SPDX-License-Identifier: MPL-2.0

using FluentAssertions;
using NUnit.Framework;
using NINA.GuideEngine.Core;
using NINA.GuideEngine.Guiding;
using NINA.GuideEngine.Simulation;
using NINA.GuideEngine.Test.TestSupport;

namespace NINA.GuideEngine.Test.Guiding;

/// <summary>The guide loop's own thread: where the loop and its continuations run, and how the thread ends.</summary>
[TestFixture]
public class LoopThreadTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
    private static readonly SettleParams Settle = new(1.5, 10, 120);

    [Test]
    public void The_loop_runs_on_a_named_background_thread_of_its_own()
    {
        Thread? loopThread = null;
        bool background = false;
        bool onPool = true;
        var caller = Thread.CurrentThread;

        var run = LoopThread.Run(
            () =>
            {
                // read on the thread itself: after the run it has ended, and a dead thread does not answer
                loopThread = Thread.CurrentThread;
                background = loopThread.IsBackground;
                onPool = loopThread.IsThreadPoolThread;
                return Task.CompletedTask;
            },
            "test guide loop");

        run.Wait(Limit).Should().BeTrue();
        loopThread.Should().NotBeNull();
        loopThread.Should().NotBeSameAs(caller);
        loopThread!.Name.Should().Be("test guide loop");
        background.Should().BeTrue();
        onPool.Should().BeFalse();
    }

    [Test]
    public void An_await_that_keeps_the_context_continues_on_the_loop_thread()
    {
        // as a camera driver does: the "image ready" comes from a foreign thread and may not continue inline
        var imageReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var waiting = new ManualResetEventSlim();
        Thread? before = null;
        Thread? after = null;
        SynchronizationContext? contextAfter = null;

        var run = LoopThread.Run(
            async () =>
            {
                before = Thread.CurrentThread;
                waiting.Set();
                await imageReady.Task.ConfigureAwait(true);
                after = Thread.CurrentThread;
                contextAfter = SynchronizationContext.Current;
            },
            "test guide loop");

        var foreign = new Thread(() =>
        {
            // let the loop reach its await, so the continuation really has to be brought back
            waiting.Wait(Limit);
            Thread.Sleep(100);
            imageReady.SetResult();
        });
        foreign.Start();
        foreign.Join();

        run.Wait(Limit).Should().BeTrue();
        after.Should().BeSameAs(before);
        after.Should().NotBeSameAs(foreign);
        contextAfter.Should().BeOfType<LoopThread>();
    }

    [Test]
    public void An_await_that_drops_the_context_leaves_the_loop_thread()
    {
        // the counterpart: this is what the awaits on the loop path must not do
        Thread? before = null;
        Thread? after = null;

        var run = LoopThread.Run(
            async () =>
            {
                before = Thread.CurrentThread;
                await Task.Delay(50).ConfigureAwait(false);
                after = Thread.CurrentThread;
            },
            "test guide loop");

        run.Wait(Limit).Should().BeTrue();
        after.Should().NotBeSameAs(before);
    }

    [Test]
    public void The_thread_ends_with_the_loop()
    {
        Thread? loopThread = null;

        var run = LoopThread.Run(
            async () =>
            {
                loopThread = Thread.CurrentThread;
                await Task.Yield();
            },
            "test guide loop");

        run.Wait(Limit).Should().BeTrue();
        loopThread!.Join(Limit).Should().BeTrue("the thread lives for one run of the loop");
    }

    [Test]
    public void A_callback_posted_after_the_end_runs_on_the_thread_pool()
    {
        LoopThread? context = null;
        Thread? loopThread = null;

        var run = LoopThread.Run(
            () =>
            {
                context = (LoopThread)SynchronizationContext.Current!;
                loopThread = Thread.CurrentThread;
                return Task.CompletedTask;
            },
            "test guide loop");
        run.Wait(Limit).Should().BeTrue();
        loopThread!.Join(Limit).Should().BeTrue();

        using var ran = new ManualResetEventSlim();
        bool onPool = false;
        context!.Post(
            _ =>
            {
                onPool = Thread.CurrentThread.IsThreadPoolThread;
                ran.Set();
            },
            null);

        ran.Wait(Limit).Should().BeTrue("a callback after the end is not dropped");
        onPool.Should().BeTrue();
    }

    [Test]
    public void A_callback_that_throws_is_reported_and_the_loop_goes_on()
    {
        var reported = new List<Exception>();
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool finished = false;

        var run = LoopThread.Run(
            async () =>
            {
                var context = SynchronizationContext.Current!;
                context.Post(_ => throw new InvalidOperationException("a subscriber's async void"), null);
                context.Post(_ => goOn.SetResult(), null);
                await goOn.Task.ConfigureAwait(true);
                finished = true;
            },
            "test guide loop",
            ex =>
            {
                lock (reported)
                {
                    reported.Add(ex);
                }
            });

        run.Wait(Limit).Should().BeTrue();
        finished.Should().BeTrue();
        reported.Should().ContainSingle().Which.Should().BeOfType<InvalidOperationException>();
    }

    [Test]
    public void A_fault_of_the_loop_reaches_the_returned_task()
    {
        var run = LoopThread.Run(
            async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("the loop failed");
            },
            "test guide loop");

        var act = () => run.Wait(Limit);

        act.Should().Throw<AggregateException>().WithInnerException<InvalidOperationException>().WithMessage("the loop failed");
    }

    [Test]
    public void A_loop_that_throws_before_its_first_await_faults_the_returned_task()
    {
        var run = LoopThread.Run(() => throw new InvalidOperationException("no loop"), "test guide loop");

        var act = () => run.Wait(Limit);

        act.Should().Throw<AggregateException>().WithInnerException<InvalidOperationException>().WithMessage("no loop");
    }

    [Test]
    public void A_cancelled_loop_cancels_the_returned_task()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var run = LoopThread.Run(() => Task.FromCanceled(cts.Token), "test guide loop");

        var act = () => run.Wait(Limit);

        act.Should().Throw<AggregateException>().WithInnerException<TaskCanceledException>();
    }

    [Test]
    public void Send_from_another_thread_runs_on_the_loop_thread()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new ManualResetEventSlim();
        LoopThread? context = null;
        Thread? loopThread = null;

        var run = LoopThread.Run(
            async () =>
            {
                context = (LoopThread)SynchronizationContext.Current!;
                loopThread = Thread.CurrentThread;
                started.Set();
                await release.Task.ConfigureAwait(true);
            },
            "test guide loop");
        started.Wait(Limit).Should().BeTrue();

        Thread? ranOn = null;
        context!.Send(_ => ranOn = Thread.CurrentThread, null);
        release.SetResult();

        run.Wait(Limit).Should().BeTrue();
        ranOn.Should().BeSameAs(loopThread);
    }

    [Test]
    public void A_wait_on_the_loop_thread_is_completed_by_that_thread()
    {
        // Task.Delay completes on a timer thread of the runtime; this wait must not: the loop thread fires it itself
        Thread? loopThread = null;
        Thread? completedOn = null;
        Thread? continuedOn = null;
        TimeSpan waited = default;

        var run = LoopThread.Run(
            async () =>
            {
                loopThread = Thread.CurrentThread;
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                var wait = LoopThread.Delay(TimeSpan.FromMilliseconds(50), CancellationToken.None);
                _ = wait.ContinueWith(
                    _ => completedOn = Thread.CurrentThread,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                await wait.ConfigureAwait(true);
                waited = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                continuedOn = Thread.CurrentThread;
            },
            "test guide loop");

        run.Wait(Limit).Should().BeTrue();
        completedOn.Should().BeSameAs(loopThread, "the loop thread times the wait, no timer of the runtime");
        continuedOn.Should().BeSameAs(loopThread);
        waited.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(50), "a wait never ends early");
    }

    [Test]
    public void Waits_complete_in_the_order_they_are_due()
    {
        var order = new List<string>();

        var run = LoopThread.Run(
            async () =>
            {
                async Task Wait(string name, int ms)
                {
                    await LoopThread.Delay(TimeSpan.FromMilliseconds(ms), CancellationToken.None).ConfigureAwait(true);
                    order.Add(name);
                }

                // as two pulses at a time and the camera: started in another order than they end
                await Task.WhenAll(Wait("long", 120), Wait("short", 20), Wait("middle", 70)).ConfigureAwait(true);
            },
            "test guide loop");

        run.Wait(Limit).Should().BeTrue();
        order.Should().Equal("short", "middle", "long");
    }

    [Test]
    public void A_wait_whose_continuation_starts_the_next_wait_goes_on()
    {
        int rounds = 0;

        var run = LoopThread.Run(
            async () =>
            {
                // the busy-flag poll of a pulse: every wait is started by the continuation of the one before
                for (int i = 0; i < 20; i++)
                {
                    await LoopThread.Delay(TimeSpan.FromMilliseconds(2), CancellationToken.None).ConfigureAwait(true);
                    rounds++;
                }
            },
            "test guide loop");

        run.Wait(Limit).Should().BeTrue();
        rounds.Should().Be(20);
    }

    [Test]
    public void A_cancelled_wait_ends_as_cancelled_on_the_loop_thread()
    {
        using var cts = new CancellationTokenSource();
        using var waiting = new ManualResetEventSlim();
        Thread? loopThread = null;
        Thread? cancelledOn = null;
        bool cancelled = false;

        var run = LoopThread.Run(
            async () =>
            {
                loopThread = Thread.CurrentThread;
                var wait = LoopThread.Delay(TimeSpan.FromHours(1), cts.Token);
                waiting.Set();
                try
                {
                    await wait.ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    cancelledOn = Thread.CurrentThread;
                }
            },
            "test guide loop");

        waiting.Wait(Limit).Should().BeTrue();
        cts.Cancel();

        run.Wait(Limit).Should().BeTrue("the cancellation ends the wait long before its hour is over");
        cancelled.Should().BeTrue();
        cancelledOn.Should().BeSameAs(loopThread);
    }

    [Test]
    public void A_token_cancelled_before_the_wait_gives_a_cancelled_task_at_once()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Task? wait = null;

        var run = LoopThread.Run(
            () =>
            {
                wait = LoopThread.Delay(TimeSpan.FromHours(1), cts.Token);
                return Task.CompletedTask;
            },
            "test guide loop");

        run.Wait(Limit).Should().BeTrue();
        wait!.IsCanceled.Should().BeTrue();
    }

    [Test]
    public void A_cancellation_after_the_wait_is_over_changes_nothing()
    {
        using var cts = new CancellationTokenSource();
        Task? wait = null;

        var run = LoopThread.Run(
            async () =>
            {
                wait = LoopThread.Delay(TimeSpan.FromMilliseconds(10), cts.Token);
                await wait.ConfigureAwait(true);
                cts.Cancel();

                // the loop goes on after it
                await LoopThread.Delay(TimeSpan.FromMilliseconds(10), CancellationToken.None).ConfigureAwait(true);
            },
            "test guide loop");

        run.Wait(Limit).Should().BeTrue();
        wait!.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Test]
    public void A_wait_still_pending_when_the_loop_ends_completes_at_its_time()
    {
        // The timer the wait is handed to can be over early by a kernel tick, which must not show. Many short waits:
        // the first ones run cold, and the time the runtime then takes to compile hides an early end.
        var delay = TimeSpan.FromMilliseconds(20);
        for (int i = 0; i < 25; i++)
        {
            HandedOverWait(delay).Should().BeGreaterThanOrEqualTo(delay, $"wait {i} is not over before its time");
        }
    }

    /// <summary>Starts a wait nobody awaits, so the loop ends with it open; returns how long it took to complete.</summary>
    private static TimeSpan HandedOverWait(TimeSpan delay)
    {
        Task? wait = null;
        long started = 0;
        long completed = 0;

        var run = LoopThread.Run(
            () =>
            {
                started = System.Diagnostics.Stopwatch.GetTimestamp();
                wait = LoopThread.Delay(delay, CancellationToken.None);

                // the time it completes, not the time this test notices
                _ = wait.ContinueWith(
                    _ => Volatile.Write(ref completed, System.Diagnostics.Stopwatch.GetTimestamp()),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                return Task.CompletedTask;
            },
            "test guide loop");

        run.Wait(Limit).Should().BeTrue();
        wait!.Wait(Limit).Should().BeTrue("a wait is not dropped with the thread");
        SpinWait.SpinUntil(() => Volatile.Read(ref completed) != 0, Limit).Should().BeTrue();
        return System.Diagnostics.Stopwatch.GetElapsedTime(started, Volatile.Read(ref completed));
    }

    [Test]
    public void A_wait_pending_at_the_end_can_still_be_cancelled()
    {
        using var cts = new CancellationTokenSource();
        Task? wait = null;

        var run = LoopThread.Run(
            () =>
            {
                wait = LoopThread.Delay(TimeSpan.FromHours(1), cts.Token);
                return Task.CompletedTask;
            },
            "test guide loop");
        run.Wait(Limit).Should().BeTrue();

        cts.Cancel();

        Action waiting = () => wait!.Wait(Limit);
        waiting.Should().Throw<AggregateException>().WithInnerException<TaskCanceledException>();
    }

    [Test]
    public async Task Off_a_loop_thread_the_wait_is_a_plain_delay()
    {
        await LoopThread.Delay(TimeSpan.FromMilliseconds(10), CancellationToken.None);

        using var cts = new CancellationTokenSource();
        var wait = LoopThread.Delay(TimeSpan.FromHours(1), cts.Token);
        cts.Cancel();

        Func<Task> cancelled = () => wait;
        await cancelled.Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public void A_wait_started_by_a_callback_after_the_end_still_completes()
    {
        LoopThread? context = null;
        Thread? loopThread = null;

        var run = LoopThread.Run(
            () =>
            {
                context = (LoopThread)SynchronizationContext.Current!;
                loopThread = Thread.CurrentThread;
                return Task.CompletedTask;
            },
            "test guide loop");
        run.Wait(Limit).Should().BeTrue();
        loopThread!.Join(Limit).Should().BeTrue();

        // late code of the loop, on the thread pool with the context of the thread that is gone: nobody would fire a
        // wait entered into that thread's list
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context!.Post(
            _ =>
            {
                SynchronizationContext.SetSynchronizationContext(context);
                try
                {
                    LoopThread.Delay(TimeSpan.FromMilliseconds(20), CancellationToken.None)
                        .ContinueWith(_ => done.TrySetResult(), TaskScheduler.Default);
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(null);
                }
            },
            null);

        done.Task.Wait(Limit).Should().BeTrue();
    }

    [Test]
    public void The_system_clock_waits_on_the_loop_thread()
    {
        // every other suite runs on the virtual clock, whose waits are complete at once; this is the clock of the app
        Thread? loopThread = null;
        Thread? completedOn = null;
        long before = 0;
        long after = 0;

        var run = LoopThread.Run(
            async () =>
            {
                loopThread = Thread.CurrentThread;
                var clock = SystemClock.Instance;
                before = clock.ElapsedMs;
                var wait = clock.Delay(TimeSpan.FromMilliseconds(40), CancellationToken.None);
                _ = wait.ContinueWith(
                    _ => completedOn = Thread.CurrentThread,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                await wait.ConfigureAwait(true);
                after = clock.ElapsedMs;
            },
            "test guide loop");

        run.Wait(Limit).Should().BeTrue();
        completedOn.Should().BeSameAs(loopThread);
        (after - before).Should().BeGreaterThanOrEqualTo(39, "the clock counts whole milliseconds");
    }

    [Test]
    public async Task The_guider_runs_its_loop_on_the_runner_and_keeps_subscribers_off_its_context()
    {
        var clock = new VirtualClock();
        var sim = new Simulator(SimulatorScenario.GoodMount, clock);
        var settings = new GuiderSettings { FocalLengthMm = SimulatorScenario.GoodMount.Camera.FocalLengthMm, ExposureMs = 2000 };
        var guider = new Guider(sim.Camera, sim.Mount, sim.Mount, clock, settings, ditherSeed: 5)
        {
            AutoStartLoop = false,
            LoopRunner = loop => LoopThread.Run(loop, "test guide loop"),
        };
        var gate = new object();
        var threads = new HashSet<string?>();
        int withLoopContext = 0;
        int steps = 0;
        int loopFaults = 0;
        guider.EventRaised += (_, e) =>
        {
            lock (gate)
            {
                threads.Add(Thread.CurrentThread.Name);
                if (SynchronizationContext.Current is LoopThread)
                {
                    withLoopContext++;
                }

                if (e is GuideStepEvent)
                {
                    steps++;
                }

                if (e is EngineFaultEvent { Source: "Guider.Loop" })
                {
                    loopFaults++;
                }
            }
        };

        _ = guider.StartGuidingAsync(Settle);
        var duration = TimeSpan.FromMinutes(6);
        guider.StartLooping(clock.CancelAt(clock.Elapsed + duration));
        await guider.WaitForLoopAsync().Within(duration);

        lock (gate)
        {
            steps.Should().BeGreaterThan(50, "the loop calibrated and guided on its own thread");
            threads.Should().Contain("test guide loop");
            withLoopContext.Should().Be(0, "subscribers do not get the loop thread's context");
            loopFaults.Should().Be(0, "the loop stayed on its thread");
        }
    }

    [Test]
    public async Task The_guider_stays_on_its_thread_when_every_wait_gives_the_thread_up()
    {
        // The virtual clock completes every wait at once, so with it alone no await on the loop path ever suspends and
        // an await that dropped the context would go unnoticed. Here every wait also gives the thread up once.
        var time = new VirtualClock();
        var clock = new YieldingClock(time);
        var sim = new Simulator(SimulatorScenario.GoodMount, clock);
        var settings = new GuiderSettings { FocalLengthMm = SimulatorScenario.GoodMount.Camera.FocalLengthMm, ExposureMs = 2000 };
        var guider = new Guider(sim.Camera, sim.Mount, sim.Mount, clock, settings, ditherSeed: 5)
        {
            AutoStartLoop = false,
            LoopRunner = loop => LoopThread.Run(loop, "test guide loop"),
        };
        var gate = new object();
        int steps = 0;
        int stepsOffTheThread = 0;
        int loopFaults = 0;
        guider.EventRaised += (_, e) =>
        {
            lock (gate)
            {
                if (e is GuideStepEvent)
                {
                    steps++;
                    if (Thread.CurrentThread.Name != "test guide loop")
                    {
                        stepsOffTheThread++;
                    }
                }

                if (e is EngineFaultEvent { Source: "Guider.Loop" })
                {
                    loopFaults++;
                }
            }
        };

        _ = guider.StartGuidingAsync(Settle);
        var duration = TimeSpan.FromMinutes(6);
        guider.StartLooping(time.CancelAt(time.Elapsed + duration));
        await guider.WaitForLoopAsync().Within(duration);

        lock (gate)
        {
            clock.Yields.Should().BeGreaterThan(100, "the waits really suspended");
            steps.Should().BeGreaterThan(50, "the loop calibrated and guided");
            stepsOffTheThread.Should().Be(0, "every guide step came from the loop's thread");
            loopFaults.Should().Be(0, "the loop never noticed it had left its thread");
        }
    }

    /// <summary>Virtual time whose waits suspend: each one comes back through the context of the caller.</summary>
    private sealed class YieldingClock(VirtualClock time) : IClock
    {
        private int yields;

        public int Yields => Volatile.Read(ref yields);

        public DateTimeOffset UtcNow => time.UtcNow;

        public long ElapsedMs => time.ElapsedMs;

        public async Task Delay(TimeSpan delay, CancellationToken ct)
        {
            await time.Delay(delay, ct).ConfigureAwait(true);
            Interlocked.Increment(ref yields);
            await Task.Yield();
        }
    }
}
