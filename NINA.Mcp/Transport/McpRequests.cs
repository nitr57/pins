// SPDX-License-Identifier: MPL-2.0

using System.Text.Json;

namespace NINA.Mcp.Transport;

/// <summary>
/// The requests of one session that are being answered: lets <c>notifications/cancelled</c> end one, and limits how many a
/// client can have open, so that it can't pile up work and memory.
/// </summary>
internal sealed class McpRequests {

    public const int MaxOpen = 16;

    private readonly object gate = new();
    private readonly Dictionary<string, OpenRequest> cancellable = new(StringComparer.Ordinal);

    private int count;

    public int OpenCount {
        get {
            lock (gate) {
                return count;
            }
        }
    }

    /// <summary>
    /// Registers a request until it is disposed; null when the session has too many open. <paramref name="always"/> admits it
    /// anyway: a stop must get through.
    /// </summary>
    public OpenRequest? TryBegin(JsonElement message, bool always, CancellationToken aborted) {
        lock (gate) {
            if (count >= MaxOpen && !always) {
                return null;
            }

            count++;

            var key = message.TryGetProperty("id", out var id) ? KeyOf(id) : null;
            var request = new OpenRequest(this, key, aborted);

            if (key is not null) {
                // An id that is used twice at the same time cancels the first one only.
                cancellable.TryAdd(key, request);
            }

            return request;
        }
    }

    /// <summary>Handles <c>notifications/cancelled</c>. False when the message is something else.</summary>
    public bool TryCancel(JsonElement message) {
        if (message.ValueKind != JsonValueKind.Object
            || message.TryGetProperty("id", out _)
            || !message.TryGetProperty("method", out var method)
            || method.ValueKind != JsonValueKind.String
            || !method.ValueEquals("notifications/cancelled")) {
            return false;
        }

        if (message.TryGetProperty("params", out var parameters)
            && parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("requestId", out var id)
            && KeyOf(id) is { } key) {
            OpenRequest? request;

            lock (gate) {
                cancellable.TryGetValue(key, out request);
            }

            // Unknown: it has just been answered, which the protocol expects to happen.
            request?.Cancel();
        }

        return true;
    }

    private void End(OpenRequest request) {
        lock (gate) {
            count--;

            if (request.Key is not null && cancellable.GetValueOrDefault(request.Key) == request) {
                cancellable.Remove(request.Key);
            }
        }
    }

    private static string? KeyOf(JsonElement id) {
        return id.ValueKind switch {
            JsonValueKind.String => "s" + id.GetString(),
            JsonValueKind.Number => "n" + id.GetRawText(),
            _ => null
        };
    }

    /// <summary>The registered requests of one HTTP request, several for a batch. Disposed once the answer is written.</summary>
    internal sealed class OpenRequests : IDisposable {

        private readonly List<OpenRequest> requests = [];

        // The messages of a batch register concurrently.
        public void Add(OpenRequest request) {
            lock (requests) {
                requests.Add(request);
            }
        }

        public void Dispose() {
            lock (requests) {
                foreach (var request in requests) {
                    request.Dispose();
                }
            }
        }
    }

    internal sealed class OpenRequest : IDisposable {

        private readonly McpRequests owner;
        private readonly CancellationTokenSource source;
        private readonly object gate = new();

        private bool disposed;

        internal OpenRequest(McpRequests owner, string? key, CancellationToken aborted) {
            this.owner = owner;
            Key = key;
            source = CancellationTokenSource.CreateLinkedTokenSource(aborted);
            Token = source.Token;
        }

        internal string? Key { get; }

        /// <summary>Cancelled when the client cancels the request or drops the connection.</summary>
        public CancellationToken Token { get; }

        internal void Cancel() {
            lock (gate) {
                if (disposed) {
                    return;
                }
            }

            try {
                source.Cancel();
            } catch (ObjectDisposedException) {
                // Answered in the same moment.
            }
        }

        public void Dispose() {
            lock (gate) {
                if (disposed) {
                    return;
                }

                disposed = true;
            }

            owner.End(this);
            source.Dispose();
        }
    }
}
