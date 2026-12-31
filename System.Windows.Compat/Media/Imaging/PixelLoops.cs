#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace System.Windows.Media.Imaging {

    /// <summary>
    /// Where the parallel loops over pixels run: on the calling thread and on helper threads that all loops share. One
    /// loop uses one thread fewer than there are cores; each further loop at the same time adds its calling thread.
    /// </summary>
    /// <remarks>
    /// The internal guider works next to the image processing. A guide frame needs a core, and most cameras need a thread
    /// pool thread to hand it over. A loop on the thread pool takes both, and the frame waits until the loop ends.
    /// </remarks>
    internal static class PixelLoops {
        private static readonly HelperThreads Helpers = new(Math.Max(1, Environment.ProcessorCount - 1));

        /// <summary>
        /// The options for a loop that starts here. A caller with a scheduler of its own keeps its loops there, for
        /// example the autofocus analysis of HocusFocus, which has its own threads and leaves a core free as well.
        /// </summary>
        public static ParallelOptions Options => new() {
            TaskScheduler = TaskScheduler.Current == TaskScheduler.Default ? Helpers : TaskScheduler.Current
        };

        private sealed class HelperThreads : TaskScheduler {
            private readonly BlockingCollection<Task> tasks = new();

            /// <param name="threadsPerLoop">The most threads one loop uses, the calling thread included.</param>
            public HelperThreads(int threadsPerLoop) {
                MaximumConcurrencyLevel = threadsPerLoop;

                // One helper even if a loop needs none: a task that can't run on the calling thread, for example because
                // the stack is nearly full, would otherwise wait forever
                for (int i = 0; i < Math.Max(1, threadsPerLoop - 1); i++) {
                    new Thread(Run) { IsBackground = true, Name = "Pixel loop" }.Start();
                }
            }

            public override int MaximumConcurrencyLevel { get; }

            protected override void QueueTask(Task task) {
                tasks.Add(task);
            }

            /// <summary>
            /// The caller of a loop runs the loop's first task, and at the end those that no helper has started, so it
            /// never waits for busy helpers. A helper that finds such a task in the queue later skips it.
            /// </summary>
            protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) {
                return TryExecuteTask(task);
            }

            protected override IEnumerable<Task> GetScheduledTasks() {
                return tasks.ToArray();
            }

            private void Run() {
                foreach (var task in tasks.GetConsumingEnumerable()) {
                    TryExecuteTask(task);
                }
            }
        }
    }
}
