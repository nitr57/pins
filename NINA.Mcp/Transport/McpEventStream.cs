// SPDX-License-Identifier: MPL-2.0

using Microsoft.AspNetCore.Http;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace NINA.Mcp.Transport;

/// <summary>
/// The event stream (SSE) of one request. Starts with the first message; until then the response can still become plain JSON.
/// </summary>
/// <remarks>
/// Messages go through a bounded queue that one writer empties. A client that reads slowly therefore never holds more than
/// <see cref="Capacity"/> messages in memory and never blocks a tool: progress is dropped while the queue is full, and a write
/// that takes longer than the timeout ends the connection.
/// </remarks>
internal sealed class McpEventStream {

    public const string ContentType = "text/event-stream";

    public const int Capacity = 16;

    private readonly HttpContext context;
    private readonly TimeSpan writeTimeout;
    private readonly object gate = new();
    private readonly Channel<byte[]> queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(Capacity) {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait
    });

    private Task? writer;

    public McpEventStream(HttpContext context, TimeSpan writeTimeout) {
        this.context = context;
        this.writeTimeout = writeTimeout;
    }

    public bool Started {
        get {
            lock (gate) {
                return writer is not null;
            }
        }
    }

    /// <summary>Queues a message that has to arrive; waits while the queue is full.</summary>
    /// <exception cref="OperationCanceledException">The connection is gone.</exception>
    public async Task SendAsync(JsonObject message) {
        Start();

        try {
            await queue.Writer.WriteAsync(Event(message), context.RequestAborted).ConfigureAwait(false);
        } catch (ChannelClosedException) {
            throw new OperationCanceledException("The event stream has ended.");
        }
    }

    /// <summary>Queues a message the client can do without; false when it was dropped.</summary>
    public bool TrySend(JsonObject message) {
        Start();

        return queue.Writer.TryWrite(Event(message));
    }

    /// <summary>A comment, which clients ignore: proxies and phones drop a silent connection.</summary>
    public void KeepAlive() {
        Start();
        queue.Writer.TryWrite(": waiting for the user\n\n"u8.ToArray());
    }

    /// <summary>Sends what is queued and ends the stream.</summary>
    public async Task CompleteAsync() {
        Task? running;

        lock (gate) {
            running = writer;
        }

        queue.Writer.TryComplete();

        if (running is not null) {
            await running.ConfigureAwait(false);
        }
    }

    private void Start() {
        lock (gate) {
            if (writer is not null) {
                return;
            }

            var response = context.Response;

            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = ContentType;
            response.Headers.CacheControl = "no-cache";

            writer = Task.Run(WriteAsync);
        }
    }

    private async Task WriteAsync() {
        try {
            await foreach (var bytes in queue.Reader.ReadAllAsync(context.RequestAborted).ConfigureAwait(false)) {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);

                limit.CancelAfter(writeTimeout);

                await context.Response.Body.WriteAsync(bytes, limit.Token).ConfigureAwait(false);
                await context.Response.Body.FlushAsync(limit.Token).ConfigureAwait(false);
            }
        } catch (Exception ex) when (ex is OperationCanceledException or IOException) {
            // Gone, or too slow: the client connects again and asks get_job.
            context.Abort();
        } finally {
            queue.Writer.TryComplete();
        }
    }

    private static byte[] Event(JsonObject message) {
        // The JSON has no line breaks, so it is one data line.
        return [.. "event: message\ndata: "u8, .. McpHttpEndpoint.Serialize(message), .. "\n\n"u8];
    }
}
