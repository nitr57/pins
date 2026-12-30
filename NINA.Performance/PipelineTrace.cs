#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace NINA.Performance {

    /// <summary>
    /// A pins stage that replaces upstream code. Each one is recorded when it has produced its result.
    /// </summary>
    internal enum PipelineStage {
        Flip,
        Statistics,
        Render,
        Debayer,
        Luminance,
        Stretch,
        StarDetection,
        FitsWrite
    }

    /// <summary>
    /// Records which pins stages ran, so tests and the autofocus replay can tell the pins code from a silent
    /// fallback to upstream.
    /// </summary>
    /// <remarks>
    /// Recording follows the async flow like <see cref="NINA.Image.Pipeline.ImagePipeline.Use"/>, including tasks
    /// started inside it. A nested recording also reports to the recordings around it. Without a recording a stage
    /// costs one <see cref="AsyncLocal{T}"/> read.
    /// </remarks>
    internal static class PipelineTrace {
        private static readonly AsyncLocal<Recording> current = new();

        public static Recording Record() {
            var recording = new Recording(current.Value);
            current.Value = recording;

            return recording;
        }

        public static void Ran(PipelineStage stage) {
            for (var recording = current.Value; recording != null; recording = recording.Outer) {
                recording.Add(stage);
            }
        }

        public sealed class Recording : IDisposable {
            private readonly ConcurrentQueue<PipelineStage> stages = new();

            internal Recording(Recording outer) {
                Outer = outer;
            }

            internal Recording Outer { get; }

            public IReadOnlyCollection<PipelineStage> Stages => stages.ToArray();

            public bool Saw(PipelineStage stage) {
                return stages.Contains(stage);
            }

            internal void Add(PipelineStage stage) {
                stages.Enqueue(stage);
            }

            public void Dispose() {
                current.Value = Outer;
            }
        }
    }
}
