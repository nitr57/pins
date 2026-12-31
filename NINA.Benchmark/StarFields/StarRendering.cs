#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System.Collections.Concurrent;

namespace NINA.Benchmark.StarFields {

    /// <summary>Model PSF metrics at one field point.</summary>
    internal readonly record struct PsfMetrics(double Hfr, double Fwhm, double Ecc, double Throughput);

    /// <summary>Rendered, noise-free image of one star: an n x n stamp whose pixel (0, 0) is frame pixel (X0, Y0), in e-.</summary>
    internal sealed record StarStamp(int X0, int Y0, int N, double[] Re, double Cx, double Cy, double HfrPx);

    /// <summary>
    /// Turns traced rays into star images: bilinear splatting, convolution with the pixel-integrated Moffat seeing profile, and
    /// the PSF metrics of the sidecar. Caches are filled deterministically, so results do not depend on the thread that fills them.
    /// </summary>
    internal static class StarRendering {
        public const double FwhmPx = 2.2;
        public const double Beta = 4.765;

        // Stamp margin around the ray footprint
        public static readonly int Pad = (int)Math.Ceiling(3 * FwhmPx) + 3;

        private const int PsfOversampling = 5;
        private const int PsfRays = 20000;

        private static readonly ConcurrentDictionary<(int Rays, double Diameter), Lazy<Pupil>> Pupils = new();
        private static readonly ConcurrentDictionary<int, Lazy<(double[] Re, double[] Im)>> PixelKernels = new();
        private static readonly ConcurrentDictionary<int, Lazy<(double[] Re, double[] Im)>> FineKernels = new();

        /// <summary>Rays per star: 500 for faint stars, doubled up to 16000 while there are more than 20 photons per ray.</summary>
        public static int RaysFor(double photons) {
            var n = 500;

            while (n < 16000 && n < photons / 20) {
                n *= 2;
            }

            return n;
        }

        /// <summary>Renders one star; null when none of its rays reaches the sensor.</summary>
        public static StarStamp? Render(Newtonian scope, SensorSpec sensor, double x, double y, double photons) {
            var (xs, ys, count, total) = TraceRays(scope, sensor, sensor.ToMM(x, y), RaysFor(photons));

            if (count == 0) {
                return null;
            }

            double cx = 0, cy = 0;
            double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
            double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;

            for (var i = 0; i < count; i++) {
                double rx = xs[i], ry = ys[i];
                cx += rx;
                cy += ry;

                if (rx < minX) {
                    minX = rx;
                }

                if (rx > maxX) {
                    maxX = rx;
                }

                if (ry < minY) {
                    minY = ry;
                }

                if (ry > maxY) {
                    maxY = ry;
                }
            }

            cx /= count;
            cy /= count;

            var n = Fft.NextPow2(Math.Ceiling(Math.Max(maxX - minX, maxY - minY)) + 2 * Pad + 2);
            var x0 = (int)(JsMath.Round((minX + maxX) / 2) - n / 2);
            var y0 = (int)(JsMath.Round((minY + maxY) / 2) - n / 2);
            var kernel = PixelKernels.GetOrAdd(n, size => new Lazy<(double[], double[])>(() => ToFft(MoffatKernel(size, FwhmPx, 5), size))).Value;
            var re = new double[n * n];
            var im = new double[n * n];
            var w = photons / total;

            for (var i = 0; i < count; i++) {
                Splat(re, n, xs[i] - x0, ys[i] - y0, w);
            }

            Convolve(re, im, kernel, n);

            return new StarStamp(x0, y0, n, re, cx, cy, PixelHfr(re, n, cx - x0, cy - y0));
        }

        /// <summary>
        /// Model PSF metrics at a field point: 5x oversampled, seeing + pixel integration + bilinear splat (Moffat (x) box (x) tent),
        /// the same chain as the rendered stars but free of the sampling phase.
        /// </summary>
        public static PsfMetrics PsfAt(Newtonian scope, SensorSpec sensor, double x, double y) {
            const int s = PsfOversampling;
            var (xs, ys, count, total) = TraceRays(scope, sensor, sensor.ToMM(x, y), PsfRays);
            double cx = 0, cy = 0;
            double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
            double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;

            for (var i = 0; i < count; i++) {
                cx += xs[i];
                cy += ys[i];
            }

            cx /= count;
            cy /= count;

            for (var i = 0; i < count; i++) {
                minX = Math.Min(minX, xs[i] - cx);
                maxX = Math.Max(maxX, xs[i] - cx);
                minY = Math.Min(minY, ys[i] - cy);
                maxY = Math.Max(maxY, ys[i] - cy);
            }

            var extent = 2 * Math.Max(Math.Max(-minX, maxX), Math.Max(-minY, maxY));
            var n = Fft.NextPow2(Math.Ceiling((extent + 2 * Pad + 4) * s));
            var kernel = FineKernels.GetOrAdd(n, size => new Lazy<(double[], double[])>(() => FineKernel(size))).Value;
            var re = new double[n * n];
            var im = new double[n * n];

            for (var i = 0; i < count; i++) {
                Splat(re, n, (xs[i] - cx) * s + n / 2.0, (ys[i] - cy) * s + n / 2.0, 1.0 / count);
            }

            Convolve(re, im, kernel, n);

            double max = 0, totalFlux = 0, mx = 0, my = 0;

            for (var i = 0; i < n * n; i++) {
                if (re[i] > 0) {
                    totalFlux += re[i];
                    max = Math.Max(max, re[i]);
                    mx += re[i] * (i % n);
                    my += re[i] * (i / n);
                }
            }

            mx /= totalFlux;
            my /= totalFlux;

            var radii = new List<(double Radius, double Value, int Index)>(n * n);
            var above = 0;
            double sxx = 0, syy = 0, sxy = 0, sw = 0;

            for (var i = 0; i < n * n; i++) {
                var v = re[i];

                if (v <= 0) {
                    continue;
                }

                var dx = i % n - mx;
                var dy = i / n - my;
                radii.Add((JsMath.Hypot(dx, dy), v, radii.Count));

                if (v >= 0.5 * max) {
                    above++;
                }

                if (v >= 0.01 * max) {
                    sxx += v * dx * dx;
                    syy += v * dy * dy;
                    sxy += v * dx * dy;
                    sw += v;
                }
            }

            // Array.prototype.sort is stable: equal radii keep their order
            radii.Sort((a, b) => a.Radius != b.Radius ? a.Radius.CompareTo(b.Radius) : a.Index.CompareTo(b.Index));

            double cumulative = 0, hfr = 0;

            for (var i = 0; i < radii.Count; i++) {
                var next = cumulative + radii[i].Value;

                if (next >= totalFlux / 2) {
                    var r0 = i > 0 ? radii[i - 1].Radius : 0;
                    hfr = r0 + (radii[i].Radius - r0) * (totalFlux / 2 - cumulative) / radii[i].Value;

                    break;
                }

                cumulative = next;
            }

            sxx /= sw;
            syy /= sw;
            sxy /= sw;

            var trace = (sxx + syy) / 2;
            var halfDifference = (sxx - syy) / 2;
            var d = Math.Sqrt(halfDifference * halfDifference + sxy * sxy);

            return new PsfMetrics(
                hfr / s,
                2 * Math.Sqrt(above / Math.PI) / s,
                Math.Sqrt(Math.Max(0, 1 - (trace - d) / (trace + d))),
                (double)count / total);
        }

        /// <summary>Curve-of-growth HFR of a noise-free stamp, each pixel counted at its centre, in 0.01 px radius bins.</summary>
        public static double PixelHfr(double[] image, int n, double cx, double cy) {
            const double dr = 0.01;
            var bins = (int)Math.Min(8192, Math.Ceiling(n * 0.75 / dr));
            var histogram = new double[bins];
            double total = 0;

            for (var y = 0; y < n; y++) {
                for (var x = 0; x < n; x++) {
                    var v = image[y * n + x];
                    var bin = (int)Math.Min(bins - 1, Math.Floor(JsMath.Hypot(x - cx, y - cy) / dr));
                    histogram[bin] += v;
                    total += v;
                }
            }

            // Interpolate between the radii of consecutive occupied bins, like a sorted curve of growth
            double cumulative = 0, previous = 0;

            for (var bin = 0; bin < bins; bin++) {
                if (histogram[bin] == 0 || double.IsNaN(histogram[bin])) {
                    continue;
                }

                var r = (bin + 0.5) * dr;

                if (cumulative + histogram[bin] >= total / 2) {
                    return previous + (r - previous) * (total / 2 - cumulative) / histogram[bin];
                }

                cumulative += histogram[bin];
                previous = r;
            }

            return double.NaN;
        }

        /// <summary>Moffat profile centred at index 0 (wrap-around), averaged over sub x sub samples per cell.</summary>
        public static double[] MoffatKernel(int n, double fwhm, int sub) {
            var alpha = fwhm / (2 * Math.Sqrt(Math.Pow(2, 1 / Beta) - 1));
            var kernel = new double[n * n];

            for (var y = 0; y < n; y++) {
                for (var x = 0; x < n; x++) {
                    double dx = x < n / 2.0 ? x : x - n;
                    double dy = y < n / 2.0 ? y : y - n;
                    double v = 0;

                    for (var i = 0; i < sub; i++) {
                        for (var j = 0; j < sub; j++) {
                            var a = dx + (i + 0.5) / sub - 0.5;
                            var b = dy + (j + 0.5) / sub - 0.5;
                            v += Math.Pow(1 + (a * a + b * b) / (alpha * alpha), -Beta);
                        }
                    }

                    kernel[y * n + x] = v;
                }
            }

            return kernel;
        }

        /// <summary>Normalises the kernel to unit sum and transforms it.</summary>
        public static (double[] Re, double[] Im) ToFft(double[] kernel, int n) {
            double sum = 0;

            foreach (var v in kernel) {
                sum += v;
            }

            var re = kernel.Select(v => v / sum).ToArray();
            var im = new double[n * n];
            Fft.Transform2D(re, im, n, inverse: false);

            return (re, im);
        }

        /// <summary>Periodic moving average of odd width w along x, then along y.</summary>
        public static double[] BoxFilter(double[] kernel, int n, int w) {
            var h = (w - 1) / 2;
            var output = new double[n * n];
            var rows = new double[n * n];

            for (var y = 0; y < n; y++) {
                for (var x = 0; x < n; x++) {
                    double v = 0;

                    for (var d = -h; d <= h; d++) {
                        v += kernel[y * n + ((x + d + n) % n)];
                    }

                    rows[y * n + x] = v / w;
                }
            }

            for (var y = 0; y < n; y++) {
                for (var x = 0; x < n; x++) {
                    double v = 0;

                    for (var d = -h; d <= h; d++) {
                        v += rows[((y + d + n) % n) * n + x];
                    }

                    output[y * n + x] = v / w;
                }
            }

            return output;
        }

        // Bilinear, pixel centres at integers
        private static void Splat(double[] re, int n, double x, double y, double w) {
            var ix = Math.Floor(x);
            var iy = Math.Floor(y);
            var fx = x - ix;
            var fy = y - iy;
            var p = (int)iy * n + (int)ix;

            re[p] += w * (1 - fx) * (1 - fy);
            re[p + 1] += w * fx * (1 - fy);
            re[p + n] += w * (1 - fx) * fy;
            re[p + n + 1] += w * fx * fy;
        }

        private static void Convolve(double[] re, double[] im, (double[] Re, double[] Im) kernel, int n) {
            Fft.Transform2D(re, im, n, inverse: false);

            for (var i = 0; i < n * n; i++) {
                var r = re[i] * kernel.Re[i] - im[i] * kernel.Im[i];
                im[i] = re[i] * kernel.Im[i] + im[i] * kernel.Re[i];
                re[i] = r;
            }

            Fft.Transform2D(re, im, n, inverse: true);
        }

        // Moffat at 5x oversampling, then the pixel box and the tent (box (x) box) of the bilinear splat
        private static (double[] Re, double[] Im) FineKernel(int n) {
            var kernel = MoffatKernel(n, FwhmPx * PsfOversampling, 1);

            for (var pass = 0; pass < 3; pass++) {
                kernel = BoxFilter(kernel, n, PsfOversampling);
            }

            return ToFft(kernel, n);
        }

        // Ray positions of one star in pixels; rays lost to obstruction or vignetting are dropped
        private static (double[] Xs, double[] Ys, int Count, int Total) TraceRays(Newtonian scope, SensorSpec sensor, double[] q, int rays) {
            var pupil = Pupils.GetOrAdd((rays, scope.Sc.D), key => new Lazy<Pupil>(() => Pupil.Sunflower(key.Diameter / 2 * 0.9999, key.Rays))).Value;
            var trace = scope.TraceStar(scope.DirectionFor(q), pupil);
            var pix = sensor.Pix * 1e-3;
            var xs = new double[trace.N];
            var ys = new double[trace.N];
            var count = 0;

            for (var i = 0; i < trace.N; i++) {
                if (trace.Ok[i]) {
                    xs[count] = sensor.W / 2.0 + trace.U[i] / pix - 0.5;
                    ys[count] = sensor.H / 2.0 - trace.V[i] / pix - 0.5;
                    count++;
                }
            }

            return (xs, ys, count, trace.N);
        }
    }
}
