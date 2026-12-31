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
using NINA.Image.ImageAnalysis;
using NINA.Image.Pipeline;
using NINA.Performance;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// The equivalence tests pass trivially while both settings run the same code. These tests show that the
    /// harness runs each side under its own setting and that every snapshot notices a difference.
    /// </summary>
    [TestFixture]
    [Parallelizable(ParallelScope.All)]
    public class EquivalenceHarnessTest {

        [Test]
        public void DescribeDifferences_ReportsCountFirstPositionAndValues() {
            ushort[] upstream = [1, 2, 3, 4, 5, 6];
            ushort[] pins = [1, 2, 9, 4, 8, 6];

            var message = Equivalence.DescribeDifferences<ushort>(upstream, pins, "pixels", width: 2);

            Assert.That(message, Is.EqualTo("pixels: 2 of 6 compared elements differ; first at index 2 (x=0, y=1): upstream 3, pins 9"));
        }

        [Test]
        public void DescribeDifferences_ReportsALengthMismatch() {
            var message = Equivalence.DescribeDifferences<byte>(new byte[] { 1, 2, 3 }, new byte[] { 1, 2 }, "bytes");

            Assert.That(message, Is.EqualTo("bytes: length differs (upstream 3, pins 2); 0 of 2 compared elements differ"));
        }

        [Test]
        public void DescribeDifferences_IsNullForEqualSequences() {
            Assert.That(Equivalence.DescribeDifferences<double>(new[] { 1d, double.NaN }, new[] { 1d, double.NaN }, "values"), Is.Null);
        }

        [Test]
        public async Task RunBothAsync_RunsEachSideUnderItsOwnSetting_IncludingWorkItStarts() {
            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var direct = ImagePipeline.Optimized;
                var inTask = await Task.Run(() => ImagePipeline.Optimized);
                await Task.Yield();
                var afterAwait = ImagePipeline.Optimized;

                return (direct, inTask, afterAwait);
            });

            Assert.That(upstream, Is.EqualTo((false, false, false)), "upstream");
            Assert.That(pins, Is.EqualTo((true, true, true)), "pins");
        }

        [Test]
        public void WithoutAScope_ThePinsPipelineRuns_UnlessTheVariableSelectsTheUpstreamCode() {
            var legacy = Environment.GetEnvironmentVariable("PINS_LEGACY_IMAGE_PIPELINE") == "1";

            Assert.That(ImagePipeline.Optimized, Is.EqualTo(!legacy));
        }

        [Test]
        public void RunBoth_RunsEachSideUnderItsOwnSetting() {
            var (upstream, pins) = Equivalence.RunBoth(() => ImagePipeline.Optimized);

            Assert.That(upstream, Is.False);
            Assert.That(pins, Is.True);
        }

        [Test]
        public void StarDetectionComparison_ReportsShiftedAndMissingStars() {
            var upstream = Snapshot(Stars(10, shift: 0f));
            var shifted = Snapshot(Stars(10, shift: 0.5f));
            var oneMissing = Snapshot(Stars(10, shift: 0f).Skip(1).ToList());
            var countTolerant = StarDetectionTolerance.Exact with { StarCount = 1, CentroidPixels = 0.1 };

            Assert.Multiple(() => {
                Assert.That(StarDetectionComparison.Differences(upstream, Snapshot(Stars(10, shift: 0f)), StarDetectionTolerance.Exact), Is.Empty, "identical detections");
                Assert.That(StarDetectionComparison.Differences(upstream, shifted, StarDetectionTolerance.Exact), Has.Some.Contains(": position, pins"), "shifted stars under the exact tolerance");
                Assert.That(StarDetectionComparison.Differences(upstream, shifted, countTolerant), Has.Some.Contains("no counterpart"), "shifted stars under a star count tolerance");
                Assert.That(StarDetectionComparison.Differences(upstream, oneMissing, countTolerant), Is.Empty, "one missing star within the star count tolerance");
                Assert.That(StarDetectionComparison.Differences(upstream, oneMissing, StarDetectionTolerance.Exact), Has.Some.Contains("DetectedStars"), "one missing star under the exact tolerance");
            });
        }

        /// <summary>
        /// Changes the input on the pins side only and checks that every snapshot the equivalence tests compare
        /// picks up the change, so a pipeline that deviates cannot pass.
        /// </summary>
        [Test]
        public async Task EverySnapshot_DetectsADeviatingPipeline() {
            const int width = 1700;
            const int height = 1100;
            var mono = SyntheticFrames.Mono(width, height, 16, seed: 11);
            var mosaic = SyntheticFrames.Bayer(64, 48, SensorType.RGGB, 16, seed: 12);

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var monoInput = (ushort[])mono.Clone();
                var mosaicInput = (ushort[])mosaic.Clone();
                if (ImagePipeline.Optimized) {
                    AddBrightSquare(monoInput, width, x: 850, y: 550);

                    // One whole 2x2 Bayer cell, so every colour plane changes.
                    foreach (var index in new[] { (2 * 64) + 36, (2 * 64) + 37, (3 * 64) + 36, (3 * 64) + 37 }) {
                        mosaicInput[index] ^= 0x0100;
                    }
                }

                var environment = new PipelineTestEnvironment();
                var monoData = environment.CreateImageData(monoInput, width, height, 16, isBayered: false);
                var monoImage = monoData.RenderImage();
                var stretched = await monoImage.Stretch(0.2, -2.8, unlinked: false);
                await monoImage.DetectStars(false, StarSensitivityEnum.Normal, NoiseReductionEnum.None);

                var mosaicData = environment.CreateImageData(mosaicInput, 64, 48, 16, isBayered: true);
                var debayered = mosaicData.RenderImage().Debayer(saveColorChannels: true, saveLumChannel: true, SensorType.RGGB);

                return (
                    Data: ImageDataSnapshot.Of(monoData),
                    Statistics: StatisticsSnapshot.Of(await monoData.Statistics.Task),
                    Rendered: BitmapSnapshot.Of(monoImage.Image),
                    Stretched: BitmapSnapshot.Of(stretched.Image),
                    Stars: StarDetectionSnapshot.Of(monoData.StarDetectionAnalysis),
                    Debayered: BitmapSnapshot.Of(debayered.Image),
                    Planes: DebayeredPlanesSnapshot.Of(debayered.DebayeredData));
            }, PipelineStage.Statistics, PipelineStage.Render, PipelineStage.Debayer, PipelineStage.Stretch, PipelineStage.StarDetection);

            Assert.Multiple(() => {
                Assert.That(Equivalence.DescribeDifferences<ushort>(upstream.Data.FlatArray, pins.Data.FlatArray, "data"), Is.Not.Null, "image data");
                Assert.That(pins.Statistics.Mean, Is.Not.EqualTo(upstream.Statistics.Mean), "statistics");
                Assert.That(Equivalence.DescribeDifferences<byte>(upstream.Rendered.Pixels, pins.Rendered.Pixels, "rendered"), Is.Not.Null, "rendered image");
                Assert.That(Equivalence.DescribeDifferences<byte>(upstream.Stretched.Pixels, pins.Stretched.Pixels, "stretched"), Is.Not.Null, "stretched image");
                Assert.That(pins.Stars.DetectedStars, Is.Not.EqualTo(upstream.Stars.DetectedStars), "star detection");
                Assert.That(Equivalence.DescribeDifferences<byte>(upstream.Debayered.Pixels, pins.Debayered.Pixels, "debayered"), Is.Not.Null, "debayered image");
                Assert.That(Equivalence.DescribeDifferences<ushort>(upstream.Planes.Lum!, pins.Planes.Lum!, "L"), Is.Not.Null, "debayered L plane");
                Assert.That(Equivalence.DescribeDifferences<ushort>(upstream.Planes.Red!, pins.Planes.Red!, "R"), Is.Not.Null, "debayered R plane");
                Assert.That(Equivalence.DescribeDifferences<ushort>(upstream.Planes.Green!, pins.Planes.Green!, "G"), Is.Not.Null, "debayered G plane");
                Assert.That(Equivalence.DescribeDifferences<ushort>(upstream.Planes.Blue!, pins.Planes.Blue!, "B"), Is.Not.Null, "debayered B plane");
            });
        }

        private static List<DetectedStar> Stars(int count, float shift) {
            return Enumerable.Range(0, count)
                .Select(i => new DetectedStar {
                    Position = new Accord.Point(100 + (50 * i) + shift, 200 + shift),
                    HFR = 2 + (0.1 * i),
                    FWHM = 4.5,
                    Eccentricity = 0.2,
                    AverageBrightness = 1000 + i,
                    MaxBrightness = 5000,
                    Background = 300,
                    BoundingBox = new System.Drawing.Rectangle(95 + (50 * i), 195, 10, 10)
                })
                .ToList();
        }

        private static StarDetectionSnapshot Snapshot(List<DetectedStar> stars) {
            return new StarDetectionSnapshot(2.5, 5, 0.2, 0.3, stars.Count, StarMeasurementUnit.Pixels, StarMeasurementUnit.Pixels, StarMeasurementUnit.Pixels, stars, null);
        }

        /// <summary>
        /// A saturated square the size of a large star, far from the frame edges.
        /// </summary>
        private static void AddBrightSquare(ushort[] pixels, int width, int x, int y) {
            for (var dy = -4; dy <= 4; dy++) {
                for (var dx = -4; dx <= 4; dx++) {
                    var falloff = 1.0 / (1 + (dx * dx) + (dy * dy));
                    pixels[((y + dy) * width) + x + dx] = (ushort)Math.Min(ushort.MaxValue, 3000 + (60000 * falloff));
                }
            }
        }
    }
}
