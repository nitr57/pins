#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NUnit.Framework;
using System.Collections.Concurrent;
using System.Windows.Media.Imaging;

namespace NINA.Test.SystemWindowsCompat {

    /// <summary>
    /// The pixel loops leave the thread pool and one core to the rest of pins, above all to the internal guider.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class PixelLoopsTest {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

        private static readonly int MostThreads = Math.Max(1, Environment.ProcessorCount - 1);

        [Test]
        public async Task ALoop_LeavesOneCoreAndTheOtherThreadsOfThePoolFree() {
            var threads = new ConcurrentDictionary<Thread, bool>();

            var caller = await Task.Run(() => {
                Parallel.For(0, 50 * Environment.ProcessorCount, PixelLoops.Options, _ => {
                    threads.TryAdd(Thread.CurrentThread, Thread.CurrentThread.IsThreadPoolThread);
                    Thread.Sleep(1);
                });

                return Thread.CurrentThread;
            });

            Assert.That(threads.Keys, Does.Contain(caller), "the caller works as well");
            Assert.That(threads.Where(thread => thread.Value).Select(thread => thread.Key), Is.EqualTo(new[] { caller }), "threads of the pool");
            Assert.That(threads, Has.Count.InRange(Math.Min(2, MostThreads), MostThreads));
        }

        [Test]
        public void ALoop_DoesNotWaitForHelpersThatWorkOnAnother() {
            using var allBusy = new CountdownEvent(MostThreads);
            using var release = new ManualResetEventSlim();
            var first = OnAThreadOfItsOwn(() => Parallel.For(0, MostThreads, PixelLoops.Options, _ => {
                allBusy.Signal();
                release.Wait();
            }));

            try {
                Assert.That(allBusy.Wait(Limit), Is.True, "the first loop uses every thread");

                var second = OnAThreadOfItsOwn(() => Parallel.For(0, 1000, PixelLoops.Options, _ => { }));

                Assert.That(second.Wait(Limit), Is.True, "the second loop waited for the first");
            } finally {
                release.Set();
                first.Wait(Limit);
            }

            static Task OnAThreadOfItsOwn(Action action) {
                return Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
        }

        /// <summary>
        /// The caller can't run a task itself when its stack is nearly full. One helper must be there for it, also on one or
        /// two cores, where a loop needs none.
        /// </summary>
        [Test]
        public void ATaskThatWaitsForAHelper_Runs() {
            var task = Task.Factory.StartNew(() => { }, CancellationToken.None, TaskCreationOptions.None, PixelLoops.Options.TaskScheduler!);

            // Task.Wait would run the task on this thread
            Assert.That(SpinWait.SpinUntil(() => task.IsCompleted, Limit), Is.True);
        }

        /// <summary>
        /// The autofocus analysis of HocusFocus has a scheduler of its own, which limits its threads and leaves a core free
        /// as well.
        /// </summary>
        [Test]
        public void ALoop_OfACallerWithItsOwnScheduler_StaysThere() {
            var own = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 2).ConcurrentScheduler;
            var used = new ConcurrentBag<TaskScheduler>();

            var loop = Task.Factory.StartNew(
                () => Parallel.For(0, 1000, PixelLoops.Options, _ => used.Add(TaskScheduler.Current)),
                CancellationToken.None,
                TaskCreationOptions.None,
                own);

            Assert.That(loop.Wait(Limit), Is.True);
            Assert.That(used.Distinct(), Is.EqualTo(new[] { own }));
        }
    }
}
