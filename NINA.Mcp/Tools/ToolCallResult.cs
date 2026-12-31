// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Observatory;
using NINA.Mcp.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Tools;

/// <summary>
/// Result of a tool call. Serialized by the protocol layer as an MCP <c>CallToolResult</c>:
/// one text content block (<see cref="Text"/>), an image block (<see cref="Image"/>, when set), <c>structuredContent</c> (<see cref="Structured"/>, when set) and <c>isError</c>.
/// </summary>
public sealed class ToolCallResult {

    private ToolCallResult(string text, JsonObject? structured, bool isError) {
        Text = text;
        Structured = structured;
        IsError = isError;
    }

    public string Text { get; }

    public JsonObject? Structured { get; }

    public bool IsError { get; }

    public ToolImage? Image { get; private init; }

    /// <summary>Success with a JSON payload. The text block carries the same JSON for clients without structured content support.</summary>
    public static ToolCallResult Json(object payload) {
        var node = JsonSerializer.SerializeToNode(payload, payload.GetType(), McpJson.Options);

        var structured = node as JsonObject ?? new JsonObject { ["value"] = node };

        // The serializer leaves out null members but keeps the null entries of a property bag.
        RemoveNulls(structured);

        return new ToolCallResult(structured.ToJsonString(McpJson.Options), structured, isError: false);
    }

    private static void RemoveNulls(JsonNode? node) {
        if (node is JsonArray items) {
            foreach (var item in items) {
                RemoveNulls(item);
            }
        } else if (node is JsonObject members) {
            foreach (var (name, value) in members.ToList()) {
                if (value is null) {
                    members.Remove(name);
                } else {
                    RemoveNulls(value);
                }
            }
        }
    }

    /// <summary>As <see cref="Json"/>, with a picture next to the data that describes it.</summary>
    public static ToolCallResult Json(object payload, ToolImage image) {
        var result = Json(payload);

        return new ToolCallResult(result.Text, result.Structured, isError: false) { Image = image };
    }

    /// <summary>Success with plain text only.</summary>
    public static ToolCallResult Success(string text) {
        return new ToolCallResult(text, structured: null, isError: false);
    }

    /// <summary>
    /// Failure the model can react to: <c>{ error: { code, reason, action } }</c>, where action says what to do about it. The
    /// text carries the same, the reason first.
    /// </summary>
    public static ToolCallResult Error(string reason, ErrorCode code = ErrorCode.Failed) {
        var name = ErrorCodes.ToName(code);
        var action = ErrorCodes.ActionFor(code);

        var structured = new JsonObject {
            ["error"] = new JsonObject {
                ["code"] = name,
                ["reason"] = reason,
                ["action"] = action
            }
        };

        return new ToolCallResult($"{reason}\n[{name}] {action}", structured, isError: true);
    }
}

/// <summary>A picture in a tool result.</summary>
public sealed record ToolImage(byte[] Data, string MimeType);
