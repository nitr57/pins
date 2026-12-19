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
using OpenCvSharp;
using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NINA.Performance.Image {

    /// <summary>
    /// The luminance of a Bayer mosaic as N.I.N.A. computes it when debayering, without the colour image.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The luminance is identical to <c>ImageUtility.Debayer(source, Format16bppGrayScale, saveLumChannel: true).Data.Lum</c>:
    /// each channel is the mean of its samples in the 3×3 neighbourhood, rounded down, and the luminance is
    /// <c>(red + green + blue) / 3</c>, rounded down. Upstream builds two full RGB48 images on the way; this class
    /// writes only the luminance, in one parallel pass.
    /// </para>
    /// <para>
    /// Intended for plugins such as Hocus Focus. This class exists only in PI 'N' Stars: look it up at runtime
    /// (for example <c>Type.GetType("NINA.Performance.Image.CfaLuminance, NINA.Performance")</c>) and keep the
    /// upstream path as the fallback. <see cref="NINA.Image.Pipeline.ImagePipeline.Optimized"/> tells whether
    /// the user switched the pins optimizations off.
    /// </para>
    /// </remarks>
    public static class CfaLuminance {

        /// <summary>
        /// Computes the luminance of a 16-bit Bayer mosaic.
        /// </summary>
        /// <param name="mosaic">Row-major mosaic of at least <paramref name="width"/> × <paramref name="height"/> samples. It is not changed.</param>
        /// <returns>A new array of <paramref name="width"/> × <paramref name="height"/> samples.</returns>
        public static unsafe ushort[] Create(ushort[] mosaic, int width, int height, SensorType bayerPattern) {
            Validate(mosaic, width, height);

            var luminance = GC.AllocateUninitializedArray<ushort>(width * height);

            fixed (ushort* source = mosaic)
            fixed (ushort* target = luminance) {
                if (FastDebayer.TryLuminance((nint)source, width * sizeof(ushort), height, width, bayerPattern, (nint)target, width * sizeof(ushort), scale: null)) {
                    return luminance;
                }
            }

            return UpstreamLuminance(mosaic, width, height, bayerPattern);
        }

        /// <summary>
        /// Computes the luminance of a 16-bit Bayer mosaic as a single-channel float image.
        /// </summary>
        /// <param name="mosaic">Row-major mosaic of at least <paramref name="width"/> × <paramref name="height"/> samples. It is not changed.</param>
        /// <param name="scale">Factor applied to every luminance value, for example <c>1.0 / (1 &lt;&lt; bitDepth)</c>.</param>
        /// <returns>
        /// A new CV_32FC1 Mat owned by the caller. Each sample equals <c>(float)luminance * (float)scale</c>, which is
        /// what <c>Mat.ConvertTo(MatType.CV_32F, scale)</c> gives for a CV_16UC1 luminance image.
        /// </returns>
        public static unsafe Mat CreateFloat(ushort[] mosaic, int width, int height, SensorType bayerPattern, double scale) {
            Validate(mosaic, width, height);

            fixed (ushort* source = mosaic) {
                return CreateFloat((nint)source, width * sizeof(ushort), width, height, bayerPattern, scale, mosaic);
            }
        }

        /// <summary>
        /// Computes the luminance of a CV_16UC1 Bayer mosaic as a single-channel float image.
        /// </summary>
        /// <param name="mosaic">The mosaic; any row step is accepted. It is not changed.</param>
        /// <inheritdoc cref="CreateFloat(ushort[], int, int, SensorType, double)" path="/param[@name='scale']"/>
        /// <inheritdoc cref="CreateFloat(ushort[], int, int, SensorType, double)" path="/returns"/>
        public static Mat CreateFloat(Mat mosaic, SensorType bayerPattern, double scale) {
            ArgumentNullException.ThrowIfNull(mosaic);

            if (mosaic.Type() != MatType.CV_16UC1) {
                throw new ArgumentException($"The mosaic must be CV_16UC1, not {mosaic.Type()}", nameof(mosaic));
            }

            if (mosaic.Cols <= 0 || mosaic.Rows <= 0) {
                throw new ArgumentException($"A {mosaic.Cols}x{mosaic.Rows} mosaic has no samples", nameof(mosaic));
            }

            return CreateFloat(mosaic.Data, mosaic.Step(), mosaic.Cols, mosaic.Rows, bayerPattern, scale, upstreamInput: null, mosaic);
        }

        private static Mat CreateFloat(nint source, long sourceStep, int width, int height, SensorType bayerPattern, double scale, ushort[] upstreamInput, Mat sourceMat = null) {
            var result = new Mat(height, width, MatType.CV_32FC1);

            try {
                if (!FastDebayer.TryLuminance(source, sourceStep, height, width, bayerPattern, result.Data, result.Step(), scale)) {
                    var luminance = UpstreamLuminance(upstreamInput ?? ToArray(sourceMat), width, height, bayerPattern);

                    using var luminanceMat = Mat.FromPixelData(height, width, MatType.CV_16UC1, luminance);
                    luminanceMat.ConvertTo(result, MatType.CV_32F, scale);
                }

                // The pass read the caller's Mat through a raw pointer
                GC.KeepAlive(sourceMat);

                return result;
            } catch {
                result.Dispose();
                throw;
            }
        }

        private static void Validate(ushort[] mosaic, int width, int height) {
            ArgumentNullException.ThrowIfNull(mosaic);

            if (width <= 0 || height <= 0 || mosaic.Length < (long)width * height) {
                throw new ArgumentException($"A {width}x{height} mosaic needs {(long)width * height} samples, the array has {mosaic.Length}", nameof(mosaic));
            }
        }

        private static ushort[] ToArray(Mat mosaic) {
            var samples = new ushort[mosaic.Rows * mosaic.Cols];

            for (int y = 0; y < mosaic.Rows; y++) {
                using var row = mosaic.Row(y);
                row.GetArray(out ushort[] values);
                values.CopyTo(samples, y * mosaic.Cols);
            }

            return samples;
        }

        /// <summary>
        /// The upstream path, for patterns and sizes the fused pass leaves to it; it also raises upstream's errors.
        /// </summary>
        private static ushort[] UpstreamLuminance(ushort[] mosaic, int width, int height, SensorType bayerPattern) {
            var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray16, null, mosaic, width * sizeof(ushort));
            source.Freeze();

            return ImageUtility.Debayer(source, System.Drawing.Imaging.PixelFormat.Format16bppGrayScale, saveColorChannels: false, saveLumChannel: true, bayerPattern).Data.Lum;
        }
    }
}
