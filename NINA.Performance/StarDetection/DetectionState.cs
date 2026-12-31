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
using NINA.Core.Utility;
using NINA.Image.ImageAnalysis;
using NINA.Image.Interfaces;
using System;

namespace NINA.Performance.StarDetection {

    /// <summary>
    /// What upstream's <c>StarDetection.GetInitialState</c> derives from the image and the parameters.
    /// </summary>
    internal sealed class DetectionState {

        /// <summary>
        /// The pixels the stars are measured on: the raw frame, or the luminance plane of a debayered image.
        /// </summary>
        public ushort[] Pixels { get; private init; }

        /// <summary>
        /// Width and height of <see cref="Pixels"/>, from the image properties.
        /// </summary>
        public int Width { get; private init; }

        public int Height { get; private init; }

        /// <summary>
        /// Width and height of the rendered image the detection runs on.
        /// </summary>
        public int SourceWidth { get; private init; }

        public int SourceHeight { get; private init; }

        public double ResizeFactor { get; private init; }

        public double InverseResizeFactor { get; private init; }

        public int MinStarSize { get; private init; }

        public int MaxStarSize { get; private init; }

        public static DetectionState Create(IRenderedImage renderedImage, StarDetectionParams p) {
            var imageData = renderedImage.RawImageData;
            var imageProperties = imageData.Properties;

            var pixels = imageData.Data.FlatArray;
            //If image was debayered, use debayered array for star HFR and local maximum identification
            if (imageProperties.IsBayered && (renderedImage is IDebayeredImage)) {
                var debayeredImage = (IDebayeredImage)renderedImage;
                var debayeredData = debayeredImage.DebayeredData;
                if (debayeredData != null && debayeredData.Lum != null && debayeredData.Lum.Length > 0) {
                    pixels = debayeredData.Lum;
                }
            }

            var resizeFactor = 1.0;
            if (imageProperties.Width > FastStarDetection.MaxWidth) {
                if (p.Sensitivity == StarSensitivityEnum.Highest) {
                    resizeFactor = Math.Max(2 / 3d, (double)FastStarDetection.MaxWidth / imageProperties.Width);
                } else if (p.Sensitivity == StarSensitivityEnum.High) {
                    var pixelSize = renderedImage.RawImageData.MetaData.Camera.PixelSize;
                    var fl = renderedImage.RawImageData.MetaData.Telescope.FocalLength;
                    var imageScale = Astrometry.AstroUtil.ArcsecPerPixel(pixelSize, fl);

                    if (double.IsNaN(imageScale)) {
                        Logger.Warning("Image scale could not be determined for star detection");
                        resizeFactor = Math.Max(1 / 2d, (double)FastStarDetection.MaxWidth / imageProperties.Width);
                    } else {
                        // Upstream as it is: the last check also catches 1.5 - 2.5"/px and overrides its 1/2
                        resizeFactor = 1.0;
                        if (imageScale < 0.5) {
                            resizeFactor = 1 / 4d;
                        }
                        if (imageScale >= 0.5 && imageScale <= 1.5) {
                            resizeFactor = 1 / 3d;
                        }
                        if (imageScale >= 1.5 && imageScale <= 2.5) {
                            resizeFactor = 1 / 2d;
                        }
                        if (imageScale > 1.5) {
                            resizeFactor = Math.Max(2 / 3d, (double)FastStarDetection.MaxWidth / imageProperties.Width);
                        }
                    }
                } else {
                    resizeFactor = (double)FastStarDetection.MaxWidth / imageProperties.Width;
                }
            }

            var minStarSize = (int)Math.Floor(5 * resizeFactor);
            //Prevent Hotpixels to be detected
            if (minStarSize < 2) {
                minStarSize = 2;
            }

            var state = new DetectionState {
                Pixels = pixels,
                Width = imageProperties.Width,
                Height = imageProperties.Height,
                SourceWidth = renderedImage.Image.PixelWidth,
                SourceHeight = renderedImage.Image.PixelHeight,
                ResizeFactor = resizeFactor,
                InverseResizeFactor = 1.0 / resizeFactor,
                MinStarSize = minStarSize,
                MaxStarSize = (int)Math.Ceiling(150 * resizeFactor)
            };

            Logger.Trace($"Star Detection initialized using resizeFactor: {state.ResizeFactor}, minimum star size: {state.MinStarSize}");

            return state;
        }
    }
}
