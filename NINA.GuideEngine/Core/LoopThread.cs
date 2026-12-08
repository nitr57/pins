// SPDX-License-Identifier: MPL-2.0

using System.Diagnostics;

namespace NINA.GuideEngine.Core;

/// <summary>
/// Runs one asynchronous loop on a thread of its own: a background thread with a single-threaded
/// <see cref="SynchronizationContext"/>. Awaits that keep the context continue on this thread instead of the thread
/// pool, so the loop does not wait behind whatever else the process queues there.
/// <para>
/// The thread lives for one run and ends when the loop's task completes. A callback posted after that runs on the
/// thread pool: it is never dropped and <see cref="Post"/> never throws. A callback that throws is reported and does
/// not end the thread.
/// </para>
/// <para>
/// <see cref="Delay"/> is the timed wait of the loop: the thread itself fires it, so the end of a guide pulse or of
/// an exposure does not wait for a thread pool timer callback either.
/// </para>
/// </summary>
public sealed class LoopThread : SynchronizationContext
{
    // The longest wait Task.Delay takes.
    private const double MaxDelayMs = uint.MaxValue - 1;

    private readonly object queueLock = new();
    private readonly Queue<(SendOrPostCallback Callback, object? State)> queue = new();
    private readonly Action<Exception>? onCallbackError;
    private readonly Thread thread;
    private bool ended;

    // the timed waits of this run, earliest first; only the loop thread reads or changes the list
    private readonly List<TimedWait> waits = [];

    private LoopThread(string name, Action<Exception>? onCallbackError)
    {
        this.onCallbackError = onCallbackError;
        thread = new Thread(Pump)
        {
            IsBackground = true,
            Name = name,
        };
    }

    /// <summary>True on the thread of this run.</summary>
    public bool IsCurrentThread => Thread.CurrentThread == thread;

    /// <summary>
    /// A wait of <paramref name="delay"/>. Called on a loop thread, the wait is timed and completed by that thread: an
    /// await that keeps the context goes on there without the thread pool. Called anywhere else, or after the loop
    /// ended, it is <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.
    /// <para>
    /// A cancelled wait completes as cancelled, on the loop thread as well. A wait still pending when the loop ends is
    /// not dropped: it goes on through <see cref="Task.Delay(TimeSpan, CancellationToken)"/> for the time that is left.
    /// </para>
    /// </summary>
    /// <param name="delay">Zero completes at once; <see cref="Timeout.InfiniteTimeSpan"/> waits for the cancellation.</param>
    public static Task Delay(TimeSpan delay, CancellationToken ct)
    {
        if (Current is not LoopThread loop || !loop.IsCurrentThread || loop.ended)
        {
            return Task.Delay(delay, ct);
        }

        // the limits of Task.Delay, so a caller sees the same on and off the loop thread
        if ((delay < TimeSpan.Zero && delay != Timeout.InfiniteTimeSpan) || delay.TotalMilliseconds > MaxDelayMs)
        {
            throw new ArgumentOutOfRangeException(nameof(delay));
        }

        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        if (delay == TimeSpan.Zero)
        {
            return Task.CompletedTask;
        }

        return loop.AddWait(delay, ct);
    }

    /// <summary>
    /// Starts a thread and runs <paramref name="loop"/> on it. The returned task completes as the loop's task does
    /// (result, fault or cancellation). Never runs <paramref name="loop"/> on the caller's thread.
    /// </summary>
    /// <param name="loop">The loop; its awaits have to keep the context to stay on the thread.</param>
    /// <param name="name">Thread name, as it shows in <c>top -H</c> and in <c>/proc</c>.</param>
    /// <param name="onCallbackError">Told about an exception a posted callback threw; may be null.</param>
    public static Task Run(Func<Task> loop, string name, Action<Exception>? onCallbackError = null)
    {
        ArgumentNullException.ThrowIfNull(loop);

        var context = new LoopThread(name, onCallbackError);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Post(_ => context.Start(loop, done), null);
        context.thread.Start();
        return done.Task;
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);

        // the flag and the enqueue under one lock: a callback is either run by the pump or handed to the pool
        lock (queueLock)
        {
            if (!ended)
            {
                queue.Enqueue((d, state));
                Monitor.Pulse(queueLock);
                return;
            }
        }

        ThreadPool.UnsafeQueueUserWorkItem(static s => s.d(s.state), (d, state), preferLocal: false);
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);

        // on the thread itself, or after its end, there is nothing to wait for
        if (IsCurrentThread || IsEnded())
        {
            d(state);
            return;
        }

        using var ran = new ManualResetEventSlim();
        Exception? error = null;
        Post(
            _ =>
            {
                try
                {
                    d(state);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    ran.Set();
                }
            },
            null);
        ran.Wait();
        if (error is not null)
        {
            throw new InvalidOperationException("The callback sent to the loop thread failed.", error);
        }
    }

    public override SynchronizationContext CreateCopy() => this;

    private bool IsEnded()
    {
        lock (queueLock)
        {
            return ended;
        }
    }

    private void Start(Func<Task> loop, TaskCompletionSource done)
    {
        Task task;
        try
        {
            task = loop();
        }
        catch (Exception ex)
        {
            task = Task.FromException(ex);
        }

        // the last callback of the run: it ends the pump, whichever thread the loop's task completes on
        task.ContinueWith(
            static (t, s) =>
            {
                var (context, tcs) = ((LoopThread, TaskCompletionSource))s!;
                context.Post(_ => context.End(t, tcs), null);
            },
            (this, done),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void End(Task loopTask, TaskCompletionSource done)
    {
        (SendOrPostCallback Callback, object? State)[] rest;
        lock (queueLock)
        {
            ended = true;
            rest = queue.ToArray();
            queue.Clear();
        }

        // what was queued behind the end goes on on the thread pool
        foreach (var (callback, state) in rest)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static s => s.callback(s.state), (callback, state), preferLocal: false);
        }

        // and so do the waits nobody fires any more
        var pending = waits.ToArray();
        waits.Clear();
        var now = Stopwatch.GetTimestamp();
        foreach (var wait in pending)
        {
            HandOver(wait, now);
        }

        if (loopTask.IsFaulted)
        {
            done.TrySetException(loopTask.Exception!.InnerExceptions);
        }
        else if (loopTask.IsCanceled)
        {
            done.TrySetCanceled();
        }
        else
        {
            done.TrySetResult();
        }
    }

    private void Pump()
    {
        SetSynchronizationContext(this);
        while (true)
        {
            (SendOrPostCallback? Callback, object? State) item = default;
            lock (queueLock)
            {
                while (queue.Count == 0)
                {
                    if (ended)
                    {
                        return;
                    }

                    var timeout = MillisecondsToNextWait();
                    if (timeout == 0)
                    {
                        break;
                    }

                    Monitor.Wait(queueLock, timeout);
                }

                if (queue.Count > 0)
                {
                    item = queue.Dequeue();
                }
            }

            // never under the lock: a callback or a continuation may post, cancel or take the caller's locks
            try
            {
                item.Callback?.Invoke(item.State);

                // after every callback, so a busy queue does not hold the waits back
                CompleteDueWaits();
            }
            catch (Exception ex)
            {
                try
                {
                    onCallbackError?.Invoke(ex);
                }
                catch
                {
                    // the report itself must not end the thread
                }
            }
        }
    }

    private Task AddWait(TimeSpan delay, CancellationToken ct)
    {
        var due = delay == Timeout.InfiniteTimeSpan
            ? long.MaxValue
            : Stopwatch.GetTimestamp() + (long)(delay.TotalSeconds * Stopwatch.Frequency);
        var wait = new TimedWait(this, due, ct);

        // earliest first, and behind the waits due at the same time
        var index = waits.Count;
        while (index > 0 && waits[index - 1].Due > due)
        {
            index--;
        }

        waits.Insert(index, wait);

        if (ct.CanBeCanceled)
        {
            // the cancellation comes on any thread: it only posts, and the loop thread (after its end the thread pool)
            // completes the wait
            wait.Registration = ct.UnsafeRegister(
                static state =>
                {
                    var cancelled = (TimedWait)state!;
                    cancelled.Owner.Post(static s => ((TimedWait)s!).Cancel(), cancelled);
                },
                wait);
        }

        return wait.Done.Task;
    }

    // Timeout for the pump's wait: 0 when a wait is due, -1 (no timeout) when there is none to wait for.
    private int MillisecondsToNextWait()
    {
        if (waits.Count == 0 || waits[0].Due == long.MaxValue)
        {
            return Timeout.Infinite;
        }

        var ticks = waits[0].Due - Stopwatch.GetTimestamp();
        if (ticks <= 0)
        {
            return 0;
        }

        // rounded up: Monitor.Wait takes whole milliseconds, and waking before the time is due only loops
        var ms = Math.Ceiling(ticks * 1000.0 / Stopwatch.Frequency);
        return ms >= int.MaxValue ? int.MaxValue : (int)ms;
    }

    private void CompleteDueWaits()
    {
        while (waits.Count > 0 && waits[0].Due != long.MaxValue && waits[0].Due <= Stopwatch.GetTimestamp())
        {
            // out of the list first: the continuation runs right here and may add the next wait
            var wait = waits[0];
            waits.RemoveAt(0);
            wait.Registration.Dispose();
            wait.Done.TrySetResult();
        }
    }

    private static void HandOver(TimedWait wait, long now)
    {
        wait.Registration.Dispose();

        TimeSpan remaining;
        if (wait.Due == long.MaxValue)
        {
            remaining = Timeout.InfiniteTimeSpan;
        }
        else if (wait.Due <= now)
        {
            remaining = TimeSpan.Zero;
        }
        else
        {
            // Task.Delay cuts its time to whole milliseconds
            remaining = TimeSpan.FromMilliseconds(Math.Ceiling(Stopwatch.GetElapsedTime(now, wait.Due).TotalMilliseconds));
        }

        // on the thread pool even when it is due: its continuation must not run on the thread that is ending
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(remaining, wait.Token).ConfigureAwait(false);

                // The timer behind Task.Delay counts on a coarse clock (one kernel tick: 1 ms here, 4 ms on a Raspberry
                // Pi) and can be over that much early. A wait never ends before its time.
                while (wait.Due != long.MaxValue && Stopwatch.GetTimestamp() < wait.Due)
                {
                    await Task.Delay(1, wait.Token).ConfigureAwait(false);
                }

                wait.Done.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                wait.Done.TrySetCanceled(wait.Token);
            }
        });
    }

    /// <summary>One pending <see cref="Delay"/>.</summary>
    private sealed class TimedWait(LoopThread owner, long due, CancellationToken token)
    {
        public LoopThread Owner { get; } = owner;

        /// <summary><see cref="Stopwatch"/> timestamp; <see cref="long.MaxValue"/> waits for the cancellation only.</summary>
        public long Due { get; } = due;

        public CancellationToken Token { get; } = token;

        // continuations run where the wait completes: on the loop thread
        public TaskCompletionSource Done { get; } = new();

        public CancellationTokenRegistration Registration { get; set; }

        public void Cancel()
        {
            // on the thread pool the loop has ended and handed its waits over
            if (Owner.IsCurrentThread)
            {
                Owner.waits.Remove(this);
            }

            Done.TrySetCanceled(Token);
        }
    }
}
