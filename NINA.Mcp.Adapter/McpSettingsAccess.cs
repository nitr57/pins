// SPDX-License-Identifier: MPL-2.0

using NINA.Core.Utility;

namespace NINA.Mcp.Adapter;

/// <summary>The rights set in Touch-N-Stars or by the PINS_MCP_* variables, see <see cref="McpSettings"/>.</summary>
internal sealed class McpSettingsAccess : IMcpAccess {

    public McpAccess Current {
        get {
            var state = McpSettings.Instance.Current;

            return new McpAccess(state.Enabled, !state.Control, state.TokenHash);
        }
    }
}
