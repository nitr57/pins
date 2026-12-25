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
using NINA.Core.Interfaces;
using NINA.Core.Utility;
using NINA.Image.FileFormat;
using NINA.Image.FileFormat.FITS;
using NINA.Image.ImageAnalysis;
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Image.Pipeline;
using NINA.Profile.Interfaces;
using System.IO;

namespace NINA.Benchmark {

    public enum ImageSaveFormat {
        FitsLegacy,
        FitsCfitsio,
        Xisf,
        XisfLz4Shuffle
    }

    /// <summary>
    /// The result of one light frame, kept so the prepared image stays referenced until its save has finished, as in the application.
    /// </summary>
    public sealed record LightFrameResult(string Path, IImageStatistics Statistics, IRenderedImage Prepared, IStarDetectionAnalysis Analysis);

    /// <summary>
    /// Drives the image pipeline through its public entry points with the options of a fresh pins profile.
    /// </summary>
    /// <remarks>
    /// The profile and the pluggable behaviors are in-memory stand-ins; nothing reads or writes the user's profiles.
    /// Every call builds new image data, so no statistics or rendered image cached by an earlier call is reused.
    /// </remarks>
    public sealed class ImagePipelineWorkload {
        public const string ScratchDirectoryVariable = "PINS_BENCH_SCRATCH_DIR";

        private static ImagePipelineWorkload? shared;

        private readonly Profile.Profile profile = new();
        private readonly IProfileService profileService;

        private ImagePipelineWorkload() {
            var scratch = Path.GetFullPath(Environment.GetEnvironmentVariable(ScratchDirectoryVariable)
                ?? Path.Combine("TestResults", "image-pipeline", "scratch"));

            // Saves land directly in <scratch>/PlateSolver, where SaveDurability skips the per-frame fsync: that flush
            // only measures the disk and costs both pipelines the same. Set before the logger starts, so its log file
            // is written below the scratch directory as well.
            CoreUtil.APPLICATIONTEMPPATH = scratch;
            SaveDirectory = Path.Combine(scratch, "PlateSolver");
            Directory.CreateDirectory(SaveDirectory);
            Logger.SetLogLevel(LogLevelEnum.WARNING);

            profileService = BenchmarkGetterProxy.Create<IProfileService>("get_ActiveProfile", profile);
            var starDetection = BenchmarkGetterProxy.Create<IPluggableBehaviorSelector<IStarDetection>>("GetBehavior", new StarDetection());
            var starAnnotator = BenchmarkGetterProxy.Create<IPluggableBehaviorSelector<IStarAnnotator>>("GetBehavior", new StarAnnotator());

            ImageDataFactory = new ImageDataFactory(profileService, starDetection, starAnnotator);
            ExposureDataFactory = new ExposureDataFactory(ImageDataFactory, profileService, starDetection, starAnnotator);
        }

        public static ImagePipelineWorkload Shared => shared ??= new ImagePipelineWorkload();

        public IImageDataFactory ImageDataFactory { get; }

        public ExposureDataFactory ExposureDataFactory { get; }

        public string SaveDirectory { get; }

        private IImageSettings Settings => profile.ImageSettings;

        public ImageMetaData CreateMetaData(BenchmarkFrame frame) {
            var metaData = new ImageMetaData();
            metaData.Image.ImageType = "LIGHT";
            metaData.Image.ExposureTime = 300;
            metaData.Image.ExposureNumber = 1;
            metaData.Image.ExposureStart = new DateTime(2026, 12, 19, 22, 0, 0, DateTimeKind.Utc);
            metaData.Camera.PixelSize = frame.PixelSize;
            metaData.Camera.SensorType = frame.SensorType;
            metaData.Telescope.FocalLength = frame.FocalLength;

            return metaData;
        }

        /// <summary>
        /// Wraps the frame the way the native camera drivers (ZWO, QHY, ToupTek, Atik) hand over their buffer.
        /// </summary>
        public Task<IImageData> CreateImageData(BenchmarkFrame frame) {
            var exposureData = ExposureDataFactory.CreateImageArrayExposureData(
                frame.Pixels,
                frame.Width,
                frame.Height,
                bitDepth: 16,
                frame.IsBayered,
                CreateMetaData(frame));

            return exposureData.ToImageData();
        }

        /// <summary>
        /// The ASCOM and Alpaca camera path: the driver's column-major <c>int[,]</c> is flipped into a flat array,
        /// through the same helper as <c>AscomCamera.DownloadExposure</c>.
        /// </summary>
        public Task<IImageData> CreateImageDataFromAscom(int[,] imageArray, BenchmarkFrame frame) {
            var exposureData = ImagePipeline.CreateFlipped2DExposureData(
                ExposureDataFactory,
                imageArray,
                bitDepth: 16,
                frame.IsBayered,
                CreateMetaData(frame));

            return exposureData.ToImageData();
        }

        /// <summary>
        /// The INDI camera path: the FITS blob the driver sent is decoded in memory.
        /// </summary>
        public Task<IImageData> CreateImageDataFromFitsBlob(byte[] blob, BenchmarkFrame frame) {
            return FITS.Load(blob, frame.IsBayered, ImageDataFactory, CancellationToken.None);
        }

        public static int[,] ToAscomArray(BenchmarkFrame frame) {
            var imageArray = new int[frame.Width, frame.Height];

            Parallel.For(0, frame.Width, x => {
                for (var y = 0; y < frame.Height; y++) {
                    imageArray[x, y] = frame.Pixels[y * frame.Width + x];
                }
            });

            return imageArray;
        }

        public byte[] ToFitsBlob(BenchmarkFrame frame) {
            var fits = new FITS(frame.Pixels, frame.Width, frame.Height);
            fits.PopulateHeaderCards(CreateMetaData(frame));

            using var stream = new MemoryStream();
            fits.Write(stream);

            return stream.ToArray();
        }

        /// <summary>
        /// Debayers with the channels ImageControlVM.PrepareImage keeps for an unlinked stretch and star detection.
        /// </summary>
        public IRenderedImage Debayer(IRenderedImage rendered, BenchmarkFrame frame) {
            return rendered.Debayer(
                saveColorChannels: Settings.UnlinkedStretch,
                saveLumChannel: Settings.DebayeredHFR,
                bayerPattern: frame.SensorType);
        }

        /// <summary>
        /// Renders the image data and debayers a colour frame, which is the input of the stretch.
        /// </summary>
        public IRenderedImage RenderForStretch(IImageData imageData, BenchmarkFrame frame) {
            var rendered = imageData.RenderImage();

            if (imageData.Properties.IsBayered && Settings.DebayerImage) {
                rendered = Debayer(rendered, frame);
            }

            return rendered;
        }

        public bool UsesUnlinkedStretch(BenchmarkFrame frame) {
            return frame.IsBayered && Settings.DebayerImage && Settings.UnlinkedStretch;
        }

        public Task<IRenderedImage> Stretch(IRenderedImage rendered, bool unlinked) {
            return rendered.Stretch(Settings.AutoStretchFactor, Settings.BlackClipping, unlinked);
        }

        public Task<IRenderedImage> DetectStars(IRenderedImage stretched, StarSensitivityEnum sensitivity) {
            return stretched.DetectStars(annotateImage: false, sensitivity, NoiseReductionEnum.None);
        }

        /// <summary>
        /// Builds the save options the way ImageSaveController does, from the profile; the XISF checksum stays at the profile's SHA-256.
        /// </summary>
        public FileSaveInfo CreateSaveInfo(ImageSaveFormat format) {
            var saveInfo = new FileSaveInfo(profileService) {
                FilePath = SaveDirectory,
                FilePattern = "$$IMAGETYPE$$_$$FRAMENR$$"
            };

            switch (format) {
                case ImageSaveFormat.FitsLegacy:
                    saveInfo.FileType = FileTypeEnum.FITS;
                    saveInfo.FITSUseLegacyWriter = true;
                    break;

                case ImageSaveFormat.FitsCfitsio:
                    saveInfo.FileType = FileTypeEnum.FITS;
                    saveInfo.FITSUseLegacyWriter = false;
                    saveInfo.FITSCompressionType = FITSCompressionTypeEnum.NONE;
                    break;

                case ImageSaveFormat.Xisf:
                    saveInfo.FileType = FileTypeEnum.XISF;
                    saveInfo.XISFCompressionType = XISFCompressionTypeEnum.NONE;
                    saveInfo.XISFByteShuffling = false;
                    break;

                case ImageSaveFormat.XisfLz4Shuffle:
                    saveInfo.FileType = FileTypeEnum.XISF;
                    saveInfo.XISFCompressionType = XISFCompressionTypeEnum.LZ4;
                    saveInfo.XISFByteShuffling = true;
                    break;
            }

            return saveInfo;
        }

        /// <summary>
        /// One light frame of a headless sequence with the profile defaults.
        /// </summary>
        /// <remarks>
        /// Mirrors TakeExposure.ProcessImageData: ImagingVM.PrepareImage runs on the thread pool while the sequence awaits
        /// the statistics, and ImageSaveController writes the file once the prepared image is ready.
        /// </remarks>
        public async Task<LightFrameResult> ProcessLightFrame(BenchmarkFrame frame) {
            var imageData = await CreateImageData(frame);

            var prepareTask = Task.Run(() => PrepareImage(imageData, frame));
            var statistics = await imageData.Statistics;
            var prepared = await prepareTask;

            var path = await imageData.SaveToDisk(CreateSaveInfo(ImageSaveFormat.FitsLegacy), CancellationToken.None);

            return new LightFrameResult(path, statistics, prepared, imageData.StarDetectionAnalysis);
        }

        // ImageControlVM.PrepareImage and ProcessImage for a light frame: stretch and star detection are always on.
        private async Task<IRenderedImage> PrepareImage(IImageData imageData, BenchmarkFrame frame) {
            var rendered = RenderForStretch(imageData, frame);
            var stretched = await Stretch(rendered, UsesUnlinkedStretch(frame));
            var processed = await stretched.DetectStars(Settings.AnnotateImage, Settings.StarSensitivity, Settings.NoiseReduction);

            // ImageControlVM.ProcessAndUpdateImage collects after every prepared image.
            GC.Collect();

            return processed;
        }
    }
}
