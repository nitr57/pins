// SPDX-License-Identifier: MPL-2.0

using NINA.Core.Utility;
using System.Runtime.CompilerServices;

namespace NINA.Mcp.Adapter;

/// <summary>The rights set in Touch-N-Stars or by the PINS_MCP_* variables, see <see cref="McpSettings"/>.</summary>
internal sealed class McpSettingsAccess : IMcpAccess {

    // Every change of the settings is a new state, which gives one McpAccess.
    private readonly ConditionalWeakTable<McpSettingsState, McpAccess> accessOf = [];

    private readonly McpSettings settings;

    public McpSettingsAccess() : this(McpSettings.Instance) {
    }

    internal McpSettingsAccess(McpSettings settings) {
        this.settings = settings;
    }

    public McpAccess Current =>
        accessOf.GetValue(settings.Current, static state => new McpAccess(state.Enabled, !state.Control, state.TokenHash));
}
