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
using NINA.Image.FileFormat;
using NINA.Image.Interfaces;
using NINA.Performance;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// The whole chain an exposure goes through (statistics, render, debayer, stretch, star detection with
    /// annotation, saving as FITS with both writers and as XISF), compared end to end, and the raw pixels it must
    /// leave untouched.
    /// </summary>
    [TestFixture]
    [Parallelizable(ParallelScope.All)]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class PipelineChainEquivalenceTest {

        private string directory = null!;

        public enum Frame {
            Mono,
            Colour,
            Mono32Bit
        }

        private sealed record ChainResult(
            StatisticsSnapshot Statistics,
            BitmapSnapshot Rendered,
            BitmapSnapshot Stretched,
            BitmapSnapshot Annotated,
            StarDetectionSnapshot Stars,
            (string Name, byte[] Bytes)[] Files,
            string? ImmutabilityFailure);

        [SetUp]
        public void SetUp() {
            directory = Path.Combine(Path.GetTempPath(), "pins-pipeline-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
        }

        [TearDown]
        public void TearDown() {
            if (Directory.Exists(directory)) {
                Directory.Delete(directory, recursive: true);
            }
        }

        [TestCase(Frame.Mono)]
        [TestCase(Frame.Colour)]
        [TestCase(Frame.Mono32Bit)]
        public async Task FullChain_IsIdentical_AndLeavesTheRawPixelsUnchanged(Frame frame) {
            await AssertChainIdentical(frame, 1700, 1100);
        }

        /// <summary>
        /// A 24 MP frame, as a modern full-frame or APS-C camera delivers it. Filter with
        /// <c>TestCategory!=Slow</c> to skip.
        /// </summary>
        [TestCase(Frame.Mono)]
        [TestCase(Frame.Colour)]
        [Category("Slow")]
        [NonParallelizable]
        public async Task FullChain_On24MegapixelFrames_IsIdentical_AndLeavesTheRawPixelsUnchanged(Frame frame) {
            await AssertChainIdentical(frame, 6000, 4000);
        }

        private async Task AssertChainIdentical(Frame frame, int width, int height) {
            var pixels = frame == Frame.Colour
                ? SyntheticFrames.Bayer(width, height, SensorType.RGGB, 16, seed: 302)
                : SyntheticFrames.Mono(width, height, 16, seed: 301);
            var pixels32Bit = frame == Frame.Mono32Bit ? pixels.Select(value => (value * 3) - 1000).ToArray() : null;
            PipelineStage[] pinsStages = [PipelineStage.Statistics, PipelineStage.Render, PipelineStage.Stretch, PipelineStage.StarDetection, PipelineStage.FitsWrite];

            if (frame == Frame.Colour) {
                pinsStages = [.. pinsStages, PipelineStage.Debayer];
            }

            var upstream = await Equivalence.RunAsync(optimized: false, () => RunChain(frame, pixels, pixels32Bit, width, height, Path.Combine(directory, "upstream")));
            var pins = await Equivalence.RunAsync(optimized: true, () => RunChain(frame, pixels, pixels32Bit, width, height, Path.Combine(directory, "pins")), pinsStages);

            Assert.That(upstream.ImmutabilityFailure, Is.Null, "upstream leaves the raw pixels unchanged");
            Assert.That(pins.ImmutabilityFailure, Is.Null, "pins leaves the raw pixels unchanged");

            StatisticsSnapshot.AssertEqual(upstream.Statistics, pins.Statistics, "statistics");
            BitmapSnapshot.AssertEqual(upstream.Rendered, pins.Rendered, "rendered image");
            BitmapSnapshot.AssertEqual(upstream.Stretched, pins.Stretched, "stretched image");
            BitmapSnapshot.AssertEqual(upstream.Annotated, pins.Annotated, "annotated image");
            StarDetectionComparison.AssertEquivalent(upstream.Stars, pins.Stars, "stars in the stretched image");
            Assert.That(upstream.Stars.DetectedStars, Is.GreaterThan(0), "the reference finds stars");

            Assert.That(pins.Files.Select(file => file.Name), Is.EqualTo(upstream.Files.Select(file => file.Name)), "saved files");
            for (var i = 0; i < upstream.Files.Length; i++) {
                Equivalence.AssertSequenceEqual(upstream.Files[i].Bytes, pins.Files[i].Bytes, $"{upstream.Files[i].Name} bytes");
            }
        }

        /// <summary>
        /// Runs the chain on a copy of the pixels and checks afterwards that neither that copy nor the image data's
        /// arrays changed. Everything is measured inside the current pipeline scope.
        /// </summary>
        private static async Task<ChainResult> RunChain(Frame frame, ushort[] pixels, int[]? pixels32Bit, int width, int height, string saveDirectory) {
            var environment = new PipelineTestEnvironment();
            var colour = frame == Frame.Colour;
            var metaData = TestMetaData.Create(sensorType: colour ? SensorType.RGGB : SensorType.Monochrome);
            var input = (ushort[])pixels.Clone();
            var input32Bit = (int[]?)pixels32Bit?.Clone();

            var imageData = input32Bit is null
                ? environment.ImageDataFactory.CreateBaseImageData(input, width, height, 16, colour, metaData)
                : await environment.ExposureDataFactory.CreateImageArrayExposureDataInt(input32Bit, width, height, 16, false, metaData).ToImageData();

            var statistics = StatisticsSnapshot.Of(await imageData.Statistics.Task);

            var rendered = imageData.RenderImage();
            if (colour) {
                rendered = rendered.Debayer(saveColorChannels: true, saveLumChannel: true, SensorType.RGGB);
            }

            var stretched = await rendered.Stretch(0.2, -2.8, unlinked: colour);
            var stretchedSnapshot = BitmapSnapshot.Of(stretched.Image);
            var annotated = await stretched.DetectStars(annotateImage: true, StarSensitivityEnum.Normal, NoiseReductionEnum.Normal);

            var files = new List<(string Name, byte[] Bytes)>();
            foreach (var fileSaveInfo in SaveSettings(saveDirectory)) {
                var path = await imageData.SaveToDisk(fileSaveInfo, CancellationToken.None);
                var (bytes, _) = FileFormatEquivalenceTest.MaskWriteTime(File.ReadAllBytes(path), fileSaveInfo.FileType);
                files.Add((Path.GetFileName(path), bytes));

                // Delete right away, so the 24 MP case keeps at most one file per setting on disk.
                File.Delete(path);
            }

            string? immutabilityFailure;
            if (input32Bit is null) {
                immutabilityFailure = Equivalence.DescribeDifferences<ushort>(pixels, input, "caller's pixel array", width)
                    ?? Equivalence.DescribeDifferences<ushort>(pixels, imageData.Data.FlatArray, "image data FlatArray", width);
            } else {
                // The 16-bit view of 32-bit data clamps values outside 0..65535 to 65535 (ImageArrayInt).
                var clamped = pixels32Bit!.Select(value => value is < 0 or > ushort.MaxValue ? ushort.MaxValue : (ushort)value).ToArray();

                immutabilityFailure = Equivalence.DescribeDifferences<int>(pixels32Bit, input32Bit, "caller's 32-bit array", width)
                    ?? Equivalence.DescribeDifferences<int>(pixels32Bit, imageData.Data.FlatArrayInt, "image data FlatArrayInt", width)
                    ?? Equivalence.DescribeDifferences<ushort>(clamped, imageData.Data.FlatArray, "image data FlatArray", width);
            }

            return new ChainResult(
                statistics,
                BitmapSnapshot.Of(rendered.Image),
                stretchedSnapshot,
                BitmapSnapshot.Of(annotated.Image),
                StarDetectionSnapshot.Of(imageData.StarDetectionAnalysis),
                files.ToArray(),
                immutabilityFailure);
        }

        private static IEnumerable<FileSaveInfo> SaveSettings(string saveDirectory) {
            yield return new FileSaveInfo {
                FilePath = saveDirectory,
                FilePattern = "chain",
                FileType = FileTypeEnum.FITS,
                FITSUseLegacyWriter = false,
                FITSCompressionType = FITSCompressionTypeEnum.RICE
            };

            yield return new FileSaveInfo {
                FilePath = saveDirectory,
                FilePattern = "chain",
                FileType = FileTypeEnum.XISF,
                XISFCompressionType = XISFCompressionTypeEnum.ZSTD,
                XISFByteShuffling = true,
                XISFChecksumType = XISFChecksumTypeEnum.SHA256
            };

            // The profile default
            yield return new FileSaveInfo {
                FilePath = saveDirectory,
                FilePattern = "chain-legacy",
                FileType = FileTypeEnum.FITS,
                FITSUseLegacyWriter = true
            };
        }
    }
}
