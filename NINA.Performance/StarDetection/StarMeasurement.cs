#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using Accord.Imaging;
using Accord.Math.Geometry;
using NINA.Image.ImageAnalysis;
using System;
using System.Drawing;
using System.Numerics;
using Point = Accord.Point;

namespace NINA.Performance.StarDetection {

    /// <summary>
    /// Measures one blob as upstream's <c>StarDetection.IdentifyStars</c> loop body and <c>Star.Calculate</c> do,
    /// reusing its buffers from blob to blob. One instance per worker thread.
    /// </summary>
    /// <remarks>
    /// Upstream collects a <c>PixelData</c> record for every pixel around the blob and copies it into arrays
    /// before measuring. Here the pixels are read from the frame where they are needed, in the same order
    /// (x outer, y inner), so every floating-point sum adds the same terms in the same order. The vectorised
    /// sums keep upstream's <see cref="Vector{T}"/> code, because the lane count decides their rounding.
    /// </remarks>
    internal sealed class StarMeasurement {

        // Constants of upstream's Star class
        private const double MeasurementRadiusScale = 1.5d;
        private const double RadialProfileBinWidth = 0.5d;
        private const int CentroidMaxIterations = 3;
        private const double CentroidConvergencePixels = 0.01d;

        private readonly DetectionState state;
        private readonly SimpleShapeChecker checker = new SimpleShapeChecker();

        // Local background and the brightness inside the star circle
        private double[] background = [];
        private double[] deviations = [];
        private ushort[] inner = [];

        // Pixels passing the centroid window; reused for the eccentricity moments afterwards
        private double[] scratch0 = [];
        private double[] scratch1 = [];
        private double[] scratch2 = [];
        private double[] scratch3 = [];

        // Radial samples (upstream's RadialSample records)
        private double[] sampleDistance = [];
        private double[] sampleRawFlux = [];
        private double[] samplePositiveFlux = [];
        private int[] samplePosX = [];
        private int[] samplePosY = [];
        private SampleOrder[] sampleOrder = [];

        // Radial profile bins of the FWHM
        private double[] binSums = [];
        private double[] binDistanceSums = [];
        private int[] binCounts = [];

        // The pixels of the current blob's large rectangle
        private Rectangle area;
        private int pixelCount;

        public StarMeasurement(DetectionState state) {
            this.state = state;
        }

        /// <summary>
        /// The star found in the blob, or null where upstream skips the blob.
        /// </summary>
        public MeasuredStar Measure(Blob blob, BlobCounter blobCounter, StarDetectionParams p, Size detectionSize) {
            if (blob.Rectangle.Width > state.MaxStarSize
                || blob.Rectangle.Height > state.MaxStarSize
                || blob.Rectangle.Width < state.MinStarSize
                || blob.Rectangle.Height < state.MinStarSize) {
                return null;
            }

            // If camera cannot subSample, but crop ratio is set, use blobs that are either within or without the ROI
            if (p.UseROI && !DetectionUtility.InROI(detectionSize, blob: blob.Rectangle, outerCropRatio: p.OuterCropRatio, innerCropRatio: p.InnerCropRatio)) {
                return null;
            }

            var inverseResizeFactor = state.InverseResizeFactor;
            var points = blobCounter.GetBlobsEdgePoints(blob);
            var rect = new Rectangle((int)Math.Floor(blob.Rectangle.X * inverseResizeFactor), (int)Math.Floor(blob.Rectangle.Y * inverseResizeFactor), (int)Math.Ceiling(blob.Rectangle.Width * inverseResizeFactor), (int)Math.Ceiling(blob.Rectangle.Height * inverseResizeFactor));

            //Build a rectangle that encompasses the blob
            int largeRectXPos = Math.Max(rect.X - rect.Width, 0);
            int largeRectYPos = Math.Max(rect.Y - rect.Height, 0);
            int largeRectWidth = rect.Width * 3;
            if (largeRectXPos + largeRectWidth > state.Width) {
                largeRectWidth = state.Width - largeRectXPos;
            }

            int largeRectHeight = rect.Height * 3;
            if (largeRectYPos + largeRectHeight > state.Height) {
                largeRectHeight = state.Height - largeRectYPos;
            }

            var largeRect = new Rectangle(largeRectXPos, largeRectYPos, largeRectWidth, largeRectHeight);

            //Star is circle
            MeasuredStar s;
            if (checker.IsCircle(points, out Point centerPoint, out float radius)) {
                s = new MeasuredStar { Position = new Point(centerPoint.X * (float)inverseResizeFactor, centerPoint.Y * (float)inverseResizeFactor), Radius = radius * inverseResizeFactor, Rectangle = rect };
            } else { //Star is elongated
                var eccentricity = CalculateEccentricity(rect.Width, rect.Height);
                //Discard highly elliptical shapes.
                if (eccentricity > 0.8) {
                    return null;
                }
                s = new MeasuredStar { Position = new Point(centerPoint.X * (float)inverseResizeFactor, centerPoint.Y * (float)inverseResizeFactor), Radius = Math.Max(rect.Width, rect.Height) / 2, Rectangle = rect };
            }

            /* get pixeldata */
            double starPixelSum = 0;
            int starPixelCount = 0;
            int backgroundCount = 0;
            int innerCount = 0;
            int size = Math.Max(0, largeRect.Width) * Math.Max(0, largeRect.Height);
            Ensure(ref background, size);
            Ensure(ref inner, Math.Max(0, rect.Width) * Math.Max(0, rect.Height));

            var pixels = state.Pixels;
            int width = state.Width;
            for (int x = largeRect.X; x < largeRect.X + largeRect.Width; x++) {
                for (int y = largeRect.Y; y < largeRect.Y + largeRect.Height; y++) {
                    var pixelValue = pixels[x + (width * y)];
                    if (x >= s.Rectangle.X && x < s.Rectangle.X + s.Rectangle.Width && y >= s.Rectangle.Y && y < s.Rectangle.Y + s.Rectangle.Height) { //We're in the small rectangle directly surrounding the star
                        if (InsideCircle(x, y, s.Position.X, s.Position.Y, s.Radius)) { // We're in the inner sanctum of the star
                            starPixelSum += pixelValue;
                            starPixelCount++;
                            inner[innerCount++] = pixelValue;
                            s.MaxPixelValue = Math.Max(s.MaxPixelValue, pixelValue);
                        }
                    } else { //We're in the larger surrounding holed rectangle, providing local background
                        background[backgroundCount++] = pixelValue;
                    }
                }
            }

            if (starPixelCount == 0) {
                return null;
            }

            s.MeanBrightness = starPixelSum / starPixelCount;
            if (backgroundCount == 0) {
                return null;
            }

            var backgroundStats = EstimateBackground(backgroundCount);
            double largeRectMean = backgroundStats.Background;
            s.SurroundingMean = largeRectMean;
            double largeRectStdev = backgroundStats.Sigma;
            int minimumNumberOfPixels = (int)Math.Ceiling(Math.Max(state.SourceWidth, state.SourceHeight) / 1000d);

            if (s.MeanBrightness >= largeRectMean + Math.Min(0.1 * largeRectMean, largeRectStdev) && CountAbove(innerCount, largeRectMean + (1.5 * largeRectStdev)) > minimumNumberOfPixels) {
                area = largeRect;
                pixelCount = size;
                Calculate(s);
                //It's a local maximum, and has enough bright pixels, so likely to be a star.
                if (s.Position.X > (s.Rectangle.X + 1) && s.Position.Y > (s.Rectangle.Y + 1) && s.Position.X < (s.Rectangle.X + s.Rectangle.Width - 2) && s.Position.Y < (s.Rectangle.Y + s.Rectangle.Height - 2)) {
                    // Only add star when centroid is not touching the rectangle edges
                    return s;
                }
            }

            return null;
        }

        private int CountAbove(int innerCount, double threshold) {
            var count = 0;
            for (int i = 0; i < innerCount; i++) {
                if (inner[i] > threshold) {
                    count++;
                }
            }

            return count;
        }

        private static bool InsideCircle(double x, double y, double centerX, double centerY, double radius) {
            return Math.Pow(x - centerX, 2) + Math.Pow(y - centerY, 2) <= Math.Pow(radius, 2);
        }

        private static double CalculateEccentricity(double width, double height) {
            var x = Math.Max(width, height);
            var y = Math.Min(width, height);
            double focus = Math.Sqrt(Math.Pow(x, 2) - Math.Pow(y, 2));
            return focus / x;
        }

        /// <summary>
        /// Upstream's <c>Star.Calculate</c> over the pixels of <see cref="area"/>.
        /// </summary>
        private void Calculate(MeasuredStar s) {
            s.HFR = double.NaN;
            s.FWHM = double.NaN;
            s.Eccentricity = double.NaN;
            s.Average = double.NaN;

            if (pixelCount == 0) {
                return;
            }

            var centroidRadius = GetMeasurementRadius(s, s.Position);
            var (Center, TotalFlux) = CalculateCentroid(s, s.Position, centroidRadius);
            if (TotalFlux <= 0) {
                return;
            }

            s.Position = Center;

            var measurementRadius = GetMeasurementRadius(s, s.Position);
            var sampleCount = CollectRadialSamples(s, s.Position, measurementRadius);
            if (sampleCount == 0) {
                return;
            }

            // Enumerable.Sum adds in list order
            var totalFlux = 0d;
            var positiveSampleCount = 0;
            for (int i = 0; i < sampleCount; i++) {
                totalFlux += samplePositiveFlux[i];
            }

            if (totalFlux <= 0) {
                return;
            }

            for (int i = 0; i < sampleCount; i++) {
                if (samplePositiveFlux[i] > 0) {
                    positiveSampleCount++;
                }
            }

            s.Average = positiveSampleCount > 0 ? totalFlux / positiveSampleCount : double.NaN;
            s.HFR = CalculateHalfFluxRadius(sampleCount, totalFlux);
            s.FWHM = CalculateFwhm(s, sampleCount);
            s.Eccentricity = CalculateEccentricity(sampleCount, s.Position);
        }

        private double GetMeasurementRadius(MeasuredStar s, Point center) {
            // The pixels cover the whole rectangle, so its edges are the coordinate extremes upstream searches for
            double minX = area.X;
            double maxX = area.X + area.Width - 1;
            double minY = area.Y;
            double maxY = area.Y + area.Height - 1;

            var availableRadius = Math.Min(
                Math.Min(center.X - minX, maxX - center.X),
                Math.Min(center.Y - minY, maxY - center.Y)) - 0.5d;

            var requestedRadius = Math.Max(s.Radius * MeasurementRadiusScale, 2d);
            return Math.Max(1d, Math.Min(requestedRadius, availableRadius));
        }

        private (Point Center, double TotalFlux) CalculateCentroid(MeasuredStar s, Point center, double radius) {
            var sigma = GetWindowSigma(radius);
            var currentCenter = center;
            var maxIterations = CentroidMaxIterations;
            var lastTotalFlux = 0d;
            var radiusSq = radius * radius;
            var negHalfInvSigmaSq = -0.5d / (sigma * sigma);
            var capacity = WithinSquare(radius);

            var fPosX = Ensure(ref scratch0, capacity);
            var fPosY = Ensure(ref scratch1, capacity);
            var fFlux = Ensure(ref scratch2, capacity);
            var fWeightedFlux = Ensure(ref scratch3, capacity);
            var pixels = state.Pixels;
            var width = state.Width;

            for (var iteration = 0; iteration < maxIterations; iteration++) {
                var filteredCount = 0;
                var cx = (double)currentCenter.X;
                var cy = (double)currentCenter.Y;

                for (int x = area.X; x < area.X + area.Width; x++) {
                    for (int y = area.Y; y < area.Y + area.Height; y++) {
                        double posX = x;
                        double posY = y;
                        var dx = posX - cx;
                        var dy = posY - cy;
                        var distSq = (dx * dx) + (dy * dy);
                        if (distSq > radiusSq) {
                            continue;
                        }

                        var flux = (double)pixels[x + (width * y)] - s.SurroundingMean;
                        if (flux <= 0) {
                            continue;
                        }

                        var window = Math.Exp(distSq * negHalfInvSigmaSq);
                        fPosX[filteredCount] = posX;
                        fPosY[filteredCount] = posY;
                        fFlux[filteredCount] = flux;
                        fWeightedFlux[filteredCount] = flux * window;
                        filteredCount++;
                    }
                }

                if (filteredCount == 0) {
                    return (currentCenter, 0);
                }

                // Vectorized accumulation over the filtered SoA spans
                var fPosXSpan = fPosX.AsSpan(0, filteredCount);
                var fPosYSpan = fPosY.AsSpan(0, filteredCount);
                var fFluxSpan = fFlux.AsSpan(0, filteredCount);
                var fWeightedFluxSpan = fWeightedFlux.AsSpan(0, filteredCount);

                var vectorSize = Vector<double>.Count;
                var vSumWeightedFlux = Vector<double>.Zero;
                var vSumX = Vector<double>.Zero;
                var vSumY = Vector<double>.Zero;
                var vSumFlux = Vector<double>.Zero;
                int vi = 0;

                for (; vi <= filteredCount - vectorSize; vi += vectorSize) {
                    var vWF = new Vector<double>(fWeightedFluxSpan.Slice(vi, vectorSize));
                    vSumWeightedFlux += vWF;
                    vSumX += new Vector<double>(fPosXSpan.Slice(vi, vectorSize)) * vWF;
                    vSumY += new Vector<double>(fPosYSpan.Slice(vi, vectorSize)) * vWF;
                    vSumFlux += new Vector<double>(fFluxSpan.Slice(vi, vectorSize));
                }

                double sumWeightedFlux = Vector.Dot(vSumWeightedFlux, Vector<double>.One);
                double sumX = Vector.Dot(vSumX, Vector<double>.One);
                double sumY = Vector.Dot(vSumY, Vector<double>.One);
                double sumFlux = Vector.Dot(vSumFlux, Vector<double>.One);

                // Scalar tail for remaining elements
                for (; vi < filteredCount; vi++) {
                    sumWeightedFlux += fWeightedFluxSpan[vi];
                    sumX += fPosXSpan[vi] * fWeightedFluxSpan[vi];
                    sumY += fPosYSpan[vi] * fWeightedFluxSpan[vi];
                    sumFlux += fFluxSpan[vi];
                }

                if (sumWeightedFlux <= 0) {
                    return (currentCenter, 0);
                }

                var refinedCenter = new Point((float)(sumX / sumWeightedFlux), (float)(sumY / sumWeightedFlux));
                lastTotalFlux = sumFlux;
                if (refinedCenter.DistanceTo(currentCenter) <= CentroidConvergencePixels) {
                    return (refinedCenter, lastTotalFlux);
                }

                currentCenter = refinedCenter;
            }

            return (currentCenter, lastTotalFlux);
        }

        private static double GetWindowSigma(double radius) {
            return Math.Max(radius / 2d, 1d);
        }

        private int CollectRadialSamples(MeasuredStar s, Point center, double radius) {
            var capacity = WithinSquare(radius);
            Ensure(ref sampleDistance, capacity);
            Ensure(ref sampleRawFlux, capacity);
            Ensure(ref samplePositiveFlux, capacity);
            Ensure(ref samplePosX, capacity);
            Ensure(ref samplePosY, capacity);

            var pixels = state.Pixels;
            var width = state.Width;
            var count = 0;

            for (int x = area.X; x < area.X + area.Width; x++) {
                for (int y = area.Y; y < area.Y + area.Height; y++) {
                    // Upstream computes this distance in Vector<double> lanes and its tail in scalars; both
                    // round each element alike
                    double posX = x;
                    double posY = y;
                    var dx = posX - center.X;
                    var dy = posY - center.Y;
                    var distance = Math.Sqrt((dx * dx) + (dy * dy));
                    if (distance > radius) {
                        continue;
                    }

                    var flux = (double)pixels[x + (width * y)] - s.SurroundingMean;
                    sampleDistance[count] = distance;
                    sampleRawFlux[count] = flux;
                    samplePositiveFlux[count] = Math.Max(flux, 0);
                    samplePosX[count] = (int)posX;
                    samplePosY[count] = (int)posY;
                    count++;
                }
            }

            return count;
        }

        private double CalculateHalfFluxRadius(int sampleCount, double totalFlux) {
            // Upstream orders with the stable OrderBy; the index breaks ties the same way
            var order = Ensure(ref sampleOrder, sampleCount).AsSpan(0, sampleCount);
            for (int i = 0; i < sampleCount; i++) {
                order[i] = new SampleOrder(sampleDistance[i], i);
            }

            order.Sort();

            var targetFlux = totalFlux / 2d;
            var cumulativeFlux = 0d;
            var previousFlux = 0d;
            var previousRadius = 0d;

            foreach (var sample in order) {
                var positiveFlux = samplePositiveFlux[sample.Index];
                if (positiveFlux <= 0) {
                    continue;
                }

                cumulativeFlux += positiveFlux;
                if (cumulativeFlux < targetFlux) {
                    previousFlux = cumulativeFlux;
                    previousRadius = sample.Distance;
                    continue;
                }

                if (cumulativeFlux == previousFlux || sample.Distance <= previousRadius) {
                    return sample.Distance;
                }

                var fraction = (targetFlux - previousFlux) / (cumulativeFlux - previousFlux);
                return previousRadius + (fraction * (sample.Distance - previousRadius));
            }

            return MaxDistance(sampleCount);
        }

        private double CalculateFwhm(MeasuredStar s, int sampleCount) {
            var peakFlux = s.MaxPixelValue - s.SurroundingMean;
            if (peakFlux <= 0) {
                return double.NaN;
            }

            var halfMaximum = peakFlux / 2d;
            var maxDistance = MaxDistance(sampleCount);
            var binCount = (int)Math.Ceiling(maxDistance / RadialProfileBinWidth) + 1;
            var sums = Ensure(ref binSums, binCount);
            var distanceSums = Ensure(ref binDistanceSums, binCount);
            var counts = Ensure(ref binCounts, binCount);
            Array.Clear(sums, 0, binCount);
            Array.Clear(distanceSums, 0, binCount);
            Array.Clear(counts, 0, binCount);

            for (int i = 0; i < sampleCount; i++) {
                var index = Math.Min((int)Math.Floor(sampleDistance[i] / RadialProfileBinWidth), binCount - 1);
                sums[index] += sampleRawFlux[i];
                distanceSums[index] += sampleDistance[i];
                counts[index]++;
            }

            var previousRadius = 0d;
            var previousValue = peakFlux;

            for (var i = 0; i < binCount; i++) {
                if (counts[i] == 0) {
                    continue;
                }

                var radius = distanceSums[i] / counts[i];
                var value = sums[i] / counts[i];
                if (i > 0 && value > previousValue) {
                    value = previousValue;
                }

                if (value <= halfMaximum) {
                    if (Math.Abs(value - previousValue) < double.Epsilon || radius <= previousRadius) {
                        return 2d * radius;
                    }

                    var fraction = (halfMaximum - previousValue) / (value - previousValue);
                    var halfMaxRadius = previousRadius + (fraction * (radius - previousRadius));
                    return 2d * halfMaxRadius;
                }

                previousRadius = radius;
                previousValue = value;
            }

            return double.NaN;
        }

        private double CalculateEccentricity(int sampleCount, Point center) {
            var count = 0;
            var fluxArr = Ensure(ref scratch0, sampleCount);
            var dxArr = Ensure(ref scratch1, sampleCount);
            var dyArr = Ensure(ref scratch2, sampleCount);

            for (int i = 0; i < sampleCount; i++) {
                if (samplePositiveFlux[i] <= 0) {
                    continue;
                }
                fluxArr[count] = samplePositiveFlux[i];
                // int minus float, as upstream's RadialSample.PosX - center.X
                dxArr[count] = samplePosX[i] - center.X;
                dyArr[count] = samplePosY[i] - center.Y;
                count++;
            }

            if (count == 0) {
                return double.NaN;
            }

            var fluxSpan = fluxArr.AsSpan(0, count);
            var dxSpan = dxArr.AsSpan(0, count);
            var dySpan = dyArr.AsSpan(0, count);

            var vectorSize = Vector<double>.Count;
            var vTotalFlux = Vector<double>.Zero;
            var vMomentXX = Vector<double>.Zero;
            var vMomentYY = Vector<double>.Zero;
            var vMomentXY = Vector<double>.Zero;
            int i2 = 0;

            for (; i2 <= count - vectorSize; i2 += vectorSize) {
                var vFlux = new Vector<double>(fluxSpan.Slice(i2, vectorSize));
                var vDx = new Vector<double>(dxSpan.Slice(i2, vectorSize));
                var vDy = new Vector<double>(dySpan.Slice(i2, vectorSize));
                vTotalFlux += vFlux;
                vMomentXX += vFlux * vDx * vDx;
                vMomentYY += vFlux * vDy * vDy;
                vMomentXY += vFlux * vDx * vDy;
            }

            double totalFlux = Vector.Dot(vTotalFlux, Vector<double>.One);
            double momentXX = Vector.Dot(vMomentXX, Vector<double>.One);
            double momentYY = Vector.Dot(vMomentYY, Vector<double>.One);
            double momentXY = Vector.Dot(vMomentXY, Vector<double>.One);

            // Scalar tail for remaining elements that do not fill a full vector
            for (; i2 < count; i2++) {
                var f = fluxSpan[i2];
                var ddx = dxSpan[i2];
                var ddy = dySpan[i2];
                totalFlux += f;
                momentXX += f * ddx * ddx;
                momentYY += f * ddy * ddy;
                momentXY += f * ddx * ddy;
            }

            if (totalFlux <= 0) {
                return double.NaN;
            }

            momentXX /= totalFlux;
            momentYY /= totalFlux;
            momentXY /= totalFlux;

            var trace = momentXX + momentYY;
            var determinantTerm = ((momentXX - momentYY) * (momentXX - momentYY)) + (4d * momentXY * momentXY);
            var root = Math.Sqrt(Math.Max(0d, determinantTerm));
            var major = (trace + root) / 2d;
            var minor = (trace - root) / 2d;

            if (major <= 0) {
                return double.NaN;
            }

            minor = Math.Max(0d, minor);
            return Math.Sqrt(Math.Max(0d, 1d - (minor / major)));
        }

        private double MaxDistance(int sampleCount) {
            var max = sampleDistance[0];
            for (int i = 1; i < sampleCount; i++) {
                if (sampleDistance[i] > max) {
                    max = sampleDistance[i];
                }
            }

            return max;
        }

        /// <summary>
        /// Upstream's sigma-clipped median of the local background, over the first <paramref name="count"/>
        /// values of <see cref="background"/>, which it sorts and clips in place.
        /// </summary>
        private (double Background, double Sigma) EstimateBackground(int count) {
            const int maxIterations = 3;
            const double sigmaThreshold = 3d;

            if (count == 0) {
                return (0d, 0d);
            }

            Ensure(ref deviations, count);

            for (var iteration = 0; iteration < maxIterations && count > 1; iteration++) {
                var valuesSpan = background.AsSpan(0, count);
                valuesSpan.Sort();
                var median = MedianFromSorted(valuesSpan);
                var deviationsSpan = deviations.AsSpan(0, count);
                var vMedian = new Vector<double>(median);
                var vectorSize = Vector<double>.Count;
                int devIdx = 0;

                // Vectorized computation of MAD
                for (; devIdx <= valuesSpan.Length - vectorSize; devIdx += vectorSize) {
                    var v = new Vector<double>(valuesSpan.Slice(devIdx, vectorSize));
                    Vector.Abs(v - vMedian).CopyTo(deviationsSpan.Slice(devIdx, vectorSize));
                }

                // Handle any remaining elements that don't fit into a vector
                for (; devIdx < valuesSpan.Length; devIdx++) {
                    deviationsSpan[devIdx] = Math.Abs(valuesSpan[devIdx] - median);
                }

                deviationsSpan.Sort();
                var mad = MedianFromSorted(deviationsSpan);
                var sigma = mad > 0 ? 1.4826d * mad : StandardDeviation(valuesSpan, median);
                if (sigma <= 0) {
                    return (median, 0d);
                }

                // The kept values stay in order, so clipping in place leaves the list upstream builds
                var clipped = 0;
                for (var index = 0; index < count; index++) {
                    var value = valuesSpan[index];
                    if (Math.Abs(value - median) <= sigmaThreshold * sigma) {
                        valuesSpan[clipped++] = value;
                    }
                }
                if (clipped == count || clipped == 0) {
                    return (median, sigma);
                }

                count = clipped;
            }

            var finalValues = background.AsSpan(0, count);
            finalValues.Sort();
            var finalMedian = MedianFromSorted(finalValues);
            return (finalMedian, StandardDeviation(finalValues, finalMedian));
        }

        private static double MedianFromSorted(ReadOnlySpan<double> values) {
            if (values.Length == 0) {
                return 0d;
            }

            var middle = values.Length / 2;
            if (values.Length % 2 == 0) {
                return (values[middle - 1] + values[middle]) / 2d;
            }

            return values[middle];
        }

        private static double StandardDeviation(ReadOnlySpan<double> span, double mean) {
            if (span.Length == 0) {
                return 0d;
            }

            var vMean = new Vector<double>(mean);
            var vSumSquares = Vector<double>.Zero;
            var vectorSize = Vector<double>.Count;
            int i = 0;

            for (; i <= span.Length - vectorSize; i += vectorSize) {
                var v = new Vector<double>(span.Slice(i, vectorSize));
                var delta = v - vMean;
                vSumSquares += delta * delta;
            }

            double sumSquares = Vector.Dot(vSumSquares, Vector<double>.One);

            for (; i < span.Length; i++) {
                var delta = span[i] - mean;
                sumSquares += delta * delta;
            }

            return Math.Sqrt(sumSquares / span.Length);
        }

        /// <summary>
        /// A bound on the pixels of <see cref="area"/> within <paramref name="radius"/> of any centre: their x and
        /// y each lie in an interval of length 2 * radius, plus a margin for the rounding of the distance test.
        /// </summary>
        private int WithinSquare(double radius) {
            var side = Math.Floor(2 * radius) + 3;
            return (int)Math.Min(pixelCount, side * side);
        }

        private static T[] Ensure<T>(ref T[] buffer, int length) {
            if (buffer.Length < length) {
                buffer = new T[Math.Max(length, buffer.Length * 2)];
            }

            return buffer;
        }

        private readonly record struct SampleOrder(double Distance, int Index) : IComparable<SampleOrder> {
            public int CompareTo(SampleOrder other) {
                var byDistance = Distance.CompareTo(other.Distance);
                return byDistance != 0 ? byDistance : Index.CompareTo(other.Index);
            }
        }
    }
}
