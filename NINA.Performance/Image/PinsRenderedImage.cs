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
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Profile.Interfaces;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace NINA.Performance.Image {

    /// <summary>
    /// A rendered image whose debayer, stretch and re-render steps run through the pins pipeline.
    /// </summary>
    /// <remarks>
    /// <see cref="BaseImageData.RenderImage"/> returns this type while the pins pipeline is selected
    /// (see <see cref="NINA.Image.Pipeline.ImagePipeline"/>). The upstream orchestration (for example
    /// ImageControlVM.PrepareImage) keeps calling the same <see cref="IRenderedImage"/> methods, and
    /// every image derived from this one stays in the pins pipeline, so no step falls back to
    /// upstream code between two optimized steps.
    /// </remarks>
    internal class PinsRenderedImage : RenderedImage, IRenderedImage {

        public PinsRenderedImage(BitmapSource image, IImageData rawImageData, IProfileService profileService, IStarDetection starDetection, IStarAnnotator starAnnotator)
            : base(image, rawImageData, profileService, starDetection, starAnnotator) {
        }

        // Debayer is not virtual upstream; re-implementing IRenderedImage routes interface calls here
        public new IDebayeredImage Debayer(bool saveColorChannels = false, bool saveLumChannel = false, SensorType bayerPattern = SensorType.RGGB) {
            return PinsDebayeredImage.Create(
                this,
                profileService,
                starDetection,
                starAnnotator,
                saveColorChannels: saveColorChannels,
                saveLumChannel: saveLumChannel,
                bayerPattern: bayerPattern);
        }

        public override IRenderedImage ReRender() {
            return new PinsRenderedImage(RawImageData.RenderBitmapSource(), RawImageData, profileService, starDetection, starAnnotator);
        }

        public override async Task<IRenderedImage> Stretch(double factor, double blackClipping, bool unlinked) {
            var stretchedImage = await FastStretch.Stretch(this, factor, blackClipping);

            return new PinsRenderedImage(stretchedImage, RawImageData, profileService, starDetection, starAnnotator);
        }
    }
}
