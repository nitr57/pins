// SPDX-License-Identifier: MPL-2.0

using NINA.Core.Utility;
using NINA.INDI;
using NINA.INDI.Catalogue;
using NINA.INDI.Enums;
using NINA.Mcp.Observatory;

namespace NINA.Mcp.Adapter;

public sealed partial class NinaObservatory {

    /// <summary>One device slot of the active profile that can hold an INDI driver.</summary>
    private sealed record IndiSlot(
        Func<string> GetDriver,
        Action<string> SetDriver,
        Action<string> SetDevice,
        Func<Task<IList<string>>> Rescan);

    public async Task<IReadOnlyList<IndiDriverInfo>> GetIndiDriversAsync(bool rescan, CancellationToken cancellationToken) {
        var drivers = await indi.GetDriversAsync(rescan, cancellationToken);

        return drivers
            .Select(driver => new IndiDriverInfo(
                driver.Name,
                driver.Label,
                driver.Types.Select(KindOf).OfType<DeviceKind>().ToList(),
                driver.Models,
                driver.Manufacturers,
                ProblemOf(driver.State),
                driver.Detected))
            .ToList();
    }

    public async Task<IndiSetupInfo> GetIndiSetupAsync(CancellationToken cancellationToken) {
        var report = await indi.CheckSetupAsync(cancellationToken);
        var drivers = await indi.GetDriversAsync(rescan: false, cancellationToken);
        var selected = new List<IndiDriverSelection>();

        foreach (var kind in Enum.GetValues<DeviceKind>()) {
            var driver = SlotOf(kind)?.GetDriver();

            // Touch-N-Stars stores "None" for no driver, and the INDI client takes it that way.
            if (!string.IsNullOrWhiteSpace(driver) && driver != "None") {
                selected.Add(new IndiDriverSelection(kind, driver, IsInstalled(drivers, driver)));
            }
        }

        return new IndiSetupInfo(
            report.ServerState switch {
                IndiServerState.Running => "running",
                IndiServerState.Starting => "starting",
                IndiServerState.NotInstalled => "not_installed",
                IndiServerState.PortInUse => "port_in_use",
                _ => "failed"
            },
            report.ForeignServer,
            report.InstallCommand,
            report.StartableDrivers,
            report.DriversNotOnPath,
            report.DriversWithoutDevice,
            selected,
            report.ServerLog);
    }

    public async Task<IndiSelectionResult> SelectIndiDriverAsync(DeviceKind kind, string driver, string? device, CancellationToken cancellationToken) {
        var slot = SlotOf(kind);

        if (slot == null) {
            return IndiSelectionResult.Fail($"The {Describe(kind)} has no INDI driver of its own.", code: ErrorCode.NotSupported);
        }

        if (IsConnected(kind)) {
            return IndiSelectionResult.Fail($"The {Describe(kind)} is connected. Disconnect it before choosing another driver.", code: ErrorCode.WrongState);
        }

        // Only a driver of the catalogue: the name ends up in a command for indiserver.
        var drivers = await indi.GetDriversAsync(rescan: false, cancellationToken);
        var entry = drivers.FirstOrDefault(candidate => candidate.Name == driver);

        if (entry == null) {
            return IndiSelectionResult.Fail($"There is no INDI driver '{driver}' on the pins box. Take a name from list_indi_drivers.", code: ErrorCode.NotFound);
        }

        if (ProblemOf(entry.State) is { } problem) {
            return IndiSelectionResult.Fail($"INDI driver '{driver}' cannot be started: {problem}.", code: ErrorCode.WrongState);
        }

        try {
            // As "search again" in Touch-N-Stars: indiserver may have been installed, or the port freed, since its start failed.
            if (!await indi.EnsureServerAsync(cancellationToken)) {
                return IndiSelectionResult.Fail(
                    "The INDI server is not running, so no driver can be started. Nothing was changed. get_indi_setup names the reason.", code: ErrorCode.WrongState);
            }

            // The start of the server is shared and runs to its end, also for a call that was cancelled meanwhile.
            cancellationToken.ThrowIfCancellationRequested();

            slot.SetDriver(driver);

            // Starts the driver and waits for its devices, as choosing it in Touch-N-Stars does.
            var ids = await slot.Rescan() ?? [];
            // The list also holds the profile's device as an offline placeholder, so the driver has to report it for this slot.
            var devices = DevicesFor(kind, driver, ids);

            cancellationToken.ThrowIfCancellationRequested();

            if (devices.Count == 0) {
                return IndiSelectionResult.Fail(
                    $"{driver} is stored in the profile, but it reported no {Describe(kind)}. Check that the equipment is powered and "
                    + "plugged in, get_indi_setup and get_indi_messages, then repeat the call.");
            }

            if (device != null && !devices.Contains(device)) {
                return IndiSelectionResult.Fail($"{driver} reports no device '{device}'.", devices, code: ErrorCode.NotFound);
            }

            if (device == null && devices.Count > 1) {
                return IndiSelectionResult.Fail($"{driver} reports {devices.Count} devices. Repeat the call with indi_device set to one of them.", devices, code: ErrorCode.InvalidArgument);
            }

            device ??= devices[0];
            slot.SetDevice(device);

            // The device list picks the profile's device only when it is read.
            ids = await slot.Rescan() ?? [];

            if (!DevicesFor(kind, driver, ids).Contains(device)) {
                return IndiSelectionResult.Fail(
                    $"{device} of {driver} is stored in the profile, but it is no longer reported as a {Describe(kind)}. Check that the "
                    + "equipment is powered and plugged in, then repeat the call.");
            }

            var unusual = entry.ConfirmedTypes.Count > 0 && !entry.Types.Select(KindOf).Contains(kind)
                ? $" The driver is not listed for a {Describe(kind)}."
                : string.Empty;

            return new IndiSelectionResult(
                true,
                $"The {Describe(kind)} now uses {device} of {driver}. Connect it with connect_device.{unusual}",
                devices,
                device);
        } catch (OperationCanceledException) {
            throw;
        } catch (Exception ex) {
            Logger.Error($"MCP: choosing INDI driver {driver} for the {Describe(kind)} failed", ex);
            return IndiSelectionResult.Fail($"Choosing INDI driver {driver} failed: {ex.Message}");
        }
    }

    private List<string> DevicesFor(DeviceKind kind, string driver, ICollection<string> listed) {
        return indi.GetDevicesOf(driver, InterfacesOf(kind)).Where(listed.Contains).ToList();
    }

    /// <summary>What a device has to report to be offered for the slot, as INDIInteraction asks for it.</summary>
    private static DeviceInterface InterfacesOf(DeviceKind kind) {
        return kind switch {
            DeviceKind.Camera => DeviceInterface.CCD_INTERFACE,
            DeviceKind.Mount => DeviceInterface.TELESCOPE_INTERFACE,
            DeviceKind.Focuser => DeviceInterface.FOCUSER_INTERFACE,
            DeviceKind.FilterWheel => DeviceInterface.FILTER_INTERFACE,
            DeviceKind.Rotator => DeviceInterface.ROTATOR_INTERFACE,
            DeviceKind.FlatDevice => DeviceInterface.LIGHTBOX_INTERFACE | DeviceInterface.DUSTCAP_INTERFACE,
            DeviceKind.Dome => DeviceInterface.DOME_INTERFACE,
            DeviceKind.Switch => DeviceInterface.AUX_INTERFACE,
            DeviceKind.Weather or DeviceKind.SafetyMonitor => DeviceInterface.WEATHER_INTERFACE,
            _ => 0
        };
    }

    public IReadOnlyList<IndiDriverMessage> GetIndiMessages() {
        return indi.GetMessages()
            .Select(message => new IndiDriverMessage(message.Timestamp, message.Device, message.Message))
            .ToList();
    }

    private IndiSlot? SlotOf(DeviceKind kind) {
        var profile = profileService.ActiveProfile;

        return kind switch {
            DeviceKind.Camera => new IndiSlot(
                () => profile.CameraSettings.IndiDriver,
                driver => profile.CameraSettings.IndiDriver = driver,
                id => profile.CameraSettings.Id = id,
                cameraMediator.Rescan),
            DeviceKind.Mount => new IndiSlot(
                () => profile.TelescopeSettings.IndiDriver,
                driver => profile.TelescopeSettings.IndiDriver = driver,
                id => profile.TelescopeSettings.Id = id,
                telescopeMediator.Rescan),
            DeviceKind.Focuser => new IndiSlot(
                () => profile.FocuserSettings.IndiDriver,
                driver => profile.FocuserSettings.IndiDriver = driver,
                id => profile.FocuserSettings.Id = id,
                focuserMediator.Rescan),
            DeviceKind.FilterWheel => new IndiSlot(
                () => profile.FilterWheelSettings.IndiDriver,
                driver => profile.FilterWheelSettings.IndiDriver = driver,
                id => profile.FilterWheelSettings.Id = id,
                filterWheelMediator.Rescan),
            DeviceKind.Rotator => new IndiSlot(
                () => profile.RotatorSettings.IndiDriver,
                driver => profile.RotatorSettings.IndiDriver = driver,
                id => profile.RotatorSettings.Id = id,
                rotatorMediator.Rescan),
            DeviceKind.FlatDevice => new IndiSlot(
                () => profile.FlatDeviceSettings.IndiDriver,
                driver => profile.FlatDeviceSettings.IndiDriver = driver,
                id => profile.FlatDeviceSettings.Id = id,
                flatDeviceMediator.Rescan),
            DeviceKind.Dome => new IndiSlot(
                () => profile.DomeSettings.IndiDriver,
                driver => profile.DomeSettings.IndiDriver = driver,
                id => profile.DomeSettings.Id = id,
                domeMediator.Rescan),
            DeviceKind.Switch => new IndiSlot(
                () => profile.SwitchSettings.IndiDriver,
                driver => profile.SwitchSettings.IndiDriver = driver,
                id => profile.SwitchSettings.Id = id,
                switchMediator.Rescan),
            DeviceKind.Weather => new IndiSlot(
                () => profile.WeatherDataSettings.IndiDriver,
                driver => profile.WeatherDataSettings.IndiDriver = driver,
                id => profile.WeatherDataSettings.Id = id,
                weatherDataMediator.Rescan),
            DeviceKind.SafetyMonitor => new IndiSlot(
                () => profile.SafetyMonitorSettings.IndiDriver,
                driver => profile.SafetyMonitorSettings.IndiDriver = driver,
                id => profile.SafetyMonitorSettings.Id = id,
                safetyMonitorMediator.Rescan),
            _ => null
        };
    }

    private bool IsInstalled(IReadOnlyList<IndiDriverEntry> drivers, string driver) {
        var entry = drivers.FirstOrDefault(candidate => candidate.Name == driver);

        return entry != null ? entry.State == IndiDriverState.Startable : indi.IsStartable(driver);
    }

    private static string? ProblemOf(IndiDriverState state) {
        return state switch {
            IndiDriverState.Startable => null,
            IndiDriverState.NotOnPath => "its program is outside the PATH, where indiserver does not look",
            _ => "its program is not installed"
        };
    }

    private static DeviceKind? KindOf(string type) {
        return type switch {
            IndiDeviceTypes.Camera => DeviceKind.Camera,
            IndiDeviceTypes.Telescope => DeviceKind.Mount,
            IndiDeviceTypes.Focuser => DeviceKind.Focuser,
            IndiDeviceTypes.FilterWheel => DeviceKind.FilterWheel,
            IndiDeviceTypes.Rotator => DeviceKind.Rotator,
            IndiDeviceTypes.FlatPanel => DeviceKind.FlatDevice,
            IndiDeviceTypes.Dome => DeviceKind.Dome,
            IndiDeviceTypes.Switches => DeviceKind.Switch,
            IndiDeviceTypes.Weather => DeviceKind.Weather,
            IndiDeviceTypes.SafetyMonitor => DeviceKind.SafetyMonitor,
            _ => null
        };
    }
}
