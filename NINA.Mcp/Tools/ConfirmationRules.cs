// SPDX-License-Identifier: MPL-2.0

namespace NINA.Mcp.Tools;

/// <summary>
/// Which calls need the user's yes first: those that move the mount or the dome, switch power, or start, replace or empty a
/// sequence. A pure function of the call. Never asked: stop_all and secure_observatory (an emergency must not wait for an
/// answer), closing the dome shutter and stopping its following (both make things safer), and everything else.
/// </summary>
internal static class ConfirmationRules {

    private static readonly Dictionary<string, Func<ToolArguments, string?>> Rules = new(StringComparer.Ordinal) {
        ["slew_mount"] = _ => "Slew the mount to the given coordinates?",
        ["center_target"] = _ => "Slew the mount and center the target?",
        ["park_mount"] = _ => "Park the mount?",
        ["unpark_mount"] = _ => "Unpark the mount?",
        ["home_mount"] = _ => "Move the mount to its home position?",
        ["set_switch"] = _ => "Change this switch or power output?",
        ["control_dome"] = Dome,
        ["start_sequence"] = _ => "Start the sequence? It moves the mount and takes exposures on its own.",
        ["load_sequence"] = _ => "Replace the current sequence with the saved one?",
        ["clear_targets"] = _ => "Remove all targets from the current sequence?",
        ["save_sequence"] = arguments => arguments.GetBool("overwrite") == true ? "Overwrite the saved sequence of that name?" : null
    };

    /// <summary>Whether some call of the tool needs a confirmation; such a tool has the confirm argument.</summary>
    public static bool Applies(string tool) {
        return Rules.ContainsKey(tool);
    }

    /// <summary>The question for the user, or null when this call needs none. The arguments are already validated.</summary>
    public static string? Question(string tool, ToolArguments arguments) {
        return Rules.TryGetValue(tool, out var rule) ? rule(arguments) : null;
    }

    private static string? Dome(ToolArguments arguments) {
        return ArgumentSpec.NormalizeEnumValue(arguments.GetString("action") ?? string.Empty) switch {
            "closeshutter" or "stopfollowing" => null,
            "openshutter" => "Open the dome shutter? The telescope is then exposed to the weather.",
            _ => "Move the dome?"
        };
    }
}
