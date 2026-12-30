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
using Accord.Imaging.Filters;
using NINA.Core.Enum;
using NINA.Image.ImageAnalysis;
using NUnit.Framework;
using OpenCvSharp;
using System.Drawing;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;

namespace NINA.Test.SystemWindowsCompat {

    /// <summary>
    /// Pins what the compat <c>BayerFilter</c> base does today: the pattern flip of its setter and how
    /// <c>Apply</c> allocates and hands over the destination. Its only subclass is NINA.Image's
    /// <c>BayerFilter16bpp</c>, which <c>ImageUtility.Debayer</c> uses, also for plugins such as Livestack.
    /// </summary>
    [TestFixture]
    public class BayerFilterCharacterizationTest {

        [Test]
        public void BayerPattern_TwoByTwo_IsStoredPointMirrored() {
            var filter = new BayerFilter16bpp();
            var pattern = new int[,] { { 1, 2 }, { 3, 4 } };

            filter.BayerPattern = pattern;
            pattern[0, 0] = 9;

            Assert.That(filter.BayerPattern, Is.EqualTo(new int[,] { { 4, 3 }, { 2, 1 } }));
            Assert.That(filter.BayerPattern, Is.Not.SameAs(pattern), "a flipped copy");
        }

        [Test]
        public void BayerPattern_OtherShapes_AreStoredAsGiven() {
            var filter = new BayerFilter16bpp();
            var wide = new int[,] { { 1, 2, 0 }, { 3, 4, 0 } };

            filter.BayerPattern = wide;
            Assert.That(filter.BayerPattern, Is.SameAs(wide));

            filter.BayerPattern = null;
            Assert.That(filter.BayerPattern, Is.Null);
        }

        [Test]
        public void PerformDemosaicing_DefaultsToTrue() {
            Assert.That(new BayerFilter16bpp().PerformDemosaicing, Is.True);
        }

        private static IEnumerable<TestCaseData> DebayerCases() {
            var sizes = new (int Width, int Height, string Name)[] {
                (3, 3, "3x3"),
                (4, 4, "4x4"),
                (5, 7, "5x7"),
                (6, 2, "6x2")
            };
            var patterns = new[] { SensorType.RGGB, SensorType.RGBG, SensorType.GRGB, SensorType.GRBG, SensorType.GBGR, SensorType.GBRG, SensorType.BGRG, SensorType.BGGR };
            foreach (var pattern in patterns) {
                foreach (var size in sizes) {
                    yield return new TestCaseData(pattern, size.Width, size.Height, true, true, true).SetArgDisplayNames(pattern.ToString(), size.Name, "demosaic", "colour+lum");
                }
            }

            yield return new TestCaseData(SensorType.RGGB, CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(6), true, true, true).SetArgDisplayNames("RGGB", "large", "demosaic", "colour+lum");

            yield return new TestCaseData(SensorType.GBRG, 9, 5, false, false, false).SetArgDisplayNames("GBRG", "9x5", "copy pattern", "no planes");
            yield return new TestCaseData(SensorType.RGGB, CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(6), false, true, false).SetArgDisplayNames("RGGB", "large", "copy pattern", "colour");
            yield return new TestCaseData(SensorType.BGGR, CompatTestPixels.LargeWidth, CompatTestPixels.LargeHeight(6), true, false, true).SetArgDisplayNames("BGGR", "large", "demosaic", "lum");
        }

        /// <summary>
        /// The debayered image and planes equal what the earlier <c>Apply</c> produced from the same mosaic.
        /// </summary>
        [TestCaseSource(nameof(DebayerCases))]
        public void Apply_BayerFilter16bpp_MatchesTheEarlierCode(SensorType pattern, int width, int height, bool demosaic, bool saveColor, bool saveLum) {
            using var mosaic = new Bitmap(width, height, DrawingPixelFormat.Format16bppGrayScale);
            CompatTestPixels.Fill(mosaic, seed: (int)pattern + width);
            var mosaicBytes = CompatTestPixels.Bytes(mosaic);
            var filter = new BayerFilter16bpp { BayerPattern = PatternOf(pattern), PerformDemosaicing = demosaic, SaveColorChannels = saveColor, SaveLumChannel = saveLum };
            var reference = new LegacyBayerFilter { BayerPattern = PatternOf(pattern), PerformDemosaicing = demosaic, SaveColorChannels = saveColor, SaveLumChannel = saveLum };
            CompatTestPixels.PoisonHeap(height, width, MatType.CV_16UC3);

            using var actual = filter.Apply(mosaic);
            using var expected = reference.LegacyApply(mosaic);

            Assert.That(actual.PixelFormat, Is.EqualTo(DrawingPixelFormat.Format48bppRgb));
            Assert.That(actual.Width, Is.EqualTo(width));
            Assert.That(actual.Height, Is.EqualTo(height));
            Assert.That(CompatTestPixels.Bytes(actual), Is.EqualTo(CompatTestPixels.Bytes(expected)));
            Assert.That(CompatTestPixels.Bytes(mosaic), Is.EqualTo(mosaicBytes), "the source is only read");
            if (saveColor || saveLum) {
                Assert.That(filter.LRGBArrays.Lum, Is.EqualTo(reference.LRGBArrays.Lum));
                Assert.That(filter.LRGBArrays.Red, Is.EqualTo(reference.LRGBArrays.Red));
                Assert.That(filter.LRGBArrays.Green, Is.EqualTo(reference.LRGBArrays.Green));
                Assert.That(filter.LRGBArrays.Blue, Is.EqualTo(reference.LRGBArrays.Blue));
            } else {
                Assert.That(filter.LRGBArrays, Is.Null);
            }
        }

        /// <summary>
        /// The destination starts zeroed, as in Accord and GDI+: a subclass that writes nothing returns black.
        /// </summary>
        [Test]
        public void Apply_DestinationStartsZeroed_EvenOnReusedMemory() {
            int height = CompatTestPixels.LargeHeight(6);
            using var mosaic = new Bitmap(CompatTestPixels.LargeWidth, height, DrawingPixelFormat.Format16bppGrayScale);
            CompatTestPixels.Fill(mosaic, seed: 21);
            CompatTestPixels.PoisonHeap(height, CompatTestPixels.LargeWidth, MatType.CV_16UC3);
            Assume.That(CompatTestPixels.FreshMatIsDirty(height, CompatTestPixels.LargeWidth, MatType.CV_16UC3), Is.True, "the allocator returned fresh memory");

            using var result = new RecordingBayerFilter().Apply(mosaic);

            Assert.That(result.PixelFormat, Is.EqualTo(DrawingPixelFormat.Format48bppRgb));
            Assert.That(CompatTestPixels.Bytes(result).All(value => value == 0), Is.True);
        }

        /// <summary>
        /// <c>ProcessFilter</c> runs once on the calling thread with both buffers as LockBits hands them out.
        /// </summary>
        [Test]
        public void Apply_HandsTheLockedBuffersToOneProcessFilterCall() {
            using var mosaic = new Bitmap(9, 4, DrawingPixelFormat.Format16bppGrayScale);
            Mat source = mosaic;
            var filter = new RecordingBayerFilter();

            using var result = filter.Apply(mosaic);

            Mat destination = result;
            Assert.That(filter.Calls, Is.EqualTo(new[] {
                (source.Data, 9, 4, 18, DrawingPixelFormat.Format16bppGrayScale, destination.Data, 9, 4, 54, DrawingPixelFormat.Format48bppRgb, Environment.CurrentManagedThreadId)
            }));
        }

        [Test]
        public void Apply_SourceFormatWithoutTranslation_KeepsTheSourceFormat() {
            using var source = new Bitmap(5, 3, DrawingPixelFormat.Format8bppIndexed);
            CompatTestPixels.Fill(source, seed: 22);

            using var result = new RecordingBayerFilter().Apply(source);

            Assert.That(result.PixelFormat, Is.EqualTo(DrawingPixelFormat.Format8bppIndexed));
            Assert.That(CompatTestPixels.Bytes(result).All(value => value == 0), Is.True);
        }

        [Test]
        public void Apply_EmptySource_ThrowsNotSupportedForTheUndefinedFormat() {
            using var source = new Bitmap();

            Assert.That(() => new BayerFilter16bpp { BayerPattern = PatternOf(SensorType.RGGB) }.Apply(source),
                Throws.TypeOf<NotSupportedException>().With.Message.EqualTo("Bitmap creation with pixel format Undefined is not supported."));
        }

        /// <summary>
        /// A single row has only two of the three colours, so <c>BayerFilter16bpp</c>'s border average divides by a
        /// zero count.
        /// </summary>
        [Test]
        public void Apply_SingleRowMosaic_ThrowsDivideByZero() {
            using var mosaic = new Bitmap(5, 1, DrawingPixelFormat.Format16bppGrayScale);

            Assert.That(() => new BayerFilter16bpp { BayerPattern = PatternOf(SensorType.RGGB) }.Apply(mosaic), Throws.TypeOf<DivideByZeroException>());
        }

        [Test]
        public void Apply_ProcessFilterException_PropagatesUnwrapped() {
            using var mosaic = new Bitmap(4, 4, DrawingPixelFormat.Format16bppGrayScale);

            Assert.That(() => new RecordingBayerFilter { Throw = true }.Apply(mosaic), Throws.TypeOf<InvalidOperationException>());
        }

        /// <summary>
        /// The table <c>ImageUtility.Debayer</c> hands the filter for each pattern.
        /// </summary>
        private static int[,] PatternOf(SensorType pattern) {
            return pattern switch {
                SensorType.RGGB => new int[,] { { RGB.B, RGB.G }, { RGB.G, RGB.R } },
                SensorType.RGBG => new int[,] { { RGB.G, RGB.B }, { RGB.G, RGB.R } },
                SensorType.GRGB => new int[,] { { RGB.B, RGB.G }, { RGB.R, RGB.G } },
                SensorType.GRBG => new int[,] { { RGB.G, RGB.B }, { RGB.R, RGB.G } },
                SensorType.GBGR => new int[,] { { RGB.R, RGB.G }, { RGB.B, RGB.G } },
                SensorType.GBRG => new int[,] { { RGB.G, RGB.R }, { RGB.B, RGB.G } },
                SensorType.BGRG => new int[,] { { RGB.G, RGB.R }, { RGB.G, RGB.B } },
                SensorType.BGGR => new int[,] { { RGB.R, RGB.G }, { RGB.G, RGB.B } },
                _ => throw new ArgumentOutOfRangeException(nameof(pattern))
            };
        }

        /// <summary>
        /// Translates 16-bit gray to 48-bit colour like <c>BayerFilter16bpp</c>, records each call and writes nothing.
        /// </summary>
        private sealed class RecordingBayerFilter : BayerFilter {

            public RecordingBayerFilter() {
                FormatTranslations[DrawingPixelFormat.Format16bppGrayScale] = DrawingPixelFormat.Format48bppRgb;
            }

            public bool Throw { get; init; }

            public List<(IntPtr, int, int, int, DrawingPixelFormat, IntPtr, int, int, int, DrawingPixelFormat, int)> Calls { get; } = new();

            protected override void ProcessFilter(UnmanagedImage sourceData, UnmanagedImage destinationData) {
                Calls.Add((sourceData.ImageData, sourceData.Width, sourceData.Height, sourceData.Stride, sourceData.PixelFormat,
                    destinationData.ImageData, destinationData.Width, destinationData.Height, destinationData.Stride, destinationData.PixelFormat,
                    Environment.CurrentManagedThreadId));
                if (Throw) {
                    throw new InvalidOperationException("recorded");
                }
            }
        }
    }
}
