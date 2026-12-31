#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Image.Pipeline;
using NINA.Performance;
using System.Text;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// Runs one scenario under the upstream code paths and under the pins pipeline and compares the results.
    /// </summary>
    /// <remarks>
    /// A scenario must build everything it uses (factories, image data, rendered images) inside the call and
    /// return a plain snapshot. Results are cached per instance and the pipeline choice is read when the work
    /// runs, so anything created outside the scope, or evaluated after it ends, would not test the setting.
    /// <para>
    /// Every run asserts that the upstream side ran no pins stage. Pass the stages the scenario reaches as
    /// <c>pinsStages</c>: the pins side must then have run each of them, so a silent fallback to the upstream code
    /// fails the test instead of comparing upstream with upstream.
    /// </para>
    /// </remarks>
    internal static class Equivalence {

        public static async Task<(T Upstream, T Pins)> RunBothAsync<T>(Func<Task<T>> scenario, params PipelineStage[] pinsStages) {
            var upstream = await RunAsync(optimized: false, scenario);
            var pins = await RunAsync(optimized: true, scenario, pinsStages);

            return (upstream, pins);
        }

        public static (T Upstream, T Pins) RunBoth<T>(Func<T> scenario, params PipelineStage[] pinsStages) {
            T upstream;
            using (ImagePipeline.Use(false))
            using (var recording = PipelineTrace.Record()) {
                upstream = scenario();
                AssertStages(recording, optimized: false, pinsStages);
            }

            T pins;
            using (ImagePipeline.Use(true))
            using (var recording = PipelineTrace.Record()) {
                pins = scenario();
                AssertStages(recording, optimized: true, pinsStages);
            }

            return (upstream, pins);
        }

        public static async Task<T> RunAsync<T>(bool optimized, Func<Task<T>> scenario, params PipelineStage[] pinsStages) {
            using (ImagePipeline.Use(optimized))
            using (var recording = PipelineTrace.Record()) {
                var result = await scenario();

                AssertStages(recording, optimized, pinsStages);

                return result;
            }
        }

        private static void AssertStages(PipelineTrace.Recording recording, bool optimized, PipelineStage[] pinsStages) {
            if (!optimized) {
                Assert.That(recording.Stages, Is.Empty, "pins stages ran although the upstream code was selected");
                return;
            }

            foreach (var stage in pinsStages) {
                Assert.That(recording.Saw(stage), Is.True, $"the pins {stage} stage did not run, so this compared upstream with upstream");
            }
        }

        /// <summary>
        /// For cases where the upstream code is expected to fail: both settings must then fail with the same
        /// exception type and message. Use it only where the failure is the behaviour under test, so a broken
        /// environment (e.g. a missing native library) cannot pass as equivalent. It names no pins stage: the failure
        /// comes from the upstream code that the pins stages fall back to.
        /// </summary>
        public static async Task<(Outcome<T> Upstream, Outcome<T> Pins)> RunBothCapturingAsync<T>(Func<Task<T>> scenario) {
            var upstream = await Outcome<T>.CaptureAsync(() => RunAsync(optimized: false, scenario));
            var pins = await Outcome<T>.CaptureAsync(() => RunAsync(optimized: true, scenario));

            return (upstream, pins);
        }

        public static void AssertSameFailure<T>(Outcome<T> upstream, Outcome<T> pins, string what) {
            Assert.That(upstream.Error, Is.Not.Null, $"{what}: the upstream code was expected to fail");
            Assert.That(pins.Error, Is.Not.Null, $"{what}: upstream failed with {upstream.Error}, the pins pipeline succeeded");
            Assert.That(pins.Error!.GetType(), Is.EqualTo(upstream.Error!.GetType()), $"{what}: different exception types");
            Assert.That(pins.Error.Message, Is.EqualTo(upstream.Error.Message), $"{what}: different exception messages");
        }

        /// <summary>
        /// Asserts element-wise equality and reports how many elements differ and where the first one is.
        /// </summary>
        /// <param name="width">When greater than zero, the first difference is also reported as x/y.</param>
        public static void AssertSequenceEqual<T>(T[]? upstream, T[]? pins, string what, int width = 0) where T : IEquatable<T> {
            if (upstream is null || pins is null) {
                Assert.That(pins is null, Is.EqualTo(upstream is null), $"{what}: upstream is {Describe(upstream)}, pins is {Describe(pins)}");
                return;
            }

            var message = DescribeDifferences<T>(upstream, pins, what, width);
            if (message != null) {
                Assert.Fail(message);
            }
        }

        /// <summary>
        /// Returns null when both sequences are equal, otherwise a diagnostic message.
        /// </summary>
        public static string? DescribeDifferences<T>(ReadOnlySpan<T> upstream, ReadOnlySpan<T> pins, string what, int width = 0) where T : IEquatable<T> {
            if (upstream.Length == pins.Length && upstream.SequenceEqual(pins)) {
                return null;
            }

            var common = Math.Min(upstream.Length, pins.Length);
            var differences = 0;
            var first = -1;
            for (var i = 0; i < common; i++) {
                if (!upstream[i].Equals(pins[i])) {
                    differences++;

                    if (first < 0) {
                        first = i;
                    }
                }
            }

            var message = new StringBuilder();
            message.Append($"{what}: ");

            if (upstream.Length != pins.Length) {
                message.Append($"length differs (upstream {upstream.Length}, pins {pins.Length}); ");
            }

            message.Append($"{differences} of {common} compared elements differ");

            if (first >= 0) {
                message.Append($"; first at index {first}");

                if (width > 0) {
                    message.Append($" (x={first % width}, y={first / width})");
                }

                message.Append($": upstream {upstream[first]}, pins {pins[first]}");
            }

            return message.ToString();
        }

        private static string Describe<T>(T[]? array) {
            return array is null ? "null" : $"an array of {array.Length}";
        }
    }

    /// <summary>
    /// The result of a scenario or the exception it threw.
    /// </summary>
    internal sealed record Outcome<T>(T? Value, Exception? Error) {

        public static async Task<Outcome<T>> CaptureAsync(Func<Task<T>> run) {
            try {
                return new Outcome<T>(await run(), null);
            } catch (Exception ex) {
                return new Outcome<T>(default, ex);
            }
        }
    }
}
