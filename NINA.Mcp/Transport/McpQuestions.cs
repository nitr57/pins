// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Protocol;
using NINA.Mcp.Tools;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Transport;

/// <summary>
/// The questions of one session that wait for the user (<c>elicitation/create</c>). The question goes out on the event stream
/// of the tool call, the answer comes in with a POST of its own.
/// </summary>
internal sealed class McpQuestions {

    /// <summary>More open questions than a user can overlook mean a client that does not answer.</summary>
    public const int MaxOpen = 4;

    private readonly ConcurrentDictionary<string, TaskCompletionSource<UserAnswer>> open = new(StringComparer.Ordinal);

    private int count;

    public int OpenCount => Volatile.Read(ref count);

    /// <summary>Sends the question and waits for the answer, at most <paramref name="timeout"/>.</summary>
    public async Task<UserAnswer> AskAsync(
        string question,
        Func<JsonObject, Task> sendAsync,
        Func<Task> keepAliveAsync,
        TimeSpan keepAliveInterval,
        TimeSpan timeout,
        CancellationToken cancellationToken) {
        if (Interlocked.Increment(ref count) > MaxOpen) {
            Interlocked.Decrement(ref count);
            return UserAnswer.None;
        }

        var id = "pins-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var answer = new TaskCompletionSource<UserAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);

        open[id] = answer;

        try {
            await sendAsync(Request(id, question)).ConfigureAwait(false);

            using var expired = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(expired.Token, cancellationToken);

            while (true) {
                try {
                    return await answer.Task.WaitAsync(keepAliveInterval, linked.Token).ConfigureAwait(false);
                } catch (TimeoutException) {
                    // Proxies and phones drop a silent connection.
                    await keepAliveAsync().ConfigureAwait(false);
                } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
                    return UserAnswer.None;
                }
            }
        } finally {
            open.TryRemove(id, out _);
            Interlocked.Decrement(ref count);
        }
    }

    /// <summary>Takes a JSON-RPC response of the client. False when it answers none of this session's questions.</summary>
    public bool TryAnswer(JsonElement message) {
        if (message.ValueKind != JsonValueKind.Object
            || message.TryGetProperty("method", out _)
            || !message.TryGetProperty("id", out var id)
            || id.ValueKind != JsonValueKind.String
            || !open.TryRemove(id.GetString()!, out var answer)) {
            return false;
        }

        return answer.TrySetResult(Read(message));
    }

    private static UserAnswer Read(JsonElement message) {
        if (!message.TryGetProperty("result", out var result)
            || result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("action", out var action)
            || action.ValueKind != JsonValueKind.String) {
            return UserAnswer.None;
        }

        return action.GetString() switch {
            "accept" => UserAnswer.Accepted,
            "decline" => UserAnswer.Declined,
            _ => UserAnswer.None
        };
    }

    /// <summary>A form without fields: accepting it is the yes.</summary>
    private static JsonObject Request(string id, string question) {
        return new JsonObject {
            ["jsonrpc"] = JsonRpc.Version,
            ["id"] = id,
            ["method"] = "elicitation/create",
            ["params"] = new JsonObject {
                ["message"] = question,
                ["requestedSchema"] = new JsonObject {
                    ["type"] = "object",
                    ["properties"] = new JsonObject()
                }
            }
        };
    }
}
