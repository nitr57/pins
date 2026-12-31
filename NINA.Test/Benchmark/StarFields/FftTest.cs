#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using FluentAssertions;
using NINA.Benchmark.StarFields;

namespace NINA.Test.Benchmark.StarFields {

    [TestFixture]
    public class FftTest {

        [TestCase(1.0, 1)]
        [TestCase(1.5, 2)]
        [TestCase(64.0, 64)]
        [TestCase(65.0, 128)]
        public void NextPow2_ReturnsTheSmallestPowerOfTwoNotBelowX(double x, int expected) {
            Fft.NextPow2(x).Should().Be(expected);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(8)]
        [TestCase(64)]
        public void Transform1D_MatchesNaiveDft(int n) {
            var (re, im) = RandomComplex(n, seed: n);
            var (expectedRe, expectedIm) = NaiveDft(re, im, n, offset: 0, stride: 1);

            Fft.Transform1D(re, im, inverse: false, offset: 0, stride: 1, n);

            AssertClose(re, expectedRe, 1e-12 * n);
            AssertClose(im, expectedIm, 1e-12 * n);
        }

        [Test]
        public void Transform1D_TransformsOnlyTheStridedElements() {
            const int n = 16, offset = 3, stride = 5;
            var (re, im) = RandomComplex(offset + n * stride, seed: 7);
            var (untouchedRe, untouchedIm) = ((double[])re.Clone(), (double[])im.Clone());
            var (expectedRe, expectedIm) = NaiveDft(re, im, n, offset, stride);

            Fft.Transform1D(re, im, inverse: false, offset, stride, n);

            for (var i = 0; i < re.Length; i++) {
                var k = (i - offset) / stride;

                if (i >= offset && (i - offset) % stride == 0) {
                    re[i].Should().BeApproximately(expectedRe[k], 1e-12 * n);
                    im[i].Should().BeApproximately(expectedIm[k], 1e-12 * n);
                } else {
                    re[i].Should().Be(untouchedRe[i]);
                    im[i].Should().Be(untouchedIm[i]);
                }
            }
        }

        [Test]
        public void Transform2D_MatchesNaiveDft() {
            const int n = 8;
            var (re, im) = RandomComplex(n * n, seed: 11);
            var expectedRe = new double[n * n];
            var expectedIm = new double[n * n];

            for (var ky = 0; ky < n; ky++) {
                for (var kx = 0; kx < n; kx++) {
                    for (var y = 0; y < n; y++) {
                        for (var x = 0; x < n; x++) {
                            var angle = -2 * Math.PI * ((double)kx * x + (double)ky * y) / n;
                            var (sin, cos) = Math.SinCos(angle);
                            expectedRe[ky * n + kx] += re[y * n + x] * cos - im[y * n + x] * sin;
                            expectedIm[ky * n + kx] += re[y * n + x] * sin + im[y * n + x] * cos;
                        }
                    }
                }
            }

            Fft.Transform2D(re, im, n, inverse: false);

            AssertClose(re, expectedRe, 1e-11);
            AssertClose(im, expectedIm, 1e-11);
        }

        [Test]
        public void Transform2D_InverseRestoresTheInput() {
            const int n = 32;
            var (re, im) = RandomComplex(n * n, seed: 13);
            var (originalRe, originalIm) = ((double[])re.Clone(), (double[])im.Clone());

            Fft.Transform2D(re, im, n, inverse: false);
            Fft.Transform2D(re, im, n, inverse: true);

            AssertClose(re, originalRe, 1e-13);
            AssertClose(im, originalIm, 1e-13);
        }

        private static (double[] Re, double[] Im) RandomComplex(int length, int seed) {
            var random = new Random(seed);
            var re = new double[length];
            var im = new double[length];

            for (var i = 0; i < length; i++) {
                re[i] = random.NextDouble() * 2 - 1;
                im[i] = random.NextDouble() * 2 - 1;
            }

            return (re, im);
        }

        private static (double[] Re, double[] Im) NaiveDft(double[] re, double[] im, int n, int offset, int stride) {
            var outRe = new double[n];
            var outIm = new double[n];

            for (var k = 0; k < n; k++) {
                for (var j = 0; j < n; j++) {
                    var (sin, cos) = Math.SinCos(-2 * Math.PI * k * j / n);
                    var p = offset + j * stride;
                    outRe[k] += re[p] * cos - im[p] * sin;
                    outIm[k] += re[p] * sin + im[p] * cos;
                }
            }

            return (outRe, outIm);
        }

        private static void AssertClose(double[] actual, double[] expected, double tolerance) {
            actual.Length.Should().Be(expected.Length);

            for (var i = 0; i < actual.Length; i++) {
                actual[i].Should().BeApproximately(expected[i], tolerance, "element {0}", i);
            }
        }
    }
}
