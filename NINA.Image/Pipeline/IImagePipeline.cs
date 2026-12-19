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
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Profile.Interfaces;
using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace NINA.Image.Pipeline {

    /// <summary>
    /// The pins image pipeline as seen from its call sites in NINA.Image and NINA.Equipment.
    /// </summary>
    /// <remarks>
    /// The implementation lives in NINA.Performance, which references this assembly, and is
    /// registered with <see cref="ImagePipeline.Register"/> at startup.
    /// </remarks>
    public interface IImagePipeline {

        /// <summary>
        /// Computes the statistics of the raw pixels as <see cref="ImageData.ImageStatistics.Create(IImageData)"/> does,
        /// except for the upstream bugs it fixes (NINA.Test/Image/Pipeline/KnownUpstreamBugs.cs).
        /// </summary>
        IImageStatistics CreateStatistics(IImageData imageData);

        /// <summary>
        /// Renders the raw pixels as a frozen Gray16 bitmap.
        /// </summary>
        BitmapSource RenderBitmapSource(IImageData imageData);

        /// <summary>
        /// Renders the raw pixels into an image whose later processing steps stay in this pipeline.
        /// </summary>
        IRenderedImage RenderImage(IImageData imageData, IProfileService profileService, IStarDetection starDetection, IStarAnnotator starAnnotator);

        /// <summary>
        /// Writes 16-bit pixels as FITS data, byte-identical to <see cref="FileFormat.FITS.FITSData.Write"/>.
        /// </summary>
        void WriteFitsData(ushort[] data, Stream stream);

        /// <summary>
        /// Converts a camera image array in [x, y] order into exposure data with the same pixels as
        /// <see cref="IExposureDataFactory.CreateFlipped2DExposureData"/>, except that <c>int</c> and <c>uint</c>
        /// values outside 0 to 65535 are clamped instead of wrapped.
        /// </summary>
        /// <returns>
        /// Exposure data from <see cref="IExposureDataFactory.CreateImageArrayExposureData"/>, or <see langword="null"/>
        /// for arrays that only the upstream path handles.
        /// </returns>
        IExposureData CreateFlipped2DExposureData(IExposureDataFactory factory, Array flipped2DArray, int bitDepth, bool isBayered, ImageMetaData metaData);
    }
}
