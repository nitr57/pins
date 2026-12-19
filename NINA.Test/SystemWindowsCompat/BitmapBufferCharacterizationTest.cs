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
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using MediaPixelFormat = System.Windows.Media.PixelFormat;
using MediaPixelFormats = System.Windows.Media.PixelFormats;

namespace NINA.Test.SystemWindowsCompat {

    /// <summary>
    /// Pins what <c>new Bitmap(width, height, format)</c>, its <c>LockBits</c> buffer and
    /// <c>BitmapSource.CopyPixels(Int32Rect, IntPtr, int, int)</c> do today. Together they are
    /// <c>ImageUtility.BitmapFromSource</c>, which NINA.Image, the stretch and debayer reference paths and plugins call.
    /// </summary>
    [TestFixture]
    public class BitmapBufferCharacterizationTest {

        private static IEnumerable<TestCaseData> SupportedFormatsAndSizes() {
            foreach (var format in DrawingBitmapFormats.Supported) {
                int bytesPerPixel = DrawingBitmapFormats.BytesPerPixel(format);
                yield return new TestCaseData(format, 1, 1).SetArgDisplayNames(format.ToString(), "1", "1");
                yield return new TestCaseData(format, 7, 3).SetArgDisplayNames(format.ToString(), "7", "3");
                yield return new TestCaseData(format, CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(bytesPerPixel))
                    .SetArgDisplayNames(format.ToString(), "large", "large");
            }
        }

        [TestCaseSource(nameof(SupportedFormatsAndSizes))]
        public void PixelFormatConstructor_ZeroesAPackedBufferOfTheFormatsLayout(DrawingPixelFormat format, int width, int height) {
            var matType = DrawingBitmapFormats.MatTypeOf(format);
            int bytesPerPixel = DrawingBitmapFormats.BytesPerPixel(format);
            CompatTestPixels.PoisonHeap(height, width, matType);

            using var bitmap = new Bitmap(width, height, format);

            Assert.That(bitmap.Width, Is.EqualTo(width));
            Assert.That(bitmap.Height, Is.EqualTo(height));
            Assert.That(bitmap.PixelFormat, Is.EqualTo(format), "the creation format, also where the Mat type is shared");
            Mat mat = bitmap;
            Assert.That(mat.Type(), Is.EqualTo(matType));
            Assert.That(mat.IsContinuous(), Is.True);

            var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, format);
            try {
                Assert.That(data.Stride, Is.EqualTo(width * bytesPerPixel), "no GDI+ 4-byte row alignment");
                Assert.That(data.Scan0, Is.EqualTo(mat.Data), "LockBits hands out the Mat's own buffer");
                Assert.That(data.PixelFormat, Is.EqualTo(format));
            } finally {
                bitmap.UnlockBits(data);
            }

            Assert.That(CompatTestPixels.Bytes(bitmap).All(value => value == 0), Is.True);
        }

        /// <summary>
        /// The zero fill matters on memory that was used before; on fresh pages the operating system already zeroes.
        /// Fails as inconclusive where this allocator hands out fresh memory, because then it proves nothing.
        /// </summary>
        [TestCase(DrawingPixelFormat.Format16bppGrayScale)]
        [TestCase(DrawingPixelFormat.Format48bppRgb)]
        public void PixelFormatConstructor_ZeroesReusedMemory(DrawingPixelFormat format) {
            var matType = DrawingBitmapFormats.MatTypeOf(format);
            int height = CompatTestPixels.LargeHeight(DrawingBitmapFormats.BytesPerPixel(format));
            CompatTestPixels.PoisonHeap(height, CompatTestPixels.LargeWidth, matType);
            Assume.That(CompatTestPixels.FreshMatIsDirty(height, CompatTestPixels.LargeWidth, matType), Is.True, "the allocator returned fresh memory");

            using var bitmap = new Bitmap(CompatTestPixels.LargeWidth, height, format);

            Assert.That(CompatTestPixels.Bytes(bitmap).All(value => value == 0), Is.True);
        }

        [TestCase(0, 0)]
        [TestCase(0, 5)]
        [TestCase(5, 0)]
        public void PixelFormatConstructor_EmptySize_GivesAnEmptyBitmapThatForgetsItsFormat(int width, int height) {
            using var bitmap = new Bitmap(width, height, DrawingPixelFormat.Format16bppGrayScale);

            Assert.That(bitmap.Width, Is.EqualTo(width));
            Assert.That(bitmap.Height, Is.EqualTo(height));
            Assert.That(bitmap.PixelFormat, Is.EqualTo(DrawingPixelFormat.Undefined));
        }

        [TestCase(-1, 5)]
        [TestCase(5, -1)]
        public void PixelFormatConstructor_NegativeSize_ThrowsFromOpenCv(int width, int height) {
            Assert.That(() => new Bitmap(width, height, DrawingPixelFormat.Format16bppGrayScale), Throws.InstanceOf<OpenCVException>());
        }

        [TestCase(DrawingPixelFormat.Undefined)]
        [TestCase(DrawingPixelFormat.Format1bppIndexed)]
        [TestCase(DrawingPixelFormat.Format4bppIndexed)]
        [TestCase(DrawingPixelFormat.Format16bppRgb555)]
        [TestCase(DrawingPixelFormat.Format64bppArgb)]
        [TestCase(DrawingPixelFormat.Format64bppPArgb)]
        public void PixelFormatConstructor_UnsupportedFormat_ThrowsNotSupported(DrawingPixelFormat format) {
            Assert.That(() => new Bitmap(4, 4, format),
                Throws.TypeOf<NotSupportedException>().With.Message.EqualTo($"Bitmap creation with pixel format {format} is not supported."));
        }

        [Test]
        public void LockBits_PartialRectangleOrOtherFormat_Throws() {
            using var bitmap = new Bitmap(4, 4, DrawingPixelFormat.Format16bppGrayScale);

            Assert.That(() => bitmap.LockBits(new Rectangle(0, 0, 2, 4), ImageLockMode.ReadOnly, DrawingPixelFormat.Format16bppGrayScale),
                Throws.TypeOf<NotSupportedException>());
            Assert.That(() => bitmap.LockBits(new Rectangle(0, 0, 4, 4), ImageLockMode.ReadOnly, DrawingPixelFormat.Format48bppRgb),
                Throws.TypeOf<NotSupportedException>());
        }

        /// <summary>
        /// Every source layout into every bitmap format, small and large: a narrower source leaves the zero fill in
        /// the rest of each row, a wider one is cut at the row's stride. Compared with the earlier code.
        /// </summary>
        private static IEnumerable<TestCaseData> BitmapFromSourceCases() {
            var sourceFormats = new[] { "Gray8", "Gray16", "Bgr24", "Bgra32", "Rgb48" };
            foreach (var sourceFormat in sourceFormats) {
                foreach (var target in DrawingBitmapFormats.Supported) {
                    yield return new TestCaseData(sourceFormat, target, 5, 3).SetArgDisplayNames(sourceFormat, target.ToString(), "5x3");
                }
            }

            yield return new TestCaseData("Gray16", DrawingPixelFormat.Format16bppGrayScale, CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2))
                .SetArgDisplayNames("Gray16", "Format16bppGrayScale", "large");
            yield return new TestCaseData("Rgb48", DrawingPixelFormat.Format48bppRgb, CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(6))
                .SetArgDisplayNames("Rgb48", "Format48bppRgb", "large");
            yield return new TestCaseData("Gray8", DrawingPixelFormat.Format8bppIndexed, CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(1))
                .SetArgDisplayNames("Gray8", "Format8bppIndexed", "large");
            yield return new TestCaseData("Gray16", DrawingPixelFormat.Format48bppRgb, CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(6))
                .SetArgDisplayNames("Gray16", "Format48bppRgb", "large");
            yield return new TestCaseData("Rgb48", DrawingPixelFormat.Format16bppGrayScale, CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2))
                .SetArgDisplayNames("Rgb48", "Format16bppGrayScale", "large");
        }

        [TestCaseSource(nameof(BitmapFromSourceCases))]
        public void BitmapFromSource_MatchesTheEarlierCode(string sourceFormatName, DrawingPixelFormat target, int width, int height) {
            MediaPixelFormat sourceFormat = MediaFormat(sourceFormatName);
            int sourceStride = width * sourceFormat.BitsPerPixel / 8;
            var pixels = CompatTestPixels.RandomBytes(sourceStride * height, seed: width + height);
            using var source = BitmapSource.Create(width, height, 96, 96, sourceFormat, null, pixels, sourceStride);
            byte[] expected = LegacyBitmapFromSource(source, target);
            CompatTestPixels.PoisonHeap(height, width, DrawingBitmapFormats.MatTypeOf(target));

            using var bitmap = ImageUtility.BitmapFromSource(source, target);

            Assert.That(bitmap.PixelFormat, Is.EqualTo(target));
            Assert.That(CompatTestPixels.Bytes(bitmap), Is.EqualTo(expected));
        }

        [Test]
        public void BitmapFromSource_NarrowerSource_KeepsTheZeroFillBehindEachRow() {
            var pixels = new ushort[] { 0x0201, 0x0403, 0x0605, 0x0807 };
            using var source = BitmapSource.Create(2, 2, 96, 96, MediaPixelFormats.Gray16, null, pixels, 4);

            using var bitmap = ImageUtility.BitmapFromSource(source, DrawingPixelFormat.Format48bppRgb);

            var expected = new byte[] {
                1, 2, 3, 4, 0, 0, 0, 0, 0, 0, 0, 0,
                5, 6, 7, 8, 0, 0, 0, 0, 0, 0, 0, 0
            };
            Assert.That(CompatTestPixels.Bytes(bitmap), Is.EqualTo(expected));
        }

        [Test]
        public void BitmapFromSource_WiderSource_CopiesTheFirstStrideBytesOfEachRow() {
            var pixels = new ushort[] { 0x0201, 0x0403, 0x0605, 0x0807 };
            using var source = BitmapSource.Create(2, 2, 96, 96, MediaPixelFormats.Gray16, null, pixels, 4);

            using var bitmap = ImageUtility.BitmapFromSource(source, DrawingPixelFormat.Format8bppIndexed);

            Assert.That(CompatTestPixels.Bytes(bitmap), Is.EqualTo(new byte[] { 1, 2, 5, 6 }));
        }

        [Test]
        public void BitmapFromSource_CopiesInsteadOfSharing() {
            var pixels = CompatTestPixels.RandomBytes(16 * 8, seed: 3);
            using var created = BitmapSource.Create(8, 8, 96, 96, MediaPixelFormats.Gray16, null, pixels, 16);
            var source = new WriteableBitmap(created);

            using var bitmap = ImageUtility.BitmapFromSource(source, DrawingPixelFormat.Format16bppGrayScale);
            Marshal.WriteByte(source.BackBuffer, 0, (byte)(pixels[0] ^ 0xFF));

            Assert.That(CompatTestPixels.Bytes(bitmap), Is.EqualTo(pixels), "a later write to the source does not show");

            CompatTestPixels.Fill(bitmap, seed: 4);
            var sourceAfterBitmapWrite = CompatTestPixels.SourceBytes(source);
            Assert.That(sourceAfterBitmapWrite.Skip(1), Is.EqualTo(pixels.Skip(1)), "a write to the bitmap does not reach the source");

            var bitmapBytes = CompatTestPixels.Bytes(bitmap);
            source.Dispose();
            Assert.That(CompatTestPixels.Bytes(bitmap), Is.EqualTo(bitmapBytes), "the bitmap outlives the source");
        }

        [Test]
        public void BitmapFromSource_FrozenAndUnfrozenSources_GiveTheSameBytes() {
            var pixels = CompatTestPixels.RandomBytes(2 * 9 * 5, seed: 5);
            using var unfrozen = BitmapSource.Create(9, 5, 96, 96, MediaPixelFormats.Gray16, null, pixels, 18);
            using var frozen = BitmapSource.Create(9, 5, 96, 96, MediaPixelFormats.Gray16, null, pixels, 18);
            frozen.Freeze();

            using var fromUnfrozen = ImageUtility.BitmapFromSource(unfrozen);
            using var fromFrozen = ImageUtility.BitmapFromSource(frozen);

            Assert.That(CompatTestPixels.Bytes(fromUnfrozen), Is.EqualTo(pixels));
            Assert.That(CompatTestPixels.Bytes(fromFrozen), Is.EqualTo(pixels));
        }

        [Test]
        public void BitmapFromSource_RegionOfInterestSource_CopiesOnlyTheRegion() {
            using var parent = new Mat(6, 10, MatType.CV_16UC1);
            CompatTestPixels.Fill(parent, seed: 6);
            using var region = new Mat(parent, new OpenCvSharp.Rect(3, 1, 5, 4));
            using var source = new BitmapSource(region);
            Assume.That(region.IsContinuous(), Is.False);

            using var bitmap = ImageUtility.BitmapFromSource(source, DrawingPixelFormat.Format16bppGrayScale);

            Assert.That(CompatTestPixels.Bytes(bitmap), Is.EqualTo(CompatTestPixels.Bytes(region)));
        }

        [Test]
        public void BitmapFromSource_EmptySource_ThrowsFromLockBits() {
            using var source = new BitmapSource();

            Assert.That(() => ImageUtility.BitmapFromSource(source, DrawingPixelFormat.Format16bppGrayScale),
                Throws.TypeOf<NotSupportedException>().With.Message.Contains("format conversion"));
        }

        [Test]
        public void BitmapFromSource_UnsupportedFormat_ThrowsNotSupported() {
            using var source = BitmapSource.Create(2, 2, 96, 96, MediaPixelFormats.Gray16, null, new ushort[4], 4);

            Assert.That(() => ImageUtility.BitmapFromSource(source, DrawingPixelFormat.Format64bppArgb), Throws.TypeOf<NotSupportedException>());
        }

        /// <summary>
        /// CopyPixels into a caller buffer that is prefilled, so bytes it must not touch are checked too.
        /// </summary>
        private static IEnumerable<TestCaseData> CopyPixelsCases() {
            // width, height, rect (x, y, w, h; empty = 0 size), stride delta to the source step, buffer size delta
            yield return new TestCaseData(5, 3, Int32Rect.Empty, 0, 0).SetArgDisplayNames("whole", "fast path");
            yield return new TestCaseData(5, 3, Int32Rect.Empty, 0, -7).SetArgDisplayNames("whole", "short buffer");
            yield return new TestCaseData(5, 3, Int32Rect.Empty, 0, 9).SetArgDisplayNames("whole", "long buffer");
            yield return new TestCaseData(5, 3, Int32Rect.Empty, 4, 0).SetArgDisplayNames("whole", "padded stride");
            yield return new TestCaseData(5, 3, Int32Rect.Empty, -3, 0).SetArgDisplayNames("whole", "short stride");
            yield return new TestCaseData(5, 3, new Int32Rect(1, 1, 3, 2), 0, 0).SetArgDisplayNames("region", "step stride");
            yield return new TestCaseData(5, 3, new Int32Rect(2, 1, 9, 9), 0, 0).SetArgDisplayNames("region", "clipped");
            yield return new TestCaseData(CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), Int32Rect.Empty, 0, 0).SetArgDisplayNames("large", "fast path");
            yield return new TestCaseData(CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), Int32Rect.Empty, 0, -1001).SetArgDisplayNames("large", "short buffer");
            yield return new TestCaseData(CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), Int32Rect.Empty, 6, 0).SetArgDisplayNames("large", "padded stride");
        }

        [TestCaseSource(nameof(CopyPixelsCases))]
        public void CopyPixels_IntoAPointer_MatchesTheEarlierCode(int width, int height, Int32Rect rect, int strideDelta, int bufferDelta) {
            var pixels = CompatTestPixels.RandomBytes(width * height * 2, seed: width ^ height);
            using var source = BitmapSource.Create(width, height, 96, 96, MediaPixelFormats.Gray16, null, pixels, width * 2);
            int stride = (width * 2) + strideDelta;
            int bufferSize = (stride * height) + bufferDelta;
            var prefill = CompatTestPixels.RandomBytes((stride * height) + 64, seed: 99);
            var expected = (byte[])prefill.Clone();
            var actual = (byte[])prefill.Clone();
            using (var lease = source.LeaseMat()) {
                WithPinned(expected, pointer => LegacyCompatImaging.CopyPixels(lease.Mat, rect, pointer, bufferSize, stride));
            }

            WithPinned(actual, pointer => source.CopyPixels(rect, pointer, bufferSize, stride));

            Assert.That(actual, Is.EqualTo(expected));
        }

        [Test]
        public void CopyPixels_IntoAPointer_EmptySource_CopiesNothing() {
            using var source = new BitmapSource();
            var buffer = new byte[] { 1, 2, 3 };

            WithPinned(buffer, pointer => source.CopyPixels(Int32Rect.Empty, pointer, buffer.Length, 1));

            Assert.That(buffer, Is.EqualTo(new byte[] { 1, 2, 3 }));
        }

        /// <summary>
        /// A BitmapSource wrapping a caller's Mat can be copied into memory that overlaps its own pixels; the single
        /// memcpy of the earlier code moved the bytes like memmove.
        /// </summary>
        [TestCase(0, TestName = "{m}(destination one row before)")]
        [TestCase(2, TestName = "{m}(destination one row after)")]
        public void CopyPixels_IntoOverlappingMemory_MatchesTheEarlierCode(int destinationRow) {
            int height = CompatTestPixels.LargeHeight(2);
            var rows = new OpenCvSharp.Rect(0, 1, CompatTestPixels.LargeWidth, height);
            using var actual = new Mat(height + 2, CompatTestPixels.LargeWidth, MatType.CV_16UC1);
            CompatTestPixels.Fill(actual, seed: 21);
            using var expected = actual.Clone();
            int stride = (int)actual.Step();

            using (var region = new Mat(actual, rows))
            using (var source = new BitmapSource(region)) {
                source.CopyPixels(Int32Rect.Empty, actual.Data + (destinationRow * stride), height * stride, stride);
            }

            using (var region = new Mat(expected, rows)) {
                LegacyCompatImaging.CopyPixels(region, Int32Rect.Empty, expected.Data + (destinationRow * stride), height * stride, stride);
            }

            Assert.That(CompatTestPixels.Bytes(actual), Is.EqualTo(CompatTestPixels.Bytes(expected)));
        }

        private static byte[] LegacyBitmapFromSource(BitmapSource source, DrawingPixelFormat target) {
            using var mat = LegacyCompatImaging.ZeroedMat(source.PixelWidth, source.PixelHeight, DrawingBitmapFormats.MatTypeOf(target));
            int stride = (int)mat.Step();
            using (var lease = source.LeaseMat()) {
                LegacyCompatImaging.CopyPixels(lease.Mat, Int32Rect.Empty, mat.Data, mat.Rows * stride, stride);
            }

            return CompatTestPixels.Bytes(mat);
        }

        private static void WithPinned(byte[] buffer, Action<IntPtr> action) {
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try {
                action(handle.AddrOfPinnedObject());
            } finally {
                handle.Free();
            }
        }

        internal static MediaPixelFormat MediaFormat(string name) {
            return name switch {
                "Gray8" => MediaPixelFormats.Gray8,
                "Gray16" => MediaPixelFormats.Gray16,
                "Bgr24" => MediaPixelFormats.Bgr24,
                "Bgra32" => MediaPixelFormats.Bgra32,
                "Bgr32" => MediaPixelFormats.Bgr32,
                "Pbgra32" => MediaPixelFormats.Pbgra32,
                "Indexed8" => MediaPixelFormats.Indexed8,
                "Bgr565" => MediaPixelFormats.Bgr565,
                "Rgb48" => MediaPixelFormats.Rgb48,
                _ => throw new ArgumentOutOfRangeException(nameof(name))
            };
        }
    }
}
