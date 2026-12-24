#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// Upstream bugs that the pins pipeline fixes on purpose.
    /// </summary>
    /// <remarks>
    /// A test that hits one of these asserts the corrected pins result and that the upstream path still
    /// shows the bug. When upstream fixes it, that assertion fails: then drop the pins fix and the deviation.
    /// </remarks>
    internal static class KnownUpstreamBugs {

        /// <summary>
        /// ImageStatistics.cs:98 stops the median search at 65534, so a median of 65535 is reported as 0.
        /// </summary>
        public const string MedianNever65535 = "upstream median search skips 65535 (ImageStatistics.cs:98)";

        /// <summary>
        /// DebayeredImage.cs:71 falls back to a linked stretch only when no planes were saved at all; with only
        /// the luminance plane saved, the unlinked stretch measures empty colour planes and returns a white image.
        /// </summary>
        public const string UnlinkedStretchOfLuminanceOnly = "upstream unlinked stretch of a luminance-only image is white (DebayeredImage.cs:71)";

        /// <summary>
        /// ExposureData.cs:178 and :197 cast int and uint camera values to ushort unchecked, so -5 becomes 65531 and
        /// 70000 becomes 4464. pins clamps them to 0 to 65535 and logs how many values it clamped.
        /// </summary>
        public const string CameraValuesWrap = "upstream wraps int and uint camera values outside 0 to 65535 (ExposureData.cs:178 and :197)";
    }
}
