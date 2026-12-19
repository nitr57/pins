#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.

    Optics model ported from Newton Star Collimation Aid (https://github.com/NeutraleNull/Newton-Star-Collimation-Aid) by its author, contributed under MPL-2.0.
*/

#endregion "copyright"

using System.Collections.Concurrent;

namespace NINA.Benchmark.StarFields {

    /// <summary>
    /// In-place radix-2 complex FFT, port of CollimationNewt's fft.js with the same operation order, so results match bit for bit.
    /// </summary>
    internal static class Fft {
        private static readonly ConcurrentDictionary<int, (double[] Cos, double[] Sin)> Twiddles = new();

        public static int NextPow2(double x) {
            var n = 1;

            while (n < x) {
                n <<= 1;
            }

            return n;
        }

        /// <summary>Transforms the n values at offset, offset + stride, ... of re and im.</summary>
        public static void Transform1D(double[] re, double[] im, bool inverse, int offset, int stride, int n) {
            for (int i = 1, j = 0; i < n; i++) {
                var bit = n >> 1;

                for (; (j & bit) != 0; bit >>= 1) {
                    j ^= bit;
                }

                j ^= bit;

                if (i < j) {
                    var p = offset + i * stride;
                    var q = offset + j * stride;
                    (re[p], re[q]) = (re[q], re[p]);
                    (im[p], im[q]) = (im[q], im[p]);
                }
            }

            var (cos, sin) = TwiddlesFor(n);
            var sign = inverse ? -1 : 1;

            for (var length = 2; length <= n; length <<= 1) {
                var half = length >> 1;
                var step = n / length;

                for (var i = 0; i < n; i += length) {
                    for (var k = 0; k < half; k++) {
                        var wr = cos[k * step];
                        var wi = sign * sin[k * step];
                        var p = offset + (i + k) * stride;
                        var q = offset + (i + k + half) * stride;
                        var xr = re[q] * wr - im[q] * wi;
                        var xi = re[q] * wi + im[q] * wr;

                        re[q] = re[p] - xr;
                        im[q] = im[p] - xi;
                        re[p] += xr;
                        im[p] += xi;
                    }
                }
            }

            if (inverse) {
                for (var i = 0; i < n; i++) {
                    re[offset + i * stride] /= n;
                    im[offset + i * stride] /= n;
                }
            }
        }

        /// <summary>2D transform of an n x n row-major array: rows first, then columns.</summary>
        public static void Transform2D(double[] re, double[] im, int n, bool inverse) {
            for (var row = 0; row < n; row++) {
                Transform1D(re, im, inverse, row * n, 1, n);
            }

            for (var column = 0; column < n; column++) {
                Transform1D(re, im, inverse, column, n, n);
            }
        }

        private static (double[] Cos, double[] Sin) TwiddlesFor(int n) {
            return Twiddles.GetOrAdd(n, static size => {
                var cos = new double[size / 2];
                var sin = new double[size / 2];

                for (var i = 0; i < size / 2; i++) {
                    cos[i] = Math.Cos(-2 * Math.PI * i / size);
                    sin[i] = Math.Sin(-2 * Math.PI * i / size);
                }

                return (cos, sin);
            });
        }
    }
}
