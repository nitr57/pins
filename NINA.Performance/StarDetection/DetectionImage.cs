#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using Accord.Imaging.Filters;
using NINA.Core.Enum;
using NINA.Image.ImageAnalysis;
using OpenCvSharp;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace NINA.Performance.StarDetection {

    /// <summary>
    /// Builds the 8-bit structure image that upstream's star detection runs its blob search on, with the same
    /// OpenCV calls but without the intermediate full-frame copies.
    /// </summary>
    internal static class DetectionImage {

        // Upstream runs AddWeighted over whole continuous planes, i.e. one row of width * height pixels. A build of
        // OpenCV may round differently in its SIMD body than in its scalar tail (the one for x64 doesn't). Bands that
        // start at a multiple of every SIMD width keep each pixel on the same side of that split.
        private const int ColourBandPixels = 64 * 1024;

        /// <summary>
        /// Gray16 to 8 bit as <see cref="ImageUtility.Convert16BppTo8Bpp"/>, read in place instead of copied first.
        /// </summary>
        public static Mat FromGray16(BitmapSource source) {
            using var lease = source.LeaseMat();
            var result = new Mat();

            try {
                lease.Mat.ConvertTo(result, MatType.CV_8UC1, 1.0 / 256.0);
            } catch {
                result.Dispose();
                throw;
            }

            // The source may pin the raw pixel array; it must outlive the conversion
            GC.KeepAlive(source);

            return result;
        }

        /// <summary>
        /// Rgb48 to 8-bit luminance as upstream's <c>Grayscale(0.2125, 0.7154, 0.0721)</c> followed by the 8-bit
        /// conversion, in bands instead of full-frame planes.
        /// </summary>
        public static unsafe Mat FromRgb48(BitmapSource source) {
            using var lease = source.LeaseMat();
            Mat rgb = lease.Mat;

            int columns = rgb.Cols;
            long total = (long)rgb.Rows * columns;
            nint data = rgb.Data;
            long step = rgb.Step();
            var result = new Mat(rgb.Rows, columns, MatType.CV_8UC1);
            nint resultData = result.Data;
            int bands = (int)((total + ColourBandPixels - 1) / ColourBandPixels);

            try {
                Parallel.For(
                    0,
                    bands,
                    PixelLoops.Options,
                    () => new ColourBand(),
                    (band, _, buffers) => {
                        long start = (long)band * ColourBandPixels;
                        int length = (int)Math.Min(ColourBandPixels, total - start);

                        buffers.Split(data, step, columns, start, length);
                        buffers.ToGray8(resultData + (nint)start, length);

                        return buffers;
                    },
                    buffers => buffers.Dispose());
            } catch (AggregateException e) {
                result.Dispose();

                // Upstream converts on one thread, so its exceptions arrive unwrapped
                ExceptionDispatchInfo.Throw(e.InnerExceptions[0]);
                throw;
            }

            GC.KeepAlive(source);

            return result;
        }

        /// <summary>
        /// Upstream's <c>StarDetection.ReduceNoise</c>, which only blurs frames wider than 1552 px.
        /// </summary>
        public static Mat ReduceNoise(Mat image, NoiseReductionEnum noiseReduction) {
            if (image.Width <= FastStarDetection.MaxWidth) {
                return image;
            }

            Mat result;

            if (noiseReduction == NoiseReductionEnum.Median) {
                result = new Mat();

                try {
                    Cv2.MedianBlur(image, result, 3);
                } catch {
                    result.Dispose();
                    throw;
                }
            } else {
                var radial = noiseReduction switch {
                    NoiseReductionEnum.High => 2,
                    NoiseReductionEnum.Highest => 3,
                    _ => 1
                };

                var blur = new FastGaussianBlur(new System.Drawing.Bitmap(image));
                LoopOptions(blur).TaskScheduler = PixelLoops.Options.TaskScheduler;

                // The returned bitmap only wraps its Mat
                result = blur.Process(radial);
            }

            image.Dispose();

            return result;
        }

        /// <summary>
        /// The options of the parallel loops in NINA's blur, which keeps them private and runs them on the thread pool.
        /// </summary>
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_pOptions")]
        private static extern ref ParallelOptions LoopOptions(FastGaussianBlur blur);

        /// <summary>
        /// <see cref="DetectionUtility.ResizeForDetection"/> on the Mat.
        /// </summary>
        public static Mat ResizeForDetection(Mat image, double resizeFactor) {
            if (image.Width <= FastStarDetection.MaxWidth) {
                return image;
            }

            var resized = new Mat();
            var size = new Size((int)Math.Floor(image.Width * resizeFactor), (int)Math.Floor(image.Height * resizeFactor));

            try {
                Cv2.Resize(image, resized, size, 0, 0, InterpolationFlags.Cubic);
            } catch {
                resized.Dispose();
                throw;
            }

            image.Dispose();

            return resized;
        }

        /// <summary>
        /// Upstream's <c>StarDetection.PrepareForStructureDetection</c>: edges, global threshold, dilation.
        /// </summary>
        public static void PrepareForStructureDetection(Mat image, NoiseReductionEnum noiseReduction, CancellationToken token) {
            if (noiseReduction == NoiseReductionEnum.None || noiseReduction == NoiseReductionEnum.Median) {
                // CannyEdgeDetector(10, 80) without its copy of the image
                using var blurred = new Mat();
                Cv2.GaussianBlur(image, blurred, new Size(5, 5), 1.4);
                Cv2.Canny(blurred, image, 10, 80);
            } else {
                new NoBlurCannyEdgeDetector(10, 80).ApplyInPlace(new System.Drawing.Bitmap(image));
            }

            token.ThrowIfCancellationRequested();

            // OpenCV's binary threshold is strict, upstream's SIS threshold is not, hence the half step
            Cv2.Threshold(image, image, SisThreshold(image) - 0.5, 255, ThresholdTypes.Binary);

            token.ThrowIfCancellationRequested();

            using (var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3))) {
                Cv2.Dilate(image, image, kernel);
            }

            token.ThrowIfCancellationRequested();
        }

        /// <summary>
        /// The threshold of the compat <see cref="SISThreshold"/> in one integer pass instead of seven float images.
        /// </summary>
        /// <remarks>
        /// Upstream sums max(|dI/dx|, |dI/dy|) and its product with I over the interior in float images, with
        /// double accumulation. Every term is an integer below 2^24, so those sums are exact and equal the
        /// integer sums here.
        /// </remarks>
        public static unsafe double SisThreshold(Mat gray) {
            int width = gray.Cols;
            int height = gray.Rows;

            if (width < 3 || height < 3) {
                return 0;
            }

            nint data = gray.Data;
            long step = gray.Step();
            long weightTotal = 0;
            long weightedTotal = 0;
            var gate = new object();

            Parallel.For(
                1,
                height - 1,
                PixelLoops.Options,
                () => (Weights: 0L, Weighted: 0L),
                (y, _, sums) => {
                    byte* above = (byte*)(data + (nint)((y - 1) * step));
                    byte* row = (byte*)(data + (nint)(y * step));
                    byte* below = (byte*)(data + (nint)((y + 1) * step));

                    for (int x = 1; x < width - 1; x++) {
                        int weight = Math.Max(Math.Abs(row[x + 1] - row[x - 1]), Math.Abs(below[x] - above[x]));
                        sums.Weights += weight;
                        sums.Weighted += (long)weight * row[x];
                    }

                    return sums;
                },
                sums => {
                    lock (gate) {
                        weightTotal += sums.Weights;
                        weightedTotal += sums.Weighted;
                    }
                });

            return weightTotal == 0 ? 0 : Math.Floor((double)weightedTotal / weightTotal);
        }

        /// <summary>
        /// Per-worker planes for one band of <see cref="FromRgb48"/>.
        /// </summary>
        private sealed class ColourBand : IDisposable {
            private readonly Mat channel0 = new(1, ColourBandPixels, MatType.CV_16UC1);
            private readonly Mat channel1 = new(1, ColourBandPixels, MatType.CV_16UC1);
            private readonly Mat channel2 = new(1, ColourBandPixels, MatType.CV_16UC1);
            private readonly Mat weighted = new(1, ColourBandPixels, MatType.CV_16UC1);
            private readonly Mat gray = new(1, ColourBandPixels, MatType.CV_16UC1);

            /// <summary>
            /// Copies the pixels [start, start + length) of the interleaved image into the three planes.
            /// </summary>
            public unsafe void Split(nint data, long step, int columns, long start, int length) {
                ushort* c0 = (ushort*)channel0.Data;
                ushort* c1 = (ushort*)channel1.Data;
                ushort* c2 = (ushort*)channel2.Data;
                long y = start / columns;
                int x = (int)(start % columns);
                ushort* row = (ushort*)(data + (nint)(y * step));

                for (int i = 0; i < length; i++) {
                    c0[i] = row[3 * x];
                    c1[i] = row[(3 * x) + 1];
                    c2[i] = row[(3 * x) + 2];

                    if (++x == columns) {
                        x = 0;
                        y++;
                        row = (ushort*)(data + (nint)(y * step));
                    }
                }
            }

            /// <summary>
            /// The two AddWeighted calls of the compat Grayscale filter and the 8-bit conversion of the first
            /// <paramref name="length"/> pixels, into <paramref name="destination"/>.
            /// </summary>
            public void ToGray8(nint destination, int length) {
                var range = new Rect(0, 0, length, 1);

                using var c0 = new Mat(channel0, range);
                using var c1 = new Mat(channel1, range);
                using var c2 = new Mat(channel2, range);
                using var w = new Mat(weighted, range);
                using var g = new Mat(gray, range);
                using var target = Mat.FromPixelData(1, length, MatType.CV_8UC1, destination);

                // Memory channel 2 is "red" to the compat filter, which assumes BGR order
                Cv2.AddWeighted(c2, 0.2125, c1, 0.7154, 0.0, w);
                Cv2.AddWeighted(w, 1.0, c0, 0.0721, 0.0, g);
                g.ConvertTo(target, MatType.CV_8UC1, 1.0 / 256.0);
            }

            public void Dispose() {
                channel0.Dispose();
                channel1.Dispose();
                channel2.Dispose();
                weighted.Dispose();
                gray.Dispose();
            }
        }
    }
}
