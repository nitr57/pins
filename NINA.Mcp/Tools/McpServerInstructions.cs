// SPDX-License-Identifier: MPL-2.0

namespace NINA.Mcp.Tools;

/// <summary>The <c>instructions</c> text the server returns from <c>initialize</c>. Registered in DI by the tool catalog.</summary>
/// <param name="ReadOnlyNote">Added in read-only mode: what the smaller set of tools means.</param>
public sealed record McpServerInstructions(string Text, string ReadOnlyNote = "") {

    public string For(bool readOnly) {
        return readOnly ? Text + ReadOnlyNote : Text;
    }
}
