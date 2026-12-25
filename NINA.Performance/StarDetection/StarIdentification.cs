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
using NINA.Core.Enum;
using NINA.Core.Utility;
using NINA.Image.ImageAnalysis;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace NINA.Performance.StarDetection {

    /// <summary>
    /// Upstream's <c>StarDetection.IdentifyStars</c> with the blobs measured in parallel.
    /// </summary>
    /// <remarks>
    /// Each blob is measured on its own (see <see cref="StarMeasurement"/>). Everything that depends on the
    /// order of the blobs runs afterwards in blob order, as upstream does: the cancellation check, the first
    /// exception, the radius sums and the star list.
    /// </remarks>
    internal static class StarIdentification {

        public static List<DetectedStar> IdentifyStars(StarDetectionParams p, DetectionState state, BlobCounter blobCounter, Size detectionSize, StarDetectionResult result, CancellationToken token, out int detectedStars) {
            using (MyStopWatch.Measure()) {
                detectedStars = 0;
                Blob[] blobs = blobCounter.GetObjectsInformation();
                var stars = new MeasuredStar[blobs.Length];
                var errors = new ExceptionDispatchInfo[blobs.Length];

                Parallel.For(
                    0,
                    blobs.Length,
                    PixelLoops.Options,
                    () => new StarMeasurement(state),
                    (i, _, measurement) => {
                        if (token.IsCancellationRequested) {
                            return measurement;
                        }

                        try {
                            stars[i] = measurement.Measure(blobs[i], blobCounter, p, detectionSize);
                        } catch (Exception e) {
                            errors[i] = ExceptionDispatchInfo.Capture(e);
                        }

                        return measurement;
                    },
                    _ => { });

                List<MeasuredStar> starList = new List<MeasuredStar>();
                double sumRadius = 0;
                double sumSquares = 0;
                for (int i = 0; i < blobs.Length; i++) {
                    token.ThrowIfCancellationRequested();
                    errors[i]?.Throw();

                    var s = stars[i];
                    if (s != null) {
                        sumRadius += s.Radius;
                        sumSquares += s.Radius * s.Radius;
                        starList.Add(s);
                    }
                }

                // No stars could be found. Return.
                if (starList.Count == 0) {
                    return new List<DetectedStar>();
                }

                //Now that we have a properly filtered star list, let's compute stats and further filter out from the mean
                if (starList.Count > 0) {
                    double avg = sumRadius / starList.Count;
                    double stdev = Math.Sqrt((sumSquares - (starList.Count * avg * avg)) / starList.Count);
                    if (p.Sensitivity != StarSensitivityEnum.Highest) {
                        starList = starList.Where(s => s.Radius <= avg + (1.5 * stdev) && s.Radius >= avg - (1.5 * stdev)).ToList<MeasuredStar>();
                    } else {
                        //More sensitivity means getting fainter and smaller stars, and maybe some noise, skewing the distribution towards low radius. Let's be more permissive towards the large star end.
                        starList = starList.Where(s => s.Radius <= avg + (2 * stdev) && s.Radius >= avg - (1.5 * stdev)).ToList<MeasuredStar>();
                    }
                }

                // Ensure we provide the list of detected stars, even if NumberOfAF stars is used
                detectedStars = starList.Count;

                //We are performing AF with only a limited number of stars
                if (p.NumberOfAFStars > 0) {
                    //First AF exposure, let's find the brightest star positions and store them
                    if (starList.Count != 0 && (p.MatchStarPositions == null || p.MatchStarPositions.Count == 0)) {
                        if (starList.Count <= p.NumberOfAFStars) {
                            result.BrightestStarPositions = starList.ConvertAll(s => s.Position);
                        } else {
                            starList = starList.OrderByDescending(s => (s.Radius * 0.3) + (s.MeanBrightness * 0.7)).Take(p.NumberOfAFStars).ToList<MeasuredStar>();
                            result.BrightestStarPositions = starList.ConvertAll(i => i.Position);
                        }
                        return starList.Select(s => s.ToDetectedStar()).ToList();
                    } else { //find the closest stars to the brightest stars previously identified
                        List<MeasuredStar> topStars = new List<MeasuredStar>();
                        p.MatchStarPositions.ForEach(pos => topStars.Add(starList.Aggregate((min, next) => min.Position.DistanceTo(pos) < next.Position.DistanceTo(pos) ? min : next)));
                        return topStars.Select(s => s.ToDetectedStar()).ToList();
                    }
                }
                return starList.Select(s => s.ToDetectedStar()).ToList();
            }
        }
    }
}
