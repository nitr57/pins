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
using NINA.Core.Utility;
using NINA.Image.ImageAnalysis;
using NINA.Image.Interfaces;
using OpenCvSharp;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NINA.Performance.Image {

    /// <summary>
    /// Applies the upstream stretch curves in one parallel pass from the source pixels into a new image.
    /// </summary>
    /// <remarks>
    /// Upstream copies the image into a zero-filled bitmap, remaps that copy in place and copies the
    /// result into a third buffer. The curves themselves still come from
    /// <see cref="ImageUtility.GetColorRemappingFilter"/> and
    /// <see cref="ImageUtility.GetColorRemappingFilterUnlinked"/>, so they stay in step with upstream.
    /// </remarks>
    internal static class FastStretch {
        private const int RowsPerBand = 64;

        public static Task<BitmapSource> Stretch(IRenderedImage image, double factor, double blackClipping) {
            return Task.Run(async () => {
                var statistics = await image.RawImageData.Statistics.Task;
                var source = image.OriginalImage;

                using (MyStopWatch.Measure()) {
                    var filter = ImageUtility.GetColorRemappingFilter(statistics, factor, blackClipping, source.Format);
                    return Remap(source, filter);
                }
            });
        }

        public static BitmapSource StretchUnlinked(
            IImageStatistics redStatistics,
            IImageStatistics greenStatistics,
            IImageStatistics blueStatistics,
            BitmapSource source,
            double factor,
            double blackClipping) {
            using (MyStopWatch.Measure()) {
                if (source.Format != PixelFormats.Rgb48) {
                    throw new NotSupportedException();
                }

                // Red and blue swapped exactly as upstream does (ImageUtility.StretchUnlinked)
                var filter = ImageUtility.GetColorRemappingFilterUnlinked(blueStatistics, greenStatistics, redStatistics, factor, blackClipping, source.Format);
                return Remap(source, filter);
            }
        }

        /// <summary>
        /// Maps every 16-bit sample of a Gray16 or Rgb48 image through the filter's lookup tables.
        /// </summary>
        /// <remarks>
        /// Channel <c>c</c> of a pixel goes through the map the upstream filter uses for memory
        /// index <c>c</c>: <see cref="RGB.B"/> = 0, <see cref="RGB.G"/> = 1, <see cref="RGB.R"/> = 2.
        /// </remarks>
        public static unsafe BitmapSource Remap(BitmapSource source, ColorRemappingGeneral filter) {
            using var lease = source.LeaseMat();
            Mat sourceMat = lease.Mat;

            int rows = sourceMat.Rows;
            int columns = sourceMat.Cols;
            int channels = sourceMat.Channels();

            if (sourceMat.Depth() != MatType.CV_16U || (channels != 1 && channels != 3)) {
                throw new NotSupportedException();
            }

            ushort[] map0 = channels == 1 ? filter.GrayMap16 : filter.BlueMap16;
            ushort[] map1 = filter.GreenMap16;
            ushort[] map2 = filter.RedMap16;

            // Every sample is written below, so the buffer needs no clearing
            var resultMat = new Mat(rows, columns, sourceMat.Type());

            try {
                nint sourceData = sourceMat.Data;
                nint resultData = resultMat.Data;
                long sourceStep = sourceMat.Step();
                long resultStep = resultMat.Step();
                int samplesPerRow = columns * channels;

                Parallel.For(0, (rows + RowsPerBand - 1) / RowsPerBand, PixelLoops.Options, band => {
                    int lastRow = Math.Min(rows, (band + 1) * RowsPerBand);

                    for (int y = band * RowsPerBand; y < lastRow; y++) {
                        var sourceRow = new ReadOnlySpan<ushort>((void*)(sourceData + y * sourceStep), samplesPerRow);
                        var resultRow = new Span<ushort>((void*)(resultData + y * resultStep), samplesPerRow);

                        if (channels == 1) {
                            RemapGray(sourceRow, resultRow, map0);
                        } else {
                            RemapColor(sourceRow, resultRow, map0, map1, map2);
                        }
                    }
                });
            } catch {
                resultMat.Dispose();
                throw;
            }

            // The source bitmap may pin the raw pixel array; it must outlive the pass
            GC.KeepAlive(source);

            var result = new BitmapSource(resultMat, foreignMat: false);
            result.Freeze();
            PipelineTrace.Ran(PipelineStage.Stretch);

            return result;
        }

        private static void RemapGray(ReadOnlySpan<ushort> source, Span<ushort> result, ushort[] map) {
            // The maps hold 65536 entries, so any ushort indexes inside them
            ref ushort mapStart = ref MemoryMarshal.GetArrayDataReference(map);

            for (int i = 0; i < source.Length; i++) {
                result[i] = Unsafe.Add(ref mapStart, source[i]);
            }
        }

        private static void RemapColor(ReadOnlySpan<ushort> source, Span<ushort> result, ushort[] map0, ushort[] map1, ushort[] map2) {
            ref ushort map0Start = ref MemoryMarshal.GetArrayDataReference(map0);
            ref ushort map1Start = ref MemoryMarshal.GetArrayDataReference(map1);
            ref ushort map2Start = ref MemoryMarshal.GetArrayDataReference(map2);

            for (int i = 0; i + 2 < source.Length; i += 3) {
                result[i] = Unsafe.Add(ref map0Start, source[i]);
                result[i + 1] = Unsafe.Add(ref map1Start, source[i + 1]);
                result[i + 2] = Unsafe.Add(ref map2Start, source[i + 2]);
            }
        }
    }
}
