#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace NINA.Performance.Image {

    /// <summary>
    /// Turns a camera image array in [x, y] order into row-major 16-bit pixels, as
    /// <c>Flipped2DExposureData.FlipAndConvert2d</c> does, in parallel and without its unused full-frame array.
    /// </summary>
    /// <remarks>
    /// Unlike upstream, <see langword="int"/> and <see langword="uint"/> values outside 0 to 65535 are clamped instead of
    /// wrapped, so that -5 becomes 0 and not 65531. Signed 16-bit arrays keep upstream's reinterpretation, because a
    /// driver may store unsigned 16-bit samples in them.
    /// </remarks>
    internal static class FastFlip {
        private const int RowsPerBand = 64;

        /// <param name="input">The camera image array.</param>
        /// <param name="clamped">The number of values that were outside 0 to 65535 and were clamped.</param>
        /// <returns>The pixels, or <see langword="null"/> for arrays that only upstream handles; it also raises upstream's errors.</returns>
        public static ushort[] TryFlipAndConvert(Array input, out long clamped) {
            clamped = 0;

            if (input == null || input.Rank != 2) {
                return null;
            }

            // Exact type checks as upstream: the runtime also lets an sbyte[,] pass as byte[,] and an int[,] as uint[,]
            var type = input.GetType();

            if (type == typeof(byte[,])) {
                return Flip((byte[,])input, out clamped);
            } else if (type == typeof(short[,])) {
                return Flip((short[,])input, out clamped);
            } else if (type == typeof(ushort[,])) {
                return Flip((ushort[,])input, out clamped);
            } else if (type == typeof(uint[,])) {
                return Flip((uint[,])input, out clamped);
            } else if (type == typeof(int[,])) {
                return Flip((int[,])input, out clamped);
            }

            return null;
        }

        private static ushort[] Flip<T>(T[,] input, out long clamped) where T : unmanaged, INumberBase<T> {
            int width = input.GetLength(0);
            int height = input.GetLength(1);
            var pixels = GC.AllocateUninitializedArray<ushort>(width * height);
            long outOfRange = 0;

            // The other types cannot hold a value outside 0 to 65535, or keep their bits (short)
            bool clamps = typeof(T) == typeof(int) || typeof(T) == typeof(uint);

            Parallel.For(0, (height + RowsPerBand - 1) / RowsPerBand, PixelLoops.Options, band => {
                ref T first = ref Unsafe.As<byte, T>(ref MemoryMarshal.GetArrayDataReference((Array)input));
                int firstRow = band * RowsPerBand;
                int lastRow = Math.Min(height, firstRow + RowsPerBand);
                long bandOutOfRange = 0;

                for (int x = 0; x < width; x++) {
                    ref T column = ref Unsafe.Add(ref first, (nint)x * height);

                    for (int y = firstRow; y < lastRow; y++) {
                        T value = Unsafe.Add(ref column, y);

                        if (clamps) {
                            ushort pixel = ushort.CreateSaturating(value);

                            if (T.CreateTruncating(pixel) != value) {
                                bandOutOfRange++;
                            }

                            pixels[(y * width) + x] = pixel;
                        } else {
                            // Truncates like upstream's unchecked (ushort) cast; byte and ushort always fit
                            pixels[(y * width) + x] = ushort.CreateTruncating(value);
                        }
                    }
                }

                if (bandOutOfRange > 0) {
                    Interlocked.Add(ref outOfRange, bandOutOfRange);
                }
            });

            clamped = outOfRange;

            return pixels;
        }
    }
}
