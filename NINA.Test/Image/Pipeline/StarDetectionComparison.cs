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

        private const int ReportedDifferences = 10;

        public static void AssertEquivalent(StarDetectionSnapshot upstream, StarDetectionSnapshot pins, string what) {
            AssertEquivalent(upstream, pins, what, StarDetectionTolerance.Current);
        }

        public static void AssertEquivalent(StarDetectionSnapshot upstream, StarDetectionSnapshot pins, string what, StarDetectionTolerance tolerance) {
            var differences = Differences(upstream, pins, tolerance);

            if (differences.Count > 0) {
                var shown = differences.Take(ReportedDifferences).ToList();
                Assert.Fail($"{what}: {differences.Count} differences, the first {shown.Count}:{Environment.NewLine}{string.Join(Environment.NewLine, shown)}");
            }
        }

        /// <summary>
        /// Lists every quantity that differs by more than its tolerance; empty when the detections are equivalent.
        /// </summary>
        public static List<string> Differences(StarDetectionSnapshot upstream, StarDetectionSnapshot pins, StarDetectionTolerance tolerance) {
            var differences = new List<string>();

            CompareCount(differences, "DetectedStars", upstream.DetectedStars, pins.DetectedStars, tolerance.StarCount);
            CompareCount(differences, "star list length", upstream.Stars.Count, pins.Stars.Count, tolerance.StarCount);
            CompareRelative(differences, "average HFR", upstream.HFR, pins.HFR, tolerance.AverageHfrRelative);
            CompareRelative(differences, "average FWHM", upstream.FWHM, pins.FWHM, tolerance.AverageHfrRelative);
            CompareRelative(differences, "average eccentricity", upstream.Eccentricity, pins.Eccentricity, tolerance.AverageHfrRelative);
            CompareRelative(differences, "HFR standard deviation", upstream.HFRStDev, pins.HFRStDev, tolerance.AverageHfrRelative);

            if ((pins.HFRUnit, pins.FWHMUnit, pins.HFRStDevUnit) != (upstream.HFRUnit, upstream.FWHMUnit, upstream.HFRStDevUnit)) {
                differences.Add($"units: upstream {(upstream.HFRUnit, upstream.FWHMUnit, upstream.HFRStDevUnit)}, pins {(pins.HFRUnit, pins.FWHMUnit, pins.HFRStDevUnit)}");
            }

            ComparePositions(differences, upstream.BrightestStarPositions, pins.BrightestStarPositions, tolerance);

            var (pairs, unmatched) = Pair(upstream.Stars, pins.Stars, tolerance);
            if (unmatched > tolerance.StarCount) {
                differences.Add(FormattableString.Invariant($"{unmatched} stars have no counterpart within {tolerance.CentroidPixels} px (tolerance {tolerance.StarCount})"));
            }

            foreach (var (expected, actual, index) in pairs) {
                CompareStar(differences, expected, actual, index, tolerance);
            }

            return differences;
        }

        private static void CompareStar(List<string> differences, DetectedStar upstream, DetectedStar pins, int index, StarDetectionTolerance tolerance) {
            var star = FormattableString.Invariant($"star {index} at ({upstream.Position.X}, {upstream.Position.Y})");

            var distance = Distance(upstream.Position, pins.Position);
            if (!(distance <= tolerance.CentroidPixels)) {
                differences.Add(FormattableString.Invariant($"{star}: position, pins ({pins.Position.X}, {pins.Position.Y}), {distance} px away"));
            }

            CompareRelative(differences, $"{star}: HFR", upstream.HFR, pins.HFR, tolerance.HfrRelative);
            CompareRelative(differences, $"{star}: FWHM", upstream.FWHM, pins.FWHM, tolerance.FwhmRelative);
            CompareAbsolute(differences, $"{star}: eccentricity", upstream.Eccentricity, pins.Eccentricity, tolerance.Eccentricity);
            CompareRelative(differences, $"{star}: average brightness", upstream.AverageBrightness, pins.AverageBrightness, tolerance.BrightnessRelative);
            CompareRelative(differences, $"{star}: max brightness", upstream.MaxBrightness, pins.MaxBrightness, tolerance.BrightnessRelative);
            CompareRelative(differences, $"{star}: background", upstream.Background, pins.Background, tolerance.BrightnessRelative);

            var box = upstream.BoundingBox;
            var pinsBox = pins.BoundingBox;
            var boxOffset = new[] { box.Left - pinsBox.Left, box.Top - pinsBox.Top, box.Right - pinsBox.Right, box.Bottom - pinsBox.Bottom }.Max(Math.Abs);
            if (boxOffset > tolerance.BoundingBoxPixels) {
                differences.Add($"{star}: bounding box, upstream {box}, pins {pinsBox}");
            }
        }

        private static void ComparePositions(List<string> differences, IReadOnlyList<Accord.Point>? upstream, IReadOnlyList<Accord.Point>? pins, StarDetectionTolerance tolerance) {
            if (upstream is null || pins is null) {
                if ((upstream is null) != (pins is null)) {
                    differences.Add($"brightest star positions: upstream {upstream?.Count.ToString() ?? "none"}, pins {pins?.Count.ToString() ?? "none"}");
                }

                return;
            }

            CompareCount(differences, "brightest star positions", upstream.Count, pins.Count, tolerance.StarCount);

            for (var i = 0; i < Math.Min(upstream.Count, pins.Count); i++) {
                if (!(Distance(upstream[i], pins[i]) <= tolerance.CentroidPixels)) {
                    differences.Add(FormattableString.Invariant($"brightest star position {i}: upstream ({upstream[i].X}, {upstream[i].Y}), pins ({pins[i].X}, {pins[i].Y})"));
                }
            }
        }

        /// <summary>
        /// Pairs stars by list order, which the annotation and the autofocus star selection depend on. Only when
        /// the star count may differ are stars paired by nearest position instead; stars on either side without a
        /// counterpart within the centroid tolerance are counted as unmatched.
        /// </summary>
        private static (List<(DetectedStar Upstream, DetectedStar Pins, int Index)> Pairs, int Unmatched) Pair(IReadOnlyList<DetectedStar> upstream, IReadOnlyList<DetectedStar> pins, StarDetectionTolerance tolerance) {
            var pairs = new List<(DetectedStar Upstream, DetectedStar Pins, int Index)>();

            if (tolerance.StarCount == 0) {
                for (var i = 0; i < Math.Min(upstream.Count, pins.Count); i++) {
                    pairs.Add((upstream[i], pins[i], i));
                }

                return (pairs, Math.Abs(upstream.Count - pins.Count));
            }

            var matched = new HashSet<DetectedStar>();
            for (var i = 0; i < upstream.Count; i++) {
                var nearest = pins.MinBy(star => Distance(upstream[i].Position, star.Position));

                if (nearest != null && Distance(upstream[i].Position, nearest.Position) <= tolerance.CentroidPixels) {
                    pairs.Add((upstream[i], nearest, i));
                    matched.Add(nearest);
                }
            }

            var unmatched = (upstream.Count - pairs.Count) + (pins.Count - matched.Count);

            return (pairs, unmatched);
        }

        private static void CompareCount(List<string> differences, string what, int upstream, int pins, int tolerance) {
            if (Math.Abs(upstream - pins) > tolerance) {
                differences.Add($"{what}: upstream {upstream}, pins {pins}");
            }
        }

        private static void CompareRelative(List<string> differences, string what, double upstream, double pins, double relative) {
            var equal = relative == 0 || double.IsNaN(upstream) || double.IsNaN(pins)
                ? upstream.Equals(pins)
                : Math.Abs(pins - upstream) <= Math.Abs(upstream) * relative;

            if (!equal) {
                differences.Add(FormattableString.Invariant($"{what}: upstream {upstream:R}, pins {pins:R}"));
            }
        }

        private static void CompareAbsolute(List<string> differences, string what, double upstream, double pins, double absolute) {
            var equal = absolute == 0 || double.IsNaN(upstream) || double.IsNaN(pins)
                ? upstream.Equals(pins)
                : Math.Abs(pins - upstream) <= absolute;

            if (!equal) {
                differences.Add(FormattableString.Invariant($"{what}: upstream {upstream:R}, pins {pins:R}"));
            }
        }

        private static double Distance(Accord.Point a, Accord.Point b) {
            var dx = (double)a.X - b.X;
            var dy = (double)a.Y - b.Y;

            return Math.Sqrt((dx * dx) + (dy * dy));
        }
    }
}
