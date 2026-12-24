#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Image.ImageAnalysis;
using NUnit.Framework;
using OpenCvSharp;
using System.Drawing;
using System.Windows;
using System.Windows.Media.Imaging;
using MediaPixelFormats = System.Windows.Media.PixelFormats;

namespace NINA.Test.SystemWindowsCompat {

    /// <summary>
    /// The parallel clear and copy must write exactly the bytes one memset or memcpy writes, whatever the size
    /// relative to the chunks, on unaligned buffers and without touching a byte around them.
    /// </summary>
    [TestFixture]
    public class PixelMemoryTest {

        private const int Guard = 64;

        private static readonly long[] Sizes = {
            1,
            PixelMemory.ChunkBytes - 1,
            PixelMemory.ChunkBytes,
            PixelMemory.ChunkBytes + 1,
            (3 * PixelMemory.ChunkBytes) + 17,
            PixelMemory.ParallelThreshold + 5
        };

        [Test]
        public void TheLargeTestImages_AreAboveTheParallelThreshold() {
            Assert.That(PixelMemory.IsLarge(CompatTestPixels.LargeBytes), Is.True);
            Assert.That(PixelMemory.IsLarge(PixelMemory.ParallelThreshold - 1), Is.False);
        }

        [TestCaseSource(nameof(Sizes))]
        public unsafe void Clear_ZeroesExactlyTheRange(long size) {
            var buffer = Enumerable.Repeat((byte)0xA5, (int)size + (2 * Guard) + 3).ToArray();

            fixed (byte* start = buffer) {
                PixelMemory.Clear(start + Guard + 3, size);
            }

            Assert.That(buffer.Take(Guard + 3).All(value => value == 0xA5), Is.True, "before the range");
            Assert.That(buffer.Skip(Guard + 3).Take((int)size).All(value => value == 0), Is.True, "the range");
            Assert.That(buffer.Skip(Guard + 3 + (int)size).All(value => value == 0xA5), Is.True, "after the range");
        }

        [TestCaseSource(nameof(Sizes))]
        public unsafe void Copy_CopiesExactlyTheRange(long size) {
            var source = CompatTestPixels.RandomBytes((int)size + 5, seed: (int)size);
            var destination = Enumerable.Repeat((byte)0xA5, (int)size + (2 * Guard) + 1).ToArray();
            var expected = (byte[])destination.Clone();
            Array.Copy(source, 5, expected, Guard + 1, size);

            fixed (byte* from = source)
            fixed (byte* to = destination) {
                PixelMemory.Copy(from + 5, to + Guard + 1, size);
            }

            Assert.That(destination, Is.EqualTo(expected));
        }

        [TestCase(1)]
        [TestCase(-1)]
        [TestCase((int)PixelMemory.ChunkBytes + 3)]
        [TestCase(-(int)PixelMemory.ChunkBytes - 3)]
        public unsafe void Copy_OverlappingRanges_MovesTheBytesLikeMemoryCopy(int shift) {
            long size = (3 * PixelMemory.ChunkBytes) + 17;
            int offset = (int)PixelMemory.ChunkBytes + Guard;
            var actual = CompatTestPixels.RandomBytes((int)size + (2 * offset), seed: shift);
            var expected = (byte[])actual.Clone();

            fixed (byte* buffer = actual) {
                PixelMemory.Copy(buffer + offset, buffer + offset + shift, size);
            }

            fixed (byte* buffer = expected) {
                Buffer.MemoryCopy(buffer + offset, buffer + offset + shift, size, size);
            }

            Assert.That(actual, Is.EqualTo(expected));
        }

        /// <summary>
        /// Threads outside the pool, such as those of the HocusFocus analysis and the internal guider, exist to be
        /// independent of it.
        /// </summary>
        [Test]
        [NonParallelizable]
        public void LargeBuffers_AreHandledWhileTheThreadPoolIsBusy_OnAThreadOfTheirOwn() {
            var pixels = new ushort[CompatTestPixels.LargeBytes];
            const int width = CompatTestPixels.LargeWidth;
            int height = pixels.Length / width;
            using var release = new ManualResetEventSlim();
            var blockers = Enumerable.Range(0, 1000).Select(_ => Task.Run(release.Wait)).ToArray();

            try {
                var worker = new Thread(() => {
                    using var source = BitmapSource.Create(width, height, 96, 96, MediaPixelFormats.Gray16, null, pixels, width * 2);
                    using var bitmap = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format16bppGrayScale);
                    var data = bitmap.LockBits(new Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.ReadWrite, bitmap.PixelFormat);
                    source.CopyPixels(Int32Rect.Empty, data.Scan0, data.Stride * height, data.Stride);
                    using var copy = BitmapSource.Create(width, height, 96, 96, MediaPixelFormats.Gray16, null, data.Scan0, data.Stride * height, data.Stride);
                    bitmap.UnlockBits(data);
                    new ColorRemappingGeneral(new ushort[65536]).ApplyInPlace(bitmap);
                }) { IsBackground = true };
                worker.Start();

                Assert.That(worker.Join(TimeSpan.FromSeconds(10)), Is.True, "the thread waited for the thread pool");
            } finally {
                release.Set();
                Task.WaitAll(blockers);
            }
        }

        [TestCaseSource(nameof(Sizes))]
        public async Task Copy_OnAThreadPoolThread_CopiesTheSameBytes(long size) {
            var source = CompatTestPixels.RandomBytes((int)size, seed: (int)size);
            var destination = new byte[size];

            await Task.Run(() => {
                Assert.That(Thread.CurrentThread.IsThreadPoolThread, Is.True, "the thread that shares the work with others");
                CopyAll(source, destination);
            });

            Assert.That(destination, Is.EqualTo(source));

            static unsafe void CopyAll(byte[] source, byte[] destination) {
                fixed (byte* from = source)
                fixed (byte* to = destination) {
                    PixelMemory.Copy(from, to, source.Length);
                }
            }
        }

        [TestCase(7, 5)]
        [TestCase(CompatTestPixels.LargeWidth, 1100)]
        public void Clear_Mat_ZeroesEveryByte(int width, int height) {
            using var mat = new Mat(height, width, MatType.CV_16UC1, Scalar.All(0xA5A5));

            PixelMemory.Clear(mat);

            Assert.That(CompatTestPixels.Bytes(mat).All(value => value == 0), Is.True);
        }

        [Test]
        public void Clear_RegionOfInterest_ZeroesOnlyTheRegion() {
            using var parent = new Mat(1200, CompatTestPixels.LargeWidth, MatType.CV_16UC1, Scalar.All(0xA5A5));
            using var region = new Mat(parent, new OpenCvSharp.Rect(1, 2, CompatTestPixels.LargeWidth - 3, 1100));
            Assume.That(PixelMemory.IsLarge(region.Total() * region.ElemSize()), Is.True);

            PixelMemory.Clear(region);

            Assert.That(CompatTestPixels.Bytes(region).All(value => value == 0), Is.True);
            using var regionAsZero = new Mat(parent.Size(), MatType.CV_16UC1, Scalar.All(0xA5A5));
            using (var regionInExpected = new Mat(regionAsZero, new OpenCvSharp.Rect(1, 2, CompatTestPixels.LargeWidth - 3, 1100))) {
                regionInExpected.SetTo(Scalar.All(0));
            }

            Assert.That(CompatTestPixels.Bytes(parent), Is.EqualTo(CompatTestPixels.Bytes(regionAsZero)));
        }
    }
}
