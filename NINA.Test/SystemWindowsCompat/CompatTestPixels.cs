#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using OpenCvSharp;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using MediaPixelFormat = System.Windows.Media.PixelFormat;
using MediaPixelFormats = System.Windows.Media.PixelFormats;

namespace NINA.Test.SystemWindowsCompat {

    /// <summary>
    /// Reads, fills and compares the raw pixel bytes of compat bitmaps for the characterization tests.
    /// </summary>
    internal static class CompatTestPixels {

        /// <summary>
        /// Above the size from which the compat layer clears and copies on several threads, so the tests that use
        /// it cover that path. The parallel tests assert it against the threshold itself.
        /// </summary>
        public const int LargeBytes = 2_200_000;

        /// <summary>
        /// Rows of an image 1031 pixels wide with at least <see cref="LargeBytes"/> bytes. 1031 is prime, so rows
        /// and chunks do not line up.
        /// </summary>
        public static int LargeHeight(int bytesPerPixel) {
            return (LargeBytes / (LargeWidth * bytesPerPixel)) + 1;
        }

        public const int LargeWidth = 1031;

        public static byte[] RandomBytes(int length, int seed) {
            var bytes = new byte[length];
            new Random(seed).NextBytes(bytes);

            return bytes;
        }

        public static ushort[] RandomUShorts(int length, int seed) {
            var random = new Random(seed);
            var values = new ushort[length];

            for (int i = 0; i < values.Length; i++) {
                values[i] = (ushort)random.Next(65536);
            }

            return values;
        }

        /// <summary>
        /// Every byte of the bitmap's buffer, rows at the stride LockBits reports.
        /// </summary>
        public static byte[] Bytes(Bitmap bitmap) {
            var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, bitmap.PixelFormat);

            try {
                var bytes = new byte[data.Stride * data.Height];
                Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);

                return bytes;
            } finally {
                bitmap.UnlockBits(data);
            }
        }

        /// <summary>
        /// The pixel bytes of each row of the Mat, packed.
        /// </summary>
        public static byte[] Bytes(Mat mat) {
            int rowBytes = mat.Cols * (int)mat.ElemSize();
            var bytes = new byte[rowBytes * mat.Rows];

            for (int y = 0; y < mat.Rows; y++) {
                Marshal.Copy(mat.Data + (int)(y * mat.Step()), bytes, y * rowBytes, rowBytes);
            }

            return bytes;
        }

        /// <summary>
        /// The pixel bytes of the bitmap source, packed, read without going through its own copy code.
        /// </summary>
        public static byte[] SourceBytes(BitmapSource source) {
            using var lease = source.LeaseMat();

            return Bytes(lease.Mat);
        }

        public static void Fill(Bitmap bitmap, int seed) {
            var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadWrite, bitmap.PixelFormat);

            try {
                var bytes = RandomBytes(data.Stride * data.Height, seed);
                Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
            } finally {
                bitmap.UnlockBits(data);
            }
        }

        public static void Fill(Mat mat, int seed) {
            int rowBytes = mat.Cols * (int)mat.ElemSize();
            var bytes = RandomBytes(rowBytes * mat.Rows, seed);

            for (int y = 0; y < mat.Rows; y++) {
                Marshal.Copy(bytes, y * rowBytes, mat.Data + (int)(y * mat.Step()), rowBytes);
            }
        }

        /// <summary>
        /// Leaves freed native memory of the given size filled with 0xFF, so a following allocation of the same
        /// size is likely to get dirty memory instead of fresh, already zeroed pages. Twice, because glibc serves
        /// the first large allocation with mmap and only reuses heap memory once it has raised its threshold.
        /// </summary>
        public static void PoisonHeap(int rows, int cols, MatType type) {
            for (int i = 0; i < 2; i++) {
                using var mat = new Mat(rows, cols, type);
                mat.SetTo(OpenCvSharp.Scalar.All(255));
            }
        }

        /// <summary>
        /// Whether a fresh, uninitialized Mat of this size now holds nonzero bytes, i.e. whether
        /// <see cref="PoisonHeap"/> worked and a missing zero fill would show.
        /// </summary>
        public static bool FreshMatIsDirty(int rows, int cols, MatType type) {
            using var mat = new Mat(rows, cols, type);

            return Bytes(mat).Any(value => value != 0);
        }

        /// <summary>
        /// The <c>System.Windows.Media</c> pixel format of the given name.
        /// </summary>
        public static MediaPixelFormat MediaFormat(string name) {
            return name switch {
                "Gray8" => MediaPixelFormats.Gray8,
                "Gray16" => MediaPixelFormats.Gray16,
                "Bgr24" => MediaPixelFormats.Bgr24,
                "Bgra32" => MediaPixelFormats.Bgra32,
                "Bgr32" => MediaPixelFormats.Bgr32,
                "Pbgra32" => MediaPixelFormats.Pbgra32,
                "Indexed8" => MediaPixelFormats.Indexed8,
                "Bgr565" => MediaPixelFormats.Bgr565,
                "Rgb48" => MediaPixelFormats.Rgb48,
                _ => throw new ArgumentOutOfRangeException(nameof(name))
            };
        }
    }
}
