// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Tools;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Protocol;

/// <summary>What the server can send to the client while it answers a request. Each member is null when this client can't take it.</summary>
public sealed record McpClientLink {

    public static McpClientLink None { get; } = new();

    /// <summary>Shows the user a yes/no question.</summary>
    public Func<string, CancellationToken, Task<UserAnswer>>? AskUser { get; init; }

    /// <summary>Sends a notification that may get lost, e.g. progress. Never blocks.</summary>
    public Action<JsonObject>? Notify { get; init; }
}
