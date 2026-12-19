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
using System.Threading.Tasks;

namespace NINA.Performance.Image {

    /// <summary>
    /// Turns a camera image array in [x, y] order into row-major 16-bit pixels, as
    /// <c>Flipped2DExposureData.FlipAndConvert2d</c> does, in parallel and without its unused full-frame array.
    /// </summary>
    internal static class FastFlip {
        private const int RowsPerBand = 64;

        /// <returns>The pixels, or <see langword="null"/> for arrays that only upstream handles; it also raises upstream's errors.</returns>
        public static ushort[] TryFlipAndConvert(Array input) {
            if (input == null || input.Rank != 2) {
                return null;
            }

            // Exact type checks as upstream: the runtime also lets an sbyte[,] pass as byte[,] and an int[,] as uint[,]
            var type = input.GetType();

            if (type == typeof(byte[,])) {
                return Flip((byte[,])input);
            } else if (type == typeof(short[,])) {
                return Flip((short[,])input);
            } else if (type == typeof(ushort[,])) {
                return Flip((ushort[,])input);
            } else if (type == typeof(uint[,])) {
                return Flip((uint[,])input);
            } else if (type == typeof(int[,])) {
                return Flip((int[,])input);
            }

            return null;
        }

        private static ushort[] Flip<T>(T[,] input) where T : unmanaged, INumberBase<T> {
            int width = input.GetLength(0);
            int height = input.GetLength(1);
            var pixels = GC.AllocateUninitializedArray<ushort>(width * height);

            Parallel.For(0, (height + RowsPerBand - 1) / RowsPerBand, band => {
                ref T first = ref Unsafe.As<byte, T>(ref MemoryMarshal.GetArrayDataReference((Array)input));
                int firstRow = band * RowsPerBand;
                int lastRow = Math.Min(height, firstRow + RowsPerBand);

                for (int x = 0; x < width; x++) {
                    ref T column = ref Unsafe.Add(ref first, (nint)x * height);

                    for (int y = firstRow; y < lastRow; y++) {
                        // Truncates like upstream's unchecked (ushort) cast
                        pixels[(y * width) + x] = ushort.CreateTruncating(Unsafe.Add(ref column, y));
                    }
                }
            });

            return pixels;
        }
    }
}
