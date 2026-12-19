// SPDX-License-Identifier: MPL-2.0

using NINA.WPF.Base.SkySurvey;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NINA.Test.SkySurvey {

    /// <summary>
    /// The software sky-map composition on the headless compat layer (SkyMapRasterRendererTest is STA and does not run on
    /// Linux): every cached image is converted to Pbgra32 before it is drawn.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class SkyMapRasterRendererHeadlessTest {

        [Test]
        public void ImageWithAlpha_IsComposited() {
            System.Windows.Interop.RenderMode previousMode = RenderOptions.ProcessRenderMode;

            try {
                RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

                // A 4-channel tile (a PNG with alpha) reports Bgra32; its conversion to Pbgra32 used to throw.
                BitmapSource tile = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, 255, 255 }, 4);
                SkyMapScene scene = new SkyMapScene([], [], [], [], []);
                using SkyMapRasterRenderer sut = new SkyMapRasterRenderer(100, 100);

                BitmapSource result = (BitmapSource)sut.Render(scene, [new SkyMapImagePlacement(tile, new Point(50, 50), 100, 100, 0)], null);

                byte[] pixels = new byte[100 * 100 * 4];
                result.CopyPixels(pixels, 100 * 4, 0);
                int center = (50 * 100 + 50) * 4;

                Assert.That(new[] { pixels[center], pixels[center + 1], pixels[center + 2], pixels[center + 3] }, Is.EqualTo(new byte[] { 0, 0, 255, 255 }));
            } finally {
                RenderOptions.ProcessRenderMode = previousMode;
            }
        }

        /// <summary>
        /// A Pbgra32 image (such as the mosaic RenderTargetBitmap of a sky survey) is drawn as it is, any other image
        /// after a conversion to Pbgra32 that copies the bytes. Both give the same frame, alpha below 255 included.
        /// </summary>
        [Test]
        public void Pbgra32Image_IsCompositedLikeTheSameBytesAsBgra32() {
            byte[] semiTransparentRed = { 0, 0, 200, 128 };

            byte[] pbgra32 = RenderTile(PixelFormats.Pbgra32, semiTransparentRed);
            byte[] bgra32 = RenderTile(PixelFormats.Bgra32, semiTransparentRed);

            Assert.That(pbgra32, Is.EqualTo(bgra32));
            Assert.That(pbgra32[(50 * 100 + 50) * 4 + 2], Is.Not.Zero, "the tile is drawn");
        }

        private static byte[] RenderTile(PixelFormat format, byte[] pixel) {
            System.Windows.Interop.RenderMode previousMode = RenderOptions.ProcessRenderMode;

            try {
                RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

                BitmapSource tile = BitmapSource.Create(1, 1, 96, 96, format, null, pixel, 4);
                SkyMapScene scene = new SkyMapScene([], [], [], [], []);
                using SkyMapRasterRenderer sut = new SkyMapRasterRenderer(100, 100);

                BitmapSource result = (BitmapSource)sut.Render(scene, [new SkyMapImagePlacement(tile, new Point(50, 50), 100, 100, 0)], null);

                byte[] pixels = new byte[100 * 100 * 4];
                result.CopyPixels(pixels, 100 * 4, 0);
                return pixels;
            } finally {
                RenderOptions.ProcessRenderMode = previousMode;
            }
        }
    }
}
