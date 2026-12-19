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
using System;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NINA.Performance.Image {

    /// <summary>
    /// A debayered image whose stretch and re-render steps run through the pins pipeline.
    /// </summary>
    internal sealed class PinsDebayeredImage : DebayeredImage {

        private PinsDebayeredImage(
            BitmapSource image,
            IImageData rawImageData,
            LRGBArrays debayeredData,
            bool saveColorChannels,
            bool saveLumChannel,
            SensorType bayerPattern,
            IProfileService profileService,
            IStarDetection starDetection,
            IStarAnnotator starAnnotator)
            : base(image, rawImageData, debayeredData, saveColorChannels, saveLumChannel, bayerPattern, profileService, starDetection, starAnnotator) {
        }

        public static IDebayeredImage Create(
            IRenderedImage imageData,
            IProfileService profileService,
            IStarDetection starDetection,
            IStarAnnotator starAnnotator,
            bool saveColorChannels,
            bool saveLumChannel,
            SensorType bayerPattern) {
            var debayered = FastDebayer.TryDebayer(imageData.Image, saveColorChannels, saveLumChannel, bayerPattern)
                ?? ImageUtility.Debayer(imageData.Image, System.Drawing.Imaging.PixelFormat.Format16bppGrayScale, saveColorChannels, saveLumChannel, bayerPattern);

            return new PinsDebayeredImage(
                image: debayered.ImageSource,
                rawImageData: imageData.RawImageData,
                debayeredData: debayered.Data,
                saveColorChannels: saveColorChannels,
                saveLumChannel: saveLumChannel,
                bayerPattern: bayerPattern,
                profileService: profileService,
                starDetection: starDetection,
                starAnnotator: starAnnotator);
        }

        public override async Task<IRenderedImage> Stretch(double factor, double blackClipping, bool unlinked) {
            if (DebayeredData?.Red is not { Length: > 0 }) {
                // Without saved colour planes only a linked stretch is possible. Upstream checks only for
                // missing data and turns a luminance-only image white (DebayeredImage.cs:71)
                unlinked = false;
            }

            var stretchedImage = unlinked
                ? await StretchUnlinked(factor, blackClipping)
                : await FastStretch.Stretch(this, factor, blackClipping);

            return new PinsDebayeredImage(
                image: stretchedImage,
                rawImageData: RawImageData,
                debayeredData: DebayeredData,
                saveColorChannels: SaveColorChannels,
                saveLumChannel: SaveLumChannel,
                bayerPattern: BayerPattern,
                profileService: profileService,
                starDetection: starDetection,
                starAnnotator: starAnnotator);
        }

        public override IRenderedImage ReRender() {
            var reRenderedImage = new PinsRenderedImage(RawImageData.RenderBitmapSource(), RawImageData, profileService, starDetection, starAnnotator);

            return reRenderedImage.Debayer(saveColorChannels: SaveColorChannels, saveLumChannel: SaveLumChannel, bayerPattern: BayerPattern);
        }

        private Task<BitmapSource> StretchUnlinked(double factor, double blackClipping) {
            return Task.Run(async () => {
                if (OriginalImage.Format != PixelFormats.Rgb48) {
                    throw new NotSupportedException();
                }

                var properties = RawImageData.Properties;
                var red = Task.Run(() => FastImageStatistics.Create(properties, DebayeredData.Red));
                var green = Task.Run(() => FastImageStatistics.Create(properties, DebayeredData.Green));
                var blue = Task.Run(() => FastImageStatistics.Create(properties, DebayeredData.Blue));
                await Task.WhenAll(red, green, blue);

                return FastStretch.StretchUnlinked(red.Result, green.Result, blue.Result, OriginalImage, factor, blackClipping);
            });
        }
    }
}
