#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using Accord.Imaging;
using NINA.Image.ImageAnalysis;
using OpenCvSharp;
using System.Drawing;
using System.Windows;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using MediaPixelFormat = System.Windows.Media.PixelFormat;

namespace NINA.Test.SystemWindowsCompat {

    /// <summary>
    /// The System.Windows.Compat imaging code as it was before its copies and fills ran on several threads
    /// (cca1d7a), kept verbatim apart from taking the Mat as a parameter. The characterization tests compare the
    /// current code with it byte for byte. Do not "fix" anything here: it is the reference.
    /// </summary>
    internal static unsafe class LegacyCompatImaging {

        /// <summary>
        /// The pixel buffer of <c>new Bitmap(width, height, format)</c>: allocated, then zeroed on one thread.
        /// </summary>
        public static Mat ZeroedMat(int width, int height, MatType type) {
            var mat = new Mat(height, width, type);
            mat.SetTo(OpenCvSharp.Scalar.All(0));

            return mat;
        }

        /// <summary>
        /// <c>BitmapSource.CopyPixels(Int32Rect, IntPtr, int, int)</c> on the bitmap's Mat.
        /// </summary>
        public static void CopyPixels(Mat _mat, Int32Rect sourceRect, IntPtr buffer, int bufferSize, int stride) {
            // Copy Mat data to a buffer pointer
            if (_mat.Empty()) return;

            // If sourceRect is empty, copy the entire image
            int srcX = sourceRect.IsEmpty ? 0 : sourceRect.X;
            int srcY = sourceRect.IsEmpty ? 0 : sourceRect.Y;
            int width = sourceRect.IsEmpty ? _mat.Width : sourceRect.Width;
            int height = sourceRect.IsEmpty ? _mat.Height : sourceRect.Height;

            // Ensure we don't exceed bounds
            width = Math.Min(width, _mat.Width - srcX);
            height = Math.Min(height, _mat.Height - srcY);

            // Copy the data
            if (sourceRect.IsEmpty && stride == _mat.Step()) {
                // Fast path: copy entire image in one go
                int dataSize = (int)(_mat.Step() * _mat.Height);

                unsafe {
                    Buffer.MemoryCopy(_mat.Data.ToPointer(), buffer.ToPointer(), bufferSize, Math.Min(dataSize, bufferSize));
                }
            } else {
                // Copy row by row
                int rowBytes = Math.Min(width * _mat.ElemSize(), stride);

                for (int y = 0; y < height; y++) {
                    IntPtr srcPtr = _mat.Data + ((srcY + y) * (int)_mat.Step()) + (srcX * _mat.ElemSize());
                    IntPtr dstPtr = buffer + (y * stride);

                    unsafe {
                        Buffer.MemoryCopy(srcPtr.ToPointer(), dstPtr.ToPointer(), bufferSize - (y * stride), rowBytes);
                    }
                }
            }
        }

        /// <summary>
        /// The Mat <c>BitmapSource.Create(..., IntPtr buffer, int bufferSize, int stride)</c> wraps. Bytes the copy
        /// does not reach stay uninitialized, see <see cref="CreateFromBufferWrittenBytes"/>.
        /// </summary>
        public static Mat CreateFromBuffer(int pixelWidth, int pixelHeight, MediaPixelFormat pixelFormat, IntPtr buffer, int bufferSize, int stride) {
            // Determine the OpenCV Mat type from the pixel format
            MatType matType = pixelFormat;

            // Create a Mat that owns its data, not just a view
            // Mat.FromPixelData creates a view that references the buffer, which may become invalid
            Mat mat = new Mat(pixelHeight, pixelWidth, matType);

            // Always copy row by row to properly handle stride mismatches and buffer bounds.
            // When a bitmap is locked with one format but converted to another, stride calculations
            // can mismatch, causing buffer overruns. This approach is safe against all variants.
            int rowBytes = (int)System.Math.Min((long)stride, mat.Step());
            int maxRowsToCopy = bufferSize / (stride > 0 ? stride : 1);
            int rowsToCopy = System.Math.Min(pixelHeight, maxRowsToCopy);

            for (int y = 0; y < rowsToCopy; y++) {
                IntPtr srcPtr = buffer + (y * stride);
                IntPtr dstPtr = mat.Data + (y * (int)mat.Step());

                unsafe {
                    System.Buffer.MemoryCopy(srcPtr.ToPointer(), dstPtr.ToPointer(), mat.Step(), rowBytes);
                }
            }

            return mat;
        }

        /// <summary>
        /// Which bytes of the Mat <see cref="CreateFromBuffer"/> writes: the first <c>min(stride, step)</c> bytes of
        /// each of the first <c>min(height, bufferSize / stride)</c> rows, for a positive stride.
        /// </summary>
        public static bool[] CreateFromBufferWrittenBytes(int pixelHeight, long step, int bufferSize, int stride) {
            var written = new bool[step * pixelHeight];

            if (stride <= 0) {
                return written;
            }

            long rowBytes = Math.Min(stride, step);
            int rowsToCopy = Math.Min(pixelHeight, bufferSize / stride);

            for (int y = 0; y < rowsToCopy; y++) {
                for (long i = 0; i < rowBytes; i++) {
                    written[(y * step) + i] = true;
                }
            }

            return written;
        }

        /// <summary>
        /// <c>BitmapSource.CopyArrayToMat</c>, behind <c>BitmapSource.Create(..., Array pixels, int stride)</c>.
        /// </summary>
        public static void CopyArrayToMat(Array pixels, int stride, Mat mat) {
            long rowBytes = (long)mat.Cols * mat.ElemSize();
            long pitch = stride == 0 ? rowBytes : stride;

            if (pitch < rowBytes) {
                throw new ArgumentOutOfRangeException(nameof(stride), $"Stride {stride} is smaller than a row of {rowBytes} bytes");
            }

            // Buffer.ByteLength is the managed size and rejects arrays of non-primitive types
            long available = Buffer.ByteLength(pixels);
            long needed = mat.Rows == 0 ? 0 : pitch * (mat.Rows - 1) + rowBytes;

            if (available < needed) {
                throw new ArgumentException($"Pixel array too small. Need {needed} bytes, got {available}", nameof(pixels));
            }

            fixed (byte* source = &System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(pixels)) {
                byte* destination = (byte*)mat.Data;
                long destinationStep = mat.Step();

                if (pitch == rowBytes && destinationStep == rowBytes) {
                    Buffer.MemoryCopy(source, destination, destinationStep * mat.Rows, needed);
                } else {
                    for (int y = 0; y < mat.Rows; y++) {
                        Buffer.MemoryCopy(source + y * pitch, destination + y * destinationStep, destinationStep, rowBytes);
                    }
                }
            }
        }
    }

    /// <summary>
    /// <c>ColorRemapping.ApplyInPlace</c> as it was: one <c>ProcessFilter</c> call over the whole image on the
    /// calling thread. A subclass, because <c>ProcessFilter</c> is protected.
    /// </summary>
    internal sealed class LegacyColorRemapping : ColorRemappingGeneral {

        public LegacyColorRemapping(ushort[] grayMap) : base(grayMap) {
        }

        public LegacyColorRemapping(ushort[] redMap, ushort[] greenMap, ushort[] blueMap) : base(redMap, greenMap, blueMap) {
        }

        public void LegacyApplyInPlace(Bitmap image) {
            var bitmapData = image.LockBits(
                new Rectangle(0, 0, image.Width, image.Height),
                System.Drawing.Imaging.ImageLockMode.ReadWrite,
                image.PixelFormat);

            try {
                // Create unmanaged image wrapper
                var unmanagedImage = new UnmanagedImage(bitmapData);

                // Process the filter
                ProcessFilter(unmanagedImage, new Rectangle(0, 0, image.Width, image.Height));
            } finally {
                image.UnlockBits(bitmapData);
            }
        }
    }

    /// <summary>
    /// <c>BayerFilter.Apply</c> as it was, with the destination zeroed by <see cref="LegacyCompatImaging.ZeroedMat"/>
    /// instead of the current <c>Bitmap</c> constructor. A subclass, because <c>ProcessFilter</c> is protected.
    /// </summary>
    internal sealed class LegacyBayerFilter : BayerFilter16bpp {

        public Bitmap LegacyApply(Bitmap source) {
            // Get the target pixel format
            var sourceFormat = source.PixelFormat;
            var destFormat = FormatTranslations.ContainsKey(sourceFormat)
                ? FormatTranslations[sourceFormat]
                : sourceFormat;

            // Create destination bitmap
            var destination = new Bitmap(LegacyCompatImaging.ZeroedMat(source.Width, source.Height, DrawingBitmapFormats.MatTypeOf(destFormat)));

            // Lock both bitmaps
            var sourceData = source.LockBits(
                new Rectangle(0, 0, source.Width, source.Height),
                System.Drawing.Imaging.ImageLockMode.ReadOnly,
                sourceFormat);

            var destData = destination.LockBits(
                new Rectangle(0, 0, destination.Width, destination.Height),
                System.Drawing.Imaging.ImageLockMode.WriteOnly,
                destFormat);

            try {
                var unmanagedSource = new UnmanagedImage(sourceData);
                var unmanagedDest = new UnmanagedImage(destData);

                ProcessFilter(unmanagedSource, unmanagedDest);
            } finally {
                source.UnlockBits(sourceData);
                destination.UnlockBits(destData);
            }

            return destination;
        }
    }

    /// <summary>
    /// The Mat layout of each GDI+ format the compat <c>Bitmap(int, int, PixelFormat)</c> accepts.
    /// </summary>
    internal static class DrawingBitmapFormats {

        public static readonly DrawingPixelFormat[] Supported = {
            DrawingPixelFormat.Format8bppIndexed,
            DrawingPixelFormat.Format16bppGrayScale,
            DrawingPixelFormat.Format24bppRgb,
            DrawingPixelFormat.Format32bppArgb,
            DrawingPixelFormat.Format32bppPArgb,
            DrawingPixelFormat.Format32bppRgb,
            DrawingPixelFormat.Format48bppRgb,
            DrawingPixelFormat.Format16bppRgb565
        };

        public static MatType MatTypeOf(DrawingPixelFormat format) {
            return format switch {
                DrawingPixelFormat.Format8bppIndexed => MatType.CV_8UC1,
                DrawingPixelFormat.Format16bppGrayScale => MatType.CV_16UC1,
                DrawingPixelFormat.Format24bppRgb => MatType.CV_8UC3,
                DrawingPixelFormat.Format32bppArgb or DrawingPixelFormat.Format32bppPArgb or DrawingPixelFormat.Format32bppRgb => MatType.CV_8UC4,
                DrawingPixelFormat.Format48bppRgb => MatType.CV_16UC3,
                DrawingPixelFormat.Format16bppRgb565 => MatType.CV_16UC1,
                _ => throw new ArgumentOutOfRangeException(nameof(format))
            };
        }

        public static int BytesPerPixel(DrawingPixelFormat format) {
            using var probe = new Mat(1, 1, MatTypeOf(format));

            return (int)probe.ElemSize();
        }
    }
}
