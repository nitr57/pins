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
using NINA.Image.FileFormat.FITS;
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Performance;
using System.Text;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// <c>SaveToDisk</c> and loading back: FITS (legacy writer and cfitsio), XISF and TIFF files are compared byte
    /// for byte, with only the write timestamps masked, and both settings must read the same file the same way.
    /// </summary>
    /// <remarks>
    /// Pins code runs only in the legacy FITS writer and in the render that a TIFF encodes. The other cases are
    /// tripwires for future hooks, see the region below.
    /// </remarks>
    [TestFixture]
    [Parallelizable(ParallelScope.All)]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class FileFormatEquivalenceTest {

        private const int Width = 161;
        private const int Height = 121;

        // 89,999 pixels: the legacy writer converts 65,536 per chunk, and the last chunk leaves a tail after its vector loop
        private const int LargeWidth = 301;
        private const int LargeHeight = 299;

        private static readonly Lazy<ushort[]> MonoFrame = new(() => SyntheticFrames.Mono(Width, Height, 16, seed: 201));
        private static readonly Lazy<ushort[]> ColourFrame = new(() => SyntheticFrames.Bayer(Width, Height, SensorType.RGGB, 16, seed: 202));
        private static readonly Lazy<ushort[]> LargeMonoFrame = new(() => SyntheticFrames.Mono(LargeWidth, LargeHeight, 16, seed: 204));
        private static readonly Lazy<int[]> Frame32Bit = new(() => {
            var random = new Random(203);

            return Enumerable.Range(0, Width * Height).Select(_ => random.Next(-1000, 300000)).ToArray();
        });

        private string directory = null!;

        public enum Source {
            Mono,
            Colour,
            Data32Bit,
            MonoAboveOneChunk
        }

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

        [TestCase(Source.Mono)]
        [TestCase(Source.Colour)]
        [TestCase(Source.Data32Bit)]
        [TestCase(Source.MonoAboveOneChunk)]
        public async Task SaveFits_LegacyWriter_IsByteIdentical(Source source) {
            await AssertSavesIdentical(source, new FileSaveInfo { FileType = FileTypeEnum.FITS, FITSUseLegacyWriter = true }, PipelineStage.FitsWrite);
        }

        [TestCase(TIFFCompressionTypeEnum.NONE)]
        [TestCase(TIFFCompressionTypeEnum.LZW)]
        [TestCase(TIFFCompressionTypeEnum.ZIP)]
        public async Task SaveTiff_IsByteIdentical(TIFFCompressionTypeEnum compression) {
            await AssertSavesIdentical(Source.Mono, new FileSaveInfo { FileType = FileTypeEnum.TIFF, TIFFCompressionType = compression }, PipelineStage.Render);
        }

        #region Tripwires: no pins hook yet

        // cfitsio, XISF and loading run no pins stage, so these cases compare upstream with upstream. They start
        // comparing as soon as a hook reaches them; then name its stage.

        private static IEnumerable<TestCaseData> CfitsioCases() {
            foreach (var compression in Enum.GetValues<FITSCompressionTypeEnum>()) {
                yield return new TestCaseData(Source.Mono, compression, false);

                // PLIO only takes values from 0 to 2^24; see SaveFits_PlioWithNegative32BitData_FailsTheSameWay.
                if (compression != FITSCompressionTypeEnum.PLIO) {
                    yield return new TestCaseData(Source.Data32Bit, compression, false);
                }
            }

            yield return new TestCaseData(Source.Mono, FITSCompressionTypeEnum.RICE, true);
            yield return new TestCaseData(Source.Colour, FITSCompressionTypeEnum.NONE, false);
            yield return new TestCaseData(Source.Colour, FITSCompressionTypeEnum.RICE, false);
        }

        /// <summary>
        /// cfitsio stamps the CHECKSUM and DATASUM comments with the write time and CHECKSUM covers that comment,
        /// so those parts are masked; everything else, including the DATASUM value, must match byte for byte.
        /// </summary>
        [TestCaseSource(nameof(CfitsioCases))]
        public async Task SaveFits_Cfitsio_IsByteIdentical_AndReadsBackTheSame(Source source, FITSCompressionTypeEnum compression, bool addFzExtension) {
            var (upstream, pins) = await AssertSavesIdentical(source, new FileSaveInfo {
                FileType = FileTypeEnum.FITS,
                FITSUseLegacyWriter = false,
                FITSCompressionType = compression,
                FITSAddFzExtension = addFzExtension
            });

            var upstreamRead = ReadCfitsio(upstream);
            var pinsRead = ReadCfitsio(pins);

            Assert.That(pinsRead.Size, Is.EqualTo(upstreamRead.Size), "size");
            Assert.That(pinsRead.BitPix, Is.EqualTo(upstreamRead.BitPix), "BITPIX");
            Equivalence.AssertSequenceEqual(upstreamRead.Pixels, pinsRead.Pixels, "pixels read back", Width);
            Equivalence.AssertSequenceEqual(upstreamRead.Cards, pinsRead.Cards, "header cards read back");
        }

        /// <summary>
        /// cfitsio rejects the negative values for PLIO compression; the save fails and removes the incomplete file.
        /// </summary>
        [Test]
        public async Task SaveFits_PlioWithNegative32BitData_FailsTheSameWay() {
            var template = new FileSaveInfo { FileType = FileTypeEnum.FITS, FITSUseLegacyWriter = false, FITSCompressionType = FITSCompressionTypeEnum.PLIO };
            var upstreamDirectory = Path.Combine(directory, "upstream");
            var pinsDirectory = Path.Combine(directory, "pins");

            var upstream = await Outcome<string>.CaptureAsync(() => Equivalence.RunAsync(optimized: false, () => Save(Source.Data32Bit, template, upstreamDirectory)));
            var pins = await Outcome<string>.CaptureAsync(() => Equivalence.RunAsync(optimized: true, () => Save(Source.Data32Bit, template, pinsDirectory)));

            Equivalence.AssertSameFailure(upstream, pins, "PLIO with negative 32-bit data");
            Assert.That(upstream.Error, Is.TypeOf<CfitsioNative.cfitsioException>(), "the reference fails in cfitsio");
            Assert.That(Directory.GetFiles(upstreamDirectory), Is.Empty, "upstream leaves no file");
            Assert.That(Directory.GetFiles(pinsDirectory), Is.Empty, "pins leaves no file");
        }

        private static IEnumerable<TestCaseData> XisfCases() {
            foreach (var compression in Enum.GetValues<XISFCompressionTypeEnum>()) {
                foreach (var shuffle in new[] { false, true }) {
                    foreach (var checksum in Enum.GetValues<XISFChecksumTypeEnum>()) {
                        yield return new TestCaseData(Source.Mono, compression, shuffle, checksum);
                    }
                }
            }

            yield return new TestCaseData(Source.Data32Bit, XISFCompressionTypeEnum.NONE, false, XISFChecksumTypeEnum.NONE);
            yield return new TestCaseData(Source.Data32Bit, XISFCompressionTypeEnum.ZSTD, true, XISFChecksumTypeEnum.SHA256);
            yield return new TestCaseData(Source.Colour, XISFCompressionTypeEnum.LZ4, true, XISFChecksumTypeEnum.SHA1);
        }

        /// <summary>
        /// The XISF header carries the write time as <c>XISF:CreationTime</c>; only that value is masked.
        /// </summary>
        [TestCaseSource(nameof(XisfCases))]
        public async Task SaveXisf_IsByteIdentical(Source source, XISFCompressionTypeEnum compression, bool byteShuffling, XISFChecksumTypeEnum checksum) {
            await AssertSavesIdentical(source, new FileSaveInfo {
                FileType = FileTypeEnum.XISF,
                XISFCompressionType = compression,
                XISFByteShuffling = byteShuffling,
                XISFChecksumType = checksum
            });
        }

        private static IEnumerable<TestCaseData> LoadCases() {
            yield return new TestCaseData(Source.Mono, new FileSaveInfo { FileType = FileTypeEnum.FITS, FITSUseLegacyWriter = true }).SetArgDisplayNames("Mono", "FITS legacy");
            yield return new TestCaseData(Source.Mono, new FileSaveInfo { FileType = FileTypeEnum.FITS, FITSUseLegacyWriter = false }).SetArgDisplayNames("Mono", "FITS cfitsio");
            yield return new TestCaseData(Source.Mono, new FileSaveInfo { FileType = FileTypeEnum.FITS, FITSUseLegacyWriter = false, FITSCompressionType = FITSCompressionTypeEnum.RICE, FITSAddFzExtension = true }).SetArgDisplayNames("Mono", "FITS RICE fz");
            yield return new TestCaseData(Source.Mono, new FileSaveInfo { FileType = FileTypeEnum.FITS, FITSUseLegacyWriter = false, FITSCompressionType = FITSCompressionTypeEnum.HCOMPRESS }).SetArgDisplayNames("Mono", "FITS HCOMPRESS");
            yield return new TestCaseData(Source.Data32Bit, new FileSaveInfo { FileType = FileTypeEnum.FITS, FITSUseLegacyWriter = false }).SetArgDisplayNames("32 bit", "FITS cfitsio");
            yield return new TestCaseData(Source.Colour, new FileSaveInfo { FileType = FileTypeEnum.FITS, FITSUseLegacyWriter = false }).SetArgDisplayNames("Colour", "FITS cfitsio");
            yield return new TestCaseData(Source.Mono, new FileSaveInfo { FileType = FileTypeEnum.XISF }).SetArgDisplayNames("Mono", "XISF");
            yield return new TestCaseData(Source.Mono, new FileSaveInfo { FileType = FileTypeEnum.XISF, XISFCompressionType = XISFCompressionTypeEnum.LZ4HC, XISFByteShuffling = true, XISFChecksumType = XISFChecksumTypeEnum.SHA3_512 }).SetArgDisplayNames("Mono", "XISF LZ4HC shuffled SHA3-512");
            yield return new TestCaseData(Source.Mono, new FileSaveInfo { FileType = FileTypeEnum.XISF, XISFCompressionType = XISFCompressionTypeEnum.ZLIB, XISFChecksumType = XISFChecksumTypeEnum.SHA1 }).SetArgDisplayNames("Mono", "XISF zlib SHA1");
            yield return new TestCaseData(Source.Data32Bit, new FileSaveInfo { FileType = FileTypeEnum.XISF, XISFCompressionType = XISFCompressionTypeEnum.ZSTD, XISFByteShuffling = true }).SetArgDisplayNames("32 bit", "XISF zstd shuffled");
            yield return new TestCaseData(Source.Colour, new FileSaveInfo { FileType = FileTypeEnum.XISF }).SetArgDisplayNames("Colour", "XISF");
            yield return new TestCaseData(Source.Mono, new FileSaveInfo { FileType = FileTypeEnum.TIFF }).SetArgDisplayNames("Mono", "TIFF");
        }

        /// <summary>
        /// One file, written by the upstream code, read under both settings.
        /// </summary>
        [TestCaseSource(nameof(LoadCases))]
        public async Task Load_IsIdentical(Source source, FileSaveInfo template) {
            var path = await Equivalence.RunAsync(optimized: false, () => Save(source, template, Path.Combine(directory, "reference")));
            var isBayered = source == Source.Colour;

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment();
                var imageData = await environment.ImageDataFactory.CreateFromFile(path, 16, isBayered);

                return (Data: ImageDataSnapshot.Of(imageData), MetaData: HeaderCards(imageData));
            });

            ImageDataSnapshot.AssertEqual(upstream.Data, pins.Data, "loaded image data");
            Equivalence.AssertSequenceEqual(upstream.MetaData, pins.MetaData, "loaded metadata as FITS header cards");
            Assert.That(upstream.Data.Width, Is.EqualTo(Width), "the reference reads the whole frame");

            // On Linux a TIFF does not keep the FITS-style metadata, so there is none to read back.
            if (template.FileType != FileTypeEnum.TIFF) {
                Assert.That(upstream.MetaData, Has.Some.Contains("M 42"), "the reference reads the metadata");
            }
        }

        private static IEnumerable<TestCaseData> InMemoryFitsCases() {
            return LoadCases().Where(data => ((FileSaveInfo)data.Arguments[1]!).FileType == FileTypeEnum.FITS);
        }

        /// <summary>
        /// INDI cameras deliver a FITS image as bytes, which <c>FITS.Load</c> reads without a file.
        /// </summary>
        [TestCaseSource(nameof(InMemoryFitsCases))]
        public async Task LoadFitsFromMemory_IsIdentical(Source source, FileSaveInfo template) {
            var path = await Equivalence.RunAsync(optimized: false, () => Save(source, template, Path.Combine(directory, "reference")));
            var bytes = File.ReadAllBytes(path);
            var isBayered = source == Source.Colour;

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment();
                var imageData = await FITS.Load((byte[])bytes.Clone(), isBayered, environment.ImageDataFactory, CancellationToken.None);

                return (Data: ImageDataSnapshot.Of(imageData), MetaData: HeaderCards(imageData));
            });

            ImageDataSnapshot.AssertEqual(upstream.Data, pins.Data, "loaded image data");
            Equivalence.AssertSequenceEqual(upstream.MetaData, pins.MetaData, "loaded metadata as FITS header cards");
            Assert.That(upstream.MetaData, Has.Some.Contains("M 42"), "the reference reads the metadata");
        }

        #endregion

        /// <summary>
        /// Saves under both settings, each into its own directory, and compares the masked file bytes.
        /// </summary>
        private async Task<(string Upstream, string Pins)> AssertSavesIdentical(Source source, FileSaveInfo template, params PipelineStage[] pinsStages) {
            var upstreamPath = await Equivalence.RunAsync(optimized: false, () => Save(source, template, Path.Combine(directory, "upstream")));
            var pinsPath = await Equivalence.RunAsync(optimized: true, () => Save(source, template, Path.Combine(directory, "pins")), pinsStages);

            Assert.That(Path.GetFileName(pinsPath), Is.EqualTo(Path.GetFileName(upstreamPath)), "file name");

            var (upstreamBytes, upstreamMasked) = MaskWriteTime(File.ReadAllBytes(upstreamPath), template.FileType);
            var (pinsBytes, pinsMasked) = MaskWriteTime(File.ReadAllBytes(pinsPath), template.FileType);

            Assert.That(pinsMasked, Is.EqualTo(upstreamMasked), "masked write timestamps");
            Equivalence.AssertSequenceEqual(upstreamBytes, pinsBytes, $"{Path.GetFileName(upstreamPath)} bytes");

            return (upstreamPath, pinsPath);
        }

        private static async Task<string> Save(Source source, FileSaveInfo template, string targetDirectory) {
            var environment = new PipelineTestEnvironment();
            var imageData = await CreateImageData(environment, source);

            // SaveToDisk rewrites FilePath, so every save gets its own copy.
            var fileSaveInfo = new FileSaveInfo {
                FilePath = targetDirectory,
                FilePattern = "frame",
                FileType = template.FileType,
                TIFFCompressionType = template.TIFFCompressionType,
                XISFCompressionType = template.XISFCompressionType,
                XISFChecksumType = template.XISFChecksumType,
                XISFByteShuffling = template.XISFByteShuffling,
                FITSCompressionType = template.FITSCompressionType,
                FITSAddFzExtension = template.FITSAddFzExtension,
                FITSUseLegacyWriter = template.FITSUseLegacyWriter
            };

            return await imageData.SaveToDisk(fileSaveInfo, CancellationToken.None);
        }

        private static async Task<IImageData> CreateImageData(PipelineTestEnvironment environment, Source source) {
            switch (source) {
                case Source.Colour:
                    return environment.CreateImageData(ColourFrame.Value, Width, Height, 16, isBayered: true, TestMetaData.Create(sensorType: SensorType.RGGB));

                case Source.Data32Bit:
                    var exposure = environment.ExposureDataFactory.CreateImageArrayExposureDataInt((int[])Frame32Bit.Value.Clone(), Width, Height, 16, false, TestMetaData.Create());
                    return await exposure.ToImageData();

                case Source.MonoAboveOneChunk:
                    return environment.CreateImageData(LargeMonoFrame.Value, LargeWidth, LargeHeight, 16, isBayered: false);

                default:
                    return environment.CreateImageData(MonoFrame.Value, Width, Height, 16, isBayered: false);
            }
        }

        /// <summary>
        /// Blanks the parts of a file that carry the time it was written and returns how many it found.
        /// </summary>
        internal static (byte[] Bytes, int Masked) MaskWriteTime(byte[] bytes, FileTypeEnum fileType) {
            var masked = 0;

            if (fileType == FileTypeEnum.FITS) {
                for (var card = 0; card + 80 <= bytes.Length; card += 80) {
                    var key = Encoding.ASCII.GetString(bytes, card, 8);
                    if (key == "CHECKSUM") {
                        Array.Fill(bytes, (byte)'#', card, 80);
                        masked++;
                    } else if (key == "DATASUM ") {
                        var comment = Array.IndexOf(bytes, (byte)'/', card, 80);
                        Array.Fill(bytes, (byte)'#', comment, card + 80 - comment);
                        masked++;
                    }
                }
            } else if (fileType == FileTypeEnum.XISF) {
                var text = Encoding.Latin1.GetString(bytes);
                var property = text.IndexOf("id=\"XISF:CreationTime\"", StringComparison.Ordinal);
                if (property >= 0) {
                    var start = text.IndexOf("value=\"", property, StringComparison.Ordinal) + "value=\"".Length;
                    var end = text.IndexOf('"', start);
                    Array.Fill(bytes, (byte)'#', start, end - start);
                    masked++;
                }
            }

            return (bytes, masked);
        }

        private static (string Size, string BitPix, int[] Pixels, string[] Cards) ReadCfitsio(string path) {
            using var reader = new CFitsioFITSReader(path);

            return (
                $"{reader.Width}x{reader.Height}",
                reader.BitPix.ToString(),
                reader.ReadAllPixels<int>(),
                reader.ReadHeader().HeaderCards
                    .Where(card => card.Key != "CHECKSUM")
                    .Select(card => card.Key == "DATASUM" ? $"DATASUM {card.Value}" : card.GetHeaderString())
                    .ToArray());
        }

        /// <summary>
        /// The metadata as the FITS header cards it produces, a complete and readable fingerprint.
        /// </summary>
        private static string[] HeaderCards(IImageData imageData) {
            var header = new FITSHeader(imageData.Properties.Width, imageData.Properties.Height);
            header.PopulateFromMetaData(imageData.MetaData);

            return header.HeaderCards.Select(card => card.GetHeaderString()).ToArray();
        }
    }
}
