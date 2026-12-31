// SPDX-License-Identifier: MPL-2.0

using Moq;
using NINA.Image.Interfaces;
using NINA.Mcp.Adapter;
using NINA.Mcp.Observatory;
using NUnit.Framework;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NINA.Test.Mcp {

    [TestFixture]
    public class NinaObservatoryPreviewTest {

        /// <summary>Black with one white star around (<paramref name="x"/>, <paramref name="y"/>).</summary>
        private static BitmapSource Star(int width, int height, int x, int y) {
            var pixels = new ushort[width * height];

            // Three pixels across, about the smallest star a camera shows; a single pixel is noise and JPEG drops it.
            for (var row = y - 1; row <= y + 1; row++) {
                Array.Fill(pixels, ushort.MaxValue, (row * width) + x - 1, 3);
            }

            return BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray16, null, pixels, width * 2);
        }

        private static BitmapImage Decode(byte[] jpeg) {
            var image = new BitmapImage();

            image.SetSource(new MemoryStream(jpeg));

            return image;
        }

        [TestCase(1600, 400, 160, 160, 40)]
        [TestCase(1000, 700, 300, 300, 210)]
        [TestCase(100, 50, 640, 100, 50)]
        public void EncodePreview_ScalesDownOnly(int width, int height, int maxWidth, int expectedWidth, int expectedHeight) {
            using var source = Star(width, height, 5, 5);

            var preview = NinaObservatory.EncodePreview(source, maxWidth);

            using var decoded = Decode(preview.Jpeg);

            Assert.That((preview.Width, preview.Height), Is.EqualTo((expectedWidth, expectedHeight)));
            Assert.That((decoded.PixelWidth, decoded.PixelHeight), Is.EqualTo((expectedWidth, expectedHeight)));
            Assert.That(source.PixelWidth, Is.EqualTo(width), "the shown image stays usable");
        }

        [Test]
        public void EncodePreview_LosesNoStar_WhereverItFalls() {
            for (var x = 160; x < 168; x++) {
                using var source = Star(320, 320, x, 163);
                using var decoded = Decode(NinaObservatory.EncodePreview(source, 40).Jpeg);

                var pixels = new byte[40 * 40 * 3];
                decoded.CopyPixels(pixels, decoded.PixelWidth * decoded.Format.BitsPerPixel / 8, 0);

                Assert.That(pixels.Max(), Is.GreaterThan(0), $"star at {x}");
            }
        }

        [Test]
        public async Task Preview_WithoutAnImage_SaysSo() {
            var result = await new NinaObservatoryHarness().Observatory.GetImagePreviewAsync(640, CancellationToken.None);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Code, Is.EqualTo(ErrorCode.WrongState));
        }

        [Test]
        public async Task Preview_IsTheShownFrameWithItsData() {
            using var source = Star(800, 400, 1, 1);
            var harness = new NinaObservatoryHarness();
            var rendered = new Mock<IRenderedImage>();
            var raw = new Mock<IImageData>();
            var metaData = new NINA.Image.ImageData.ImageMetaData();

            metaData.Image.Id = 12;
            metaData.Image.ImageType = "LIGHT";
            metaData.Image.ExposureTime = 30;
            metaData.FilterWheel.Filter = "Ha";
            raw.SetupGet(data => data.MetaData).Returns(metaData);
            rendered.SetupGet(image => image.Image).Returns(source);
            rendered.SetupGet(image => image.RawImageData).Returns(raw.Object);
            harness.ImageControl.SetupGet(control => control.RenderedImage).Returns(rendered.Object);

            var preview = (await harness.Observatory.GetImagePreviewAsync(200, CancellationToken.None)).Preview!;

            Assert.That((preview.Width, preview.Height, preview.FullWidth, preview.FullHeight), Is.EqualTo((200, 100, 800, 400)));
            Assert.That((preview.Id, preview.ImageType, preview.Filter, preview.ExposureSeconds), Is.EqualTo((12, "LIGHT", "Ha", 30d)));
            Assert.That(preview.TargetName, Is.Null);
        }
    }
}
