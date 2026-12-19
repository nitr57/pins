#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using Moq;
using NINA.Core.Interfaces;
using NINA.Image.ImageAnalysis;
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Profile.Interfaces;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// Profile values the image pipeline reads. The defaults switch every optional behaviour off.
    /// </summary>
    internal sealed record PipelineProfile {
        public bool Create32BitData { get; init; }

        public double InnerCropRatio { get; init; } = 1d;

        public double OuterCropRatio { get; init; } = 1d;

        public int BrightestStars { get; init; }

        public bool AnnotateUnlimitedStars { get; init; }
    }

    /// <summary>
    /// The real factories with the built-in star detection and annotation, as the application composes them.
    /// </summary>
    /// <remarks>
    /// Create one per pipeline scope: nothing here may be shared between the upstream and the pins run.
    /// </remarks>
    internal sealed class PipelineTestEnvironment {

        public PipelineTestEnvironment(PipelineProfile? profile = null, IStarDetection? starDetection = null, IStarAnnotator? starAnnotator = null) {
            profile ??= new PipelineProfile();

            var profileService = new Mock<IProfileService>();
            profileService.SetupGet(p => p.ActiveProfile.CameraSettings.ASCOMCreate32BitData).Returns(profile.Create32BitData);
            profileService.SetupGet(p => p.ActiveProfile.CameraSettings.BitScaling).Returns(false);
            profileService.SetupGet(p => p.ActiveProfile.FocuserSettings.AutoFocusInnerCropRatio).Returns(profile.InnerCropRatio);
            profileService.SetupGet(p => p.ActiveProfile.FocuserSettings.AutoFocusOuterCropRatio).Returns(profile.OuterCropRatio);
            profileService.SetupGet(p => p.ActiveProfile.FocuserSettings.AutoFocusUseBrightestStars).Returns(profile.BrightestStars);
            profileService.SetupGet(p => p.ActiveProfile.ImageSettings.AnnotateUnlimitedStars).Returns(profile.AnnotateUnlimitedStars);

            StarDetection = starDetection ?? new StarDetection();
            StarAnnotator = starAnnotator ?? new StarAnnotator();

            var starDetectionSelector = new Mock<IPluggableBehaviorSelector<IStarDetection>>();
            starDetectionSelector.Setup(s => s.GetBehavior()).Returns(StarDetection);

            var starAnnotatorSelector = new Mock<IPluggableBehaviorSelector<IStarAnnotator>>();
            starAnnotatorSelector.Setup(s => s.GetBehavior()).Returns(StarAnnotator);

            ProfileService = profileService.Object;
            ImageDataFactory = new ImageDataFactory(ProfileService, starDetectionSelector.Object, starAnnotatorSelector.Object);
            ExposureDataFactory = new ExposureDataFactory(ImageDataFactory, ProfileService, starDetectionSelector.Object, starAnnotatorSelector.Object);
        }

        public IProfileService ProfileService { get; }

        public IStarDetection StarDetection { get; }

        public IStarAnnotator StarAnnotator { get; }

        public IImageDataFactory ImageDataFactory { get; }

        public ExposureDataFactory ExposureDataFactory { get; }

        /// <summary>
        /// Wraps a copy of the pixels, so the caller's array stays a pristine reference.
        /// </summary>
        public IImageData CreateImageData(ushort[] pixels, int width, int height, int bitDepth, bool isBayered, ImageMetaData? metaData = null) {
            return ImageDataFactory.CreateBaseImageData(
                input: (ushort[])pixels.Clone(),
                width: width,
                height: height,
                bitDepth: bitDepth,
                isBayered: isBayered,
                metaData: metaData ?? TestMetaData.Create());
        }
    }
}
