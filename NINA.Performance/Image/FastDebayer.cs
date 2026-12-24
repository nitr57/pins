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
using NINA.Core.Utility;
using NINA.Image.ImageData;
using OpenCvSharp;
using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace NINA.Performance.Image {

    /// <summary>
    /// Demosaics a Gray16 Bayer image in one parallel pass, bit-identical to <see cref="NINA.Image.ImageAnalysis.ImageUtility.Debayer(BitmapSource, System.Drawing.Imaging.PixelFormat, bool, bool, SensorType)"/>.
    /// </summary>
    /// <remarks>
    /// Like upstream, every output channel is the mean of the samples of that colour in the 3×3
    /// neighbourhood, clipped at the image edges, rounded down. Upstream copies the source into a
    /// new bitmap, demosaics into a zero-filled second one, divides three times per pixel and copies
    /// the result into a third buffer before it extracts the planes. This pass reads the source in
    /// place, writes the result and the planes directly and divides by multiplying.
    /// </remarks>
    internal static class FastDebayer {
        private const int RowsPerBand = 64;

        // Plugins debayer on schedulers with threads of their own, as the HocusFocus analysis does. By default Parallel.For
        // would leave them for the thread pool and wait for it.
        private static ParallelOptions OnCurrentScheduler => new() { TaskScheduler = TaskScheduler.Current };

        /// <summary>
        /// Debayers the image, or returns <see langword="null"/> for input that only upstream handles.
        /// </summary>
        public static unsafe DebayeredImageData TryDebayer(BitmapSource source, bool saveColorChannels, bool saveLumChannel, SensorType bayerPattern) {
            var pattern = EffectivePattern(bayerPattern);

            if (pattern == null) {
                return null;
            }

            using (MyStopWatch.Measure()) {
                using var lease = source.LeaseMat();
                Mat sourceMat = lease.Mat;

                int rows = sourceMat.Rows;
                int columns = sourceMat.Cols;

                // A single row or column leaves a colour without samples; upstream throws DivideByZeroException there.
                // Two pixels need no interior pass, which upstream runs anyway and reads past the row
                if (sourceMat.Type() != MatType.CV_16UC1 || rows < 2 || columns < 2) {
                    return null;
                }

                Logger.Debug($"Debayering pattern {bayerPattern}");

                var planes = CreatePlanes(rows * columns, saveColorChannels, saveLumChannel);
                var sites = CreateSites(pattern);

                // Every sample is written below, so the buffer needs no clearing
                var resultMat = new Mat(rows, columns, MatType.CV_16UC3);

                try {
                    var image = new Frame(
                        source: sourceMat.Data,
                        sourceStep: sourceMat.Step(),
                        result: resultMat.Data,
                        resultStep: resultMat.Step(),
                        rows: rows,
                        columns: columns,
                        pattern: pattern);

                    fixed (ushort* lum = planes?.Lum)
                    fixed (ushort* red = planes?.Red)
                    fixed (ushort* green = planes?.Green)
                    fixed (ushort* blue = planes?.Blue) {
                        var output = new Planes(
                            lum: saveLumChannel ? (nint)lum : 0,
                            red: saveColorChannels ? (nint)red : 0,
                            green: saveColorChannels ? (nint)green : 0,
                            blue: saveColorChannels ? (nint)blue : 0);

                        Parallel.For(0, (rows + RowsPerBand - 1) / RowsPerBand, OnCurrentScheduler, band => {
                            int lastRow = Math.Min(rows, (band + 1) * RowsPerBand);

                            for (int y = band * RowsPerBand; y < lastRow; y++) {
                                DemosaicRow(image, sites, y);
                                output.Extract(image, y);
                            }
                        });
                    }
                } catch {
                    resultMat.Dispose();
                    throw;
                }

                // The source bitmap may pin the raw pixel array; it must outlive the pass
                GC.KeepAlive(source);

                var imageSource = new BitmapSource(resultMat, foreignMat: false);
                imageSource.Freeze();
                PipelineTrace.Ran(PipelineStage.Debayer);

                return new DebayeredImageData {
                    ImageSource = imageSource,
                    Data = planes
                };
            }
        }

        /// <summary>
        /// Writes the luminance plane that <see cref="TryDebayer"/> saves, without building the colour image.
        /// </summary>
        /// <param name="target">Start of the first output row: ushort samples, or float samples when <paramref name="scale"/> is set.</param>
        /// <param name="scale">Factor for float output: each sample is <c>(float)luminance * (float)scale</c>.</param>
        /// <returns><see langword="false"/> for input that only upstream handles; nothing was written then.</returns>
        public static unsafe bool TryLuminance(nint source, long sourceStep, int rows, int columns, SensorType bayerPattern, nint target, long targetStep, double? scale) {
            var pattern = EffectivePattern(bayerPattern);

            if (pattern == null || rows < 2 || columns < 2) {
                return false;
            }

            var sites = CreateSites(pattern);
            bool asFloat = scale.HasValue;
            float factor = (float)scale.GetValueOrDefault();

            Parallel.For(0, (rows + RowsPerBand - 1) / RowsPerBand, OnCurrentScheduler, band => {
                int lastRow = Math.Min(rows, (band + 1) * RowsPerBand);
                var rowBuffer = ArrayPool<ushort>.Shared.Rent(columns * 3);

                try {
                    fixed (ushort* row = rowBuffer) {
                        // A step of 0 makes every result row land in this band's buffer
                        var image = new Frame(source, sourceStep, (nint)row, 0, rows, columns, pattern);

                        for (int y = band * RowsPerBand; y < lastRow; y++) {
                            DemosaicRow(image, sites, y);

                            nint targetRow = target + (nint)(y * targetStep);

                            for (int x = 0; x < columns; x++) {
                                // As Planes.Extract: integer division by 3 matches upstream's truncated (r + g + b) / 3.0
                                ushort luminance = (ushort)((row[x * 3] + row[x * 3 + 1] + row[x * 3 + 2]) / 3);

                                if (asFloat) {
                                    ((float*)targetRow)[x] = luminance * factor;
                                } else {
                                    ((ushort*)targetRow)[x] = luminance;
                                }
                            }
                        }
                    }
                } finally {
                    ArrayPool<ushort>.Shared.Return(rowBuffer);
                }
            });

            PipelineTrace.Ran(PipelineStage.Luminance);

            return true;
        }

        /// <summary>
        /// The memory channel of each position in the 2×2 Bayer cell, as the upstream filter applies it.
        /// </summary>
        /// <remarks>
        /// ImageUtility.Debayer hands the compat BayerFilter a flipped table that the filter flips
        /// back, so the layout in effect reads like the SensorType name, row by row.
        /// </remarks>
        private static int[,] EffectivePattern(SensorType bayerPattern) {
            const int R = RGB.R, G = RGB.G, B = RGB.B;

            return bayerPattern switch {
                SensorType.RGGB => new[,] { { R, G }, { G, B } },
                SensorType.RGBG => new[,] { { R, G }, { B, G } },
                SensorType.GRGB => new[,] { { G, R }, { G, B } },
                SensorType.GRBG => new[,] { { G, R }, { B, G } },
                SensorType.GBGR => new[,] { { G, B }, { G, R } },
                SensorType.GBRG => new[,] { { G, B }, { R, G } },
                SensorType.BGRG => new[,] { { B, G }, { R, G } },
                SensorType.BGGR => new[,] { { B, G }, { G, R } },
                _ => null
            };
        }

        /// <summary>
        /// Allocates the planes exactly as BayerFilter16bpp does: unused planes are empty, no planes give null.
        /// </summary>
        private static LRGBArrays CreatePlanes(int pixelCount, bool saveColorChannels, bool saveLumChannel) {
            if (!saveColorChannels && !saveLumChannel) {
                return null;
            }

            // Every element is written by the pass
            ushort[] Plane(bool used) {
                return used ? GC.AllocateUninitializedArray<ushort>(pixelCount) : Array.Empty<ushort>();
            }

            return new LRGBArrays(
                Plane(saveLumChannel),
                Plane(saveColorChannels),
                Plane(saveColorChannels),
                Plane(saveColorChannels));
        }

        private static Site[] CreateSites(int[,] pattern) {
            var sites = new Site[4];

            for (int py = 0; py < 2; py++) {
                for (int px = 0; px < 2; px++) {
                    sites[(py << 1) | px] = new Site(
                        center: pattern[py, px],
                        horizontal: pattern[py, 1 - px],
                        vertical: pattern[1 - py, px],
                        diagonal: pattern[1 - py, 1 - px]);
                }
            }

            return sites;
        }

        private static unsafe void DemosaicRow(in Frame image, Site[] sites, int y) {
            if (y == 0 || y == image.Rows - 1) {
                for (int x = 0; x < image.Columns; x++) {
                    image.DemosaicClipped(x, y);
                }

                return;
            }

            ushort* top = image.SourceRow(y - 1);
            ushort* middle = image.SourceRow(y);
            ushort* bottom = image.SourceRow(y + 1);
            ushort* result = image.ResultRow(y);

            Site evenSite = sites[(y & 1) << 1];
            Site oddSite = sites[((y & 1) << 1) | 1];

            image.DemosaicClipped(0, y);

            for (int x = 1; x < image.Columns - 1; x++) {
                // The window of every interior pixel splits into four groups of one Bayer position each
                int center = middle[x];
                int horizontal = middle[x - 1] + middle[x + 1];
                int vertical = top[x] + bottom[x];
                int diagonal = top[x - 1] + top[x + 1] + bottom[x - 1] + bottom[x + 1];

                if ((x & 1) == 0) {
                    evenSite.Write(result + x * 3, center, horizontal, vertical, diagonal);
                } else {
                    oddSite.Write(result + x * 3, center, horizontal, vertical, diagonal);
                }
            }

            image.DemosaicClipped(image.Columns - 1, y);
        }

        /// <summary>
        /// One position of the 2×2 Bayer cell: which channel each group of its 3×3 window feeds, and how to average.
        /// </summary>
        private readonly struct Site {
            // All bits set where a group (center, horizontal pair, vertical pair, four diagonals) feeds memory channel 0, 1 or 2
            private readonly int center0, center1, center2;
            private readonly int horizontal0, horizontal1, horizontal2;
            private readonly int vertical0, vertical1, vertical2;
            private readonly int diagonal0, diagonal1, diagonal2;

            // ceil(2^32 / count): for sums below 2^20 and counts up to 9, (sum * this) >> 32 equals sum / count
            private readonly ulong reciprocal0, reciprocal1, reciprocal2;

            public Site(int center, int horizontal, int vertical, int diagonal) {
                int Mask(int group, int channel) {
                    return group == channel ? -1 : 0;
                }

                center0 = Mask(center, 0);
                center1 = Mask(center, 1);
                center2 = Mask(center, 2);
                horizontal0 = Mask(horizontal, 0);
                horizontal1 = Mask(horizontal, 1);
                horizontal2 = Mask(horizontal, 2);
                vertical0 = Mask(vertical, 0);
                vertical1 = Mask(vertical, 1);
                vertical2 = Mask(vertical, 2);
                diagonal0 = Mask(diagonal, 0);
                diagonal1 = Mask(diagonal, 1);
                diagonal2 = Mask(diagonal, 2);

                ulong Reciprocal(int channel) {
                    int count = (center == channel ? 1 : 0)
                        + (horizontal == channel ? 2 : 0)
                        + (vertical == channel ? 2 : 0)
                        + (diagonal == channel ? 4 : 0);

                    // Every supported pattern has all three colours in each 2x2 cell, so count >= 1
                    return ((1UL << 32) + (ulong)count - 1) / (ulong)count;
                }

                reciprocal0 = Reciprocal(0);
                reciprocal1 = Reciprocal(1);
                reciprocal2 = Reciprocal(2);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public unsafe void Write(ushort* pixel, int center, int horizontal, int vertical, int diagonal) {
                uint sum0 = (uint)((center & center0) + (horizontal & horizontal0) + (vertical & vertical0) + (diagonal & diagonal0));
                uint sum1 = (uint)((center & center1) + (horizontal & horizontal1) + (vertical & vertical1) + (diagonal & diagonal1));
                uint sum2 = (uint)((center & center2) + (horizontal & horizontal2) + (vertical & vertical2) + (diagonal & diagonal2));

                pixel[0] = (ushort)((sum0 * reciprocal0) >> 32);
                pixel[1] = (ushort)((sum1 * reciprocal1) >> 32);
                pixel[2] = (ushort)((sum2 * reciprocal2) >> 32);
            }
        }

        private readonly unsafe struct Frame {
            private readonly nint source;
            private readonly long sourceStep;
            private readonly nint result;
            private readonly long resultStep;
            private readonly int[,] pattern;

            public Frame(nint source, long sourceStep, nint result, long resultStep, int rows, int columns, int[,] pattern) {
                this.source = source;
                this.sourceStep = sourceStep;
                this.result = result;
                this.resultStep = resultStep;
                this.pattern = pattern;
                Rows = rows;
                Columns = columns;
            }

            public int Rows { get; }

            public int Columns { get; }

            public ushort* SourceRow(int y) {
                return (ushort*)(source + y * sourceStep);
            }

            public ushort* ResultRow(int y) {
                return (ushort*)(result + y * resultStep);
            }

            /// <summary>
            /// Averages the window clipped at the image edges, exactly as BayerFilter16bpp.ProcessBorders.
            /// </summary>
            public void DemosaicClipped(int x, int y) {
                int sum0 = 0, sum1 = 0, sum2 = 0;
                int count0 = 0, count1 = 0, count2 = 0;

                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(Rows - 1, y + 1); ny++) {
                    ushort* row = SourceRow(ny);

                    for (int nx = Math.Max(0, x - 1); nx <= Math.Min(Columns - 1, x + 1); nx++) {
                        switch (pattern[ny & 1, nx & 1]) {
                            case 0:
                                sum0 += row[nx];
                                count0++;
                                break;

                            case 1:
                                sum1 += row[nx];
                                count1++;
                                break;

                            default:
                                sum2 += row[nx];
                                count2++;
                                break;
                        }
                    }
                }

                ushort* pixel = ResultRow(y) + x * 3;
                pixel[0] = (ushort)(sum0 / count0);
                pixel[1] = (ushort)(sum1 / count1);
                pixel[2] = (ushort)(sum2 / count2);
            }
        }

        private readonly unsafe struct Planes {
            private readonly nint lum;
            private readonly nint red;
            private readonly nint green;
            private readonly nint blue;

            public Planes(nint lum, nint red, nint green, nint blue) {
                this.lum = lum;
                this.red = red;
                this.green = green;
                this.blue = blue;
            }

            /// <summary>
            /// Copies one demosaiced row into the planes, as BayerFilter16bpp.ExtractLrgba.
            /// </summary>
            public void Extract(in Frame image, int y) {
                ushort* pixel = image.ResultRow(y);
                long offset = (long)y * image.Columns;

                if (red != 0) {
                    // Upstream fills Red from memory channel RGB.B and Blue from RGB.R
                    ushort* redRow = (ushort*)red + offset;
                    ushort* greenRow = (ushort*)green + offset;
                    ushort* blueRow = (ushort*)blue + offset;

                    for (int x = 0; x < image.Columns; x++) {
                        redRow[x] = pixel[x * 3 + RGB.B];
                        greenRow[x] = pixel[x * 3 + RGB.G];
                        blueRow[x] = pixel[x * 3 + RGB.R];
                    }
                }

                if (lum != 0) {
                    ushort* lumRow = (ushort*)lum + offset;

                    for (int x = 0; x < image.Columns; x++) {
                        // Integer division by 3 matches upstream's (r + g + b) / 3.0 truncated, for all sums below 2^53
                        lumRow[x] = (ushort)((pixel[x * 3] + pixel[x * 3 + 1] + pixel[x * 3 + 2]) / 3);
                    }
                }
            }
        }
    }
}
