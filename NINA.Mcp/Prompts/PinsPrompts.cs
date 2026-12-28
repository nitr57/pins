// SPDX-License-Identifier: MPL-2.0

namespace NINA.Mcp.Prompts;

internal static class PinsPrompts {

    public static McpPrompt StartNight { get; } = new(
        "start_night",
        "Start the night",
        "Checks the observatory, chooses or confirms a target and prepares the sequence. Asks before anything moves.",
        [new McpPromptArgument("target", "What to image, e.g. M31. Omit for suggestions.")],
        ControlsHardware: true,
        arguments => {
            var target = arguments.TryGetValue("target", out var wanted)
                ? $"The target is \"{wanted}\": get its coordinates from find_targets and check it with plan_targets. Say so if it is too low, too close to the moon or not up in the dark."
                : "Suggest up to three targets for tonight with find_targets and plan_targets, with the reason for each in one line, and let me choose.";

            return
                $"""
                Start my imaging night with pins. Answer in the language I use with you.

                1. Read get_status and get_system_health. Tell me in a few lines what is connected, what is missing and what speaks against starting now (weather, safety monitor, disk space, clock).
                2. {target}
                3. Ask whether to go on. Then connect what is missing, cool the camera and unpark the mount.
                4. Prepare the sequence: one of my target templates (list_target_templates) if there are any, otherwise propose filters, exposure time and count and let me confirm them. Show the finished sequence in short.
                5. Start it only after my yes, then check with get_events and get_recent_images that the first frame is good.

                Ask before every step that moves the mount or the dome, switches power or changes the sequence. When something fails, stop, say why and what I can do.
                """;
        });

    public static McpPrompt MorningReport { get; } = new(
        "morning_report",
        "Morning report",
        "What the night brought: frames, quality, problems and the state the observatory is in now.",
        [],
        ControlsHardware: false,
        _ =>
            """
            Give me the report of last night's imaging session. Answer in the language I use with you. Only read, change nothing.

            Use get_session_summary, get_events, get_sequence, get_guider_report and get_status; look into read_log and list_guide_incidents only where something went wrong.

            1. First line: did the night work out, and is the observatory safe now (mount parked, dome closed, camera warm)?
            2. Per target: frames and total exposure per filter, and how HFR, star count and guiding developed.
            3. Problems: what happened when, the likely cause, and what I should do before the next night.

            Keep it short. If data is missing, for example because pins was restarted, say so instead of guessing.
            """);
}
