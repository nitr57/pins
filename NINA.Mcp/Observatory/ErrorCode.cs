// SPDX-License-Identifier: MPL-2.0

namespace NINA.Mcp.Observatory;

/// <summary>Why a call failed. Clients see the snake_case name, see <see cref="ErrorCodes"/>.</summary>
public enum ErrorCode {

    /// <summary>The operation was tried and did not work.</summary>
    Failed,

    InvalidArgument,

    /// <summary>No filter, sequence, driver, job, ... of that name.</summary>
    NotFound,

    NotConnected,

    /// <summary>The device or the profile cannot do this at all.</summary>
    NotSupported,

    /// <summary>Something has to be done first, e.g. unparking the mount.</summary>
    WrongState,

    Busy,

    /// <summary>secure_observatory holds the devices: unlike <see cref="Busy"/> nothing to wait for and repeat.</summary>
    Held,

    SequenceRunning,

    ConfirmationRequired,

    Declined,

    Cancelled,

    Internal
}

public static class ErrorCodes {

    /// <summary>The name clients see.</summary>
    public static string ToName(ErrorCode code) {
        return code switch {
            ErrorCode.InvalidArgument => "invalid_argument",
            ErrorCode.NotFound => "not_found",
            ErrorCode.NotConnected => "not_connected",
            ErrorCode.NotSupported => "not_supported",
            ErrorCode.WrongState => "wrong_state",
            ErrorCode.Busy => "busy",
            ErrorCode.Held => "held",
            ErrorCode.SequenceRunning => "sequence_running",
            ErrorCode.ConfirmationRequired => "confirmation_required",
            ErrorCode.Declined => "declined",
            ErrorCode.Cancelled => "cancelled",
            ErrorCode.Internal => "internal_error",
            _ => "failed"
        };
    }

    /// <summary>What to do about it. The reason of the single failure may say more.</summary>
    public static string ActionFor(ErrorCode code) {
        return code switch {
            ErrorCode.InvalidArgument => "Correct the arguments and repeat the call.",
            ErrorCode.NotFound => "Read the list the name comes from again and repeat the call with a name from it.",
            ErrorCode.NotConnected => "Connect the device with connect_device; if that fails, the user checks power and cable.",
            ErrorCode.NotSupported => "This setup cannot do it: tell the user, do not repeat the call.",
            ErrorCode.WrongState => "Do the step the reason names first, then repeat the call.",
            ErrorCode.Busy => "Wait until get_status or list_jobs shows it idle, then repeat the call.",
            ErrorCode.Held => "Leave the devices alone while the observatory is being secured; repeat the call only if the user asks for it.",
            ErrorCode.SequenceRunning => "Wait for the sequence, or stop it with stop_sequence if the user wants that.",
            ErrorCode.ConfirmationRequired => "Ask the user; only after a yes repeat the same call with confirm: true, and with the plan id if the message names one.",
            ErrorCode.Declined => "Do not repeat the call unless the user asks for it.",
            ErrorCode.Cancelled => "Repeat the call only if the user still wants it.",
            ErrorCode.Internal => "Tell the user; read_log has the details.",
            _ => "Look for the cause with read_log and check get_status before trying again."
        };
    }
}
