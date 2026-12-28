// SPDX-License-Identifier: MPL-2.0

namespace NINA.Mcp.Tools;

/// <summary>How the user answered a question the client showed.</summary>
public enum UserAnswer {
    Accepted,

    Declined,

    /// <summary>Dismissed, not answered in time, or the client could not show the question.</summary>
    None
}
