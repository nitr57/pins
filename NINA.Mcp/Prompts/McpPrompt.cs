// SPDX-License-Identifier: MPL-2.0

namespace NINA.Mcp.Prompts;

/// <summary>One MCP prompt: a ready-made request the user picks in the client.</summary>
/// <param name="ControlsHardware">Asks for tools that are missing in read-only mode, where the prompt is not listed.</param>
/// <param name="Build">The text for the given arguments, which are declared, single-line and not blank.</param>
public sealed record McpPrompt(
    string Name,
    string Title,
    string Description,
    IReadOnlyList<McpPromptArgument> Arguments,
    bool ControlsHardware,
    Func<IReadOnlyDictionary<string, string>, string> Build);

/// <summary>An argument of a prompt. All are optional.</summary>
public sealed record McpPromptArgument(string Name, string Description);
