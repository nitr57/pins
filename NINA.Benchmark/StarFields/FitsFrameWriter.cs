#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System.Text;

namespace NINA.Benchmark.StarFields {

    /// <summary>
    /// Writes the 16-bit FITS frames: header cards formatted as the JavaScript generator did, sky and camera noise added to the
    /// expectation image, sensor defects, big-endian data with BZERO = 32768, both parts padded to 2880 bytes.
    /// </summary>
    internal static class FitsFrameWriter {
        private const int BlockSize = 2880;
        private const int BandRows = 64;

        // What a pixel takes from Box-Muller: the cosine of a new (u, v) pair, the sine of the previous pair, or nothing because its value is final (Poisson branch)
        private const byte Cosine = 0;
        private const byte Sine = 1;
        private const byte Finished = 2;

        /// <summary>An 80-character header card; strings are quoted and padded to 8 characters, other values right-aligned.</summary>
        public static string Card(string key, object value, string comment = "") {
            var formatted = value switch {
                string s => $"'{s.Replace("'", "''").PadRight(8)}'".PadRight(20),
                bool b => (b ? "T" : "F").PadLeft(20),
                _ => JsMath.ToJsString(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)).PadLeft(20)
            };
            var card = $"{key.PadRight(8)}= {formatted}{(comment.Length > 0 ? " / " + comment : "")}";

            return Fit(card);
        }

        public static string CommentCard(string text) {
            return Fit("COMMENT " + text);
        }

        /// <summary>The cards plus END, padded with spaces to a multiple of 2880 bytes.</summary>
        public static byte[] Header(IEnumerable<string> cards) {
            var text = string.Concat(cards) + "END".PadRight(80);
            var padded = text.PadRight((text.Length + BlockSize - 1) / BlockSize * BlockSize, ' ');

            return Encoding.Latin1.GetBytes(padded);
        }

        /// <summary>
        /// Adds sky and noise to the expectation image (e-) and writes the frame. The random draws happen in pixel order as in
        /// the JavaScript generator; only the per-pixel arithmetic runs in parallel. Returns the minimum and maximum ADU.
        /// </summary>
        public static (int Min, int Max) Write(
            string path,
            SensorSpec sensor,
            bool mono,
            float[] image,
            uint seed,
            byte[] header,
            SensorDefects? defects,
            ParallelOptions parallel) {

            using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);

            return Write(file, sensor, mono, image, seed, header, defects, parallel);
        }

        /// <summary>Writes the frame to a stream, for example a file or memory.</summary>
        public static (int Min, int Max) Write(
            Stream output,
            SensorSpec sensor,
            bool mono,
            float[] image,
            uint seed,
            byte[] header,
            SensorDefects? defects,
            ParallelOptions parallel) {

            int w = sensor.W, h = sensor.H;
            var random = new StarFieldRandom(seed);
            var readNoise = Camera.ReadNoise;
            var readNoise2 = readNoise * readNoise;
            double[] sky = mono
                ? [Camera.SkyE, Camera.SkyE, Camera.SkyE]
                : [
                    Camera.SkyRgb[0] * Camera.SkyE * Camera.BayerTransmission,
                    Camera.SkyRgb[1] * Camera.SkyE * Camera.BayerTransmission,
                    Camera.SkyRgb[2] * Camera.SkyE * Camera.BayerTransmission
                ];
            var half = JsMath.Hypot(w, h) / 2;
            var amplitude = defects?.Amplitude ?? 0;
            var gx = defects != null ? amplitude * defects.Cos / half : 0;
            var gy = defects != null ? amplitude * defects.Sin / half : 0;

            var lambda = new double[BandRows * w];
            var u = new double[BandRows * w];
            var v = new double[BandRows * w];
            var kind = new byte[BandRows * w];
            var values = new ushort[BandRows * w];
            var bytes = new byte[BandRows * w * 2];
            var hasSpare = false;
            double spareU = 0, spareV = 0;
            int overrideIndex = 0, min = 65535, max = 0;

            output.Write(header);

            for (var y0 = 0; y0 < h; y0 += BandRows) {
                var rows = Math.Min(BandRows, h - y0);

                // Expected e- and the random draws of every pixel, in the generator's order
                for (var r = 0; r < rows; r++) {
                    var y = y0 + r;
                    var gRow = 1 + gy * (y - h / 2.0);

                    for (var x = 0; x < w; x++) {
                        var i = r * w + x;
                        var s = sky[(x & 1) + (y & 1)] * (gRow + gx * (x - w / 2.0));
                        var lam = image[y * w + x] + s;

                        if (lam > 30) {
                            // lam + sqrt(lam + rn²) * gauss()
                            lambda[i] = lam;

                            if (hasSpare) {
                                kind[i] = Sine;
                                hasSpare = false;
                            } else {
                                spareU = random.Next();
                                spareV = random.Next();
                                kind[i] = Cosine;
                                hasSpare = true;
                            }

                            u[i] = spareU;
                            v[i] = spareV;
                        } else {
                            // poisson(lam) + rn * gauss(); poisson() draws uniforms only for lam <= 30
                            var poisson = random.Poisson(lam);
                            double gauss;

                            if (hasSpare) {
                                gauss = BoxMuller(spareU, spareV, Sine);
                                hasSpare = false;
                            } else {
                                spareU = random.Next();
                                spareV = random.Next();
                                gauss = BoxMuller(spareU, spareV, Cosine);
                                hasSpare = true;
                            }

                            lambda[i] = poisson + readNoise * gauss;
                            kind[i] = Finished;
                        }
                    }
                }

                // Noise, gain, offset and clipping: independent per pixel
                Parallel.For(0, rows, parallel, r => {
                    var y = y0 + r;

                    for (var x = 0; x < w; x++) {
                        var i = r * w + x;
                        var e = kind[i] == Finished
                            ? lambda[i]
                            : lambda[i] + Math.Sqrt(lambda[i] + readNoise2) * BoxMuller(u[i], v[i], kind[i]);

                        if (e > Camera.FullWell) {
                            e = Camera.FullWell;
                        }

                        var adu = JsMath.Round(e / Camera.Gain + Camera.Offset);

                        if (defects != null && x == defects.HotColumnX) {
                            adu += SensorDefects.HotColumnExcessAdu;
                        }

                        values[i] = (ushort)(adu < 0 ? 0 : adu > Camera.AdcMax ? Camera.AdcMax : adu);
                    }
                });

                if (defects != null) {
                    var end = (long)(y0 + rows) * w;

                    while (overrideIndex < defects.Overrides.Count && defects.Overrides[overrideIndex].Index < end) {
                        var (index, value) = defects.Overrides[overrideIndex++];
                        values[index - (long)y0 * w] = (ushort)value;
                    }
                }

                var count = rows * w;

                for (var i = 0; i < count; i++) {
                    var value = values[i];
                    var biased = value ^ 0x8000;
                    bytes[2 * i] = (byte)(biased >> 8);
                    bytes[2 * i + 1] = (byte)biased;

                    if (value < min) {
                        min = value;
                    }

                    if (value > max) {
                        max = value;
                    }
                }

                output.Write(bytes, 0, 2 * count);
            }

            var dataLength = (long)w * h * 2;
            var padding = (dataLength + BlockSize - 1) / BlockSize * BlockSize - dataLength;
            output.Write(new byte[padding]);

            return (min, max);
        }

        private static double BoxMuller(double u, double v, byte half) {
            var r = Math.Sqrt(-2 * Math.Log(u));
            var t = 2 * Math.PI * v;

            return half == Sine ? r * Math.Sin(t) : r * Math.Cos(t);
        }

        private static string Fit(string card) {
            return (card.Length > 80 ? card[..80] : card).PadRight(80);
        }
    }
}
