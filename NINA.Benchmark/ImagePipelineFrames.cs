#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Enum;
using NINA.Image.FileFormat.FITS;
using NINA.Image.Interfaces;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NINA.Benchmark {

    /// <summary>
    /// A 16-bit camera frame as a driver hands it over. Every benchmark invocation reads the same pixels and never writes them.
    /// </summary>
    /// <param name="SeededStars">Stars drawn into a synthetic frame; -1 for a frame loaded from a file.</param>
    public sealed record BenchmarkFrame(
        string Name,
        ushort[] Pixels,
        int Width,
        int Height,
        SensorType SensorType,
        double PixelSize,
        double FocalLength,
        int SeededStars) {

        public bool IsBayered => SensorType is not (SensorType.Monochrome or SensorType.Color);

        /// <summary>
        /// A 64-bit FNV-1a hash of the pixels, to prove that a run left the shared input unchanged and that the generator is deterministic.
        /// </summary>
        public ulong Checksum() {
            var hash = 14695981039346656037UL;
            var words = MemoryMarshal.Cast<ushort, ulong>(Pixels.AsSpan());

            foreach (var word in words) {
                hash = (hash ^ word) * 1099511628211UL;
            }

            for (var i = words.Length * 4; i < Pixels.Length; i++) {
                hash = (hash ^ Pixels[i]) * 1099511628211UL;
            }

            return hash;
        }
    }

    /// <summary>
    /// Names and builds the frames the image pipeline benchmarks run on.
    /// </summary>
    internal static class BenchmarkFrames {
        public const string Mono61 = "Mono61MP";
        public const string Rggb61 = "Rggb61MP";
        public const string Mono102 = "Mono102MP";
        public const string FitsDirectoryVariable = "PINS_BENCH_FITS_DIR";
        public const string LargeFrameVariable = "PINS_BENCH_102MP";

        private const string FitsPrefix = "Fits:";

        // One frame at a time: two 61 MP inputs plus the int[,] and FITS copies would otherwise stay resident across cases.
        private static BenchmarkFrame? cached;

        /// <summary>
        /// The synthetic 61 MP frames, the 102 MP frame when PINS_BENCH_102MP is 1, and the FITS files of PINS_BENCH_FITS_DIR.
        /// </summary>
        public static IEnumerable<string> All() {
            var frames = new List<string> { Mono61, Rggb61 };

            if (Environment.GetEnvironmentVariable(LargeFrameVariable) == "1") {
                frames.Add(Mono102);
            }

            frames.AddRange(RealFrames());

            return frames;
        }

        public static IEnumerable<string> Bayered() {
            return [Rggb61, .. RealFrames().Where(HasBayerPattern)];
        }

        /// <summary>
        /// The frames of FITS files in the directory named by PINS_BENCH_FITS_DIR, sorted by file name; none when the variable is unset.
        /// </summary>
        public static IEnumerable<string> RealFrames() {
            var directory = Environment.GetEnvironmentVariable(FitsDirectoryVariable);

            if (string.IsNullOrWhiteSpace(directory)) {
                return [];
            }

            return Directory.EnumerateFiles(directory)
                .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".fits" or ".fit" or ".fts")
                .Select(path => FitsPrefix + Path.GetFileName(path))
                .Order(StringComparer.Ordinal)
                .ToArray();
        }

        public static BenchmarkFrame Get(string name, IImageDataFactory imageDataFactory) {
            if (cached?.Name == name) {
                return cached;
            }

            cached = null;
            cached = Create(name, imageDataFactory);

            return cached;
        }

        private static BenchmarkFrame Create(string name, IImageDataFactory imageDataFactory) {
            if (name.StartsWith(FitsPrefix, StringComparison.Ordinal)) {
                return LoadFits(name, imageDataFactory);
            }

            return name switch {
                Mono61 => SyntheticFrameGenerator.Create(name, 9576, 6388, SensorType.Monochrome, seed: 61),
                Rggb61 => SyntheticFrameGenerator.Create(name, 9576, 6388, SensorType.RGGB, seed: 62),
                Mono102 => SyntheticFrameGenerator.Create(name, 11664, 8750, SensorType.Monochrome, seed: 102),
                _ => throw new ArgumentException($"Unknown benchmark frame '{name}'.", nameof(name))
            };
        }

        private static string FitsPath(string name) {
            var directory = Environment.GetEnvironmentVariable(FitsDirectoryVariable)
                ?? throw new InvalidOperationException($"{name} needs {FitsDirectoryVariable}.");

            return Path.Combine(directory, name[FitsPrefix.Length..]);
        }

        // shortcut: reads only the primary header, so a tile-compressed file counts as mono; decode it first if that matters.
        private static bool HasBayerPattern(string name) {
            using var stream = File.OpenRead(FitsPath(name));
            Span<byte> card = stackalloc byte[80];

            while (stream.ReadAtLeast(card, card.Length, throwOnEndOfStream: false) == card.Length) {
                if (card.StartsWith("END     "u8)) {
                    break;
                }

                if (card.StartsWith("BAYERPAT="u8)) {
                    var value = Encoding.ASCII.GetString(card[9..]).Split('/', 2)[0].Trim().Trim('\'').Trim();

                    return Enum.TryParse<SensorType>(value, out var sensor)
                        && Enum.IsDefined(sensor)
                        && sensor is not (SensorType.Monochrome or SensorType.Color);
                }
            }

            return false;
        }

        private static BenchmarkFrame LoadFits(string name, IImageDataFactory imageDataFactory) {
            var path = FitsPath(name);

            // The INDI camera decodes its FITS blob the same way; the BAYERPAT card decides mono or colour.
            var imageData = FITS.Load(new Uri(path), isBayered: false, imageDataFactory, CancellationToken.None).GetAwaiter().GetResult();
            var metaData = imageData.MetaData;

            return new BenchmarkFrame(
                name,
                imageData.Data.FlatArray,
                imageData.Properties.Width,
                imageData.Properties.Height,
                metaData.Camera.SensorType,
                metaData.Camera.PixelSize,
                metaData.Telescope.FocalLength,
                SeededStars: -1);
        }
    }

    /// <summary>
    /// Draws a deterministic star field: sky background with a gradient, read and shot noise, Gaussian stars from faint to
    /// saturated, and hot pixels. A colour frame is an RGGB mosaic of a scene with coloured sky and stars.
    /// </summary>
    internal static class SyntheticFrameGenerator {
        // IMX455/IMX461 pixels behind a 530 mm refractor: 1.46"/px, which selects the 1/3 downscale of "High" star detection.
        public const double PixelSize = 3.76;
        public const double FocalLength = 530;

        private const double SkyLevel = 1200;
        private const double SkyGradient = 400;
        private const double ReadNoise = 12;
        private const int PixelsPerStar = 10000;
        private const int PixelsPerHotPixel = 10000;

        public static BenchmarkFrame Create(string name, int width, int height, SensorType sensorType, int seed) {
            var pixels = new ushort[width * height];
            var bayered = sensorType == SensorType.RGGB;

            DrawSky(pixels, width, height, bayered, seed);

            var random = new SplitMix64((ulong)seed);
            var stars = width * height / PixelsPerStar;

            for (var i = 0; i < stars; i++) {
                DrawStar(pixels, width, height, bayered, ref random);
            }

            DrawHotPixels(pixels, ref random);

            return new BenchmarkFrame(name, pixels, width, height, sensorType, PixelSize, FocalLength, stars);
        }

        private static void DrawSky(ushort[] pixels, int width, int height, bool bayered, int seed) {
            Parallel.For(0, height, y => {
                // One generator per row keeps the frame identical however the rows are scheduled.
                var random = new SplitMix64((ulong)seed << 32 | (uint)y);
                var row = pixels.AsSpan(y * width, width);

                for (var x = 0; x < width; x++) {
                    var sky = SkyLevel + SkyGradient * (x + (double)y) / (width + height);

                    if (bayered) {
                        sky *= ChannelWeight(x, y, red: 1.15, green: 1.0, blue: 0.8);
                    }

                    var noise = Math.Sqrt(ReadNoise * ReadNoise + sky) * random.NextGaussian();
                    row[x] = Clamp(sky + noise);
                }
            });
        }

        private static void DrawStar(ushort[] pixels, int width, int height, bool bayered, ref SplitMix64 random) {
            var centerX = random.NextDouble() * width;
            var centerY = random.NextDouble() * height;
            var sigma = (2.5 + 3.5 * random.NextDouble()) / 2.3548;

            // Power law from 250 ADU upwards: many faint stars, and about 1 % above full well.
            var peak = 250 * Math.Pow(Math.Max(random.NextDouble(), 1e-3), -1.2);
            var red = 0.6 + 0.8 * random.NextDouble();
            var blue = 0.6 + 0.8 * random.NextDouble();

            // Draw out to where the profile falls below 1 ADU.
            var radius = (int)Math.Ceiling(sigma * Math.Sqrt(2 * Math.Log(peak)));
            var left = Math.Max(0, (int)centerX - radius);
            var right = Math.Min(width - 1, (int)centerX + radius);
            var top = Math.Max(0, (int)centerY - radius);
            var bottom = Math.Min(height - 1, (int)centerY + radius);
            var inverseTwoSigmaSquared = 1 / (2 * sigma * sigma);

            for (var y = top; y <= bottom; y++) {
                for (var x = left; x <= right; x++) {
                    var dx = x + 0.5 - centerX;
                    var dy = y + 0.5 - centerY;
                    var flux = peak * Math.Exp(-(dx * dx + dy * dy) * inverseTwoSigmaSquared);

                    if (bayered) {
                        flux *= ChannelWeight(x, y, red, green: 1.0, blue);
                    }

                    var index = y * width + x;
                    pixels[index] = Clamp(pixels[index] + flux);
                }
            }
        }

        private static void DrawHotPixels(ushort[] pixels, ref SplitMix64 random) {
            var count = pixels.Length / PixelsPerHotPixel;

            for (var i = 0; i < count; i++) {
                var index = (int)(random.NextDouble() * pixels.Length);
                pixels[index] = Clamp(20000 + 45535 * random.NextDouble());
            }
        }

        // Standard RGGB: red at (0, 0), blue at (1, 1).
        private static double ChannelWeight(int x, int y, double red, double green, double blue) {
            return (x & 1, y & 1) switch {
                (0, 0) => red,
                (1, 1) => blue,
                _ => green
            };
        }

        private static ushort Clamp(double value) {
            return (ushort)Math.Clamp(Math.Round(value), 0, ushort.MaxValue);
        }

        private struct SplitMix64(ulong seed) {
            private ulong state = seed;

            public ulong Next() {
                var z = state += 0x9E3779B97F4A7C15UL;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;

                return z ^ (z >> 31);
            }

            public double NextDouble() {
                return (Next() >> 11) * (1.0 / (1UL << 53));
            }

            // Box-Muller; 1 - u keeps the logarithm finite.
            public double NextGaussian() {
                var u1 = 1 - NextDouble();
                var u2 = NextDouble();

                return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
            }
        }
    }
}
