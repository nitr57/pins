// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Observatory;

namespace NINA.Mcp.Tools;

/// <summary>
/// The readings of a device that get_status shows for all devices at once. It names what to leave out, not what to keep, so
/// that a new reading shows up. get_status with a device and the status resource have everything.
/// </summary>
public static class StatusBrief {

    private static readonly IReadOnlyDictionary<DeviceKind, HashSet<string>> LeftOut = new Dictionary<DeviceKind, HashSet<string>> {
        [DeviceKind.Camera] = [
            "defaultGain", "defaultOffset", "pixelSizeMicrons", "sensorWidth", "sensorHeight", "sensorType", "exposureMinSeconds",
            "exposureMaxSeconds", "gainMin", "gainMax", "offsetMin", "offsetMax"
        ],
        [DeviceKind.Mount] = [
            "raHoursMount", "decDegreesMount", "mountEpoch", "trackingMode", "canPark", "canFindHome", "siderealTimeHours"
        ],
        [DeviceKind.Focuser] = ["maxStep", "isSettling", "temperatureCompensation"],
        [DeviceKind.Guider] = ["pixelScaleArcsecPerPixel", "peakRaArcsec", "peakDecArcsec"],
        [DeviceKind.Rotator] = ["mechanicalPositionDegrees"],
        [DeviceKind.FlatDevice] = ["minBrightness", "maxBrightness"]
    };

    public static IReadOnlyDictionary<string, object?> Of(DeviceStatus device) {
        var leftOut = LeftOut.GetValueOrDefault(device.Kind);

        return device.Properties
            .Where(reading => leftOut is null || !leftOut.Contains(reading.Key))
            .ToDictionary(reading => reading.Key, reading => Shorten(device.Kind, reading.Key, reading.Value));
    }

    private static object? Shorten(DeviceKind kind, string name, object? value) {
        if (kind == DeviceKind.FilterWheel && name == "filters" && value is IEnumerable<IReadOnlyDictionary<string, object?>> filters) {
            return filters.Select(filter => filter.GetValueOrDefault("name")).ToList();
        }

        if (kind == DeviceKind.Switch && name == "switches" && value is IEnumerable<IReadOnlyDictionary<string, object?>> switches) {
            return switches.Select(ShortenSwitch).ToList();
        }

        return value;
    }

    /// <summary>What set_switch needs, plus the range of a switch that is more than on and off.</summary>
    private static Dictionary<string, object?> ShortenSwitch(IReadOnlyDictionary<string, object?> item) {
        var onOff = Is(item, "min", 0) && Is(item, "max", 1) && Is(item, "step", 1);
        var hasIdentity = item.GetValueOrDefault("deviceId") is not null;

        return item
            .Where(member => !(onOff && (member.Key is "min" or "max" or "step")) && !(hasIdentity && member.Key == "index"))
            .ToDictionary(member => member.Key, member => member.Value);
    }

    private static bool Is(IReadOnlyDictionary<string, object?> item, string name, double expected) {
        return item.GetValueOrDefault(name) is { } value && Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture) == expected;
    }
}
