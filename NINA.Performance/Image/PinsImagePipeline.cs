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
using NINA.Image.ImageAnalysis;
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Image.Pipeline;
using NINA.Performance.FileFormat;
using NINA.Performance.StarDetection;
using NINA.Profile.Interfaces;
using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NINA.Performance.Image {

    /// <summary>
    /// Connects the pins image pipeline to the hook in <see cref="NINA.Image.ImageData.BaseImageData"/>.
    /// </summary>
    internal sealed class PinsImagePipeline : IImagePipeline {

        public IImageStatistics CreateStatistics(IImageData imageData) {
            return FastImageStatistics.Create(imageData);
        }

        public BitmapSource RenderBitmapSource(IImageData imageData) {
            var properties = imageData.Properties;

            // Upstream renders an empty frame as an empty bitmap that only the next step rejects; the pinned view would throw here
            if (properties.Width <= 0 || properties.Height <= 0) {
                return ImageUtility.CreateSourceFromArray(imageData.Data, properties, PixelFormats.Gray16);
            }

            return PinnedArrayBitmapSource.Create(imageData.Data.FlatArray, properties.Width, properties.Height);
        }

        public IRenderedImage RenderImage(IImageData imageData, IProfileService profileService, IStarDetection starDetection, IStarAnnotator starAnnotator) {
            return new PinsRenderedImage(RenderBitmapSource(imageData), imageData, profileService, PinsStarDetection.For(starDetection), starAnnotator);
        }

        public void WriteFitsData(ushort[] data, Stream stream) {
            FastFitsData.Write(data, stream);
        }

        public IExposureData CreateFlipped2DExposureData(IExposureDataFactory factory, Array flipped2DArray, int bitDepth, bool isBayered, ImageMetaData metaData) {
            var pixels = FastFlip.TryFlipAndConvert(flipped2DArray, out long clamped);

            if (pixels != null) {
                PipelineTrace.Ran(PipelineStage.Flip);
            }

            if (clamped > 0) {
                Logger.Warning($"Clamped {clamped} of {flipped2DArray.Length} camera values outside 0 to 65535 ({flipped2DArray.GetType().Name})");
            }

            // Upstream never produces 32-bit data here: Flipped2DExposureData reads Create32BitData before it assigns it
            return pixels == null
                ? null
                : factory.CreateImageArrayExposureData(pixels, flipped2DArray.GetLength(0), flipped2DArray.GetLength(1), bitDepth, isBayered, metaData);
        }
    }
}
