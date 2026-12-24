#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using OpenCvSharp;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace System.Windows.Media.Imaging {

    /// <summary>
    /// Clears and copies large pixel buffers on several threads. Filling a freshly allocated buffer is bound by the
    /// page faults of its first touch, and those run in parallel. Each thread writes its own byte range, so the
    /// result is the same as from one memset or memcpy.
    /// </summary>
    internal static unsafe class PixelMemory {

        /// <summary>
        /// From this many bytes on a buffer is split; below it one thread is as fast.
        /// </summary>
        internal const long ParallelThreshold = 2L << 20;

        internal const long ChunkBytes = 1L << 20;

        public static bool IsLarge(long byteCount) {
            return byteCount >= ParallelThreshold;
        }

        /// <summary>
        /// Sets every byte of the Mat to zero, as <c>mat.SetTo(Scalar.All(0))</c>.
        /// </summary>
        public static void Clear(Mat mat) {
            long byteCount = mat.Total() * mat.ElemSize();

            if (!IsLarge(byteCount) || !mat.IsContinuous()) {
                mat.SetTo(Scalar.All(0));
                return;
            }

            Clear((byte*)mat.Data, byteCount);

            // The finalizer must not free the buffer while the workers still write to it
            GC.KeepAlive(mat);
        }

        public static void Clear(byte* destination, long byteCount) {
            ForEachChunk(
                byteCount,
                (start, length) => NativeMemory.Clear(destination + start, (nuint)length));
        }

        /// <summary>
        /// Copies <paramref name="byteCount"/> bytes like <see cref="Buffer.MemoryCopy(void*, void*, long, long)"/>.
        /// Overlapping buffers are copied on one thread, because chunks copied in parallel would read bytes another
        /// chunk has already overwritten.
        /// </summary>
        public static void Copy(byte* source, byte* destination, long byteCount) {
            if (source < destination + byteCount && destination < source + byteCount) {
                Buffer.MemoryCopy(source, destination, byteCount, byteCount);
                return;
            }

            ForEachChunk(
                byteCount,
                (start, length) => Buffer.MemoryCopy(source + start, destination + start, length, length));
        }

        private static void ForEachChunk(long byteCount, Action<long, long> action) {
            long chunks = (byteCount + ChunkBytes - 1) / ChunkBytes;

            ForEach(chunks, chunk => {
                long start = chunk * ChunkBytes;
                action(start, Math.Min(ChunkBytes, byteCount - start));
            });
        }

        /// <summary>
        /// Runs the action for every index below <paramref name="count"/>, on several threads if the caller is a thread
        /// pool thread.
        /// </summary>
        /// <remarks>
        /// <c>Parallel.For</c> returns only when each helper it queued has run or has been taken back. A thread pool thread
        /// takes back the helpers that nobody has started; any other thread waits until the pool gets to them, for seconds
        /// if the pool is busy. Such a thread, for example one of the HocusFocus analysis, does the work alone.
        /// </remarks>
        internal static void ForEach(long count, Action<long> action) {
            if (Thread.CurrentThread.IsThreadPoolThread) {
                Parallel.For(0L, count, action);
                return;
            }

            for (long i = 0; i < count; i++) {
                action(i);
            }
        }
    }
}
