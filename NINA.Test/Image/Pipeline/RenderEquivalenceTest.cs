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
using NINA.Image.Interfaces;
using NINA.Performance;
using NINA.Performance.Image;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// <c>RenderImage</c>, <c>Debayer</c> and <c>Stretch</c>: pixel bytes, pixel format and debayered planes.
    /// </summary>
    [TestFixture]
    [Parallelizable(ParallelScope.All)]
    public class RenderEquivalenceTest {

        private static readonly SensorType[] DebayerPatterns = [
            SensorType.RGGB,
            SensorType.BGGR,
            SensorType.GBRG,
            SensorType.GRBG,
            SensorType.GRGB,
            SensorType.GBGR,
            SensorType.RGBG,
            SensorType.BGRG
        ];

        private static readonly (int Width, int Height)[] DebayerSizes = [(2, 2), (3, 3), (4, 4), (2, 5), (5, 2), (5, 4), (4, 5), (64, 48), (65, 47), (127, 95)];

        [TestCase(1, 1, 16)]
        [TestCase(3, 5, 16)]
        [TestCase(5, 3, 8)]
        [TestCase(641, 479, 12)]
        [TestCase(1024, 768, 14)]
        [TestCase(1024, 768, 16)]
        public void RenderImage_IsIdentical(int width, int height, int bitDepth) {
            var pixels = SyntheticFrames.Mono(Math.Max(width, 16), Math.Max(height, 16), bitDepth, seed: width)[..(width * height)];

            var (upstream, pins) = Equivalence.RunBoth(() => {
                var imageData = new PipelineTestEnvironment().CreateImageData(pixels, width, height, bitDepth, isBayered: false);
                var rendered = imageData.RenderImage();

                return (
                    Image: BitmapSnapshot.Of(rendered.Image),
                    Original: BitmapSnapshot.Of(rendered.OriginalImage),
                    Bitmap: BitmapSnapshot.Of(imageData.RenderBitmapSource()),
                    SameRawData: ReferenceEquals(rendered.RawImageData, imageData));
            }, PipelineStage.Render);

            BitmapSnapshot.AssertEqual(upstream.Image, pins.Image, "Image");
            BitmapSnapshot.AssertEqual(upstream.Original, pins.Original, "OriginalImage");
            BitmapSnapshot.AssertEqual(upstream.Bitmap, pins.Bitmap, "RenderBitmapSource");
            Assert.That(pins.SameRawData, Is.EqualTo(upstream.SameRawData), "RawImageData is the rendered image data");
        }

        [Test]
        public async Task RenderImage_Of32BitData_IsIdentical() {
            var random = new Random(21);
            var pixels = Enumerable.Range(0, 99 * 77).Select(_ => random.Next(-500, 90000)).ToArray();

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment();
                var exposure = environment.ExposureDataFactory.CreateImageArrayExposureDataInt((int[])pixels.Clone(), 99, 77, 16, false, TestMetaData.Create());
                var rendered = (await exposure.ToImageData()).RenderImage();

                return BitmapSnapshot.Of(rendered.Image);
            }, PipelineStage.Render);

            BitmapSnapshot.AssertEqual(upstream, pins, "32-bit data");
        }

        private static IEnumerable<TestCaseData> EmptyFrameCases() {
            foreach (var (width, height) in new[] { (0, 0), (0, 4), (4, 0) }) {
                foreach (var step in new[] { "Stretch", "Debayer", "DetectStars" }) {
                    yield return new TestCaseData(width, height, step);
                }
            }
        }

        /// <summary>
        /// Upstream renders an empty frame as an empty bitmap and fails on the next step. The pins render hands an
        /// empty frame to the upstream render, so the failure is the upstream one rather than an early one in the render.
        /// </summary>
        [TestCaseSource(nameof(EmptyFrameCases))]
        public async Task ProcessingAnEmptyFrame_FailsTheSameWay(int width, int height, string step) {
            var (upstream, pins) = await Equivalence.RunBothCapturingAsync(async () => {
                var imageData = new PipelineTestEnvironment().CreateImageData([], width, height, 16, isBayered: step == "Debayer");
                var rendered = imageData.RenderImage();

                var processed = step switch {
                    "Stretch" => await rendered.Stretch(0.2, -2.8, unlinked: false),
                    "Debayer" => rendered.Debayer(saveColorChannels: true, saveLumChannel: true, SensorType.RGGB),
                    _ => await rendered.DetectStars(annotateImage: false, StarSensitivityEnum.Normal, NoiseReductionEnum.None)
                };

                return BitmapSnapshot.Of(processed.Image);
            });

            Equivalence.AssertSameFailure(upstream, pins, $"{step} of a {width}x{height} frame");
        }

        /// <summary>
        /// <c>ImageControlVM</c> re-renders the shown image from its raw data. A pins image re-renders, and debayers
        /// again, with the pins code.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void ReRender_IsIdentical(bool debayered) {
            const int width = 65;
            const int height = 47;
            var pixels = Mosaic(width, height, SensorType.RGGB);
            PipelineStage[] pinsStages = debayered ? [PipelineStage.Render, PipelineStage.Debayer] : [PipelineStage.Render];

            var (upstream, pins) = Equivalence.RunBoth(() => {
                var rendered = new PipelineTestEnvironment().CreateImageData(pixels, width, height, 16, isBayered: debayered).RenderImage();

                if (debayered) {
                    rendered = rendered.Debayer(saveColorChannels: true, saveLumChannel: true, SensorType.RGGB);
                }

                IRenderedImage reRendered;
                PipelineStage[] stages;

                using (var recording = PipelineTrace.Record()) {
                    reRendered = rendered.ReRender();
                    stages = recording.Stages.Distinct().Order().ToArray();
                }

                return (
                    Image: BitmapSnapshot.Of(reRendered.Image),
                    Original: BitmapSnapshot.Of(reRendered.OriginalImage),
                    Planes: DebayeredPlanesSnapshot.Of((reRendered as IDebayeredImage)?.DebayeredData),
                    IsDebayered: reRendered is IDebayeredImage,
                    Stages: stages);
            }, pinsStages);

            BitmapSnapshot.AssertEqual(upstream.Image, pins.Image, "re-rendered Image");
            BitmapSnapshot.AssertEqual(upstream.Original, pins.Original, "re-rendered OriginalImage");
            DebayeredPlanesSnapshot.AssertEqual(upstream.Planes, pins.Planes, "re-rendered", width);
            Assert.That(pins.IsDebayered, Is.EqualTo(upstream.IsDebayered), "the re-rendered image is debayered like the original");
            Assert.That(upstream.IsDebayered, Is.EqualTo(debayered), "the reference keeps the debayer");
            Assert.That(pins.Stages, Is.EqualTo(pinsStages), "ReRender itself runs the pins stages");
        }

        /// <summary>
        /// A stretched colour image keeps its Bayer pattern and the choice of saved planes, so re-rendering it debayers
        /// the raw data as before.
        /// </summary>
        [TestCase(true, false)]
        [TestCase(false, true)]
        public async Task ReRender_AfterAStretch_IsIdentical(bool saveColorChannels, bool saveLumChannel) {
            const int width = 65;
            const int height = 47;
            const SensorType pattern = SensorType.GBRG;
            var mosaic = Mosaic(width, height, pattern);

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var rendered = new PipelineTestEnvironment().CreateImageData(mosaic, width, height, 16, isBayered: true).RenderImage();
                var stretched = await rendered.Debayer(saveColorChannels, saveLumChannel, pattern).Stretch(0.2, -2.8, unlinked: false);
                var reRendered = (IDebayeredImage)stretched.ReRender();

                return (
                    Image: BitmapSnapshot.Of(reRendered.Image),
                    Planes: DebayeredPlanesSnapshot.Of(reRendered.DebayeredData),
                    Flags: (reRendered.SaveColorChannels, reRendered.SaveLumChannel, reRendered.BayerPattern));
            }, PipelineStage.Render, PipelineStage.Debayer, PipelineStage.Stretch);

            BitmapSnapshot.AssertEqual(upstream.Image, pins.Image, "re-rendered Image");
            DebayeredPlanesSnapshot.AssertEqual(upstream.Planes, pins.Planes, "re-rendered", width);
            Assert.That(pins.Flags, Is.EqualTo(upstream.Flags), "debayer options");
            Assert.That(upstream.Flags, Is.EqualTo((saveColorChannels, saveLumChannel, pattern)), "the reference keeps the options");
        }

        private static IEnumerable<TestCaseData> DebayerCases() {
            foreach (var pattern in DebayerPatterns) {
                foreach (var (width, height) in DebayerSizes) {
                    yield return new TestCaseData(pattern, width, height, true, true);
                }

                foreach (var (saveColor, saveLum) in new[] { (false, false), (true, false), (false, true) }) {
                    yield return new TestCaseData(pattern, 65, 47, saveColor, saveLum);
                }
            }
        }

        [TestCaseSource(nameof(DebayerCases))]
        public void Debayer_IsIdentical(SensorType pattern, int width, int height, bool saveColorChannels, bool saveLumChannel) {
            var mosaic = Mosaic(width, height, pattern);

            var (upstream, pins) = Equivalence.RunBoth(() => {
                var imageData = new PipelineTestEnvironment().CreateImageData(mosaic, width, height, 16, isBayered: true);
                var debayered = imageData.RenderImage().Debayer(saveColorChannels, saveLumChannel, pattern);

                return (
                    Image: BitmapSnapshot.Of(debayered.Image),
                    Original: BitmapSnapshot.Of(debayered.OriginalImage),
                    Planes: DebayeredPlanesSnapshot.Of(debayered.DebayeredData),
                    Flags: (debayered.SaveColorChannels, debayered.SaveLumChannel, debayered.BayerPattern));
            }, PipelineStage.Render, PipelineStage.Debayer);

            BitmapSnapshot.AssertEqual(upstream.Image, pins.Image, "debayered Image");
            BitmapSnapshot.AssertEqual(upstream.Original, pins.Original, "debayered OriginalImage");
            DebayeredPlanesSnapshot.AssertEqual(upstream.Planes, pins.Planes, "debayered", width);
            Assert.That(pins.Flags, Is.EqualTo(upstream.Flags), "debayer options");
            Assert.That(upstream.Image.Format, Is.EqualTo("Rgb48"), "the reference is a colour image");
        }

        [TestCase(SensorType.Monochrome)]
        [TestCase(SensorType.Color)]
        [TestCase(SensorType.CMYG)]
        [TestCase(SensorType.CMYG2)]
        [TestCase(SensorType.LRGB)]
        public async Task Debayer_RejectsUnsupportedPatterns_TheSameWay(SensorType pattern) {
            var mosaic = Mosaic(8, 6, SensorType.RGGB);

            var (upstream, pins) = await Equivalence.RunBothCapturingAsync(() => {
                var imageData = new PipelineTestEnvironment().CreateImageData(mosaic, 8, 6, 16, isBayered: true);

                return Task.FromResult(imageData.RenderImage().Debayer(true, true, pattern));
            });

            Equivalence.AssertSameFailure(upstream, pins, pattern.ToString());
        }

        /// <summary>
        /// Frames one pixel wide or high have no 2x2 Bayer cell; upstream fails on them.
        /// </summary>
        [TestCase(1, 1)]
        [TestCase(1, 8)]
        [TestCase(8, 1)]
        public async Task Debayer_FailsOnFramesWithoutABayerCell_TheSameWay(int width, int height) {
            var mosaic = SyntheticFrames.Ramp(width, height, ushort.MaxValue);

            var (upstream, pins) = await Equivalence.RunBothCapturingAsync(() => {
                var imageData = new PipelineTestEnvironment().CreateImageData(mosaic, width, height, 16, isBayered: true);

                return Task.FromResult(imageData.RenderImage().Debayer(true, true, SensorType.RGGB));
            });

            Equivalence.AssertSameFailure(upstream, pins, $"{width}x{height}");
        }

        private static IEnumerable<TestCaseData> MonoStretchCases() {
            var frames = new[] { ("16 bit", 16, 0.05), ("12 bit", 12, 0.05), ("bright 16 bit", 16, 0.7) };

            foreach (var (name, bitDepth, background) in frames) {
                foreach (var factor in new[] { 0.05, 0.2, 0.5 }) {
                    foreach (var blackClipping in new[] { -4.0, -2.8, -1.0, 0.0 }) {
                        yield return new TestCaseData(bitDepth, background, factor, blackClipping, false).SetArgDisplayNames(name, FormattableString.Invariant($"{factor}"), FormattableString.Invariant($"{blackClipping}"), "linked");
                    }
                }

                // A mono image has nothing to unlink; the flag must not change the result.
                yield return new TestCaseData(bitDepth, background, 0.2, -2.8, true).SetArgDisplayNames(name, "0.2", "-2.8", "unlinked");
            }
        }

        [TestCaseSource(nameof(MonoStretchCases))]
        public async Task Stretch_Mono_IsIdentical(int bitDepth, double background, double factor, double blackClipping, bool unlinked) {
            const int width = 641;
            const int height = 479;
            var pixels = SyntheticFrames.Mono(width, height, bitDepth, seed: 31, background);

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var rendered = new PipelineTestEnvironment().CreateImageData(pixels, width, height, bitDepth, isBayered: false).RenderImage();
                var stretched = await rendered.Stretch(factor, blackClipping, unlinked);

                return (Stretched: BitmapSnapshot.Of(stretched.Image), Original: BitmapSnapshot.Of(rendered.Image));
            }, PipelineStage.Statistics, PipelineStage.Render, PipelineStage.Stretch);

            BitmapSnapshot.AssertEqual(upstream.Original, pins.Original, "rendered image");
            BitmapSnapshot.AssertEqual(upstream.Stretched, pins.Stretched, "stretched image");
            Assert.That(upstream.Stretched.Pixels, Is.Not.EqualTo(upstream.Original.Pixels), "the reference stretch changes the image");
        }

        /// <summary>
        /// With more than half of the pixels at 65535 the median is 65535, which upstream reports as 0
        /// (<see cref="KnownUpstreamBugs.MedianNever65535"/>). The pins stretch is the upstream stretch with the
        /// corrected statistics.
        /// </summary>
        [Test]
        public async Task Stretch_OfAMostlySaturatedFrame_UsesTheCorrectedMedian() {
            const int width = 64;
            const int height = 48;
            var pixels = SyntheticFrames.Mono(width, height, 16, seed: 51);
            Array.Fill(pixels, ushort.MaxValue, 0, pixels.Length * 3 / 5);

            // Computed before the upstream run, which must record no pins stage
            var corrected = FastImageStatistics.Create(new ImageProperties(width, height, 16, isBayered: false, gain: 0, offset: 0), pixels);

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var rendered = new PipelineTestEnvironment().CreateImageData(pixels, width, height, 16, isBayered: false).RenderImage();

                return BitmapSnapshot.Of((await rendered.Stretch(0.2, -2.8, unlinked: false)).Image);
            }, PipelineStage.Statistics, PipelineStage.Render, PipelineStage.Stretch);

            var upstreamWithCorrectedStatistics = await Equivalence.RunAsync(optimized: false, async () => {
                var imageData = new PipelineTestEnvironment().CreateImageData(pixels, width, height, 16, isBayered: false);
                imageData.SetImageStatistics(corrected);

                return BitmapSnapshot.Of((await imageData.RenderImage().Stretch(0.2, -2.8, unlinked: false)).Image);
            });

            Assert.That(corrected.Median, Is.EqualTo(65535d), "corrected median");
            BitmapSnapshot.AssertEqual(upstreamWithCorrectedStatistics, pins, "stretch with the corrected median");
            Assert.That(upstream.Pixels, Is.Not.EqualTo(pins.Pixels), $"{KnownUpstreamBugs.MedianNever65535}; if upstream fixed it, drop the pins fix");
        }

        /// <summary>
        /// A stretch starts from the original image, not from the 24-bit image with the annotated stars.
        /// </summary>
        [Test]
        public async Task Stretch_OfAnAnnotatedFrame_IsIdentical() {
            const int width = 640;
            const int height = 480;
            var pixels = SyntheticFrames.Mono(width, height, 16, seed: 31);

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var rendered = new PipelineTestEnvironment().CreateImageData(pixels, width, height, 16, isBayered: false).RenderImage();
                var annotated = await rendered.DetectStars(annotateImage: true, StarSensitivityEnum.Normal, NoiseReductionEnum.None);
                var stretched = await annotated.Stretch(0.2, -2.8, unlinked: false);

                return (AnnotatedFormat: annotated.Image.Format.ToString(), Stretched: BitmapSnapshot.Of(stretched.Image));
            }, PipelineStage.Render, PipelineStage.Stretch);

            Assert.That(upstream.AnnotatedFormat, Is.Not.EqualTo(upstream.Stretched.Format), "the annotated image has another format");
            BitmapSnapshot.AssertEqual(upstream.Stretched, pins.Stretched, "stretched Image");
        }

        private static IEnumerable<TestCaseData> ColourStretchCases() {
            var frames = new[] { (SensorType.RGGB, 16), (SensorType.GBRG, 12) };
            var channels = new[] { (true, true), (false, false), (false, true), (true, false) };

            foreach (var (pattern, bitDepth) in frames) {
                foreach (var (saveColor, saveLum) in channels) {
                    foreach (var unlinked in new[] { false, true }) {
                        foreach (var (factor, blackClipping) in new[] { (0.2, -2.8), (0.5, 0.0) }) {
                            yield return new TestCaseData(pattern, bitDepth, saveColor, saveLum, unlinked, factor, blackClipping);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Unlinked stretching measures each saved colour plane; without saved planes it falls back to a
        /// linked stretch. With only the luminance plane saved, upstream measures empty colour planes and the
        /// unlinked result is a white image; the pins pipeline falls back to the linked stretch there
        /// (<see cref="KnownUpstreamBugs.UnlinkedStretchOfLuminanceOnly"/>).
        /// </summary>
        [TestCaseSource(nameof(ColourStretchCases))]
        public async Task Stretch_Debayered_IsIdentical(SensorType pattern, int bitDepth, bool saveColorChannels, bool saveLumChannel, bool unlinked, double factor, double blackClipping) {
            const int width = 321;
            const int height = 241;
            var mosaic = SyntheticFrames.Bayer(width, height, pattern, bitDepth, seed: 41);

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var rendered = new PipelineTestEnvironment().CreateImageData(mosaic, width, height, bitDepth, isBayered: true).RenderImage();
                var debayered = rendered.Debayer(saveColorChannels, saveLumChannel, pattern);
                var stretched = await debayered.Stretch(factor, blackClipping, unlinked);
                var linked = await debayered.Stretch(factor, blackClipping, unlinked: false);

                return (
                    Stretched: BitmapSnapshot.Of(stretched.Image),
                    Linked: BitmapSnapshot.Of(linked.Image),
                    Planes: DebayeredPlanesSnapshot.Of((stretched as IDebayeredImage)?.DebayeredData),
                    IsDebayered: stretched is IDebayeredImage);
            }, PipelineStage.Statistics, PipelineStage.Render, PipelineStage.Debayer, PipelineStage.Stretch);

            if (unlinked && saveLumChannel && !saveColorChannels) {
                Assert.That(upstream.Stretched.Pixels, Is.All.EqualTo((byte)255), $"{KnownUpstreamBugs.UnlinkedStretchOfLuminanceOnly}; if upstream fixed it, drop the pins fix");
                BitmapSnapshot.AssertEqual(upstream.Linked, pins.Stretched, "unlinked stretch of a luminance-only image falls back to the linked stretch");
            } else {
                BitmapSnapshot.AssertEqual(upstream.Stretched, pins.Stretched, "stretched colour image");
            }

            BitmapSnapshot.AssertEqual(upstream.Linked, pins.Linked, "linked stretch");

            DebayeredPlanesSnapshot.AssertEqual(upstream.Planes, pins.Planes, "planes kept after the stretch", width);
            Assert.That(pins.IsDebayered, Is.EqualTo(upstream.IsDebayered), "the stretched image is still debayered");
        }

        /// <summary>
        /// A star field mosaic with saturated pixels in the first Bayer cell, so tiny frames contain them too.
        /// </summary>
        private static ushort[] Mosaic(int width, int height, SensorType pattern) {
            var full = SyntheticFrames.Bayer(Math.Max(width, 16), Math.Max(height, 16), pattern, 16, seed: (width * 31) + height);
            var mosaic = new ushort[width * height];

            for (var y = 0; y < height; y++) {
                Array.Copy(full, y * Math.Max(width, 16), mosaic, y * width, width);
            }

            mosaic[0] = ushort.MaxValue;
            mosaic[^1] = ushort.MaxValue;

            return mosaic;
        }
    }
}
