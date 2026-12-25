#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Model;
using NINA.Image.ImageAnalysis;
using NINA.Image.Interfaces;
using NINA.Image.Pipeline;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using UpstreamStarDetection = NINA.Image.ImageAnalysis.StarDetection;

namespace NINA.Performance.StarDetection {

    /// <summary>
    /// The built-in NINA star detection, which runs the pins implementation while the pins pipeline is selected.
    /// </summary>
    /// <remarks>
    /// It derives from the upstream detector so that it can be registered as the default pluggable behaviour,
    /// and re-implements <see cref="IStarDetection"/> because the upstream members are not virtual. The choice
    /// is made per call through <see cref="ImagePipeline.Optimized"/>. Inputs that the pins implementation
    /// does not cover go to the upstream detector.
    /// </remarks>
    internal sealed class PinsStarDetection : UpstreamStarDetection, IStarDetection {

        public static PinsStarDetection Shared { get; } = new();

        // The profile stores the selected behaviour by its ContentId, so this must stay the upstream one
        public new string ContentId => typeof(UpstreamStarDetection).FullName;

        public new async Task<StarDetectionResult> Detect(IRenderedImage image, PixelFormat pf, StarDetectionParams p, IProgress<ApplicationStatus> progress, CancellationToken token) {
            bool supported;
            try {
                supported = ImagePipeline.Optimized && FastStarDetection.Supports(image, pf);
            } catch (Exception) {
                // An unusable image, such as a disposed one, fails in the upstream code with its own exception and progress reports
                supported = false;
            }

            if (!supported) {
                return await base.Detect(image, pf, p, progress, token);
            }

            // Synchronous like upstream, whose async method never awaits
            var result = FastStarDetection.Detect(image, pf, p, progress, token);

            PipelineTrace.Ran(PipelineStage.StarDetection);

            return result;
        }

        /// <summary>
        /// The detector a pins rendered image uses: the pins detection in place of the upstream one, any other
        /// detector (for example a plugin's) unchanged.
        /// </summary>
        public static IStarDetection For(IStarDetection injected) {
            return injected?.GetType() == typeof(UpstreamStarDetection) ? Shared : injected;
        }
    }
}
