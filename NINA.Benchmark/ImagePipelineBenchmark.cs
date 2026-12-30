#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using NINA.Core.Enum;
using NINA.Image.Interfaces;
using NINA.Image.Pipeline;
using System.IO;

namespace NINA.Benchmark {

    /// <summary>
    /// A short in-process job for operations that take from tens of milliseconds to seconds on a 61 MP frame.
    /// </summary>
    /// <remarks>
    /// The benchmarks run in the host process, so the native libraries staged next to NINA.Benchmark load; the child
    /// project BenchmarkDotNet would otherwise generate does not contain them. One invocation per iteration lets
    /// every iteration start from freshly built inputs.
    /// </remarks>
    public sealed class ImagePipelineBenchmarkConfig : ManualConfig {

        public ImagePipelineBenchmarkConfig() {
            AddJob(Job.Default
                .WithToolchain(new InProcessEmitToolchain(TimeSpan.FromMinutes(15), logOutput: true))
                .WithStrategy(RunStrategy.Monitoring)
                .WithLaunchCount(1)
                .WithWarmupCount(2)
                .WithIterationCount(15)
                .WithInvocationCount(1)
                .WithUnrollFactor(1)
                .WithId("ImagePipeline"));
            AddColumn(StatisticColumn.Median, StatisticColumn.Min, StatisticColumn.Max);
        }
    }

    /// <summary>
    /// Measures each image pipeline stage, before (<see cref="Optimized"/> false: the upstream code) and after (true: the pins pipeline).
    /// </summary>
    /// <remarks>
    /// Each measured call works on new image data inside the <see cref="ImagePipeline.Use"/> scope: image data computes its
    /// statistics once, with the pipeline selected when they are first requested, and a rendered image keeps the pipeline
    /// that rendered it. Iteration setups build the input a stage receives in the application, under the same setting,
    /// outside the measurement.
    /// </remarks>
    public abstract class ImagePipelineBenchmarkBase {
        protected ImagePipelineWorkload workload = null!;
        protected BenchmarkFrame frame = null!;
        protected IImageData? imageData;
        protected IRenderedImage? rendered;
        protected object? result;
        protected string? savedPath;

        private ulong inputChecksum;

        [Params(false, true)]
        public bool Optimized { get; set; }

        protected abstract string FrameName { get; }

        [GlobalSetup]
        public void Setup() {
            workload = ImagePipelineWorkload.Shared;
            frame = BenchmarkFrames.Get(FrameName, workload.ImageDataFactory);
            inputChecksum = frame.Checksum();
        }

        [GlobalCleanup]
        public void VerifyInputUnchanged() {
            if (frame.Checksum() != inputChecksum) {
                throw new InvalidOperationException($"{FrameName}: the pipeline modified the shared input frame.");
            }
        }

        // Releases the iteration's images before the next setup builds new ones, which keeps a 61 MP colour frame to one set in memory.
        [IterationCleanup]
        public void ReleaseIteration() {
            if (savedPath != null) {
                File.Delete(savedPath);
            }

            imageData = null;
            rendered = null;
            result = null;
            savedPath = null;
        }

        protected IDisposable Pipeline() {
            return ImagePipeline.Use(Optimized);
        }

        protected IImageData NewImageData() {
            return workload.CreateImageData(frame).GetAwaiter().GetResult();
        }

        // The application has awaited the statistics by the time it stretches or saves a frame.
        protected IImageData NewImageDataWithStatistics() {
            var data = NewImageData();
            data.Statistics.Task.GetAwaiter().GetResult();

            return data;
        }
    }

    /// <summary>
    /// The stages every frame passes, the camera entry points, and one complete light frame.
    /// </summary>
    [Config(typeof(ImagePipelineBenchmarkConfig))]
    [MemoryDiagnoser]
    public class ImagePipelineBenchmark : ImagePipelineBenchmarkBase {
        private int[,] ascomArray = null!;
        private byte[] fitsBlob = null!;

        [ParamsSource(nameof(Frames))]
        public string Frame { get; set; } = "";

        public static IEnumerable<string> Frames => BenchmarkFrames.All();

        protected override string FrameName => Frame;

        [GlobalSetup(Target = nameof(AscomToImageData))]
        public void SetupAscom() {
            Setup();
            ascomArray = ImagePipelineWorkload.ToAscomArray(frame);
        }

        [GlobalSetup(Target = nameof(IndiFitsBlobToImageData))]
        public void SetupIndi() {
            Setup();
            fitsBlob = workload.ToFitsBlob(frame);
        }

        [IterationSetup(Target = nameof(Stretch))]
        public void PrepareStretch() {
            using var scope = Pipeline();

            rendered = workload.RenderForStretch(NewImageDataWithStatistics(), frame);
        }

        [IterationSetup(Targets = [nameof(DetectStarsNormal), nameof(DetectStarsHigh)])]
        public void PrepareStarDetection() {
            using var scope = Pipeline();

            var display = workload.RenderForStretch(NewImageDataWithStatistics(), frame);
            rendered = workload.Stretch(display, workload.UsesUnlinkedStretch(frame)).GetAwaiter().GetResult();
        }

        [IterationSetup(Targets = [nameof(SaveFitsLegacy), nameof(SaveFitsCfitsio), nameof(SaveXisf), nameof(SaveXisfLz4Shuffle)])]
        public void PrepareSave() {
            using var scope = Pipeline();

            imageData = NewImageDataWithStatistics();
        }

        [Benchmark]
        public async Task Statistics() {
            using var scope = Pipeline();

            var data = await workload.CreateImageData(frame);
            result = await data.Statistics;
        }

        [Benchmark]
        public async Task Render() {
            using var scope = Pipeline();

            var data = await workload.CreateImageData(frame);
            result = data.RenderImage();
        }

        /// <summary>
        /// Linked stretch of the rendered image; a colour frame is debayered first, as in the application.
        /// </summary>
        [Benchmark]
        public async Task Stretch() {
            using var scope = Pipeline();

            result = await workload.Stretch(rendered!, unlinked: false);
        }

        /// <summary>
        /// Detection without annotation or noise reduction on the stretched image; a colour frame is debayered and stretched unlinked first.
        /// </summary>
        [Benchmark]
        public Task DetectStarsNormal() {
            return DetectStars(StarSensitivityEnum.Normal);
        }

        [Benchmark]
        public Task DetectStarsHigh() {
            return DetectStars(StarSensitivityEnum.High);
        }

        [Benchmark]
        public Task SaveFitsLegacy() {
            return Save(ImageSaveFormat.FitsLegacy);
        }

        [Benchmark]
        public Task SaveFitsCfitsio() {
            return Save(ImageSaveFormat.FitsCfitsio);
        }

        [Benchmark]
        public Task SaveXisf() {
            return Save(ImageSaveFormat.Xisf);
        }

        [Benchmark]
        public Task SaveXisfLz4Shuffle() {
            return Save(ImageSaveFormat.XisfLz4Shuffle);
        }

        [Benchmark]
        public async Task AscomToImageData() {
            using var scope = Pipeline();

            result = await workload.CreateImageDataFromAscom(ascomArray, frame);
        }

        [Benchmark]
        public async Task IndiFitsBlobToImageData() {
            using var scope = Pipeline();

            result = await workload.CreateImageDataFromFitsBlob(fitsBlob, frame);
        }

        /// <summary>
        /// Statistics, render, debayer, stretch, star detection and the FITS save of one light frame with the profile defaults.
        /// </summary>
        [Benchmark]
        public async Task LightFrame() {
            using var scope = Pipeline();

            var lightFrame = await workload.ProcessLightFrame(frame);
            savedPath = lightFrame.Path;
            result = lightFrame;
        }

        private async Task DetectStars(StarSensitivityEnum sensitivity) {
            using var scope = Pipeline();

            var detected = await workload.DetectStars(rendered!, sensitivity);
            result = detected;

            // A synthetic frame without detections would benchmark an empty pass.
            if (frame.SeededStars > 0 && detected.RawImageData.StarDetectionAnalysis.DetectedStars <= 0) {
                throw new InvalidOperationException($"{Frame}: star detection found no stars.");
            }
        }

        private async Task Save(ImageSaveFormat format) {
            using var scope = Pipeline();

            savedPath = await imageData!.SaveToDisk(workload.CreateSaveInfo(format), CancellationToken.None);
        }
    }

    /// <summary>
    /// The stages only a colour (Bayer) frame passes.
    /// </summary>
    [Config(typeof(ImagePipelineBenchmarkConfig))]
    [MemoryDiagnoser]
    public class ImagePipelineBayerBenchmark : ImagePipelineBenchmarkBase {

        [ParamsSource(nameof(Frames))]
        public string Frame { get; set; } = "";

        public static IEnumerable<string> Frames => BenchmarkFrames.Bayered();

        protected override string FrameName => Frame;

        [IterationSetup(Target = nameof(Debayer))]
        public void PrepareDebayer() {
            using var scope = Pipeline();

            rendered = NewImageData().RenderImage();
        }

        [IterationSetup(Target = nameof(StretchUnlinked))]
        public void PrepareUnlinkedStretch() {
            using var scope = Pipeline();

            rendered = workload.RenderForStretch(NewImageDataWithStatistics(), frame);
        }

        /// <summary>
        /// Debayers with the colour and luminance channels the default profile keeps.
        /// </summary>
        [Benchmark]
        public void Debayer() {
            using var scope = Pipeline();

            result = workload.Debayer(rendered!, frame);
        }

        /// <summary>
        /// Unlinked stretch of the debayered image; it computes the statistics of each colour channel itself.
        /// </summary>
        [Benchmark]
        public async Task StretchUnlinked() {
            using var scope = Pipeline();

            result = await workload.Stretch(rendered!, unlinked: true);
        }
    }
}
