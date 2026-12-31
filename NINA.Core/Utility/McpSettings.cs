#region "copyright"

/*
    Copyright © 2025 the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NINA.Core.Utility {

    /// <summary>What the MCP server allows right now, and which part of it an environment variable decides.</summary>
    public sealed record McpSettingsState {
        public bool Enabled { get; init; }

        /// <summary>Clients may control the observatory; otherwise they can only read and stop.</summary>
        public bool Control { get; init; }

        public bool HasToken => TokenHash != null;

        /// <summary>SHA-256 of the token every request needs; null when none is set.</summary>
        public byte[] TokenHash { get; init; }

        /// <summary>When the token was created here; null for one from the environment.</summary>
        public DateTimeOffset? TokenCreated { get; init; }

        public bool EnabledFromEnvironment { get; init; }

        public bool ControlFromEnvironment { get; init; }

        public bool TokenFromEnvironment { get; init; }

        /// <summary>The settings file can't be read. The server stays off until the settings are saved again.</summary>
        public bool Broken { get; init; }
    }

    /// <summary>
    /// The settings of the MCP server that can be changed while pins runs. They live here because both the server (NINA.Mcp,
    /// through its adapter) and the Touch-N-Stars plugin need them. The PINS_MCP_* variables win over them, one by one. No
    /// MCP tool reaches them, so a client can't change its own rights.
    /// </summary>
    /// <remarks>
    /// Control needs a token in any case, unless PINS_MCP_READONLY=0 says otherwise. Without a file and with the same
    /// variables the result is that of McpServerOptions.FromEnvironment, i.e. pins without these settings.
    /// </remarks>
    public sealed class McpSettings {
        private static readonly Lazy<McpSettings> LazyInstance = new(() =>
            new McpSettings(Path.Combine(CoreUtil.APPLICATIONTEMPPATH, "mcp-settings.json"), Environment.GetEnvironmentVariable));

        private readonly string file;
        private readonly bool? enabledVariable;
        private readonly bool? readOnlyVariable;
        private readonly byte[] tokenVariable;
        private readonly object gate = new();
        private Stored stored;
        private volatile McpSettingsState current;

        /// <summary>For tests: settings in their own file with their own variables.</summary>
        public McpSettings(string file, Func<string, string> getVariable) {
            this.file = file;
            enabledVariable = ParseBool(getVariable("PINS_MCP_ENABLED"));
            readOnlyVariable = ParseBool(getVariable("PINS_MCP_READONLY"));
            string token = getVariable("PINS_MCP_TOKEN");
            tokenVariable = string.IsNullOrWhiteSpace(token) ? null : Hash(token.Trim());
            stored = Load();
            current = Resolve(stored);
        }

        public static McpSettings Instance => LazyInstance.Value;

        /// <summary>Cheap: asked for every request.</summary>
        public McpSettingsState Current => current;

        /// <summary>Changes what is not null.</summary>
        /// <exception cref="InvalidOperationException">An environment variable decides it, or control has no token.</exception>
        /// <exception cref="IOException">The file can't be written; nothing has changed.</exception>
        public McpSettingsState Set(bool? enabled, bool? control) {
            lock (gate) {
                if (enabled != null && current.EnabledFromEnvironment) {
                    throw new InvalidOperationException("PINS_MCP_ENABLED decides whether the MCP server runs.");
                }
                if (control != null && current.ControlFromEnvironment) {
                    throw new InvalidOperationException("PINS_MCP_READONLY decides what MCP clients may do.");
                }
                if (control == true && !current.HasToken) {
                    throw new InvalidOperationException("Control needs a token: create one first.");
                }
                return Save(stored with { Enabled = enabled ?? stored.Enabled, Control = control ?? stored.Control });
            }
        }

        /// <summary>Creates a token, which replaces the last one. It is returned only here; the file has its hash.</summary>
        /// <exception cref="InvalidOperationException">PINS_MCP_TOKEN sets the token.</exception>
        /// <exception cref="IOException">The file can't be written; nothing has changed.</exception>
        public string CreateToken() {
            lock (gate) {
                RequireOwnToken();
                string token = "pins-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
                Save(stored with { TokenHash = Convert.ToHexStringLower(Hash(token)), TokenCreated = DateTimeOffset.Now });
                return token;
            }
        }

        /// <summary>Removes the token and with it the right to control, also for a token created later.</summary>
        /// <exception cref="InvalidOperationException">PINS_MCP_TOKEN sets the token.</exception>
        /// <exception cref="IOException">The file can't be written; nothing has changed.</exception>
        public McpSettingsState RemoveToken() {
            lock (gate) {
                RequireOwnToken();
                return Save(stored with { TokenHash = null, TokenCreated = null, Control = false });
            }
        }

        private void RequireOwnToken() {
            if (current.TokenFromEnvironment) {
                throw new InvalidOperationException("PINS_MCP_TOKEN sets the token.");
            }
        }

        private sealed record Stored {
            public bool? Enabled { get; init; }
            public bool? Control { get; init; }
            public string TokenHash { get; init; }
            public DateTimeOffset? TokenCreated { get; init; }
            internal bool Broken { get; init; }
        }

        private McpSettingsState Resolve(Stored settings) {
            byte[] tokenHash = tokenVariable ?? (settings.TokenHash == null ? null : Convert.FromHexString(settings.TokenHash));
            bool control = readOnlyVariable is { } readOnly
                ? !readOnly
                // Whoever set the variable for the token got control with it before there were settings.
                : tokenHash != null && (settings.Control ?? tokenVariable != null);

            return new McpSettingsState {
                Enabled = enabledVariable ?? (!settings.Broken && (settings.Enabled ?? true)),
                Control = control,
                TokenHash = tokenHash,
                TokenCreated = tokenVariable == null ? settings.TokenCreated : null,
                EnabledFromEnvironment = enabledVariable != null,
                ControlFromEnvironment = readOnlyVariable != null,
                TokenFromEnvironment = tokenVariable != null,
                Broken = settings.Broken
            };
        }

        private Stored Load() {
            try {
                if (!File.Exists(file)) {
                    return new Stored();
                }
                var settings = JsonSerializer.Deserialize<Stored>(File.ReadAllText(file)) ?? throw new JsonException("empty");
                if (settings.TokenHash != null && Convert.FromHexString(settings.TokenHash).Length != SHA256.HashSizeInBytes) {
                    throw new FormatException("not a token hash");
                }
                return settings;
            } catch (Exception ex) when (ex is JsonException or FormatException or IOException or UnauthorizedAccessException) {
                // Going on without the token it may hold would open the server to everybody.
                Logger.Error($"MCP: the settings {file} can't be read, so the MCP server stays off: {ex.Message}");
                return new Stored { Broken = true };
            }
        }

        private McpSettingsState Save(Stored settings) {
            settings = settings with { Broken = false };
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temporary = file + ".tmp";
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            try {
                using (var stream = new FileStream(temporary, options)) {
                    JsonSerializer.Serialize(stream, settings);
                    // The box may lose power at any time; an empty file would turn the server off.
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, file, overwrite: true);
            } catch (UnauthorizedAccessException ex) {
                throw new IOException(ex.Message, ex);
            }
            stored = settings;
            current = Resolve(settings);
            Logger.Info($"MCP: settings changed: server {(current.Enabled ? "on" : "off")}, clients may {(current.Control ? "control" : "only read")}, token {(current.HasToken ? "set" : "not set")}");
            return current;
        }

        private static byte[] Hash(string token) {
            return SHA256.HashData(Encoding.UTF8.GetBytes(token));
        }

        /// <summary>Null when it is not set or no yes or no, which then counts as not set.</summary>
        private static bool? ParseBool(string value) {
            return value?.Trim().ToLowerInvariant() switch {
                "1" or "true" or "yes" or "on" => true,
                "0" or "false" or "no" or "off" => false,
                _ => null
            };
        }
    }
}
