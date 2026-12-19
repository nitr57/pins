#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Utility;
using NINA.Image.Pipeline;
using NINA.Performance.Image;
using NINA.Performance.StarDetection;

namespace NINA.Performance {

    /// <summary>
    /// Switches the application to the pins performance optimizations.
    /// </summary>
    public static class PerformanceModule {

        /// <summary>
        /// Registers every pins optimization with its hook in the upstream libraries. Call once at startup.
        /// </summary>
        /// <remarks>
        /// Without this call the application runs the unchanged upstream code paths. The log states which path is
        /// active, because <c>PINS_LEGACY_IMAGE_PIPELINE=1</c> keeps the upstream paths despite the registration.
        /// </remarks>
        public static void Register() {
            ImagePipeline.Register(new PinsImagePipeline());

            Logger.Info(ImagePipeline.Optimized
                ? "Image pipeline: pins (PINS_LEGACY_IMAGE_PIPELINE=1 selects the upstream code after a restart)"
                : "Image pipeline: upstream, because PINS_LEGACY_IMAGE_PIPELINE=1");
        }

        /// <summary>
        /// Creates the built-in star detection for the dependency injection container, in place of
        /// <see cref="NINA.Image.ImageAnalysis.StarDetection"/>.
        /// </summary>
        /// <remarks>
        /// It runs the pins implementation while the pins pipeline is selected and the upstream detection
        /// otherwise, and keeps the upstream ContentId that profiles store.
        /// </remarks>
        public static NINA.Image.ImageAnalysis.StarDetection CreateStarDetection() {
            return new PinsStarDetection();
        }
    }
}
