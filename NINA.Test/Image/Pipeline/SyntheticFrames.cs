#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Image.ImageData;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// Deterministic star field frames: a sky background with a gradient and Gaussian noise, Gaussian stars over
    /// four decades of brightness (the brightest are clipped at full scale) and single hot pixels.
    /// </summary>
    internal static class SyntheticFrames {

        /// <summary>
        /// A mono star field.
        /// </summary>
        /// <param name="background">Sky level as a fraction of full scale.</param>
        public static ushort[] Mono(int width, int height, int bitDepth, int seed, double background = 0.05) {
            var maxValue = (1 << bitDepth) - 1;
            var random = new Random(seed);
            var sky = new double[width * height];

            for (var y = 0; y < height; y++) {
                for (var x = 0; x < width; x++) {
                    var gradient = 0.02 * ((double)x / width) + 0.01 * ((double)y / height);
                    sky[(y * width) + x] = (background + gradient) * maxValue;
                }
            }

            AddStars(sky, width, height, maxValue, random, Channel.Mono);

            return Quantize(sky, maxValue, noiseSigma: 0.004 * maxValue, random);
        }

        /// <summary>
        /// The Bayer mosaic of a coloured star field with a reddish nebula, laid out as the pattern's name reads:
        /// the first two letters are row 0, the last two row 1.
        /// </summary>
        public static ushort[] Bayer(int width, int height, SensorType pattern, int bitDepth, int seed) {
            var maxValue = (1 << bitDepth) - 1;
            var random = new Random(seed);
            var letters = pattern.ToString();
            var planes = new Dictionary<char, double[]>();

            foreach (var (channel, letter) in new[] { (Channel.Red, 'R'), (Channel.Green, 'G'), (Channel.Blue, 'B') }) {
                var plane = new double[width * height];
                var channelRandom = new Random(seed);
                var skyColour = letter switch {
                    'R' => 0.9,
                    'G' => 1.1,
                    _ => 0.8
                };

                for (var y = 0; y < height; y++) {
                    for (var x = 0; x < width; x++) {
                        var gradient = 0.015 * ((double)x / width);
                        var nebula = (letter == 'B' ? 0.01 : 0.06) * Gaussian(x - (0.6 * width), y - (0.4 * height), 0.15 * Math.Max(width, height));
                        plane[(y * width) + x] = ((0.05 * skyColour) + gradient + nebula) * maxValue;
                    }
                }

                // Every plane gets the same star positions from its own copy of the seed, only the colour differs.
                AddStars(plane, width, height, maxValue, channelRandom, channel);
                planes[letter] = plane;
            }

            var mosaic = new double[width * height];
            for (var y = 0; y < height; y++) {
                for (var x = 0; x < width; x++) {
                    var letter = letters[((y & 1) * 2) + (x & 1)];
                    mosaic[(y * width) + x] = planes[letter][(y * width) + x];
                }
            }

            return Quantize(mosaic, maxValue, noiseSigma: 0.004 * maxValue, random);
        }

        /// <summary>
        /// Stars at given places on a flat 16-bit sky.
        /// </summary>
        public static ushort[] Stars(int width, int height, int seed, IEnumerable<PlacedStar> stars) {
            const int maxValue = ushort.MaxValue;
            var plane = Enumerable.Repeat(0.05 * maxValue, width * height).ToArray();

            foreach (var star in stars) {
                var reach = (int)Math.Ceiling(star.Disc ? star.Radius : 5 * star.Radius);

                for (var y = Math.Max(0, (int)star.Y - reach); y <= Math.Min(height - 1, (int)star.Y + reach); y++) {
                    for (var x = Math.Max(0, (int)star.X - reach); x <= Math.Min(width - 1, (int)star.X + reach); x++) {
                        var profile = star.Disc
                            ? (Math.Pow(x - star.X, 2) + Math.Pow(y - star.Y, 2) <= star.Radius * star.Radius ? 1 : 0)
                            : Gaussian(x - star.X, y - star.Y, star.Radius);
                        plane[(y * width) + x] += 0.5 * maxValue * profile;
                    }
                }
            }

            return Quantize(plane, maxValue, noiseSigma: 0.004 * maxValue, new Random(seed));
        }

        /// <param name="Radius">The sigma of a Gaussian star, or the radius of a disc.</param>
        /// <param name="Disc">A uniform disc, as of a strongly defocused telescope, instead of a Gaussian star.</param>
        public readonly record struct PlacedStar(double X, double Y, double Radius, bool Disc = false);

        public static ushort[] Constant(int width, int height, ushort value) {
            return Enumerable.Repeat(value, width * height).ToArray();
        }

        /// <summary>
        /// Values cycling through 0..max, so every pixel position has a distinct value in small frames.
        /// </summary>
        public static ushort[] Ramp(int width, int height, int maxValue) {
            return Enumerable.Range(0, width * height)
                .Select(i => (ushort)((i * 7919L) % (maxValue + 1)))
                .ToArray();
        }

        private enum Channel {
            Mono,
            Red,
            Green,
            Blue
        }

        private static void AddStars(double[] plane, int width, int height, int maxValue, Random random, Channel channel) {
            var starCount = Math.Max(3, width * height / 6000);

            for (var i = 0; i < starCount; i++) {
                var centerX = 8 + (random.NextDouble() * (width - 16));
                var centerY = 8 + (random.NextDouble() * (height - 16));
                var sigma = 1.2 + (random.NextDouble() * 2.3);

                // Log-uniform peak from 1 % to 300 % of full scale, so some stars clip.
                var peak = Math.Pow(10, -2 + (random.NextDouble() * 2.5)) * maxValue;
                var temperature = random.NextDouble();
                var colour = channel switch {
                    Channel.Red => 0.7 + (0.6 * (1 - temperature)),
                    Channel.Green => 1.0,
                    Channel.Blue => 0.7 + (0.6 * temperature),
                    _ => 1.0
                };

                var radius = (int)Math.Ceiling(5 * sigma);
                for (var y = Math.Max(0, (int)centerY - radius); y <= Math.Min(height - 1, (int)centerY + radius); y++) {
                    for (var x = Math.Max(0, (int)centerX - radius); x <= Math.Min(width - 1, (int)centerX + radius); x++) {
                        plane[(y * width) + x] += peak * colour * Gaussian(x - centerX, y - centerY, sigma);
                    }
                }
            }

            var hotPixels = Math.Max(1, width * height / 20000);
            for (var i = 0; i < hotPixels; i++) {
                plane[random.Next(plane.Length)] = maxValue;
            }
        }

        private static double Gaussian(double dx, double dy, double sigma) {
            return Math.Exp(-((dx * dx) + (dy * dy)) / (2 * sigma * sigma));
        }

        private static ushort[] Quantize(double[] values, int maxValue, double noiseSigma, Random random) {
            var result = new ushort[values.Length];

            for (var i = 0; i < values.Length; i++) {
                // Box-Muller
                var u1 = 1.0 - random.NextDouble();
                var u2 = random.NextDouble();
                var noise = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2) * noiseSigma;

                result[i] = (ushort)Math.Clamp(Math.Round(values[i] + noise), 0, maxValue);
            }

            return result;
        }
    }

    internal static class TestMetaData {

        public const double PixelSize = 3.76;

        /// <summary>
        /// Fully populated metadata with a fixed exposure start, so file headers are reproducible.
        /// </summary>
        /// <param name="arcsecPerPixel">NaN leaves the focal length unknown, so the image scale is unknown too.</param>
        public static ImageMetaData Create(double arcsecPerPixel = 1.2, SensorType sensorType = SensorType.Monochrome) {
            var metaData = new ImageMetaData();

            metaData.Image.ExposureStart = new DateTime(2026, 3, 14, 21, 30, 15, 123, DateTimeKind.Utc);
            metaData.Image.ExposureNumber = 42;
            metaData.Image.ImageType = "LIGHT";
            metaData.Image.Binning = "1x1";
            metaData.Image.ExposureTime = 120;

            metaData.Camera.Name = "Synthetic Camera";
            metaData.Camera.PixelSize = PixelSize;
            metaData.Camera.Temperature = -10;
            metaData.Camera.SetPoint = -10;
            metaData.Camera.Gain = 100;
            metaData.Camera.Offset = 50;
            metaData.Camera.ElectronsPerADU = 0.8;
            metaData.Camera.SensorType = sensorType;
            metaData.Camera.BayerOffsetX = 0;
            metaData.Camera.BayerOffsetY = 0;
            metaData.Camera.ReadoutModeName = "Normal";

            metaData.Telescope.Name = "Synthetic Telescope";
            metaData.Telescope.FocalLength = double.IsNaN(arcsecPerPixel) ? double.NaN : FocalLengthFor(arcsecPerPixel);
            metaData.Telescope.FocalRatio = 5;

            metaData.Focuser.Name = "Synthetic Focuser";
            metaData.Focuser.Position = 12345;
            metaData.Focuser.StepSize = 1.5;
            metaData.Focuser.Temperature = 7.25;

            metaData.FilterWheel.Name = "Synthetic Filter Wheel";
            metaData.FilterWheel.Filter = "Ha";

            metaData.Target.Name = "M 42";
            metaData.Observer.Latitude = 48.1;
            metaData.Observer.Longitude = 11.6;
            metaData.Observer.Elevation = 520;

            return metaData;
        }

        public static double FocalLengthFor(double arcsecPerPixel) {
            return AstroUtil.ArcsecPerPixel(PixelSize, 1d) / arcsecPerPixel;
        }
    }
}
