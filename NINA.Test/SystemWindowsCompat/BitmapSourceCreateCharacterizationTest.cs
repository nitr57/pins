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
using NINA.Image.ImageData;
using NUnit.Framework;
using OpenCvSharp;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using MediaPixelFormat = System.Windows.Media.PixelFormat;
using MediaPixelFormats = System.Windows.Media.PixelFormats;

namespace NINA.Test.SystemWindowsCompat {

    /// <summary>
    /// Pins the copies of <c>BitmapSource.Create</c>: from a pointer as <c>ImageUtility.ConvertBitmap</c> uses it at
    /// the end of every stretch and debayer, and from an array as <c>ImageUtility.CreateSourceFromArray</c> uses it
    /// for every rendered frame. Bytes the pointer copy does not reach stay uninitialized today and are not compared.
    /// </summary>
    [TestFixture]
    public class BitmapSourceCreateCharacterizationTest {

        private static readonly string[] MediaFormats = { "Gray8", "Gray16", "Bgr24", "Bgra32", "Bgr32", "Pbgra32", "Indexed8", "Bgr565", "Rgb48" };

        private static IEnumerable<TestCaseData> PointerCases() {
            foreach (var format in MediaFormats) {
                // stride delta to the packed row, buffer size delta to stride * height
                yield return new TestCaseData(format, 5, 3, 0, 0).SetArgDisplayNames(format, "5x3", "packed");
                yield return new TestCaseData(format, 5, 3, 6, 0).SetArgDisplayNames(format, "5x3", "padded source");
                yield return new TestCaseData(format, 5, 3, 0, -1).SetArgDisplayNames(format, "5x3", "one byte short");
            }

            yield return new TestCaseData("Gray16", 5, 3, -3, 0).SetArgDisplayNames("Gray16", "5x3", "stride below the row");
            yield return new TestCaseData("Gray16", 5, 3, 0, 1000).SetArgDisplayNames("Gray16", "5x3", "long buffer");
            yield return new TestCaseData("Gray16", 5, 3, 0, -30).SetArgDisplayNames("Gray16", "5x3", "no row");
            yield return new TestCaseData("Gray16", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), 0, 0).SetArgDisplayNames("Gray16", "large", "packed");
            yield return new TestCaseData("Rgb48", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(6), 0, 0).SetArgDisplayNames("Rgb48", "large", "packed");
            yield return new TestCaseData("Bgra32", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(4), 0, 0).SetArgDisplayNames("Bgra32", "large", "packed");
            yield return new TestCaseData("Gray16", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), 10, 0).SetArgDisplayNames("Gray16", "large", "padded source");
            yield return new TestCaseData("Gray16", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), -2, 0).SetArgDisplayNames("Gray16", "large", "stride below the row");
            yield return new TestCaseData("Rgb48", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(6), 0, -(CompatTestPixels.LargeWidth * 6 * 5) - 1).SetArgDisplayNames("Rgb48", "large", "six rows short");
            yield return new TestCaseData("Gray8", (CompatTestPixels.LargeBytes) + 1, 1, 0, 0).SetArgDisplayNames("Gray8", "large", "one row");
        }

        [TestCaseSource(nameof(PointerCases))]
        public void Create_FromPointer_CopiesLikeTheEarlierCode(string formatName, int width, int height, int strideDelta, int bufferDelta) {
            MediaPixelFormat format = BitmapBufferCharacterizationTest.MediaFormat(formatName);
            int stride = (width * format.BitsPerPixel / 8) + strideDelta;
            int bufferSize = (stride * height) + bufferDelta;
            var buffer = CompatTestPixels.RandomBytes(Math.Max(stride * height, 0) + Math.Max(bufferDelta, 0), seed: width + stride);
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try {
                using var expected = LegacyCompatImaging.CreateFromBuffer(width, height, format, handle.AddrOfPinnedObject(), bufferSize, stride);

                using var actual = BitmapSource.Create(width, height, 96, 96, format, null, handle.AddrOfPinnedObject(), bufferSize, stride);

                using var lease = actual.LeaseMat();
                Assert.That(lease.Mat.Type(), Is.EqualTo(expected.Type()));
                Assert.That(lease.Mat.Size(), Is.EqualTo(expected.Size()));
                AssertWrittenBytesEqual(lease.Mat, expected, LegacyCompatImaging.CreateFromBufferWrittenBytes(height, expected.Step(), bufferSize, stride));
            } finally {
                handle.Free();
            }
        }

        [Test]
        public void Create_FromPointer_ZeroStride_CopiesNothingAndDoesNotThrow() {
            var buffer = new byte[64];
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try {
                using var source = BitmapSource.Create(4, 4, 96, 96, MediaPixelFormats.Gray8, null, handle.AddrOfPinnedObject(), buffer.Length, 0);

                Assert.That(source.PixelWidth, Is.EqualTo(4));
                Assert.That(source.PixelHeight, Is.EqualTo(4));
            } finally {
                handle.Free();
            }
        }

        /// <summary>
        /// A negative stride becomes a negative row length, which Buffer.MemoryCopy rejects when it converts it.
        /// </summary>
        [Test]
        public void Create_FromPointer_NegativeStride_ThrowsOverflow() {
            var buffer = new byte[64];
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try {
                Assert.That(() => BitmapSource.Create(4, 4, 96, 96, MediaPixelFormats.Gray8, null, handle.AddrOfPinnedObject(), buffer.Length, -10),
                    Throws.TypeOf<OverflowException>());
            } finally {
                handle.Free();
            }
        }

        [Test]
        public void Create_FromPointer_CopiesAnUnfrozenOpenCvOwnedImage() {
            var buffer = CompatTestPixels.RandomBytes(CompatTestPixels.LargeWidth * 2 * CompatTestPixels.LargeHeight(2), seed: 31);
            var original = (byte[])buffer.Clone();
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            BitmapSource source;
            try {
                source = BitmapSource.Create(CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), 96, 96, MediaPixelFormats.Gray16, null,
                    handle.AddrOfPinnedObject(), buffer.Length, CompatTestPixels.LargeWidth * 2);
                buffer[0] ^= 0xFF;
            } finally {
                handle.Free();
            }

            using (source) {
                Assert.That(source.IsFrozen, Is.False);
                Assert.That(CompatTestPixels.SourceBytes(source), Is.EqualTo(original), "a copy, not a view of the buffer");
                source.Freeze();
                using var shared = source.TryShareMat();
                Assert.That(shared, Is.Not.Null, "OpenCV owns the buffer, so a frozen image can share it");
            }
        }

        /// <summary>
        /// <c>ImageUtility.ConvertBitmap</c> from every bitmap format into every image format it can be asked for:
        /// a narrower target cuts each row at the stride of the target, a wider one leaves the rest uninitialized.
        /// </summary>
        private static IEnumerable<TestCaseData> ConvertBitmapCases() {
            var bitmapFormats = new[] {
                DrawingPixelFormat.Format8bppIndexed,
                DrawingPixelFormat.Format16bppGrayScale,
                DrawingPixelFormat.Format24bppRgb,
                DrawingPixelFormat.Format32bppArgb,
                DrawingPixelFormat.Format48bppRgb
            };
            foreach (var bitmapFormat in bitmapFormats) {
                foreach (var target in new[] { "Gray8", "Gray16", "Bgr24", "Bgra32", "Rgb48" }) {
                    yield return new TestCaseData(bitmapFormat, target, 7, 3).SetArgDisplayNames(bitmapFormat.ToString(), target, "7x3");
                }
            }

            yield return new TestCaseData(DrawingPixelFormat.Format16bppGrayScale, "Gray16", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2)).SetArgDisplayNames("Format16bppGrayScale", "Gray16", "large");
            yield return new TestCaseData(DrawingPixelFormat.Format48bppRgb, "Rgb48", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(6)).SetArgDisplayNames("Format48bppRgb", "Rgb48", "large");
            yield return new TestCaseData(DrawingPixelFormat.Format24bppRgb, "Bgr24", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(3)).SetArgDisplayNames("Format24bppRgb", "Bgr24", "large");
            yield return new TestCaseData(DrawingPixelFormat.Format48bppRgb, "Gray16", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(6)).SetArgDisplayNames("Format48bppRgb", "Gray16", "large");
        }

        [TestCaseSource(nameof(ConvertBitmapCases))]
        public void ConvertBitmap_MatchesTheEarlierCode(DrawingPixelFormat bitmapFormat, string targetName, int width, int height) {
            MediaPixelFormat target = BitmapBufferCharacterizationTest.MediaFormat(targetName);
            using var bitmap = new Bitmap(width, height, bitmapFormat);
            CompatTestPixels.Fill(bitmap, seed: width * 3);
            Mat bitmapMat = bitmap;
            int stride = (int)bitmapMat.Step();
            using var expected = LegacyCompatImaging.CreateFromBuffer(width, height, target, bitmapMat.Data, stride * height, stride);

            using var actual = ImageUtility.ConvertBitmap(bitmap, target);

            CompatTestPixels.Fill(bitmap, seed: 1);
            using var lease = actual.LeaseMat();
            Assert.That(lease.Mat.Type(), Is.EqualTo(expected.Type()));
            AssertWrittenBytesEqual(lease.Mat, expected, LegacyCompatImaging.CreateFromBufferWrittenBytes(height, expected.Step(), stride * height, stride));
        }

        [TestCase(DrawingPixelFormat.Format16bppRgb565, "Bgr565")]
        [TestCase(DrawingPixelFormat.Format32bppRgb, "Bgra32")]
        [TestCase(DrawingPixelFormat.Format32bppArgb, "Bgra32")]
        [TestCase(DrawingPixelFormat.Format32bppPArgb, "Gray16")]
        [TestCase(DrawingPixelFormat.Format16bppGrayScale, "Gray16")]
        [TestCase(DrawingPixelFormat.Format24bppRgb, "Gray16")]
        [TestCase(DrawingPixelFormat.Format48bppRgb, "Gray16")]
        [TestCase(DrawingPixelFormat.Format8bppIndexed, "Gray16")]
        public void ConvertBitmap_WithoutTargetFormat_PicksTheTargetFromTheBitmapFormat(DrawingPixelFormat bitmapFormat, string expectedTarget) {
            using var bitmap = new Bitmap(6, 2, bitmapFormat);
            CompatTestPixels.Fill(bitmap, seed: 32);
            Mat bitmapMat = bitmap;
            int stride = (int)bitmapMat.Step();
            using var expected = LegacyCompatImaging.CreateFromBuffer(6, 2, BitmapBufferCharacterizationTest.MediaFormat(expectedTarget), bitmapMat.Data, stride * 2, stride);

            using var actual = ImageUtility.ConvertBitmap(bitmap);

            using var lease = actual.LeaseMat();
            Assert.That(lease.Mat.Type(), Is.EqualTo(expected.Type()));
            AssertWrittenBytesEqual(lease.Mat, expected, LegacyCompatImaging.CreateFromBufferWrittenBytes(2, expected.Step(), stride * 2, stride));
        }

        [TestCase(5, 3)]
        [TestCase(CompatTestPixels.LargeWidth, 1100)]
        public void CreateSourceFromArray_CopiesTheArrayIntoAFrozenGray16Image(int width, int height) {
            var pixels = CompatTestPixels.RandomUShorts(width * height, seed: 33);
            var expected = MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
            var properties = new ImageProperties(width, height, 16, false, 0, 0);

            using var source = ImageUtility.CreateSourceFromArray(new ImageArray(pixels), properties, MediaPixelFormats.Gray16);
            pixels[0] ^= 0xFFFF;

            Assert.That(source.IsFrozen, Is.True);
            Assert.That(source.Format == MediaPixelFormats.Gray16, Is.True);
            Assert.That(CompatTestPixels.SourceBytes(source), Is.EqualTo(expected));
            using var shared = source.TryShareMat();
            Assert.That(shared, Is.Not.Null, "OpenCV owns the buffer");
        }

        private static IEnumerable<TestCaseData> ArrayCases() {
            yield return new TestCaseData("Gray16", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), 0).SetArgDisplayNames("Gray16", "large", "packed");
            yield return new TestCaseData("Gray16", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), CompatTestPixels.LargeWidth * 2).SetArgDisplayNames("Gray16", "large", "explicit packed stride");
            yield return new TestCaseData("Gray16", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), (CompatTestPixels.LargeWidth * 2) + 6).SetArgDisplayNames("Gray16", "large", "padded");
            yield return new TestCaseData("Rgb48", CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(6), 0).SetArgDisplayNames("Rgb48", "large", "packed");
            yield return new TestCaseData("Gray8", CompatTestPixels.LargeBytes + 1, 1, 0).SetArgDisplayNames("Gray8", "large", "one row");
            yield return new TestCaseData("Bgr24", 7, 3, 0).SetArgDisplayNames("Bgr24", "7x3", "packed");
        }

        [TestCaseSource(nameof(ArrayCases))]
        public void Create_FromArray_MatchesTheEarlierCode(string formatName, int width, int height, int stride) {
            MediaPixelFormat format = BitmapBufferCharacterizationTest.MediaFormat(formatName);
            int pitch = stride == 0 ? width * format.BitsPerPixel / 8 : stride;
            var pixels = CompatTestPixels.RandomBytes(pitch * height, seed: width ^ pitch);
            using var expected = new Mat(height, width, (MatType)format);
            LegacyCompatImaging.CopyArrayToMat(pixels, stride, expected);

            using var actual = BitmapSource.Create(width, height, 96, 96, format, null, pixels, stride);

            Assert.That(CompatTestPixels.SourceBytes(actual), Is.EqualTo(CompatTestPixels.Bytes(expected)));
        }

        [Test]
        public void Create_FromArray_UShortAndIntArrays_CopyTheirRawBytes() {
            var shorts = CompatTestPixels.RandomUShorts(CompatTestPixels.LargeWidth * CompatTestPixels.LargeHeight(2), seed: 34);
            var ints = new int[CompatTestPixels.LargeWidth * CompatTestPixels.LargeHeight(4)];
            new Random(35).NextBytes(MemoryMarshal.AsBytes(ints.AsSpan()));

            using var gray16 = BitmapSource.Create(CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(2), 96, 96, MediaPixelFormats.Gray16, null, shorts, 0);
            using var bgra32 = BitmapSource.Create(CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(4), 96, 96, MediaPixelFormats.Bgra32, null, ints, 0);

            Assert.That(CompatTestPixels.SourceBytes(gray16), Is.EqualTo(MemoryMarshal.AsBytes(shorts.AsSpan()).ToArray()));
            Assert.That(CompatTestPixels.SourceBytes(bgra32), Is.EqualTo(MemoryMarshal.AsBytes(ints.AsSpan()).ToArray()));
        }

        /// <summary>
        /// The reported format is the one the bitmap was created with, also where formats share a Mat layout
        /// (Bgra32, Bgr32 and Pbgra32; Gray8 and Indexed8; Gray16 and Bgr565). The Mat type alone used to report the
        /// first of them, so <c>ImageArrayExposureData.FromBitmapSource</c> rejected a Bgr32 or Pbgra32 source as
        /// Bgra32.
        /// </summary>
        [TestCase("Bgra32")]
        [TestCase("Bgr32")]
        [TestCase("Pbgra32")]
        [TestCase("Gray8")]
        [TestCase("Indexed8")]
        [TestCase("Gray16")]
        [TestCase("Bgr565")]
        [TestCase("Bgr24")]
        [TestCase("Rgb48")]
        public void Format_IsTheFormatTheBitmapWasCreatedWith(string createdAs) {
            MediaPixelFormat format = BitmapBufferCharacterizationTest.MediaFormat(createdAs);
            int stride = 2 * format.BitsPerPixel / 8;

            using var source = BitmapSource.Create(2, 2, 96, 96, format, null, new byte[stride * 2], stride);

            Assert.That(source.Format.ToString(), Is.EqualTo(createdAs));
        }

        /// <summary>
        /// A format without a name gets the Mat layout of its bit count, or Bgr24 for a bit count no layout has. Its
        /// bits per pixel are still reported only where they match the Mat, because callers derive strides from them.
        /// </summary>
        [TestCase(64, 3, "Bgr24")]
        [TestCase(16, 2, "PixelFormat(16bpp)")]
        public void Format_OfAnUnnamedFormat_HasTheBitsPerPixelOfTheMat(int bitsPerPixel, int bytesPerPixel, string reported) {
            var unnamed = new MediaPixelFormat { BitsPerPixel = bitsPerPixel };
            int stride = 2 * bytesPerPixel;

            using var source = BitmapSource.Create(2, 2, 96, 96, unnamed, null, new byte[stride * 2], stride);
            using var lease = source.LeaseMat();

            Assert.That(lease.Mat.ElemSize(), Is.EqualTo(bytesPerPixel), "the Mat layout");
            Assert.That(source.Format.BitsPerPixel, Is.EqualTo(bytesPerPixel * 8));
            Assert.That(source.Format.ToString(), Is.EqualTo(reported));
        }

        private static IEnumerable<TestCaseData> NewBitmapCases() {
            foreach (var format in MediaFormats) {
                yield return new TestCaseData(format, "pointer").SetArgDisplayNames(format, "Create from a pointer");
                yield return new TestCaseData(format, "WriteableBitmap").SetArgDisplayNames(format, "WriteableBitmap");
                yield return new TestCaseData(format, "RenderTargetBitmap").SetArgDisplayNames(format, "RenderTargetBitmap");
            }
        }

        /// <summary>
        /// The other ways to make a new bitmap report the format as <c>BitmapSource.Create</c> from an array does.
        /// </summary>
        [TestCaseSource(nameof(NewBitmapCases))]
        public void Format_OfANewBitmap_IsReportedAsByCreate(string formatName, string constructor) {
            MediaPixelFormat format = BitmapBufferCharacterizationTest.MediaFormat(formatName);
            int stride = 2 * format.BitsPerPixel / 8;
            var pixels = new byte[stride * 2];
            using var created = BitmapSource.Create(2, 2, 96, 96, format, null, pixels, stride);
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try {
                using BitmapSource bitmap = constructor switch {
                    "pointer" => BitmapSource.Create(2, 2, 96, 96, format, null, handle.AddrOfPinnedObject(), pixels.Length, stride),
                    "WriteableBitmap" => new WriteableBitmap(2, 2, 96, 96, format, null),
                    _ => new RenderTargetBitmap(2, 2, 96, 96, format)
                };

                Assert.That(bitmap.Format.ToString(), Is.EqualTo(created.Format.ToString()));
            } finally {
                handle.Free();
            }
        }

        private static void AssertWrittenBytesEqual(Mat actual, Mat expected, bool[] written) {
            Assert.That(actual.Step(), Is.EqualTo(expected.Step()));
            var actualBytes = RawBytes(actual);
            var expectedBytes = RawBytes(expected);
            Assert.That(written.Length, Is.EqualTo(expectedBytes.Length));
            for (int i = 0; i < written.Length; i++) {
                if (written[i] && actualBytes[i] != expectedBytes[i]) {
                    Assert.Fail($"Byte {i} (row {i / actual.Step()}) is {actualBytes[i]}, the earlier code wrote {expectedBytes[i]}.");
                }
            }
        }

        private static byte[] RawBytes(Mat mat) {
            var bytes = new byte[mat.Step() * mat.Rows];
            Marshal.Copy(mat.Data, bytes, 0, bytes.Length);
            return bytes;
        }
    }
}
