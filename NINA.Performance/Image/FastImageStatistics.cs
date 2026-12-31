#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Utility;
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using System;
using System.Buffers;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace NINA.Performance.Image {

    /// <summary>
    /// Computes the <see cref="ImageStatistics"/> of <see cref="ImageStatistics.Create(ImageProperties, ushort[])"/>
    /// from a histogram that is built in parallel.
    /// </summary>
    /// <remarks>
    /// Only the histogram needs a pass over the pixels. Sum, sum of squares, minimum, maximum and
    /// their occurrence counts all follow exactly from it: the sums are integer and therefore
    /// independent of order. Median, MAD and the display histogram are derived with the upstream
    /// code, so every value is bit-identical to the upstream result, except for images whose median
    /// is 65535: the median search reaches that value, which upstream skips, so median and MAD differ
    /// there (<c>KnownUpstreamBugs.MedianNever65535</c>).
    /// </remarks>
    internal static class FastImageStatistics {
        private const int HistogramLength = ushort.MaxValue + 1;

        // Below this many pixels the thread hand-off costs more than counting on one thread
        private const int ParallelThreshold = 1 << 20;

        private const int ChunkLength = 1 << 20;

        public static IImageStatistics Create(IImageData imageData) {
            return Create(imageData.Properties, imageData.Data.FlatArray);
        }

        public static IImageStatistics Create(ImageProperties imageProperties, ushort[] array) {
            using (MyStopWatch.Measure()) {
                int[] histogram = BuildHistogram(array);
                var statistics = FromHistogram(imageProperties.BitDepth, histogram, array.Length);

                PipelineTrace.Ran(PipelineStage.Statistics);

                return statistics;
            }
        }

        /// <summary>
        /// Counts how often each 16-bit value occurs.
        /// </summary>
        public static int[] BuildHistogram(ushort[] array) {
            var total = new int[HistogramLength];

            if (array.Length < ParallelThreshold) {
                Count(array.AsSpan(), total);
                return total;
            }

            int chunks = (array.Length + ChunkLength - 1) / ChunkLength;
            var mergeLock = new object();

            // Pooled: every worker task needs its own 256 KiB histogram, which would land on the large object heap
            Parallel.For(
                0,
                chunks,
                PixelLoops.Options,
                RentHistogram,
                (chunk, _, local) => {
                    int start = chunk * ChunkLength;
                    Count(array.AsSpan(start, Math.Min(ChunkLength, array.Length - start)), local);

                    return local;
                },
                local => {
                    lock (mergeLock) {
                        for (int i = 0; i < HistogramLength; i++) {
                            total[i] += local[i];
                        }
                    }

                    ArrayPool<int>.Shared.Return(local);
                });

            return total;
        }

        private static int[] RentHistogram() {
            var histogram = ArrayPool<int>.Shared.Rent(HistogramLength);
            Array.Clear(histogram, 0, HistogramLength);

            return histogram;
        }

        private static void Count(ReadOnlySpan<ushort> values, int[] histogram) {
            // A ushort always indexes inside the 65536 entries, so the bounds check is redundant
            ref int bins = ref MemoryMarshal.GetArrayDataReference(histogram);

            foreach (ushort value in values) {
                Unsafe.Add(ref bins, value)++;
            }
        }

        /// <summary>
        /// Derives all statistics from a histogram of <paramref name="count"/> pixels.
        /// </summary>
        public static IImageStatistics FromHistogram(int bitDepth, int[] pixelValueCounts, int count) {
            long sum = 0;
            long squareSum = 0;

            // Same results as the per-pixel sums upstream, including wrap-around, because long
            // arithmetic is exact modulo 2^64 in any order
            for (int value = 0; value < HistogramLength; value++) {
                long occurrences = pixelValueCounts[value];
                sum += occurrences * value;
                squareSum += occurrences * value * value;
            }

            ushort min = ushort.MaxValue;
            long minOccurrences = 0;
            ushort max = 0;
            long maxOccurrences = 0;

            int first = Array.FindIndex(pixelValueCounts, c => c > 0);

            if (first >= 0) {
                int last = Array.FindLastIndex(pixelValueCounts, c => c > 0);
                min = (ushort)first;
                minOccurrences = pixelValueCounts[first];
                max = (ushort)last;
                maxOccurrences = pixelValueCounts[last];
            }

            // From here on the upstream ImageStatistics.Create code, except that the median search
            // includes the value 65535; upstream stops one short (ImageStatistics.cs:98)
            double mean = sum / (double)count;
            double variance = (squareSum - count * mean * mean) / (count);
            double stdev = Math.Sqrt(variance);

            var occurrencesSoFar = 0;
            double median = 0d;
            int median1 = 0, median2 = 0;
            var medianlength = count / 2.0;

            for (int i = 0; i <= ushort.MaxValue; i++) {
                occurrencesSoFar += pixelValueCounts[i];

                if (occurrencesSoFar > medianlength) {
                    median1 = i;
                    median2 = i;
                    break;
                } else if (occurrencesSoFar == medianlength) {
                    median1 = i;

                    for (int j = i + 1; j <= ushort.MaxValue; j++) {
                        if (pixelValueCounts[j] > 0) {
                            median2 = j;
                            break;
                        }
                    }

                    break;
                }
            }

            median = (median1 + median2) / 2.0;

            var medianAbsoluteDeviation = 0.0d;
            occurrencesSoFar = 0;
            var idxDown = median1;
            var idxUp = median2;

            while (true) {
                if (idxDown >= 0 && idxDown != idxUp) {
                    occurrencesSoFar += pixelValueCounts[idxDown] + pixelValueCounts[idxUp];
                } else {
                    occurrencesSoFar += pixelValueCounts[idxUp];
                }

                if (occurrencesSoFar > medianlength) {
                    medianAbsoluteDeviation = Math.Abs(idxUp - median);
                    break;
                }

                idxUp++;
                idxDown--;

                if (idxUp > ushort.MaxValue) {
                    break;
                }
            }

            var maxPossibleValue = (ushort)((1 << bitDepth) - 1);
            var factor = (double)ImageStatistics.HISTOGRAMRESOLUTION / maxPossibleValue;
            var histogram = pixelValueCounts
                .Select((value, index) => new { Index = index, Value = value })
                .GroupBy(
                    x => Math.Floor((double)Math.Min(maxPossibleValue, x.Index) * factor),
                    x => x.Value)
                .Select(g => new OxyPlot.DataPoint(g.Key, g.Sum()))
                .OrderBy(item => item.X).ToImmutableList();

            var statistics = NewStatistics();
            SetBitDepth(statistics, bitDepth);
            SetStDev(statistics, stdev);
            SetMean(statistics, mean);
            SetMedian(statistics, median);
            SetMedianAbsoluteDeviation(statistics, medianAbsoluteDeviation);
            SetMax(statistics, max);
            SetMaxOccurrences(statistics, maxOccurrences);
            SetMin(statistics, min);
            SetMinOccurrences(statistics, minOccurrences);
            SetHistogram(statistics, histogram);

            return statistics;
        }

        // The upstream type has a private constructor and private setters. Building the same type
        // keeps every consumer that might check for ImageStatistics working.
        [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
        private static extern ImageStatistics NewStatistics();

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_BitDepth")]
        private static extern void SetBitDepth(ImageStatistics statistics, int value);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_StDev")]
        private static extern void SetStDev(ImageStatistics statistics, double value);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Mean")]
        private static extern void SetMean(ImageStatistics statistics, double value);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Median")]
        private static extern void SetMedian(ImageStatistics statistics, double value);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_MedianAbsoluteDeviation")]
        private static extern void SetMedianAbsoluteDeviation(ImageStatistics statistics, double value);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Max")]
        private static extern void SetMax(ImageStatistics statistics, int value);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_MaxOccurrences")]
        private static extern void SetMaxOccurrences(ImageStatistics statistics, long value);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Min")]
        private static extern void SetMin(ImageStatistics statistics, int value);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_MinOccurrences")]
        private static extern void SetMinOccurrences(ImageStatistics statistics, long value);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Histogram")]
        private static extern void SetHistogram(ImageStatistics statistics, ImmutableList<OxyPlot.DataPoint> value);
    }
}
