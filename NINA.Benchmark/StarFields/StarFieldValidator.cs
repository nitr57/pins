#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NINA.Benchmark.StarFields {

    /// <summary>
    /// Independent check of synthetic FITS frames against their JSON sidecars, a port of validate.py with the same thresholds.
    /// It reads the FITS bytes itself and checks the header, file length and padding, pixel statistics, star centroids,
    /// fluxes and HFR, the Bayer phase (OSC) and the listed defects. Unlike validate.py it requires the exact COMMENT cards
    /// and blanks after the END card.
    /// </summary>
    internal sealed class StarFieldValidator {
        private static readonly (string Name, int X, int Y)[] Phases = [("RGGB", 0, 0), ("GRBG", 1, 0), ("GBRG", 0, 1), ("BGGR", 1, 1)];

        // Share of R, G, B pixels in the mosaic
        private static readonly double[] MosaicShare = [0.25, 0.5, 0.25];

        private int failures;

        /// <summary>Validates every .fits file of the directory in ordinal name order; returns the number of failed checks.</summary>
        public static int ValidateDirectory(string directory) {
            var validator = new StarFieldValidator();
            var paths = Directory.EnumerateFiles(directory, "*.fits").Order(StringComparer.Ordinal).ToArray();

            if (paths.Length == 0) {
                validator.Check(false, $"no .fits files in {directory}");
            }

            foreach (var path in paths) {
                try {
                    validator.Validate(path);
                } catch (Exception e) when (e is IOException
                    or UnauthorizedAccessException
                    or JsonException
                    or KeyNotFoundException
                    or InvalidOperationException
                    or FormatException) {

                    // A missing or malformed sidecar, or a sidecar field of the wrong type
                    validator.Check(false, $"cannot validate: {e.Message}");
                }
            }

            Console.WriteLine($"FAILURES: {validator.failures}");

            return validator.failures;
        }

        private void Check(bool ok, string message) {
            if (!ok) {
                failures++;
            }

            Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + message);
        }

        private void Validate(string path) {
            Console.WriteLine(path);

            using var document = JsonDocument.Parse(File.ReadAllBytes(path[..^5] + ".json"));
            var truth = document.RootElement;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            var fileLength = stream.Length;
            var (cards, comments, headerLength, hasEnd) = ReadHeader(stream);

            // ReadHeader stops right after the END card
            var endOfCards = stream.Position;
            int w = truth.GetProperty("width").GetInt32(), h = truth.GetProperty("height").GetInt32();
            var sensor = truth.GetProperty("sensor");
            var osc = sensor.GetProperty("type").GetString() == "osc";
            var camera = truth.GetProperty("camera");
            var variant = truth.GetProperty("variant").GetString()!;

            string? Card(string key) {
                return cards.GetValueOrDefault(key);
            }

            double Number(string key) {
                return double.TryParse(Card(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
            }

            // Header
            Check(Card("SIMPLE") == "T" && Card("BITPIX") == "16" && Card("NAXIS") == "2", "SIMPLE/BITPIX/NAXIS");
            Check(Number("NAXIS1") == w && Number("NAXIS2") == h, $"NAXIS1/2 = {w}x{h}");
            Check(Card("BZERO") == "32768" && Card("BSCALE") == "1", "BZERO 32768, BSCALE 1");
            Check(Card("IMAGETYP") == "LIGHT" && Card("XBINNING") == "1" && Card("YBINNING") == "1", "IMAGETYP, binning");
            Check(Number("XPIXSZ") == sensor.GetProperty("pixelSizeUm").GetDouble() && Number("YPIXSZ") == Number("XPIXSZ"), "pixel size");
            Check(Math.Abs(Number("EXPTIME") - camera.GetProperty("exptime").GetDouble()) < 1e-3, $"EXPTIME {Card("EXPTIME")}");
            Check(Card("INSTRUME") == sensor.GetProperty("name").GetString(), $"INSTRUME {Card("INSTRUME") ?? "None"}");
            Check(osc ? Card("BAYERPAT") == "RGGB" : !cards.ContainsKey("BAYERPAT"), $"BAYERPAT {Card("BAYERPAT") ?? "None"}");
            var seeds = truth.GetProperty("seeds");
            var defectsSeed = seeds.GetProperty("defects");
            var seedComment = $"Seeds: stars {seeds.GetProperty("stars")}, noise {seeds.GetProperty("noise")}"
                + (defectsSeed.ValueKind == JsonValueKind.Null ? "." : $", defects {defectsSeed}.");
            var variantComment = $"PINS synthetic test frame. Variant: {variant}. Sensor type: {sensor.GetProperty("type").GetString()}.";
            Check(comments.Contains(variantComment) && comments.Contains(seedComment), "COMMENT cards name the variant and the seeds");
            Check(hasEnd && IsFilled(stream, endOfCards, headerLength, (byte)' '), $"header {headerLength} bytes, blank after END");

            // Length and padding
            var dataLength = (long)w * h * 2;
            var padded = (dataLength + 2879) / 2880 * 2880;
            Check(fileLength == headerLength + padded, $"file length {fileLength} = header + padded data");
            Check(IsFilled(stream, Math.Min(fileLength, headerLength + dataLength), fileLength, 0), "data padding is zero");

            if (fileLength < headerLength + dataLength) {
                return;
            }

            var image = ReadImage(stream, headerLength, w * h);
            int min = image.Min(), max = image.Max();
            Check(min == camera.GetProperty("pixelMin").GetInt32() && max == camera.GetProperty("pixelMax").GetInt32(), $"min/max {min}/{max} match JSON");

            // Background per Bayer channel (or mono)
            var gain = camera.GetProperty("egain").GetDouble();
            var offset = camera.GetProperty("offsetAdu").GetDouble();
            var readNoise = camera.GetProperty("readNoiseE").GetDouble();
            var skyE = camera.GetProperty("skyE");
            double[] sky = osc
                ? [skyE.GetProperty("R").GetDouble(), skyE.GetProperty("G").GetDouble(), skyE.GetProperty("B").GetDouble()]
                : [skyE.GetDouble(), skyE.GetDouble(), skyE.GetDouble()];

            for (var c = 0; c < (osc ? 3 : 1); c++) {
                var sample = new List<double>();

                if (osc) {
                    // img[rows, cols][::4, ::4] of the channel's 2 x 2 phase
                    int x0 = c == 0 ? 0 : 1, y0 = c == 2 ? 1 : 0;

                    for (var y = y0; y < h; y += 8) {
                        for (var x = x0; x < w; x += 8) {
                            sample.Add(image[y * w + x]);
                        }
                    }
                } else {
                    for (var y = h / 4; y < 3 * h / 4; y += 4) {
                        for (var x = w / 4; x < 3 * w / 4; x += 4) {
                            sample.Add(image[y * w + x]);
                        }
                    }
                }

                var median = Median(sample);
                var expect = offset + sky[c] / gain;
                var tolerance = variant == "defects" ? 0.15 * expect : 0.03 * expect + 3;
                Check(Math.Abs(median - expect) < tolerance, $"background ch{c}: median {F(median, 1)} ADU, expected {F(expect, 1)}");
            }

            var everySeventh = new List<double>();

            for (var y = 0; y < h; y += 7) {
                for (var x = 0; x < w; x += 7) {
                    everySeventh.Add(image[y * w + x]);
                }
            }

            var mean = image.Sum(v => (long)v) / (double)image.Length;
            Console.WriteLine($"        stats: mean {F(mean, 1)}, median {F(Median(everySeventh), 1)}, min {min}, max {max}");

            var stars = truth.GetProperty("stars").EnumerateArray().Select(SidecarStar.From).ToArray();
            var defects = truth.GetProperty("defects");
            var hasDefects = defects.ValueKind == JsonValueKind.Object;

            // As in validate.py, a frame without reference stars skips the remaining checks
            if (!CheckStars(image, w, h, osc, stars, hasDefects ? defects : null, gain, readNoise, sky)) {
                return;
            }

            if (hasDefects) {
                CheckDefects(image, w, stars, defects);
            } else {
                Check(!stars.Any(s => s.Saturated), "sidecar marks no star as saturated");
            }
        }

        // Bright, unsaturated, isolated stars away from the edges and from defects: centroid, flux, HFR and Bayer phase.
        // Returns false when there is no reference star.
        private bool CheckStars(
            ushort[] image,
            int w,
            int h,
            bool osc,
            SidecarStar[] stars,
            JsonElement? defects,
            double gain,
            double readNoise,
            double[] sky) {

            var bad = new List<(int X, int Y)>();

            if (defects is JsonElement d) {
                bad.AddRange(DefectPixels(d).Select(p => (p[0], p[1])));
            }

            var hotColumn = defects?.GetProperty("hotColumn").GetProperty("x").GetInt32() ?? 0;
            var reach = stars.Select(s => 2.2 * s.Hfr + 6).ToArray();
            var fluxMax = stars.Where(s => !s.Saturated).Max(s => s.Flux);
            var picks = new List<(SidecarStar Star, int R)>();

            // Brightest first; equal fluxes keep their sidecar order, where numpy's argsort guarantees no order
            foreach (var i in Enumerable.Range(0, stars.Length).OrderByDescending(i => stars[i].Flux)) {
                var s = stars[i];
                var r = Math.Max(8, (int)reach[i]);

                if (s.Flux < 0.1 * fluxMax) {
                    break;
                }

                var inside = r + 10 < s.X && s.X < w - r - 11 && r + 10 < s.Y && s.Y < h - r - 11;

                if (s.Saturated || !inside) {
                    continue;
                }

                var crowded = false;

                for (var j = 0; j < stars.Length && !crowded; j++) {
                    var distance = double.Hypot(stars[j].X - s.X, stars[j].Y - s.Y);
                    crowded = distance < r + reach[j] + 2 && distance > 0 && stars[j].Flux > 0.005 * s.Flux;
                }

                if (crowded) {
                    continue;
                }

                var nearDefect = defects != null
                    && (Math.Abs(s.X - hotColumn) < r + 10 || bad.Any(p => Math.Abs(p.X - s.X) < r + 10 && Math.Abs(p.Y - s.Y) < r + 10));

                if (nearDefect) {
                    continue;
                }

                picks.Add((s, r));

                if (picks.Count == 25) {
                    break;
                }
            }

            var errors = new List<double>();
            var fluxRatios = new List<double>();
            var hfrRatios = new List<double>();
            var sigmas = new List<double>();
            var offsets = new List<(double X, double Y)>();
            var channelErrors = new List<double>();
            var bestPhases = new List<string>();

            foreach (var (s, r) in picks) {
                int cxi = (int)Math.Round(s.X), cyi = (int)Math.Round(s.Y);
                var outer = r + 8;

                // Local background per channel from the annulus r+2 .. r+8
                var channels = osc ? 3 : 1;
                var background = new double[3];

                for (var c = 0; c < channels; c++) {
                    var annulus = new List<double>();

                    for (var y = -outer; y <= outer; y++) {
                        for (var x = -outer; x <= outer; x++) {
                            var rr = double.Hypot(x, y);

                            if (rr >= r + 2 && rr <= r + 8 && (!osc || Channel(cxi + x, cyi + y) == c)) {
                                annulus.Add(image[(cyi + y) * w + cxi + x]);
                            }
                        }
                    }

                    background[c] = Median(annulus);
                }

                if (!osc) {
                    background[1] = background[2] = background[0];
                }

                int x0 = cxi - r, y0 = cyi - r, size = 2 * r + 1;
                var e = new double[size * size];
                var normalized = new double[size * size];
                var weight = new double[size * size];
                double total = 0, sumX = 0, sumY = 0, sumE = 0;

                for (var y = 0; y < size; y++) {
                    for (var x = 0; x < size; x++) {
                        var c = osc ? Channel(x0 + x, y0 + y) : 0;
                        var k = y * size + x;
                        e[k] = (image[(y0 + y) * w + x0 + x] - background[c]) * gain;

                        // Undo the star colour per Bayer channel: grey PSF
                        weight[k] = osc ? s.Rgb[c] : 1;
                        normalized[k] = osc ? e[k] / weight[k] : e[k];
                        total += normalized[k];
                        sumX += normalized[k] * x;
                        sumY += normalized[k] * y;
                        sumE += e[k];
                    }
                }

                var cx = sumX / total + x0;
                var cy = sumY / total + y0;

                // Expected centroid: this star plus the faint neighbours whose centroid lies in the box
                double ex = 0, ey = 0, et = 0;

                foreach (var other in stars) {
                    if (Math.Abs(other.X - x0 - r) <= r + 0.5 && Math.Abs(other.Y - y0 - r) <= r + 0.5) {
                        var t = Weight(other, osc ? s.Rgb : null);
                        ex += t * other.X;
                        ey += t * other.Y;
                        et += t;
                    }
                }

                ex /= et;
                ey /= et;
                errors.Add(double.Hypot(cx - ex, cy - ey));
                offsets.Add((cx - ex, cy - ey));

                // Centroid noise (radial rms) from photon and read noise in the aperture
                double variance = 0;

                for (var y = 0; y < size; y++) {
                    for (var x = 0; x < size; x++) {
                        var k = y * size + x;
                        var c = osc ? Channel(x0 + x, y0 + y) : 0;
                        var v = Math.Max(e[k], 0) + sky[c] + readNoise * readNoise;
                        var weighted = osc ? v / (weight[k] * weight[k]) : v;
                        var dx = x + x0 - cx;
                        var dy = y + y0 - cy;
                        variance += weighted * (dx * dx + dy * dy);
                    }
                }

                sigmas.Add(Math.Sqrt(variance) / total);
                fluxRatios.Add(sumE / s.Flux);
                hfrRatios.Add(CurveOfGrowthHfr(normalized, size, s.X - x0, s.Y - y0) / s.HfrPx);

                if (osc) {
                    // Bayer phase: channel shares of the star under each possible pattern against its colour
                    var rgbSum = s.Rgb[0] + s.Rgb[1] + s.Rgb[2];
                    var best = (Name: "", Error: double.PositiveInfinity);

                    foreach (var (name, px, py) in Phases) {
                        var sums = new double[3];
                        var counts = new int[3];

                        for (var y = 0; y < size; y++) {
                            for (var x = 0; x < size; x++) {
                                var c = ((x + x0 + px) & 1) + ((y + y0 + py) & 1);
                                sums[c] += e[y * size + x];
                                counts[c]++;
                            }
                        }

                        var per = new[] { sums[0] / counts[0], sums[1] / counts[1], sums[2] / counts[2] };
                        var perSum = per[0] + per[1] + per[2];
                        var error = Enumerable.Range(0, 3).Max(c => Math.Abs(per[c] / perSum - s.Rgb[c] / rgbSum));

                        if (name == "RGGB") {
                            channelErrors.Add(error);
                        }

                        if (error < best.Error) {
                            best = (name, error);
                        }
                    }

                    bestPhases.Add(best.Name);
                }
            }

            Check(picks.Count >= 3, $"{picks.Count} bright isolated reference stars");

            if (picks.Count == 0) {
                return false;
            }

            var fluxRange = $"{F(picks.Min(p => p.Star.Flux), 0)}..{F(picks.Max(p => p.Star.Flux), 0)}";
            Console.WriteLine($"        reference stars: flux {fluxRange} e-, aperture r {picks.Min(p => p.R)}..{picks.Max(p => p.R)} px");

            // The Rayleigh median is 0.83 sigma; 1.5 leaves room for n = 3..25 reference stars over 90 frames
            var normalizedErrors = errors.Select((err, i) => err / sigmas[i]).ToList();
            Check(
                errors.Select((err, i) => err < 0.05 + 4 * sigmas[i]).All(ok => ok) && Median(normalizedErrors) < 1.5,
                $"centroid vs JSON: median {F(Median(errors), 3)} px, max {F(errors.Max(), 3)} px; "
                    + $"each within 0.05 px + 4 sigma, median {F(Median(normalizedErrors), 2)} sigma");

            // Standard error of the mean offset per axis
            var standardError = Math.Sqrt(sigmas.Sum(sigma => sigma * sigma / 2)) / sigmas.Count;
            var biasX = offsets.Average(o => o.X);
            var biasY = offsets.Average(o => o.Y);
            Check(
                Math.Abs(biasX) < 3 * standardError + 0.02 && Math.Abs(biasY) < 3 * standardError + 0.02,
                $"no systematic centroid offset: mean dx {Signed(biasX)}, dy {Signed(biasY)} px (3 sigma = {F(3 * standardError, 3)})");
            Check(Math.Abs(Median(fluxRatios) - 1) < 0.05, $"aperture flux / JSON flux: median {F(Median(fluxRatios), 3)}");
            Check(Math.Abs(Median(hfrRatios) - 1) < 0.1, $"measured HFR / JSON hfrPx: median {F(Median(hfrRatios), 3)}");

            if (osc) {
                var share = bestPhases.Count(p => p == "RGGB") / (double)bestPhases.Count;
                var percent = Math.Round(share * 100).ToString("F0", CultureInfo.InvariantCulture);
                Check(
                    Median(channelErrors) < 0.05 && share >= 0.6,
                    $"Bayer phase: RGGB fits best for {percent}% of the stars, median channel-share error {F(Median(channelErrors), 3)}");
            }

            return true;

            static int Channel(int x, int y) {
                return (x & 1) + (y & 1);
            }

            // Total of the star in the normalised image: mosaic e- divided by the reference star's colour
            static double Weight(SidecarStar star, double[]? reference) {
                if (reference == null) {
                    return star.Flux;
                }

                var share = new double[3];

                for (var c = 0; c < 3; c++) {
                    share[c] = star.Rgb[c] * MosaicShare[c];
                }

                var shareSum = share[0] + share[1] + share[2];

                return star.Flux * (share[0] / shareSum / reference[0] + share[1] / shareSum / reference[1] + share[2] / shareSum / reference[2]);
            }
        }

        private void CheckDefects(ushort[] image, int w, SidecarStar[] stars, JsonElement defects) {
            var pixels = DefectPixels(defects).ToList();
            Check(pixels.All(p => image[p[1] * w + p[0]] == p[2]), $"{pixels.Count} hot/cold pixel values exact");

            var hotColumn = defects.GetProperty("hotColumn");
            var x = hotColumn.GetProperty("x").GetInt32();
            var h = image.Length / w;
            var column = new List<double>();
            var reference = new List<double>();

            for (var y = 0; y < h; y += 5) {
                column.Add(image[y * w + x]);
                reference.Add(image[y * w + x - 2]);
            }

            var difference = Median(column) - Median(reference);
            Check(Math.Abs(difference - hotColumn.GetProperty("excessAdu").GetDouble()) < 50, $"hot column {x}: +{F(difference, 0)} ADU");

            var boosted = stars.Where(s => s.Boosted).ToList();
            var peaks = boosted.Select(s => {
                int cx = (int)Math.Round(s.X), cy = (int)Math.Round(s.Y), peak = 0;

                for (var y = cy - 2; y < cy + 3; y++) {
                    for (var xx = cx - 2; xx < cx + 3; xx++) {
                        peak = Math.Max(peak, image[y * w + xx]);
                    }
                }

                return peak;
            }).ToList();
            Check(boosted.Count == 6 && peaks.All(p => p == 65535), $"saturated stars clip at 65535: [{string.Join(", ", peaks)}]");
        }

        private static IEnumerable<int[]> DefectPixels(JsonElement defects) {
            static int[] Pixel(JsonElement p) {
                return p.EnumerateArray().Select(v => v.GetInt32()).ToArray();
            }

            return defects.GetProperty("hotPixels").EnumerateArray().Select(Pixel)
                .Concat(defects.GetProperty("hotPairs").EnumerateArray().SelectMany(pair => pair.EnumerateArray().Select(Pixel)))
                .Concat(defects.GetProperty("coldPixels").EnumerateArray().Select(Pixel));
        }

        internal static (Dictionary<string, string> Cards, List<string> Comments, long HeaderLength, bool HasEnd) ReadHeader(Stream stream) {
            var cards = new Dictionary<string, string>();
            var comments = new List<string>();
            var buffer = new byte[80];
            long position = 0;
            var hasEnd = false;

            while (stream.ReadAtLeast(buffer, 80, throwOnEndOfStream: false) == 80) {
                var card = Encoding.ASCII.GetString(buffer);
                position += 80;

                var key = card[..8].Trim();

                if (key == "END") {
                    hasEnd = true;
                    break;
                }

                if (key == "COMMENT") {
                    comments.Add(card[8..].Trim());
                } else if (card[8..10] == "= ") {
                    var value = card[10..];
                    var slash = value.IndexOf(" /", StringComparison.Ordinal);
                    value = (slash >= 0 ? value[..slash] : value).Trim();
                    cards[key] = value.StartsWith('\'') ? value.Trim('\'').Trim() : value;
                }
            }

            return (cards, comments, (position + 2879L) / 2880 * 2880, hasEnd);
        }

        // Big-endian 16-bit data with BZERO 32768, read in chunks so the file is never held in memory as a whole
        internal static ushort[] ReadImage(Stream stream, long offset, int count) {
            var image = new ushort[count];
            var buffer = new byte[1 << 20];
            stream.Position = offset;

            for (var start = 0; start < count; start += buffer.Length / 2) {
                var n = Math.Min(buffer.Length / 2, count - start);
                stream.ReadExactly(buffer, 0, 2 * n);

                for (var i = 0; i < n; i++) {
                    image[start + i] = (ushort)(((buffer[2 * i] << 8) | buffer[2 * i + 1]) ^ 0x8000);
                }
            }

            return image;
        }

        // True when every byte from start up to end, or up to the end of the stream if that comes first, equals value
        private static bool IsFilled(Stream stream, long start, long end, byte value) {
            var buffer = new byte[1 << 16];
            stream.Position = start;

            for (var position = start; position < end;) {
                var n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, end - position));

                if (n == 0) {
                    break;
                }

                if (buffer.AsSpan(0, n).IndexOfAnyExcept(value) >= 0) {
                    return false;
                }

                position += n;
            }

            return true;
        }

        // Curve-of-growth HFR around (cx, cy) as validate.py computes it: sorted radii, cumulative sum, numpy's left binary search.
        // Equal radii keep their index order, where numpy's argsort guarantees no order.
        private static double CurveOfGrowthHfr(double[] image, int size, double cx, double cy) {
            var order = Enumerable.Range(0, image.Length)
                .Select(i => (Radius: double.Hypot(i % size - cx, i / size - cy), Value: image[i]))
                .OrderBy(p => p.Radius)
                .ToArray();
            var cumulative = new double[order.Length];
            double sum = 0;

            for (var i = 0; i < order.Length; i++) {
                sum += order[i].Value;
                cumulative[i] = sum;
            }

            var half = cumulative[^1] / 2;
            int low = 0, high = cumulative.Length;

            while (low < high) {
                var middle = low + ((high - low) >> 1);

                if (cumulative[middle] < half) {
                    low = middle + 1;
                } else {
                    high = middle;
                }
            }

            var r0 = low > 0 ? order[low - 1].Radius : 0;

            return r0 + (order[low].Radius - r0) * (half - (low > 0 ? cumulative[low - 1] : 0)) / order[low].Value;
        }

        // NaN as np.median returns it; List.Sort would put NaN first and return a finite value
        private static double Median(List<double> values) {
            if (values.Exists(double.IsNaN)) {
                return double.NaN;
            }

            values.Sort();
            var middle = values.Count / 2;

            return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
        }

        private static string F(double value, int digits) {
            return value.ToString("F" + digits, CultureInfo.InvariantCulture);
        }

        private static string Signed(double value) {
            return (value >= 0 ? "+" : "") + F(value, 3);
        }

        private sealed record SidecarStar(double X, double Y, double Flux, double Hfr, double HfrPx, bool Saturated, bool Boosted, double[] Rgb) {

            public static SidecarStar From(JsonElement star) {
                return new SidecarStar(
                    star.GetProperty("x").GetDouble(),
                    star.GetProperty("y").GetDouble(),
                    star.GetProperty("flux").GetDouble(),
                    star.GetProperty("hfr").GetDouble(),
                    star.GetProperty("hfrPx").ValueKind == JsonValueKind.Number ? star.GetProperty("hfrPx").GetDouble() : double.NaN,
                    star.GetProperty("saturated").GetBoolean(),
                    star.TryGetProperty("boosted", out var boosted) && boosted.GetBoolean(),
                    star.TryGetProperty("rgb", out var rgb) ? rgb.EnumerateArray().Select(v => v.GetDouble()).ToArray() : [1, 1, 1]);
            }
        }
    }
}
