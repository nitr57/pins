// SPDX-License-Identifier: MPL-2.0

namespace NINA.Mcp.Observatory;

/// <summary>A small JPEG of the frame pins shows, with what is known about the frame.</summary>
public sealed record ImagePreview(byte[] Jpeg, int Width, int Height, int FullWidth, int FullHeight) {

    /// <summary>The id in the image history; null for a frame that has none.</summary>
    public int? Id { get; init; }

    public DateTimeOffset? Time { get; init; }

    public string? ImageType { get; init; }

    public string? Filter { get; init; }

    public double? ExposureSeconds { get; init; }

    public string? TargetName { get; init; }
}

public sealed record ImagePreviewResult(bool Success, string Message, ImagePreview? Preview = null) {

    /// <summary>Only meaningful for a failure.</summary>
    public ErrorCode Code { get; init; }

    public static ImagePreviewResult Fail(string message, ErrorCode code) {
        return new ImagePreviewResult(false, message) { Code = code };
    }
}
