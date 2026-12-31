#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using System.Windows.Media.Imaging;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// The pixel bytes of a bitmap as a consumer copies them out.
    /// </summary>
    internal sealed record BitmapSnapshot(string Format, int Width, int Height, byte[] Pixels) {

        public static BitmapSnapshot Of(BitmapSource source) {
            var stride = ((source.PixelWidth * source.Format.BitsPerPixel) + 7) / 8;
            var pixels = new byte[stride * source.PixelHeight];
            source.CopyPixels(pixels, stride, 0);

            return new BitmapSnapshot(source.Format.ToString(), source.PixelWidth, source.PixelHeight, pixels);
        }

        public static void AssertEqual(BitmapSnapshot upstream, BitmapSnapshot pins, string what) {
            Assert.That(pins.Format, Is.EqualTo(upstream.Format), $"{what}: pixel format");
            Assert.That((pins.Width, pins.Height), Is.EqualTo((upstream.Width, upstream.Height)), $"{what}: size");

            var bytesPerRow = upstream.Height == 0 ? 0 : upstream.Pixels.Length / upstream.Height;
            Equivalence.AssertSequenceEqual(upstream.Pixels, pins.Pixels, $"{what}: pixel bytes ({upstream.Format}, {bytesPerRow} bytes per row)", bytesPerRow);
        }
    }

    internal sealed record StatisticsSnapshot(
        int BitDepth,
        double StDev,
        double Mean,
        double Median,
        double MedianAbsoluteDeviation,
        int Max,
        long MaxOccurrences,
        int Min,
        long MinOccurrences,
        double[] HistogramX,
        double[] HistogramY) {

        public static StatisticsSnapshot Of(IImageStatistics statistics) {
            return new StatisticsSnapshot(
                statistics.BitDepth,
                statistics.StDev,
                statistics.Mean,
                statistics.Median,
                statistics.MedianAbsoluteDeviation,
                statistics.Max,
                statistics.MaxOccurrences,
                statistics.Min,
                statistics.MinOccurrences,
                statistics.Histogram.Select(point => point.X).ToArray(),
                statistics.Histogram.Select(point => point.Y).ToArray());
        }

        public static void AssertEqual(StatisticsSnapshot upstream, StatisticsSnapshot pins, string what) {
            Assert.Multiple(() => {
                Assert.That(pins.BitDepth, Is.EqualTo(upstream.BitDepth), $"{what}: BitDepth");
                Assert.That(pins.StDev, Is.EqualTo(upstream.StDev), $"{what}: StDev");
                Assert.That(pins.Mean, Is.EqualTo(upstream.Mean), $"{what}: Mean");
                Assert.That(pins.Median, Is.EqualTo(upstream.Median), $"{what}: Median");
                Assert.That(pins.MedianAbsoluteDeviation, Is.EqualTo(upstream.MedianAbsoluteDeviation), $"{what}: MedianAbsoluteDeviation");
                Assert.That(pins.Max, Is.EqualTo(upstream.Max), $"{what}: Max");
                Assert.That(pins.MaxOccurrences, Is.EqualTo(upstream.MaxOccurrences), $"{what}: MaxOccurrences");
                Assert.That(pins.Min, Is.EqualTo(upstream.Min), $"{what}: Min");
                Assert.That(pins.MinOccurrences, Is.EqualTo(upstream.MinOccurrences), $"{what}: MinOccurrences");
                Equivalence.AssertSequenceEqual(upstream.HistogramX, pins.HistogramX, $"{what}: histogram X");
                Equivalence.AssertSequenceEqual(upstream.HistogramY, pins.HistogramY, $"{what}: histogram Y");
            });
        }
    }

    /// <summary>
    /// The image data an exposure turns into: properties and both pixel arrays.
    /// </summary>
    internal sealed record ImageDataSnapshot(int Width, int Height, int BitDepth, bool IsBayered, int Gain, int Offset, ushort[] FlatArray, int[]? FlatArrayInt) {

        public static ImageDataSnapshot Of(IImageData imageData) {
            var properties = imageData.Properties;

            return new ImageDataSnapshot(
                properties.Width,
                properties.Height,
                properties.BitDepth,
                properties.IsBayered,
                properties.Gain,
                properties.Offset,
                (ushort[])imageData.Data.FlatArray.Clone(),
                (int[]?)imageData.Data.FlatArrayInt?.Clone());
        }

        public static void AssertEqual(ImageDataSnapshot upstream, ImageDataSnapshot pins, string what) {
            Assert.That(
                (pins.Width, pins.Height, pins.BitDepth, pins.IsBayered, pins.Gain, pins.Offset),
                Is.EqualTo((upstream.Width, upstream.Height, upstream.BitDepth, upstream.IsBayered, upstream.Gain, upstream.Offset)),
                $"{what}: properties");
            Equivalence.AssertSequenceEqual(upstream.FlatArray, pins.FlatArray, $"{what}: FlatArray", upstream.Width);
            Equivalence.AssertSequenceEqual(upstream.FlatArrayInt, pins.FlatArrayInt, $"{what}: FlatArrayInt", upstream.Width);
        }
    }

    /// <summary>
    /// The planes a debayer keeps; an empty array stands for a plane that was not saved, null for no data at all.
    /// </summary>
    internal sealed record DebayeredPlanesSnapshot(ushort[]? Lum, ushort[]? Red, ushort[]? Green, ushort[]? Blue, bool HasData) {

        public static DebayeredPlanesSnapshot Of(LRGBArrays? data) {
            return new DebayeredPlanesSnapshot(
                (ushort[]?)data?.Lum?.Clone(),
                (ushort[]?)data?.Red?.Clone(),
                (ushort[]?)data?.Green?.Clone(),
                (ushort[]?)data?.Blue?.Clone(),
                data != null);
        }

        public static void AssertEqual(DebayeredPlanesSnapshot upstream, DebayeredPlanesSnapshot pins, string what, int width) {
            Assert.That(pins.HasData, Is.EqualTo(upstream.HasData), $"{what}: DebayeredData present");
            Equivalence.AssertSequenceEqual(upstream.Lum, pins.Lum, $"{what}: L plane", width);
            Equivalence.AssertSequenceEqual(upstream.Red, pins.Red, $"{what}: R plane", width);
            Equivalence.AssertSequenceEqual(upstream.Green, pins.Green, $"{what}: G plane", width);
            Equivalence.AssertSequenceEqual(upstream.Blue, pins.Blue, $"{what}: B plane", width);
        }
    }
}
