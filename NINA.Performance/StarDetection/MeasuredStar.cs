#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Image.ImageAnalysis;
using System.Drawing;
using Point = Accord.Point;

namespace NINA.Performance.StarDetection {

    /// <summary>
    /// The values of upstream's <c>StarDetection.Star</c>, whose measured properties cannot be set from outside.
    /// </summary>
    internal sealed class MeasuredStar {
        public double Radius;
        public Rectangle Rectangle;
        public double MeanBrightness;
        public double SurroundingMean;
        public double MaxPixelValue;
        public Point Position;
        public double HFR;
        public double FWHM;
        public double Eccentricity;
        public double Average;

        public DetectedStar ToDetectedStar() {
            return new DetectedStar() {
                HFR = HFR,
                FWHM = FWHM,
                Eccentricity = Eccentricity,
                Position = Position,
                AverageBrightness = Average,
                MaxBrightness = MaxPixelValue,
                Background = SurroundingMean,
                BoundingBox = Rectangle
            };
        }
    }
}
