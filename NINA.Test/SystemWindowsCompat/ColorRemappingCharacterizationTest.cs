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
using NINA.Image.ImageAnalysis;
using NUnit.Framework;
using OpenCvSharp;
using System.Drawing;
using System.Runtime.InteropServices;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;

namespace NINA.Test.SystemWindowsCompat {

    /// <summary>
    /// Pins what the compat <c>ColorRemapping.ApplyInPlace</c> does today with the only remapping filter there is,
    /// NINA.Image's <c>ColorRemappingGeneral</c>: the stretch of <c>ImageUtility.Stretch</c>/<c>StretchUnlinked</c>
    /// and of plugins such as Livestack (<c>ImageUtility.GetColorRemappingFilter(...).ApplyInPlace(bitmap)</c>).
    /// </summary>
    [TestFixture]
    public class ColorRemappingCharacterizationTest {

        private static readonly ushort[] GrayMap = Map(value => (ushort)(65535 - value));
        private static readonly ushort[] RedMap = Map(value => (ushort)(value ^ 0x1234));
        private static readonly ushort[] GreenMap = Map(value => (ushort)((value * 7) + 3));
        private static readonly ushort[] BlueMap = Map(value => (ushort)((value << 3) | (value >> 13)));

        private static IEnumerable<TestCaseData> Sizes(int bytesPerPixel) {
            yield return new TestCaseData(1, 1).SetArgDisplayNames("1x1");
            yield return new TestCaseData(7, 3).SetArgDisplayNames("7x3");
            yield return new TestCaseData(CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(bytesPerPixel)).SetArgDisplayNames("large");
            yield return new TestCaseData(CompatTestPixels.LargeWidth, (64 * 17) + 13).SetArgDisplayNames("large, partial band");
            yield return new TestCaseData((CompatTestPixels.LargeBytes / bytesPerPixel) + 1, 1).SetArgDisplayNames("large, one row");
            yield return new TestCaseData(CompatTestPixels.LargeBytes / bytesPerPixel / 3, 3).SetArgDisplayNames("large, three rows");
        }

        private static IEnumerable<TestCaseData> GraySizes() => Sizes(2);

        private static IEnumerable<TestCaseData> ColorSizes() => Sizes(6);

        [TestCaseSource(nameof(GraySizes))]
        public void ApplyInPlace_Gray16_MapsEverySampleLikeTheEarlierCode(int width, int height) {
            using var actual = new Bitmap(width, height, DrawingPixelFormat.Format16bppGrayScale);
            CompatTestPixels.Fill(actual, seed: width + height);
            using var expected = new Bitmap(actual);
            var original = CompatTestPixels.Bytes(actual);

            new ColorRemappingGeneral(GrayMap).ApplyInPlace(actual);
            new LegacyColorRemapping(GrayMap).LegacyApplyInPlace(expected);

            var result = CompatTestPixels.Bytes(actual);
            Assert.That(result, Is.EqualTo(CompatTestPixels.Bytes(expected)));
            Assert.That(result, Is.EqualTo(MapSamples(original, 0, original.Length / 2, _ => GrayMap)));
        }

        [TestCaseSource(nameof(ColorSizes))]
        public void ApplyInPlace_Rgb48_MapsMemoryChannelTwoWithTheRedMap(int width, int height) {
            using var actual = new Bitmap(width, height, DrawingPixelFormat.Format48bppRgb);
            CompatTestPixels.Fill(actual, seed: width * height);
            using var expected = new Bitmap(actual);
            var original = CompatTestPixels.Bytes(actual);

            new ColorRemappingGeneral(RedMap, GreenMap, BlueMap).ApplyInPlace(actual);
            new LegacyColorRemapping(RedMap, GreenMap, BlueMap).LegacyApplyInPlace(expected);

            var result = CompatTestPixels.Bytes(actual);
            Assert.That(result, Is.EqualTo(CompatTestPixels.Bytes(expected)));
            Assert.That(result, Is.EqualTo(MapSamples(original, 0, original.Length / 2, index => ChannelMap(index % 3))));
        }

        [Test]
        public void ApplyInPlace_EmptyBitmap_DoesNothing() {
            using var empty = new Bitmap();
            using var noRows = new Bitmap(4, 0, DrawingPixelFormat.Format16bppGrayScale);

            Assert.That(() => new ColorRemappingGeneral(GrayMap).ApplyInPlace(empty), Throws.Nothing);
            Assert.That(() => new ColorRemappingGeneral(GrayMap).ApplyInPlace(noRows), Throws.Nothing);
        }

        /// <summary>
        /// <c>ColorRemappingGeneral.ProcessFilter</c> ignores the stride and walks width × height samples from the
        /// first one, so in a padded buffer it maps the padding and leaves the end of the last rows alone.
        /// </summary>
        [TestCase(5, 4, 14)]
        [TestCase(CompatTestPixels.LargeWidth, 1100, (CompatTestPixels.LargeWidth * 2) + 6)]
        public void ApplyInPlace_PaddedStride_MapsTheFirstWidthTimesHeightSamples(int width, int height, int stride) {
            var buffer = CompatTestPixels.RandomBytes(stride * height, seed: 11);
            var original = (byte[])buffer.Clone();
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try {
                using var bitmap = new Bitmap(width, height, stride, DrawingPixelFormat.Format16bppGrayScale, handle.AddrOfPinnedObject());

                new ColorRemappingGeneral(GrayMap).ApplyInPlace(bitmap);
            } finally {
                handle.Free();
            }

            Assert.That(buffer, Is.EqualTo(MapSamples(original, 0, width * height, _ => GrayMap)));
        }

        [TestCase(10, 8, 2, 1, 4, 3)]
        [TestCase(CompatTestPixels.LargeWidth, 1200, 1, 2, CompatTestPixels.LargeWidth - 3, 1100)]
        public void ApplyInPlace_RegionOfInterest_MapsWidthTimesHeightSamplesFromTheRegionsStart(int parentWidth, int parentHeight, int x, int y, int width, int height) {
            using var parent = new Mat(parentHeight, parentWidth, MatType.CV_16UC1);
            CompatTestPixels.Fill(parent, seed: 12);
            var original = CompatTestPixels.Bytes(parent);
            using var bitmap = new Bitmap(new Mat(parent, new OpenCvSharp.Rect(x, y, width, height)));

            new ColorRemappingGeneral(GrayMap).ApplyInPlace(bitmap);

            Assert.That(CompatTestPixels.Bytes(parent), Is.EqualTo(MapSamples(original, (y * parentWidth) + x, width * height, _ => GrayMap)));
        }

        /// <summary>
        /// A gray filter on a colour bitmap and a colour filter on a gray one take the other branch of
        /// <c>ProcessFilter</c>, whose maps are null: it throws on the first sample, before writing anything.
        /// </summary>
        [TestCase(DrawingPixelFormat.Format48bppRgb, true)]
        [TestCase(DrawingPixelFormat.Format16bppGrayScale, false)]
        public void ApplyInPlace_FilterForTheOtherFormat_ThrowsNullReferenceAndLeavesTheBitmap(DrawingPixelFormat format, bool grayFilter) {
            int height = CompatTestPixels.LargeHeight(DrawingBitmapFormats.BytesPerPixel(format));
            using var bitmap = new Bitmap(CompatTestPixels.LargeWidth, height, format);
            CompatTestPixels.Fill(bitmap, seed: 13);
            var original = CompatTestPixels.Bytes(bitmap);
            var filter = grayFilter ? new ColorRemappingGeneral(GrayMap) : new ColorRemappingGeneral(RedMap, GreenMap, BlueMap);

            Assert.That(() => filter.ApplyInPlace(bitmap), Throws.TypeOf<NullReferenceException>());
            Assert.That(CompatTestPixels.Bytes(bitmap), Is.EqualTo(original));
        }

        /// <summary>
        /// A subclass gets exactly one <c>ProcessFilter</c> call over the whole image, on the calling thread.
        /// </summary>
        [Test]
        public void ApplyInPlace_Subclass_GetsOneProcessFilterCallForTheWholeImage() {
            int height = CompatTestPixels.LargeHeight(2);
            using var bitmap = new Bitmap(CompatTestPixels.LargeWidth, height, DrawingPixelFormat.Format16bppGrayScale);
            Mat mat = bitmap;
            var filter = new RecordingColorRemapping(GrayMap);

            filter.ApplyInPlace(bitmap);

            Assert.That(filter.Calls, Has.Count.EqualTo(1));
            var call = filter.Calls[0];
            Assert.That(call.Rect, Is.EqualTo(new Rectangle(0, 0, CompatTestPixels.LargeWidth, height)));
            Assert.That(call.Width, Is.EqualTo(CompatTestPixels.LargeWidth));
            Assert.That(call.Height, Is.EqualTo(height));
            Assert.That(call.Stride, Is.EqualTo(CompatTestPixels.LargeWidth * 2));
            Assert.That(call.ImageData, Is.EqualTo(mat.Data));
            Assert.That(call.PixelFormat, Is.EqualTo(DrawingPixelFormat.Format16bppGrayScale));
            Assert.That(call.ThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
        }

        /// <summary>
        /// The banded path is chosen by the full name of NINA.Image's <c>ColorRemappingGeneral</c>. A rename would
        /// switch it off without changing a byte of the result, so the choice itself is pinned here.
        /// </summary>
        [TestCase(DrawingPixelFormat.Format16bppGrayScale)]
        [TestCase(DrawingPixelFormat.Format48bppRgb)]
        public void ApplyInPlace_ColorRemappingGeneral_RemapsALargeBitmapInBands(DrawingPixelFormat format) {
            int height = CompatTestPixels.LargeHeight(DrawingBitmapFormats.BytesPerPixel(format));
            using var bitmap = new Bitmap(CompatTestPixels.LargeWidth, height, format);
            bool gray = format == DrawingPixelFormat.Format16bppGrayScale;
            var filter = gray ? new ColorRemappingGeneral(GrayMap) : new ColorRemappingGeneral(RedMap, GreenMap, BlueMap);
            var subclass = gray ? new LegacyColorRemapping(GrayMap) : new LegacyColorRemapping(RedMap, GreenMap, BlueMap);

            var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), System.Drawing.Imaging.ImageLockMode.ReadWrite, format);

            try {
                Assert.That(filter.CanProcessInBands(data), Is.True);
                Assert.That(subclass.CanProcessInBands(data), Is.False, "a subclass gets the single call");
            } finally {
                bitmap.UnlockBits(data);
            }
        }

        [Test]
        public void ApplyInPlace_WritesTheBitmapsOwnBuffer() {
            using var bitmap = new Bitmap(6, 4, DrawingPixelFormat.Format16bppGrayScale);
            CompatTestPixels.Fill(bitmap, seed: 14);
            Mat shared = bitmap;
            using var clone = bitmap.GetMat();
            var original = CompatTestPixels.Bytes(clone);

            new ColorRemappingGeneral(GrayMap).ApplyInPlace(bitmap);

            Assert.That(CompatTestPixels.Bytes(shared), Is.EqualTo(MapSamples(original, 0, 24, _ => GrayMap)), "the Mat the implicit conversion returns is the bitmap's own");
            Assert.That(CompatTestPixels.Bytes(clone), Is.EqualTo(original), "GetMat copies");
        }

        private static ushort[] ChannelMap(int memoryChannel) {
            return memoryChannel switch {
                RGB.R => RedMap,
                RGB.G => GreenMap,
                _ => BlueMap
            };
        }

        private static ushort[] Map(Func<int, ushort> function) {
            return Enumerable.Range(0, 65536).Select(function).ToArray();
        }

        /// <summary>
        /// The bytes with <paramref name="count"/> 16-bit samples from sample <paramref name="first"/> on mapped
        /// through the map chosen by each sample's index relative to <paramref name="first"/>.
        /// </summary>
        private static byte[] MapSamples(byte[] bytes, int first, int count, Func<int, ushort[]> mapOf) {
            var result = (byte[])bytes.Clone();
            for (int i = 0; i < count; i++) {
                int offset = (first + i) * 2;
                ushort value = BitConverter.ToUInt16(result, offset);
                ushort mapped = mapOf(i)[value];
                result[offset] = (byte)mapped;
                result[offset + 1] = (byte)(mapped >> 8);
            }

            return result;
        }

        private sealed record ProcessFilterCall(int Width, int Height, int Stride, IntPtr ImageData, DrawingPixelFormat PixelFormat, Rectangle Rect, int ThreadId);

        private sealed class RecordingColorRemapping : ColorRemappingGeneral {

            public RecordingColorRemapping(ushort[] grayMap) : base(grayMap) {
            }

            public List<ProcessFilterCall> Calls { get; } = new List<ProcessFilterCall>();

            protected override void ProcessFilter(UnmanagedImage image, Rectangle rect) {
                lock (Calls) {
                    Calls.Add(new ProcessFilterCall(image.Width, image.Height, image.Stride, image.ImageData, image.PixelFormat, rect, Environment.CurrentManagedThreadId));
                }

                base.ProcessFilter(image, rect);
            }
        }
    }
}
