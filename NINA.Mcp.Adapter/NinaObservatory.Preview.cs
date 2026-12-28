// SPDX-License-Identifier: MPL-2.0

using NINA.Core.Utility;
using NINA.Mcp.Observatory;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NINA.Mcp.Adapter;

public sealed partial class NinaObservatory {

    private const int PreviewQuality = 80;

    /// <summary>One at a time: scaling a 60 megapixel frame takes a core of the box.</summary>
    private readonly SemaphoreSlim previewGate = new(1, 1);

    public async Task<ImagePreviewResult> GetImagePreviewAsync(int maxWidth, CancellationToken cancellationToken) {
        await previewGate.WaitAsync(cancellationToken);

        try {
            var rendered = imageControl.RenderedImage;
            var source = rendered?.Image;

            if (rendered == null || source == null || source.PixelWidth <= 0) {
                return ImagePreviewResult.Fail("pins has no image yet since it started: take one with capture_image.", ErrorCode.WrongState);
            }

            var metaData = rendered.RawImageData?.MetaData;

            var preview = await Task.Run(() => {
                var (jpeg, width, height) = EncodePreview(source, maxWidth);

                return new ImagePreview(jpeg, width, height, source.PixelWidth, source.PixelHeight);
            }, cancellationToken);

            return new ImagePreviewResult(true, string.Empty, preview with {
                Id = metaData?.Image?.Id is >= 0 and var id ? id : null,
                Time = metaData?.Image?.ExposureStart is { Year: > 1 } start ? new DateTimeOffset(start) : null,
                ImageType = NullIfEmpty(metaData?.Image?.ImageType),
                Filter = NullIfEmpty(metaData?.FilterWheel?.Filter),
                ExposureSeconds = metaData?.Image == null ? null : Positive(metaData.Image.ExposureTime),
                TargetName = NullIfEmpty(metaData?.Target?.Name)
            });
        } catch (OperationCanceledException) {
            throw;
        } catch (Exception ex) {
            Logger.Error("MCP: the preview of the last image failed", ex);

            return ImagePreviewResult.Fail($"The preview failed: {ex.Message}", ErrorCode.Failed);
        } finally {
            previewGate.Release();
        }
    }

    /// <summary>
    /// <paramref name="source"/> as JPEG, at most <paramref name="maxWidth"/> wide and never enlarged. Halves the image until
    /// it is less than twice too wide: every pixel then counts, where one large step would skip most of them and lose stars.
    /// </summary>
    internal static (byte[] Jpeg, int Width, int Height) EncodePreview(BitmapSource source, int maxWidth) {
        var steps = new List<BitmapSource>();

        try {
            var current = source;

            while (current.PixelWidth > maxWidth) {
                var factor = Math.Max(0.5, (double)maxWidth / current.PixelWidth);

                current = new TransformedBitmap(current, new ScaleTransform(factor, factor));
                steps.Add(current);
            }

            using var frame = BitmapFrame.Create(current);
            using var stream = new MemoryStream();

            var encoder = new JpegBitmapEncoder { QualityLevel = PreviewQuality };

            encoder.Frames.Add(frame);
            encoder.Save(stream);

            return (stream.ToArray(), current.PixelWidth, current.PixelHeight);
        } finally {
            steps.ForEach(step => step.Dispose());
        }
    }

    private static string? NullIfEmpty(string? text) {
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}
