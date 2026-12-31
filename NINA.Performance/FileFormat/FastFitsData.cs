#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Image.FileFormat.FITS;
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace NINA.Performance.FileFormat {

    /// <summary>
    /// Writes 16-bit pixels as FITS data in chunks, byte-identical to <see cref="FITSData.Write"/>.
    /// </summary>
    /// <remarks>
    /// Upstream writes every byte with its own Stream.WriteByte call. FITS stores the value minus
    /// 32768 as a big-endian signed short, which is the value with its top bit flipped, byte-swapped.
    /// </remarks>
    internal static class FastFitsData {
        private const int ChunkPixels = 64 * 1024;

        public static void Write(ushort[] data, Stream stream) {
            if (!BitConverter.IsLittleEndian) {
                new FITSData(data).Write(stream);
                return;
            }

            var buffer = ArrayPool<ushort>.Shared.Rent(Math.Min(ChunkPixels, data.Length));

            try {
                for (int offset = 0; offset < data.Length; offset += ChunkPixels) {
                    var chunk = buffer.AsSpan(0, Math.Min(ChunkPixels, data.Length - offset));

                    BinaryPrimitives.ReverseEndianness(data.AsSpan(offset, chunk.Length), chunk);

                    // After the swap the top bit of the value sits in the low byte
                    FlipBits(chunk, 0x0080);

                    stream.Write(MemoryMarshal.AsBytes(chunk));
                }
            } finally {
                ArrayPool<ushort>.Shared.Return(buffer);
            }

            PipelineTrace.Ran(PipelineStage.FitsWrite);
        }

        private static void FlipBits(Span<ushort> values, ushort mask) {
            var vectors = MemoryMarshal.Cast<ushort, Vector<ushort>>(values);
            var vectorMask = new Vector<ushort>(mask);

            for (int i = 0; i < vectors.Length; i++) {
                vectors[i] ^= vectorMask;
            }

            for (int i = vectors.Length * Vector<ushort>.Count; i < values.Length; i++) {
                values[i] ^= mask;
            }
        }
    }
}
