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
using System;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace NINA.Performance.Image {

    /// <summary>
    /// A Gray16 bitmap that shows the raw pixel array itself instead of a copy of it.
    /// </summary>
    /// <remarks>
    /// Upstream renders every frame by copying the whole pixel array into a new image. This view
    /// pins the array for as long as the bitmap lives and keeps the array alive. Nothing writes to
    /// a rendered image in place: filters work on copies, and the compat layer never shares the
    /// buffer of a Mat it did not allocate (see BitmapSource.TryShareMat).
    /// </remarks>
    internal sealed class PinnedArrayBitmapSource : BitmapSource {
        // A pinned handle also keeps the array alive
        private GCHandle pin;

        private PinnedArrayBitmapSource(Mat view, GCHandle pin) : base(view) {
            this.pin = pin;
        }

        /// <summary>
        /// Creates a frozen Gray16 view of the first <paramref name="width"/> × <paramref name="height"/> values.
        /// </summary>
        public static BitmapSource Create(ushort[] pixels, int width, int height) {
            ArgumentNullException.ThrowIfNull(pixels);

            if (width <= 0 || height <= 0 || pixels.Length < (long)width * height) {
                throw new ArgumentException($"A {width}x{height} image needs {(long)width * height} pixels, the array has {pixels.Length}", nameof(pixels));
            }

            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);

            try {
                var view = Mat.FromPixelData(height, width, MatType.CV_16UC1, pin.AddrOfPinnedObject());
                var bitmap = new PinnedArrayBitmapSource(view, pin);
                bitmap.Freeze();
                PipelineTrace.Ran(PipelineStage.Render);

                return bitmap;
            } catch {
                pin.Free();
                throw;
            }
        }

        protected override void Dispose(bool disposing) {
            base.Dispose(disposing);

            // Also reached from the finalizer, which is when undisposed bitmaps let go of the array
            if (pin.IsAllocated) {
                pin.Free();
            }
        }
    }
}
