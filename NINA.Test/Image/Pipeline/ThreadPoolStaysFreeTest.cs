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
using NINA.Image.Interfaces;
using NINA.Performance.Image;
using NINA.Performance.StarDetection;
using NUnit.Framework;
using System.Windows.Media;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// The internal guider needs a thread of the pool for most guide frames. It gets one at once while a light frame is
    /// processed, because no step of the pipeline runs its pixel loops on the pool.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ThreadPoolStaysFreeTest {
        private const int Width = 1920;
        private const int Height = 1200;

        public enum Step {
            Statistics,
            FlipCameraArray,
            Debayer,
            Stretch,
            DetectStarsMono,
            DetectStarsWithNoiseReduction,
            DetectStarsColour
        }

        [Test]
        public void AStep_FinishesWhileTheThreadPoolIsBusy([Values] Step step) {
            var run = Prepare(step);
            using var busy = new BusyThreadPool();

            var task = Task.Factory.StartNew(run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Assert.That(task.Wait(TimeSpan.FromSeconds(10)), Is.True, "the step waited for the thread pool");
        }

        private static Action Prepare(Step step) {
            switch (step) {
                case Step.Statistics:
                    var pixels = SyntheticFrames.Mono(Width, Height, 16, seed: 1);
                    return () => FastImageStatistics.BuildHistogram(pixels);

                case Step.FlipCameraArray:
                    var cameraArray = new int[Width, Height];
                    return () => FastFlip.TryFlipAndConvert(cameraArray, out _);

                case Step.Debayer:
                    var mosaic = Render(isBayered: true).Image;
                    return () => FastDebayer.TryDebayer(mosaic, saveColorChannels: true, saveLumChannel: true, SensorType.RGGB);

                case Step.Stretch:
                    var image = Render(isBayered: false).Image;
                    return () => FastStretch.Remap(image, new ColorRemappingGeneral(new ushort[ushort.MaxValue + 1]));

                case Step.DetectStarsMono:
                    var mono = Render(isBayered: false);
                    return () => DetectStars(mono, PixelFormats.Gray16);

                case Step.DetectStarsWithNoiseReduction:
                    var noisy = Render(isBayered: false);
                    return () => DetectStars(noisy, PixelFormats.Gray16, NoiseReductionEnum.High);

                case Step.DetectStarsColour:
                    var colour = Render(isBayered: true).Debayer(saveColorChannels: true, saveLumChannel: true, bayerPattern: SensorType.RGGB);
                    return () => DetectStars(colour, PixelFormats.Rgb48);

                default:
                    throw new ArgumentOutOfRangeException(nameof(step));
            }
        }

        private static IRenderedImage Render(bool isBayered) {
            var pixels = isBayered
                ? SyntheticFrames.Bayer(Width, Height, SensorType.RGGB, 16, seed: 2)
                : SyntheticFrames.Mono(Width, Height, 16, seed: 1);

            return new PipelineTestEnvironment().CreateImageData(pixels, Width, Height, 16, isBayered).RenderImage();
        }

        private static void DetectStars(IRenderedImage image, PixelFormat format, NoiseReductionEnum noiseReduction = NoiseReductionEnum.None) {
            var parameters = new StarDetectionParams { Sensitivity = StarSensitivityEnum.Normal, NoiseReduction = noiseReduction };
            var result = FastStarDetection.Detect(image, format, parameters, null, CancellationToken.None);

            Assert.That(result.DetectedStars, Is.GreaterThan(0));
        }
    }
}
