// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Jobs;
using NINA.Mcp.Observatory;

namespace NINA.Mcp.Tools.Catalog;

/// <summary>The device slots a profile stores an INDI driver for. The guider has none of its own.</summary>
internal static class IndiKinds {

    public static IReadOnlyList<string> Names { get; } = Enum.GetValues<DeviceKind>()
        .Where(kind => kind != DeviceKind.Guider)
        .Select(DeviceKinds.ToName)
        .ToList();
}

internal sealed class ListIndiDriversTool : ObservatoryTool {

    public const int DefaultLimit = 40;

    public ListIndiDriversTool(IPinsObservatory observatory) : base(observatory) {
    }

    public override string Name => "list_indi_drivers";

    public override string Title => "List INDI drivers";

    public override string Description =>
        "INDI drivers installed on the pins box. detected marks those whose maker has a USB device plugged in; it is only a "
        + "hint: mounts, focusers and other devices behind a serial converter cannot be recognized, so ask the user for the "
        + "model instead of concluding that nothing is there. Filter by device slot "
        + "and by search text (model, manufacturer or driver name); without a filter the list is long and cut at limit "
        + "(total tells how many matched). A driver without devices is one whose type is not known yet: it is listed for "
        + "every slot. problem says why a driver cannot be started. Choose one with select_indi_driver. rescan reads the "
        + "disk again after a driver package was installed. Side-effect free.";

    protected override string Output =>
        "{ total: integer, drivers: [{ name: string, label: string, devices: [string], detected: boolean, problem: string "
        + "}] }";

    public override ToolAnnotations Annotations => ToolAnnotations.Query;

    protected override void DefineArguments(ToolSchema arguments) {
        arguments.Enum("device", "Only drivers for this device slot.", IndiKinds.Names);
        arguments.String("search", "Only drivers whose model, manufacturer, label or name contains all of these words.", maxLength: 100);
        arguments.Boolean("detected_only", "Only drivers of a plugged in USB device. Default false.", defaultValue: false);
        arguments.Integer("limit", $"Most drivers to return. Default {DefaultLimit}.", minimum: 1, maximum: 500, defaultValue: DefaultLimit);
        arguments.Boolean("rescan", "Read the disk again instead of using the cached list. Default false.", defaultValue: false);
    }

    protected override async Task<ToolCallResult> ExecuteAsync(ToolArguments arguments, ToolContext context, CancellationToken cancellationToken) {
        DeviceKind? kind = arguments.Has("device") ? DeviceKinds.Read(arguments, "device") : null;
        var words = (arguments.GetString("search") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var detectedOnly = arguments.GetBool("detected_only") ?? false;
        var limit = arguments.GetInt("limit") ?? DefaultLimit;

        var drivers = await Observatory.GetIndiDriversAsync(arguments.GetBool("rescan") ?? false, cancellationToken).ConfigureAwait(false);

        var matching = drivers
            .Where(driver => kind is null || driver.Kinds.Count == 0 || driver.Kinds.Contains(kind.Value))
            .Where(driver => !detectedOnly || driver.Detected)
            .Where(driver => words.All(word => Matches(driver, word)))
            // Those known to serve the slot before those of unknown type; the sort is stable.
            .OrderByDescending(driver => driver.Detected)
            .ThenBy(driver => driver.Kinds.Count == 0)
            .ToList();

        return ToolCallResult.Json(new {
            total = matching.Count,
            drivers = matching.Take(limit).Select(driver => new {
                name = driver.Name,
                label = driver.Label,
                devices = driver.Kinds.Select(DeviceKinds.ToName),
                detected = driver.Detected ? true : (bool?)null,
                problem = driver.Problem
            })
        });
    }

    private static bool Matches(IndiDriverInfo driver, string word) {
        return driver.Models.Concat(driver.Manufacturers).Append(driver.Label).Append(driver.Name)
            .Any(text => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }
}

internal sealed class GetIndiSetupTool : ObservatoryTool {

    private const int LogLines = 15;

    public GetIndiSetupTool(IPinsObservatory observatory) : base(observatory) {
    }

    public override string Name => "get_indi_setup";

    public override string Title => "Get INDI setup";

    public override string Description =>
        "Checks the INDI installation of the pins box: whether indiserver runs, how many drivers it can start, which driver "
        + "the active profile holds per device slot and whether that driver is still installed, and drivers that run without "
        + "having found a device. problems lists what is wrong and what to do about it. Call it when an INDI device cannot "
        + "be selected or connected, then get_indi_messages for what the drivers say. Side-effect free.";

    protected override string Output =>
        "{ serverState: string, startableDrivers: integer, selected: [{ device: string, driver: string, installed: "
        + "boolean }], driversWithoutDevice: [string], problems: [string], serverLog: [string] }";

    public override ToolAnnotations Annotations => ToolAnnotations.Query;

    protected override void DefineArguments(ToolSchema arguments) {
        arguments.Boolean("include_log", "Add the newest lines indiserver and its drivers wrote. Default false.", defaultValue: false);
    }

    protected override async Task<ToolCallResult> ExecuteAsync(ToolArguments arguments, ToolContext context, CancellationToken cancellationToken) {
        var setup = await Observatory.GetIndiSetupAsync(cancellationToken).ConfigureAwait(false);

        return ToolCallResult.Json(new {
            serverState = setup.ServerState,
            startableDrivers = setup.StartableDrivers,
            selected = setup.Selected.Select(selection => new {
                device = DeviceKinds.ToName(selection.Kind),
                driver = selection.Driver,
                installed = selection.Installed
            }),
            driversWithoutDevice = setup.DriversWithoutDevice,
            problems = Problems(setup),
            serverLog = arguments.GetBool("include_log") == true ? setup.ServerLog.TakeLast(LogLines) : null
        });
    }

    internal static IReadOnlyList<string> Problems(IndiSetupInfo setup) {
        var problems = new List<string>();

        switch (setup.ServerState) {
            case "not_installed":
                problems.Add("indiserver is not installed. " + (setup.InstallCommand is null
                    ? "Install INDI with the system's package manager, then restart pins."
                    : $"The user can install it on the pins box with: {setup.InstallCommand}"));
                break;

            case "port_in_use":
                problems.Add($"Another program holds the port of the INDI server ({setup.ForeignServer ?? "unknown program"}). pins does not end it; the user has to stop it.");
                break;

            case "failed":
                problems.Add("indiserver did not start or was lost; see the server log (include_log: true).");
                break;
        }

        if (setup.ServerState != "not_installed" && setup.StartableDrivers == 0) {
            problems.Add("No INDI driver is installed. The user can install driver packages in Touch-N-Stars.");
        }

        foreach (var selection in setup.Selected.Where(selection => !selection.Installed)) {
            problems.Add($"The profile's {DeviceKinds.ToName(selection.Kind)} driver {selection.Driver} is not installed: install its package or choose another with select_indi_driver.");
        }

        if (setup.DriversWithoutDevice.Count > 0) {
            problems.Add($"Running without a device: {string.Join(", ", setup.DriversWithoutDevice)}. Check that the equipment is powered and plugged in.");
        }

        if (setup.DriversNotOnPath.Count > 0) {
            problems.Add($"Installed outside the PATH, so indiserver cannot start them: {string.Join(", ", setup.DriversNotOnPath)}.");
        }

        return problems;
    }
}

internal sealed class SelectIndiDriverTool : ObservatoryTool {

    public SelectIndiDriverTool(IPinsObservatory observatory) : base(observatory) {
    }

    public override string Name => "select_indi_driver";

    public override string Title => "Select INDI driver";

    public override string Description =>
        "Chooses the INDI driver of one device slot in the active profile, starts it and selects the device it reports. "
        + "driver is a name from list_indi_drivers. When the driver reports several devices, nothing is selected until "
        + "the call is repeated with indi_device. The slot must be disconnected (disconnect_device). It does not connect: use "
        + "connect_device afterwards. Runs as a background job holding that device slot.";

    public override ToolAnnotations Annotations => ToolAnnotations.Change;

    protected override bool StartsJob => true;

    protected override void DefineArguments(ToolSchema arguments) {
        arguments.Enum("device", "Device slot.", IndiKinds.Names, required: true);
        arguments.String("driver", "Driver name from list_indi_drivers, e.g. \"indi_asi_ccd\".", required: true, maxLength: 200);
        arguments.String("indi_device", "The device to use when the driver reports several, exactly as listed in the previous result.", maxLength: 200);
    }

    protected override Task<ToolCallResult> ExecuteAsync(ToolArguments arguments, ToolContext context, CancellationToken cancellationToken) {
        var kind = DeviceKinds.Read(arguments, "device");
        var slot = DeviceKinds.ToName(kind);
        var driver = arguments.GetString("driver", required: true)!.Trim();
        var device = arguments.GetString("indi_device")?.Trim();

        return RunJobAsync(
            arguments,
            context,
            new JobRequest("select_driver", $"Select {driver} for {slot}", slot) {
                RequiresIdle = DeviceConnectionTool.DisconnectRequiresIdle(kind)
            },
            async token => {
                var result = await Observatory
                    .SelectIndiDriverAsync(kind, driver, string.IsNullOrEmpty(device) ? null : device, token)
                    .ConfigureAwait(false);

                var data = new {
                    devices = result.Devices,
                    selectedDevice = result.SelectedDevice
                };

                return result.Success ? JobOutcome.Ok(result.Message, data) : JobOutcome.Fail(result.Message, data, result.Code);
            },
            cancellationToken);
    }
}

internal sealed class GetIndiMessagesTool : ObservatoryTool {

    public const int DefaultLimit = 30;

    public GetIndiMessagesTool(IPinsObservatory observatory) : base(observatory) {
    }

    public override string Name => "get_indi_messages";

    public override string Title => "Get INDI messages";

    public override string Description =>
        "The newest messages the INDI drivers sent (connection errors, firmware versions, warnings of the hardware), oldest "
        + "first, with the driver's own UTC timestamp. Filter by INDI device name or by text. Use it when an INDI device "
        + "does not connect or misbehaves; read_log has pins' own view. Side-effect free.";

    protected override string Output =>
        "{ total: integer, messages: [{ time: string, device: string, text: string }] }";

    public override ToolAnnotations Annotations => ToolAnnotations.Query;

    protected override void DefineArguments(ToolSchema arguments) {
        arguments.String("indi_device", "Only messages of INDI devices whose name contains this text.", maxLength: 200);
        arguments.String("contains", "Only messages that contain this text.", maxLength: 200);
        arguments.Integer("limit", $"Most messages to return. Default {DefaultLimit}.", minimum: 1, maximum: 200, defaultValue: DefaultLimit);
    }

    protected override Task<ToolCallResult> ExecuteAsync(ToolArguments arguments, ToolContext context, CancellationToken cancellationToken) {
        var device = arguments.GetString("indi_device")?.Trim() ?? string.Empty;
        var contains = arguments.GetString("contains")?.Trim() ?? string.Empty;
        var limit = arguments.GetInt("limit") ?? DefaultLimit;

        var matching = Observatory.GetIndiMessages()
            .Where(message => message.Device.Contains(device, StringComparison.OrdinalIgnoreCase)
                && message.Text.Contains(contains, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return Task.FromResult(ToolCallResult.Json(new {
            total = matching.Count,
            messages = matching.TakeLast(limit).Select(message => new {
                time = message.Time,
                device = message.Device,
                text = message.Text
            })
        }));
    }
}
