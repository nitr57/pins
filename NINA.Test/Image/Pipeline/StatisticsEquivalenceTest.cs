#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Enum;
using NINA.Image.ImageData;
using NINA.Image.Pipeline;
using NINA.Performance;
using NINA.Performance.Image;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// <c>IImageData.Statistics</c> and <c>ImageStatistics.Create</c>: every property, including the histogram.
    /// </summary>
    [TestFixture]
    [Parallelizable(ParallelScope.All)]
    public class StatisticsEquivalenceTest {

        /// <summary>
        /// A test frame, generated on first use rather than at test discovery.
        /// </summary>
        public sealed record Frame(string Name, Func<ushort[]> Generate, int Width, int Height, int BitDepth) {
            private readonly Lazy<ushort[]> pixels = new(Generate);

            public ushort[] Pixels => pixels.Value;

            /// <summary>
            /// Set when the frame hits an upstream bug that the pins pipeline fixes (see <see cref="KnownUpstreamBugs"/>).
            /// </summary>
            public string? FixedUpstreamBug { get; init; }

            public override string ToString() => Name;
        }

        private static IEnumerable<TestCaseData> Frames() {
            foreach (var bitDepth in new[] { 8, 12, 14, 16 }) {
                yield return Case(new Frame($"star field {bitDepth} bit", () => SyntheticFrames.Mono(640, 480, bitDepth, seed: bitDepth), 640, 480, bitDepth));
            }

            yield return Case(new Frame("bright star field 16 bit", () => SyntheticFrames.Mono(320, 240, 16, seed: 4, background: 0.7), 320, 240, 16));
            yield return Case(new Frame("Bayer mosaic 16 bit", () => SyntheticFrames.Bayer(321, 241, SensorType.RGGB, 16, seed: 6), 321, 241, 16));
            yield return Case(new Frame("star field 2 MP 16 bit", () => SyntheticFrames.Mono(1920, 1080, 16, seed: 7), 1920, 1080, 16));
            yield return Case(new Frame("all zero", () => SyntheticFrames.Constant(64, 48, 0), 64, 48, 16));
            yield return Case(new Frame("all 65535", () => SyntheticFrames.Constant(64, 48, ushort.MaxValue), 64, 48, 16) { FixedUpstreamBug = KnownUpstreamBugs.MedianNever65535 });
            yield return Case(new Frame("all 4095 at 12 bit", () => SyntheticFrames.Constant(64, 48, 4095), 64, 48, 12));
            yield return Case(new Frame("single pixel", () => new ushort[] { 1234 }, 1, 1, 16));
            yield return Case(new Frame("single pixel 0", () => new ushort[] { 0 }, 1, 1, 16));
            yield return Case(new Frame("single pixel 65535", () => new ushort[] { ushort.MaxValue }, 1, 1, 16) { FixedUpstreamBug = KnownUpstreamBugs.MedianNever65535 });
            yield return Case(new Frame("two pixels", () => new ushort[] { 100, 300 }, 2, 1, 16));
            yield return Case(new Frame("0 and 65535, equal counts", () => Alternate(64, 48, majority65535: null), 64, 48, 16));
            yield return Case(new Frame("0 and 65535, mostly 0", () => Alternate(65, 47, majority65535: false), 65, 47, 16));
            yield return Case(new Frame("0 and 65535, mostly 65535", () => Alternate(65, 47, majority65535: true), 65, 47, 16) { FixedUpstreamBug = KnownUpstreamBugs.MedianNever65535 });
            // The median is 60000, and the search for the deviation has to reach 65535 itself
            yield return Case(new Frame("deviation decided by 65535", () => [.. Enumerable.Repeat((ushort)0, 450), .. Enumerable.Repeat((ushort)60000, 100), .. Enumerable.Repeat(ushort.MaxValue, 450)], 40, 25, 16));
            yield return Case(new Frame("values above the 12 bit depth", () => SyntheticFrames.Ramp(200, 150, ushort.MaxValue), 200, 150, 12));
            yield return Case(new Frame("ramp over the full range", () => SyntheticFrames.Ramp(256, 256, ushort.MaxValue), 256, 256, 16));
        }

        private static TestCaseData Case(Frame frame) {
            return new TestCaseData(frame).SetArgDisplayNames(frame.Name);
        }

        [TestCaseSource(nameof(Frames))]
        public async Task ImageDataStatistics_AreIdentical(Frame frame) {
            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment();
                var imageData = environment.CreateImageData(frame.Pixels, frame.Width, frame.Height, frame.BitDepth, isBayered: false);

                return StatisticsSnapshot.Of(await imageData.Statistics.Task);
            }, PipelineStage.Statistics);

            AssertIdentical(upstream, pins, frame);
        }

        /// <summary>
        /// <c>ImageStatistics.Create(ImageProperties, ushort[])</c> has no hook. The pins code calls
        /// <see cref="FastImageStatistics.Create(ImageProperties, ushort[])"/> in its place, for example for the unlinked
        /// stretch of a debayered image.
        /// </summary>
        [TestCaseSource(nameof(Frames))]
        public void ImageStatisticsCreate_IsIdentical(Frame frame) {
            var (upstream, pins) = Equivalence.RunBoth(() => {
                var properties = new ImageProperties(frame.Width, frame.Height, frame.BitDepth, isBayered: false, gain: 0, offset: 0);
                var pixels = (ushort[])frame.Pixels.Clone();
                var statistics = ImagePipeline.Optimized
                    ? FastImageStatistics.Create(properties, pixels)
                    : ImageStatistics.Create(properties, pixels);

                return StatisticsSnapshot.Of(statistics);
            }, PipelineStage.Statistics);

            AssertIdentical(upstream, pins, frame);
        }

        /// <summary>
        /// 32-bit image data is measured through its clamped 16-bit view.
        /// </summary>
        [Test]
        public async Task ImageDataStatistics_Of32BitData_AreIdentical() {
            var random = new Random(9);
            var pixels = Enumerable.Range(0, 300 * 200).Select(_ => random.Next(-1000, 80000)).ToArray();

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment();
                var exposure = environment.ExposureDataFactory.CreateImageArrayExposureDataInt((int[])pixels.Clone(), 300, 200, 16, false, TestMetaData.Create());
                var imageData = await exposure.ToImageData();

                return StatisticsSnapshot.Of(await imageData.Statistics.Task);
            }, PipelineStage.Statistics);

            StatisticsSnapshot.AssertEqual(upstream, pins, "32-bit data");
        }

        /// <summary>
        /// Requires identical statistics, except for the corrections listed in <see cref="KnownUpstreamBugs"/>.
        /// </summary>
        private static void AssertIdentical(StatisticsSnapshot upstream, StatisticsSnapshot pins, Frame frame) {
            if (frame.FixedUpstreamBug == KnownUpstreamBugs.MedianNever65535) {
                // Every frame here has its median at 65535 and more than half of its pixels there
                Assert.That((pins.Median, pins.MedianAbsoluteDeviation), Is.EqualTo((65535d, 0d)), $"{frame.Name}: corrected median and MAD");
                Assert.That(upstream.Median, Is.EqualTo(0d), $"{frame.Name}: {KnownUpstreamBugs.MedianNever65535}; if upstream fixed it, drop the pins fix");

                upstream = upstream with { Median = pins.Median, MedianAbsoluteDeviation = pins.MedianAbsoluteDeviation };
            }

            StatisticsSnapshot.AssertEqual(upstream, pins, frame.Name);
            Assert.That(upstream.HistogramY.Sum(), Is.EqualTo(frame.Pixels.Length), "the reference histogram counts every pixel");
        }

        private static ushort[] Alternate(int width, int height, bool? majority65535) {
            var pixels = new ushort[width * height];
            for (var i = 0; i < pixels.Length; i++) {
                pixels[i] = i % 2 == 0 ? (ushort)0 : ushort.MaxValue;
            }

            // An odd pixel count already gives one value the majority; the flag picks which.
            if (majority65535 == true && pixels.Length % 2 == 1) {
                pixels[0] = ushort.MaxValue;
                pixels[1] = 0;
                pixels[2] = ushort.MaxValue;
            }

            return pixels;
        }
    }
}
