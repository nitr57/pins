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
using NINA.Image.ImageAnalysis;
using NINA.Image.Interfaces;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// How far the pins star detection may deviate from upstream, one named tolerance per quantity.
    /// </summary>
    /// <remarks>
    /// Every tolerance is zero: the pins pipeline has to reproduce upstream exactly. Relax a value only in
    /// <see cref="Current"/>, only for a documented, intended change of the algorithm (for example a different
    /// rounding of an intermediate image by ±1 DN), and put the justification in a comment next to it.
    /// </remarks>
    internal sealed record StarDetectionTolerance {

        public static StarDetectionTolerance Exact { get; } = new();

        /// <summary>
        /// The tolerance every star detection comparison uses. Relax here, with a justification.
        /// </summary>
        public static StarDetectionTolerance Current { get; } = Exact;

        /// <summary>
        /// Maximum difference in the number of detected stars. Above zero, stars are paired by nearest position
        /// instead of list order.
        /// </summary>
        public int StarCount { get; init; }

        /// <summary>
        /// Maximum distance between paired star centroids, in pixels.
        /// </summary>
        public double CentroidPixels { get; init; }

        /// <summary>
        /// Maximum relative difference of a star's HFR.
        /// </summary>
        public double HfrRelative { get; init; }

        /// <summary>
        /// Maximum relative difference of a star's FWHM.
        /// </summary>
        public double FwhmRelative { get; init; }

        /// <summary>
        /// Maximum absolute difference of a star's eccentricity.
        /// </summary>
        public double Eccentricity { get; init; }

        /// <summary>
        /// Maximum relative difference of a star's average and maximum brightness and of its local background.
        /// </summary>
        public double BrightnessRelative { get; init; }

        /// <summary>
        /// Maximum difference of a star's bounding box edges, in pixels.
        /// </summary>
        public int BoundingBoxPixels { get; init; }

        /// <summary>
        /// Maximum relative difference of the averages over all stars (HFR, FWHM, eccentricity) and of the HFR
        /// standard deviation.
        /// </summary>
        public double AverageHfrRelative { get; init; }
    }

    /// <summary>
    /// What a star detection leaves in the image's <see cref="IStarDetectionAnalysis"/>, plus what only the
    /// detection result carries.
    /// </summary>
    internal sealed record StarDetectionSnapshot(
        double HFR,
        double FWHM,
        double Eccentricity,
        double HFRStDev,
        int DetectedStars,
        StarMeasurementUnit HFRUnit,
        StarMeasurementUnit FWHMUnit,
        StarMeasurementUnit HFRStDevUnit,
        IReadOnlyList<DetectedStar> Stars,
        IReadOnlyList<Accord.Point>? BrightestStarPositions) {

        public static StarDetectionSnapshot Of(IStarDetectionAnalysis analysis) {
            return new StarDetectionSnapshot(
                analysis.HFR,
                analysis.FWHM,
                analysis.Eccentricity,
                analysis.HFRStDev,
                analysis.DetectedStars,
                analysis.HFRUnit,
                analysis.FWHMUnit,
                analysis.HFRStDevUnit,
                analysis.StarList?.ToList() ?? new List<DetectedStar>(),
                null);
        }

        public static StarDetectionSnapshot Of(StarDetectionResult result) {
            return new StarDetectionSnapshot(
                result.AverageHFR,
                result.AverageFWHM,
                result.AverageEccentricity,
                result.HFRStdDev,
                result.DetectedStars,
                StarMeasurementUnit.Pixels,
                StarMeasurementUnit.Pixels,
                StarMeasurementUnit.Pixels,
                result.StarList?.ToList() ?? new List<DetectedStar>(),
                result.BrightestStarPositions?.ToList());
        }
    }

    internal static class StarDetectionComparison {

        public static void AssertEquivalent(StarDetectionSnapshot upstream, StarDetectionSnapshot pins, string what) {
            AssertEquivalent(upstream, pins, what, StarDetectionTolerance.Current);
        }

        public static void AssertEquivalent(StarDetectionSnapshot upstream, StarDetectionSnapshot pins, string what, StarDetectionTolerance tolerance) {
            Assert.Multiple(() => {
                Assert.That(pins.DetectedStars, Is.EqualTo(upstream.DetectedStars).Within(tolerance.StarCount), $"{what}: DetectedStars");
                Assert.That(pins.Stars.Count, Is.EqualTo(upstream.Stars.Count).Within(tolerance.StarCount), $"{what}: star list length");
                AssertRelative(upstream.HFR, pins.HFR, tolerance.AverageHfrRelative, $"{what}: average HFR");
                AssertRelative(upstream.FWHM, pins.FWHM, tolerance.AverageHfrRelative, $"{what}: average FWHM");
                AssertRelative(upstream.Eccentricity, pins.Eccentricity, tolerance.AverageHfrRelative, $"{what}: average eccentricity");
                AssertRelative(upstream.HFRStDev, pins.HFRStDev, tolerance.AverageHfrRelative, $"{what}: HFR standard deviation");
                Assert.That((pins.HFRUnit, pins.FWHMUnit, pins.HFRStDevUnit), Is.EqualTo((upstream.HFRUnit, upstream.FWHMUnit, upstream.HFRStDevUnit)), $"{what}: units");
            });

            AssertPositions(upstream.BrightestStarPositions, pins.BrightestStarPositions, tolerance, $"{what}: brightest star positions");

            foreach (var (expected, actual, index) in Pair(upstream.Stars, pins.Stars, tolerance)) {
                var star = $"{what}: star {index} at ({expected.Position.X}, {expected.Position.Y})";

                Assert.Multiple(() => {
                    Assert.That(Distance(expected.Position, actual.Position), Is.LessThanOrEqualTo(tolerance.CentroidPixels), $"{star}: position, pins ({actual.Position.X}, {actual.Position.Y})");
                    AssertRelative(expected.HFR, actual.HFR, tolerance.HfrRelative, $"{star}: HFR");
                    AssertRelative(expected.FWHM, actual.FWHM, tolerance.FwhmRelative, $"{star}: FWHM");
                    Assert.That(actual.Eccentricity, Is.EqualTo(expected.Eccentricity).Within(tolerance.Eccentricity), $"{star}: eccentricity");
                    AssertRelative(expected.AverageBrightness, actual.AverageBrightness, tolerance.BrightnessRelative, $"{star}: average brightness");
                    AssertRelative(expected.MaxBrightness, actual.MaxBrightness, tolerance.BrightnessRelative, $"{star}: max brightness");
                    AssertRelative(expected.Background, actual.Background, tolerance.BrightnessRelative, $"{star}: background");
                    Assert.That(actual.BoundingBox.Left, Is.EqualTo(expected.BoundingBox.Left).Within(tolerance.BoundingBoxPixels), $"{star}: bounding box left");
                    Assert.That(actual.BoundingBox.Top, Is.EqualTo(expected.BoundingBox.Top).Within(tolerance.BoundingBoxPixels), $"{star}: bounding box top");
                    Assert.That(actual.BoundingBox.Right, Is.EqualTo(expected.BoundingBox.Right).Within(tolerance.BoundingBoxPixels), $"{star}: bounding box right");
                    Assert.That(actual.BoundingBox.Bottom, Is.EqualTo(expected.BoundingBox.Bottom).Within(tolerance.BoundingBoxPixels), $"{star}: bounding box bottom");
                });
            }
        }

        private static void AssertPositions(IReadOnlyList<Accord.Point>? upstream, IReadOnlyList<Accord.Point>? pins, StarDetectionTolerance tolerance, string what) {
            if (upstream is null || pins is null) {
                Assert.That(pins is null, Is.EqualTo(upstream is null), what);
                return;
            }

            Assert.That(pins.Count, Is.EqualTo(upstream.Count).Within(tolerance.StarCount), $"{what}: count");

            for (var i = 0; i < Math.Min(upstream.Count, pins.Count); i++) {
                Assert.That(Distance(upstream[i], pins[i]), Is.LessThanOrEqualTo(tolerance.CentroidPixels), $"{what}: position {i}");
            }
        }

        /// <summary>
        /// Pairs stars by list order, which the annotation and the autofocus star selection depend on. Only when
        /// the star count may differ are stars paired by nearest position instead, and unmatched ones skipped.
        /// </summary>
        private static IEnumerable<(DetectedStar Upstream, DetectedStar Pins, int Index)> Pair(IReadOnlyList<DetectedStar> upstream, IReadOnlyList<DetectedStar> pins, StarDetectionTolerance tolerance) {
            if (tolerance.StarCount == 0) {
                for (var i = 0; i < Math.Min(upstream.Count, pins.Count); i++) {
                    yield return (upstream[i], pins[i], i);
                }

                yield break;
            }

            for (var i = 0; i < upstream.Count; i++) {
                var nearest = pins.MinBy(star => Distance(upstream[i].Position, star.Position));
                if (nearest != null && Distance(upstream[i].Position, nearest.Position) <= tolerance.CentroidPixels) {
                    yield return (upstream[i], nearest, i);
                }
            }
        }

        private static void AssertRelative(double upstream, double pins, double relative, string what) {
            if (relative == 0 || double.IsNaN(upstream)) {
                Assert.That(pins, Is.EqualTo(upstream), what);
                return;
            }

            Assert.That(pins, Is.EqualTo(upstream).Within(Math.Abs(upstream) * relative), what);
        }

        private static double Distance(Accord.Point a, Accord.Point b) {
            var dx = (double)a.X - b.X;
            var dy = (double)a.Y - b.Y;

            return Math.Sqrt((dx * dx) + (dy * dy));
        }
    }
}
