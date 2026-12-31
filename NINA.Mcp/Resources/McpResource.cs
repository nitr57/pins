// SPDX-License-Identifier: MPL-2.0

using System.Text.Json.Nodes;

namespace NINA.Mcp.Resources;

/// <summary>One MCP resource: state of pins as JSON that a client can attach to a conversation without calling a tool.</summary>
/// <param name="Read">Reads the current content. Must not block on hardware.</param>
public sealed record McpResource(string Uri, string Name, string Title, string Description, Func<JsonObject> Read) {

    public const string MimeType = "application/json";
}
