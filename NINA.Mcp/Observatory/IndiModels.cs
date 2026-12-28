// SPDX-License-Identifier: MPL-2.0

namespace NINA.Mcp.Observatory;

/// <summary>One INDI driver found on the pins box.</summary>
/// <param name="Name">The program name, which select_indi_driver takes.</param>
/// <param name="Kinds">The device slots it serves; empty when nothing is known yet.</param>
/// <param name="Problem">Why indiserver can't start it, null when it can.</param>
/// <param name="Detected">A USB device of this driver's maker is plugged in. Only a hint: devices behind serial converters are never detected.</param>
public sealed record IndiDriverInfo(
    string Name,
    string Label,
    IReadOnlyList<DeviceKind> Kinds,
    IReadOnlyList<string> Models,
    IReadOnlyList<string> Manufacturers,
    string? Problem,
    bool Detected);

/// <summary>The driver the active profile holds for one device slot.</summary>
/// <param name="Installed">False when the driver was removed from the box since.</param>
public sealed record IndiDriverSelection(DeviceKind Kind, string Driver, bool Installed);

/// <summary>State of the INDI installation. <see cref="ServerState"/> is running, starting, not_installed, port_in_use or failed.</summary>
public sealed record IndiSetupInfo(
    string ServerState,
    string? ForeignServer,
    string? InstallCommand,
    int StartableDrivers,
    IReadOnlyList<string> DriversNotOnPath,
    IReadOnlyList<string> DriversWithoutDevice,
    IReadOnlyList<IndiDriverSelection> Selected,
    IReadOnlyList<string> ServerLog);

/// <summary>Result of choosing a driver: the devices it reported and the one the profile now uses (null: none or ambiguous).</summary>
public sealed record IndiSelectionResult(
    bool Success,
    string Message,
    IReadOnlyList<string> Devices,
    string? SelectedDevice) {

    /// <summary>Only meaningful for a failure.</summary>
    public ErrorCode Code { get; init; }

    public static IndiSelectionResult Fail(string message, IReadOnlyList<string>? devices = null, ErrorCode code = ErrorCode.Failed) {
        return new IndiSelectionResult(false, message, devices ?? [], null) { Code = code };
    }
}

/// <summary>A message an INDI driver sent, with the driver's own timestamp (UTC, may be empty).</summary>
public sealed record IndiDriverMessage(string Time, string Device, string Text);
