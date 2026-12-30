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

    /// <summary>Pupil sampling, PSF normalisation and the pixel to sensor-mm convention of the star-field generator.</summary>
    [TestFixture]
    public class StarRenderingTest {
        // The 10 MP IMX294 sensor: 4144 x 2822 pixels of 4.63 um
        private static readonly SensorSpec Sensor = StarFieldGenerator.Sensors.Single(s => s.Mp == 10);

        [Test]
        public void Sunflower_MatchesJavaScriptMakePupil() {
            var pupil = Pupil.Sunflower(100 * 0.9999, 500);

            pupil.N.Should().Be(500);
            pupil.X[0].Should().Be(3.161961432402362);
            pupil.Y[0].Should().Be(0);

            // Values from cos and sin of large angles may differ in the last bit between C runtimes
            pupil.X[499].Should().BeApproximately(-80.46771415880752, 1e-12);
            pupil.Y[499].Should().BeApproximately(-59.27013647661397, 1e-12);
        }

        [Test]
        public void Sunflower_StaysInsideTheDisc() {
            var pupil = Pupil.Sunflower(50, 2000);

            for (var i = 0; i < pupil.N; i++) {
                double.Hypot(pupil.X[i], pupil.Y[i]).Should().BeLessThan(50);
            }
        }

        [Test]
        public void MoffatKernel_HasTheRequestedFwhm() {
            // Without subsampling the cells sit on integer offsets, so a FWHM of 2 puts half the peak at x = 1
            var kernel = StarRendering.MoffatKernel(16, 2.0, 1);

            (kernel[1] / kernel[0]).Should().BeApproximately(0.5, 1e-12);
            (kernel[16] / kernel[0]).Should().BeApproximately(0.5, 1e-12);
            kernel[15].Should().BeApproximately(kernel[1], 1e-15);
        }

        [Test]
        public void ToFft_NormalisesTheKernelToUnitSum() {
            var (re, im) = StarRendering.ToFft(StarRendering.MoffatKernel(32, StarRendering.FwhmPx, 5), 32);

            re[0].Should().BeApproximately(1, 1e-12);
            im[0].Should().Be(0);
        }

        [Test]
        public void Render_KeepsTheFluxOfTheRaysThatReachTheSensor() {
            const double photons = 1e5;
            var scope = FocusedScope();
            var (x, y) = (2071.5, 1410.5);

            var stamp = StarRendering.Render(scope, Sensor, x, y, photons)!;
            var throughput = StarRendering.PsfAt(scope, Sensor, x, y).Throughput;

            // Throughput of the central obstruction and vignetting; the PSF metrics trace more rays than the star
            var sum = stamp.Re.Sum();
            sum.Should().BeLessThan(photons);
            (sum / photons).Should().BeApproximately(throughput, 0.01);

            // On axis the ray centroid lands on the requested pixel position
            stamp.Cx.Should().BeApproximately(x, 0.05);
            stamp.Cy.Should().BeApproximately(y, 0.05);
        }

        [Test]
        public void PsfAt_MatchesTheJavaScriptPsfGridNode() {
            // Node (4, 2) of the 9 x 6 grid in 10mp_IMX294_mono_focused.json
            var metrics = StarRendering.PsfAt(FocusedScope(), Sensor, 2071.5, 1128.4);

            JsMath.RoundTo(metrics.Hfr, 3).Should().Be(1.414);
            JsMath.RoundTo(metrics.Fwhm, 3).Should().Be(2.641);
            JsMath.RoundTo(metrics.Ecc, 3).Should().Be(0);
            JsMath.RoundTo(metrics.Throughput, 3).Should().Be(0.869);
        }

        [Test]
        public void ToMM_PutsTheSensorCentreAtTheOrigin() {
            var centre = Sensor.ToMM((Sensor.W - 1) / 2.0, (Sensor.H - 1) / 2.0);

            centre.Should().Equal(0, 0);
        }

        [Test]
        public void ToMM_HasXRightAndYUp() {
            var origin = Sensor.ToMM(100, 200);
            var right = Sensor.ToMM(101, 200);
            var down = Sensor.ToMM(100, 201);
            var pixelMM = Sensor.Pix * 1e-3;

            (right[0] - origin[0]).Should().BeApproximately(pixelMM, 1e-12);
            (right[1] - origin[1]).Should().Be(0);
            (down[1] - origin[1]).Should().BeApproximately(-pixelMM, 1e-12);
            (down[0] - origin[0]).Should().Be(0);
        }

        [Test]
        public void ToPx_InvertsToMM() {
            var pixel = Sensor.ToPx(Sensor.ToMM(12.25, 2800.75));

            pixel[0].Should().BeApproximately(12.25, 1e-9);
            pixel[1].Should().BeApproximately(2800.75, 1e-9);
        }

        // The "focused" pass: the reference scope for this sensor, focused at the field centre
        private static Newtonian FocusedScope() {
            var scope = new Newtonian(StarFieldGenerator.Scope with { Nx = Sensor.W, Ny = Sensor.H, Pixel = Sensor.Pix });

            return scope.With(scope.St with { Focus = scope.BestFocusAt([0, 0]) });
        }
    }
}
