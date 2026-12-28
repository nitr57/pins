// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Jobs;
using NINA.Mcp.Observatory;

namespace NINA.Mcp.Tools.Catalog;

internal sealed class GetStatusTool : ObservatoryTool {

    public GetStatusTool(IPinsObservatory observatory) : base(observatory) {
    }

    public override string Name => "get_status";

    public override string Title => "Get observatory status";

    public override string Description =>
        "Snapshot of the whole observatory: every device slot (camera, mount, focuser, filter_wheel, guider, rotator, "
        + "flat_device, dome, switch, weather, safety_monitor) with connected flag, device name and key readings "
        + "(e.g. camera temperature in °C and cooler power, mount RA in hours / Dec in degrees (J2000; the mount's native "
        + "epoch values are in raHoursMount/decDegreesMount), altitude, tracking, park state, focuser position in steps, "
        + "current filter, guider state (e.g. Guiding, Looping, Calibrating, Stopped) and RMS in arcsec), whether the advanced sequence "
        + "is running and which items run, and all running background jobs. Fast and side-effect free; it does not wait "
        + "for hardware. Call it first in every session, before acting on hardware, and to monitor progress. It shows the "
        + "readings that change or matter; device shows every reading of one device (sensor and gain limits, filter offsets, "
        + "mount epoch and abilities, ...).";

    protected override string Output =>
        "{ time: string, sequence: { running: boolean, runningItems: [string] }, "
        + "devices: [{ device: string, connected: boolean, name: string, properties: object }], notConnected: [string], "
        + $"runningJobs: [{OutputShape.JobBody}], details: string }}";

    public override ToolAnnotations Annotations => ToolAnnotations.Query;

    protected override void DefineArguments(ToolSchema arguments) {
        arguments.Enum("device", "Only this device, with every reading. Omit for all devices in short.", DeviceKinds.All);
    }

    protected override Task<ToolCallResult> ExecuteAsync(ToolArguments arguments, ToolContext context, CancellationToken cancellationToken) {
        DeviceKind? only = arguments.Has("device") ? DeviceKinds.Read(arguments, "device") : null;

        return Task.FromResult(ToolCallResult.Json(Payload(Observatory.GetStatus(), context.Jobs, only, brief: only is null)));
    }

    /// <summary>The payload; the status resource uses it with everything.</summary>
    internal static object Payload(ObservatoryStatus status, IJobManager jobs, DeviceKind? only, bool brief) {
        var runningJobs = jobs.List()
            .Where(job => job.State == JobState.Running)
            .Select(JobPayload.Describe)
            .ToList();

        var asked = status.Devices.Where(device => only is null || device.Kind == only).ToList();

        // A device whose readings failed counts as not connected but has the reason in its properties.
        var devices = asked
            .Where(device => device.Connected || device.Properties.Count > 0)
            .Select(device => new {
                device = DeviceKinds.ToName(device.Kind),
                connected = device.Connected,
                name = device.Name,
                properties = brief ? StatusBrief.Of(device) : device.Properties
            })
            .ToList();

        return new {
            time = status.Time,
            sequence = new {
                running = status.SequenceRunning,
                runningItems = status.RunningSequenceItems
            },
            devices,
            notConnected = asked.Where(device => !device.Connected).Select(device => DeviceKinds.ToName(device.Kind)).ToList(),
            runningJobs,
            details = brief && devices.Count > 0 ? "get_status with device has every reading of one device." : null
        };
    }
}

internal sealed class GetRecentImagesTool : ObservatoryTool {

    public GetRecentImagesTool(IPinsObservatory observatory) : base(observatory) {
    }

    public override string Name => "get_recent_images";

    public override string Title => "Get recent images";

    public override string Description =>
        "The newest entries of the image history (captures by the sequence and by capture_image), newest first: time, "
        + "image type, filter, exposure in seconds, HFR (half flux radius in pixels, lower is sharper), detected star count, "
        + "mean/median/standard deviation in ADU, camera temperature in °C, guiding RMS in arcsec, target name and file path, "
        + "and for saved frames FWHM in pixels, eccentricity and the focuser position. get_session_summary aggregates them. "
        + "Use it to judge focus (rising HFR → run_autofocus), clouds (star count drops), and sequence progress.";

    protected override string Output =>
        "{ count: integer, images: [{ id: integer, time: string, imageType: string, filter: string, exposureSeconds: number, "
        + "hfr: number, stars: integer, mean: number, median: number, standardDeviation: number, cameraTemperature: number, "
        + "guidingRmsArcsec: number, targetName: string, filePath: string, fwhmPixels: number, eccentricity: number, "
        + "focuserPosition: integer }] }";

    public override ToolAnnotations Annotations => ToolAnnotations.Query;

    protected override void DefineArguments(ToolSchema arguments) {
        arguments.Integer("count", "Number of images to return (1-50).", minimum: 1, maximum: 50, defaultValue: 10);
    }

    protected override Task<ToolCallResult> ExecuteAsync(ToolArguments arguments, ToolContext context, CancellationToken cancellationToken) {
        var count = arguments.GetInt("count") ?? 10;

        var images = Observatory.GetRecentImages(count);

        var payload = new {
            count = images.Count,
            images
        };

        return Task.FromResult(ToolCallResult.Json(payload));
    }
}

internal sealed class GetImagePreviewTool : ObservatoryTool {

    public GetImagePreviewTool(IPinsObservatory observatory) : base(observatory) {
    }

    public override string Name => "get_image_preview";

    public override string Title => "Look at the last image";

    public override string Description =>
        "The last frame as a small picture (JPEG, stretched as pins shows it) with its id, filter, exposure and target. Use it "
        + "when you need to see the frame: clouds, gradients, trails, framing, dew. For focus and star counts "
        + "get_recent_images is cheaper and more exact; the picture is scaled down and shows no fine star shapes. A picture "
        + "costs many tokens, so ask for it only when the user wants it or the numbers do not explain a problem.";

    protected override string Output =>
        "{ id: integer, time: string, imageType: string, filter: string, exposureSeconds: number, targetName: string, "
        + "width: integer, height: integer, fullWidth: integer, fullHeight: integer }";

    public override ToolAnnotations Annotations => ToolAnnotations.Query;

    protected override void DefineArguments(ToolSchema arguments) {
        arguments.Integer("max_width", "Width of the picture in pixels (160-1600, default 640).", minimum: 160, maximum: 1600, defaultValue: 640);
    }

    protected override async Task<ToolCallResult> ExecuteAsync(ToolArguments arguments, ToolContext context, CancellationToken cancellationToken) {
        var result = await Observatory.GetImagePreviewAsync(arguments.GetInt("max_width") ?? 640, cancellationToken).ConfigureAwait(false);

        if (!result.Success || result.Preview is not { } preview) {
            return ToolCallResult.Error(result.Message, result.Code);
        }

        return ToolCallResult.Json(
            new {
                preview.Id,
                preview.Time,
                preview.ImageType,
                preview.Filter,
                preview.ExposureSeconds,
                preview.TargetName,
                preview.Width,
                preview.Height,
                preview.FullWidth,
                preview.FullHeight
            },
            new ToolImage(preview.Jpeg, "image/jpeg"));
    }
}
