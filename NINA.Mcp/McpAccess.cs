// SPDX-License-Identifier: MPL-2.0

using System.Security.Cryptography;
using System.Text;

namespace NINA.Mcp;

/// <summary>What clients may do right now.</summary>
/// <param name="Enabled">False: the endpoint answers every request with 404.</param>
/// <param name="ReadOnly">Only query tools and stops are listed and callable.</param>
/// <param name="TokenHash">SHA-256 of the bearer token every request needs; null when none is needed.</param>
public sealed record McpAccess(bool Enabled, bool ReadOnly, byte[]? TokenHash);

/// <summary>Asked anew for every request, so that a host can change the rights while the server runs. Must be cheap.</summary>
public interface IMcpAccess {

    /// <summary>
    /// The same object as long as nobody changed the settings. A user's yes given across a change does not count, also when the
    /// rights were taken and given back meanwhile.
    /// </summary>
    McpAccess Current { get; }
}

/// <summary>The rights of <see cref="McpServerOptions"/>, for a host that does not change them.</summary>
internal sealed class FixedMcpAccess : IMcpAccess {

    public FixedMcpAccess(McpServerOptions options) {
        Current = new McpAccess(
            options.Enabled,
            options.ReadOnly,
            string.IsNullOrEmpty(options.BearerToken) ? null : SHA256.HashData(Encoding.UTF8.GetBytes(options.BearerToken)));
    }

    public McpAccess Current { get; }
}
