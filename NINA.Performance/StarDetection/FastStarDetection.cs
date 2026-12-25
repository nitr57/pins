#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using Accord.Imaging;
using NINA.Core.Enum;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Image.ImageAnalysis;
using NINA.Image.Interfaces;
using OpenCvSharp;
using System;
using System.Linq;
using System.Threading;
using System.Windows.Media;

namespace NINA.Performance.StarDetection {

    /// <summary>
    /// The upstream star detection (<see cref="NINA.Image.ImageAnalysis.StarDetection.Detect"/>) without its
    /// full-frame copies and per-pixel allocations, with identical results.
    /// </summary>
    /// <remarks>
    /// The structure, the Info and Warning messages and the progress reports follow upstream step by step; the
    /// <see cref="MyStopWatch"/> timings in the trace log do not. The image preparation is in
    /// <see cref="DetectionImage"/>, the star measurement in <see cref="StarIdentification"/>.
    /// </remarks>
    internal static class FastStarDetection {
        public const int MaxWidth = 1552;

        /// <summary>
        /// Whether the pins implementation covers the input. Upstream branches on <paramref name="pf"/>, not on
        /// the image's own format, so any other combination keeps the upstream conversions and their results.
        /// </summary>
        public static bool Supports(IRenderedImage image, PixelFormat pf) {
            var format = image?.Image?.Format;

            return pf == PixelFormats.Rgb48 ? format == PixelFormats.Rgb48 : format == PixelFormats.Gray16;
        }

        public static StarDetectionResult Detect(IRenderedImage image, PixelFormat pf, StarDetectionParams p, IProgress<ApplicationStatus> progress, CancellationToken token) {
            var result = new StarDetectionResult();
            Mat detectionImage = null;

            try {
                using (MyStopWatch.Measure()) {
                    progress?.Report(new ApplicationStatus() { Status = "Preparing image for star detection" });

                    var state = DetectionState.Create(image, p);
                    detectionImage = pf == PixelFormats.Rgb48
                        ? DetectionImage.FromRgb48(image.Image)
                        : DetectionImage.FromGray16(image.Image);

                    token.ThrowIfCancellationRequested();

                    if (p.NoiseReduction != NoiseReductionEnum.None) {
                        detectionImage = DetectionImage.ReduceNoise(detectionImage, p.NoiseReduction);
                    }

                    detectionImage = DetectionImage.ResizeForDetection(detectionImage, state.ResizeFactor);

                    DetectionImage.PrepareForStructureDetection(detectionImage, p.NoiseReduction, token);

                    progress?.Report(new ApplicationStatus() { Status = "Detecting structures" });

                    var blobCounter = new BlobCounter();
                    blobCounter.ProcessImage(new System.Drawing.Bitmap(detectionImage));

                    token.ThrowIfCancellationRequested();

                    progress?.Report(new ApplicationStatus() { Status = "Analyzing stars" });

                    var detectionSize = new System.Drawing.Size(detectionImage.Width, detectionImage.Height);
                    result.StarList = StarIdentification.IdentifyStars(p, state, blobCounter, detectionSize, result, token, out var detectedStars);

                    token.ThrowIfCancellationRequested();

                    if (result.StarList.Count > 0) {
                        var validHfrValues = result.StarList.Select(star => star.HFR).Where(hfr => !double.IsNaN(hfr)).ToList();
                        result.DetectedStars = detectedStars;

                        if (validHfrValues.Count > 0) {
                            var mean = validHfrValues.Average();
                            var stdDev = 0d;
                            if (validHfrValues.Count > 1) {
                                stdDev = Math.Sqrt(validHfrValues.Sum(hfr => (hfr - mean) * (hfr - mean)) / (validHfrValues.Count - 1));
                            }

                            var validFwhmValues = result.StarList.Select(star => star.FWHM).Where(fwhm => !double.IsNaN(fwhm)).ToList();
                            var averageFwhm = validFwhmValues.Count > 0 ? validFwhmValues.Average() : double.NaN;
                            var validEccentricities = result.StarList.Select(star => star.Eccentricity).Where(ecc => !double.IsNaN(ecc)).ToList();
                            var averageEccentricity = validEccentricities.Count > 0 ? validEccentricities.Average() : double.NaN;

                            Logger.Info($"Average HFR: {mean}, Average FWHM: {averageFwhm}, Average Eccentricity: {averageEccentricity}, HFR σ: {stdDev}, Detected Stars {detectedStars}, Sensitivity {p.Sensitivity}, ResizeFactor: {Math.Round(state.ResizeFactor, 2)}");

                            result.AverageHFR = mean;
                            result.AverageFWHM = averageFwhm;
                            result.AverageEccentricity = averageEccentricity;
                            result.HFRStdDev = stdDev;
                        }
                    }
                }
            } catch (OperationCanceledException) {
            } finally {
                progress?.Report(new ApplicationStatus() { Status = string.Empty });
                detectionImage?.Dispose();
            }

            return result;
        }
    }
}
