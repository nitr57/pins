// SPDX-License-Identifier: MPL-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using NINA.Mcp.Protocol;
using NINA.Mcp.Test.Fakes;
using NINA.Mcp.Tools;
using NINA.Mcp.Transport;
using NUnit.Framework;
using System.Net;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Test;

/// <summary>Progress, cancelling a request and the limits of one client, over a real HTTP connection.</summary>
[TestFixture]
public class TransportProgressTests {

    private ProtocolTestServer server = null!;
    private TaskCompletionSource release = null!;
    private int started;
    private int cancelled;

    [SetUp]
    public async Task SetUp() {
        release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        started = 0;
        cancelled = 0;

        var slow = new ProtocolFakeTool("slow", ToolAnnotations.Query, async (_, context, token) => {
            Interlocked.Increment(ref started);
            context.ReportActivity?.Invoke("Slew to M31");

            try {
                await release.Task.WaitAsync(token);
            } catch (OperationCanceledException) {
                Interlocked.Increment(ref cancelled);
                throw;
            }

            return ToolCallResult.Success("done");
        });

        // Like a tool that waits for a job: a cancelled wait returns the job's state.
        var job = new ProtocolFakeTool("job", ToolAnnotations.Query, async (_, _, token) => {
            Interlocked.Increment(ref started);
            await release.Task.WaitAsync(token).ContinueWith(_ => { }, TaskScheduler.Default);
            Interlocked.Increment(ref cancelled);

            return ToolCallResult.Success("still running");
        });

        server = await ProtocolTestServer.StartAsync(
            new McpServerOptions { ProgressInterval = TimeSpan.FromMilliseconds(50) },
            [slow, job, new ProtocolFakeTool("stop_all", ToolAnnotations.Stop), new ProtocolFakeTool("secure_observatory", ToolAnnotations.Hardware)]);
    }

    [TearDown]
    public async Task TearDown() {
        release.TrySetResult();
        await server.DisposeAsync();
    }

    private static string Call(string id, string tool = "slow", string meta = "{}") {
        return $$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"tools/call","params":{"name":"{{{tool}}}","_meta":{{{meta}}}}}""";
    }

    private static async Task<List<JsonNode>> EventsAsync(HttpResponseMessage response) {
        return (await response.Content.ReadAsStringAsync())
            .Split('\n')
            .Where(line => line.StartsWith("data: ", StringComparison.Ordinal))
            .Select(line => JsonNode.Parse(line["data: ".Length..])!)
            .ToList();
    }

    private static async Task UntilAsync(Func<bool> condition) {
        for (var i = 0; i < 500 && !condition(); i++) {
            await Task.Delay(10);
        }

        Assert.That(condition(), Is.True);
    }

    [TestCase("\"p1\"")]
    [TestCase("17")]
    public async Task Progress_IsSentUntilTheAnswer(string token) {
        var session = await server.InitializeAsync();
        var call = server.PostAsync(Call("1", meta: $$"""{"progressToken":{{token}}}"""), session);

        await Task.Delay(400);
        release.SetResult();

        using var response = await call;
        var events = await EventsAsync(response);
        var progress = events.SkipLast(1).ToList();

        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/event-stream"));
        Assert.That(progress, Has.Count.GreaterThan(1));
        Assert.That(progress.Select(item => item["method"]!.GetValue<string>()), Has.All.EqualTo("notifications/progress"));
        Assert.That(progress.Select(item => item["params"]!["progressToken"]!.ToJsonString()), Has.All.EqualTo(token));
        Assert.That(progress.Select(item => item["params"]!["progress"]!.GetValue<double>()), Is.Ordered.And.Unique);
        Assert.That(progress[^1]["params"]!["message"]!.GetValue<string>(), Is.EqualTo("Slew to M31"));
        Assert.That(events[^1]["result"]!["content"]![0]!["text"]!.GetValue<string>(), Is.EqualTo("done"));
    }

    [Test]
    public async Task WithoutTokenOrEventStream_TheAnswerIsPlainJson() {
        var session = await server.InitializeAsync();
        var noStream = server.CreatePost(Call("2", meta: """{"progressToken":1}"""), session);

        noStream.Headers.Accept.Clear();
        noStream.Headers.Accept.ParseAdd("application/json");

        var calls = new[] { server.PostAsync(Call("1"), session), server.Client.SendAsync(noStream) };

        await Task.Delay(200);
        release.SetResult();

        foreach (var response in await Task.WhenAll(calls)) {
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("application/json"));
            response.Dispose();
        }
    }

    [TestCase("\"a\"", "{}", "slow")]
    [TestCase("5", "{}", "slow")]
    [TestCase("6", """{"progressToken":1}""", "slow")]
    [TestCase("7", "{}", "job")]
    [TestCase("8", """{"progressToken":1}""", "job")]
    public async Task CancelledNotification_EndsTheWaitWithoutAnAnswer(string id, string meta, string tool) {
        var session = await server.InitializeAsync();
        var call = server.PostAsync(Call(id, tool, meta), session);

        await UntilAsync(() => started == 1);
        await Task.Delay(100);

        using var notification = await CancelAsync(session, id);
        using var response = await call;

        Assert.That(notification.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        Assert.That(cancelled, Is.EqualTo(1));
        Assert.That((await EventsAsync(response)).Where(item => item["result"] is not null || item["error"] is not null), Is.Empty);

        if (meta == "{}") {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        }
    }

    [Test]
    public async Task CancelledNotification_OfAnotherSessionOrId_ChangesNothing() {
        var session = await server.InitializeAsync();
        var stranger = await server.InitializeAsync();
        var call = server.PostAsync(Call("1"), session);

        await UntilAsync(() => started == 1);

        (await CancelAsync(stranger, "1")).Dispose();
        (await CancelAsync(session, "\"1\"")).Dispose();
        (await CancelAsync(session, "{}")).Dispose();
        release.SetResult();

        using var response = await call;

        Assert.That(cancelled, Is.Zero);
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("done"));
    }

    [Test]
    public async Task TooManyRequests_AreRefused_ButEmergenciesAreAnswered_AndOthersAreNotAffected() {
        var session = await server.InitializeAsync();
        var other = await server.InitializeAsync();
        var calls = Enumerable.Range(1, McpRequests.MaxOpen).Select(id => server.PostAsync(Call(id.ToString()), session)).ToList();

        await UntilAsync(() => started == McpRequests.MaxOpen);

        using var refused = await server.PostAsync(Call("99"), session);
        using var stop = await server.PostAsync(Call("100", "stop_all"), session);
        using var secure = await server.PostAsync(Call("101", "secure_observatory"), session);
        using var foreign = await server.PostAsync("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", other);

        var error = JsonNode.Parse(await refused.Content.ReadAsStringAsync())!;

        Assert.That(error["id"]!.GetValue<int>(), Is.EqualTo(99));
        Assert.That(error["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpcErrorCodes.TooManyRequests));
        Assert.That(await stop.Content.ReadAsStringAsync(), Does.Contain("\"isError\":false"));
        Assert.That(await secure.Content.ReadAsStringAsync(), Does.Contain("\"isError\":false"));
        Assert.That(await foreign.Content.ReadAsStringAsync(), Does.Contain("\"result\""));

        release.SetResult();

        foreach (var response in await Task.WhenAll(calls)) {
            response.Dispose();
        }

        using var again = await server.PostAsync(Call("1"), session);

        Assert.That(await again.Content.ReadAsStringAsync(), Does.Contain("done"));
    }

    // ----- The queue of one stream, with a client that does not read -----

    [Test]
    public async Task SlowClient_FillsOnlyItsQueue_AndIsDroppedAfterTheTimeout() {
        var context = new DefaultHttpContext();
        var lifetime = new Lifetime();

        context.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
        var body = new StuckStream();

        context.Response.Body = body;

        var stream = new McpEventStream(context, TimeSpan.FromSeconds(1));
        var message = new JsonObject { ["method"] = "notifications/progress" };

        // The writer has to hold the first message before the queue is filled: taking it later would free a place.
        Assert.That(stream.TrySend((JsonObject)message.DeepClone()), Is.True);
        await body.Writing.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var accepted = Enumerable.Range(0, 1000).Count(_ => stream.TrySend((JsonObject)message.DeepClone()));

        Assert.That(accepted, Is.EqualTo(McpEventStream.Capacity), "one is being written, the rest waits or is dropped");
        Assert.ThrowsAsync(Is.InstanceOf<OperationCanceledException>(), () => stream.SendAsync(message));

        await stream.CompleteAsync();

        Assert.That(lifetime.RequestAborted.IsCancellationRequested, Is.True);
    }

    // One message and a batch: a request counts as open until its plain JSON answer is written, which ends after the timeout.
    [TestCase(false)]
    [TestCase(true)]
    public async Task SlowClient_KeepsItsRequestOpen_UntilTheAnswerIsWrittenOrTimesOut(bool batch) {
        var options = new McpServerOptions { StreamWriteTimeout = TimeSpan.FromSeconds(2) };

        await using var slowServer = await ProtocolTestServer.StartAsync(options);

        var version = batch ? McpProtocolVersions.Oldest : ProtocolTestServer.LatestVersion;
        var session = slowServer.Services.GetRequiredService<McpSessionStore>().Create(version);
        var ping = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";
        var body = new StuckStream();
        var context = new DefaultHttpContext();
        var lifetime = new Lifetime();

        context.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
        context.Request.Method = "POST";
        context.Request.ContentType = "application/json";
        context.Request.Headers["Mcp-Session-Id"] = session.Id;
        context.Request.Headers["MCP-Protocol-Version"] = version;
        context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(batch ? $"[{ping},{ping.Replace("1,", "2,")}]" : ping));
        context.Response.Body = body;

        var post = slowServer.Services.GetRequiredService<McpHttpEndpoint>().HandlePostAsync(context);

        await body.Writing.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(session.Requests.OpenCount, Is.EqualTo(batch ? 2 : 1));

        await post.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(session.Requests.OpenCount, Is.Zero);
        Assert.That(lifetime.RequestAborted.IsCancellationRequested, Is.True, "the connection is dropped");
    }

    private Task<HttpResponseMessage> CancelAsync(string session, string id) {
        return server.PostAsync($$$"""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":{{{id}}}}}""", session);
    }

    private sealed class Lifetime : IHttpRequestLifetimeFeature {

        private readonly CancellationTokenSource source = new();

        public CancellationToken RequestAborted {
            get => source.Token;
            set => throw new NotSupportedException();
        }

        public void Abort() {
            source.Cancel();
        }
    }

    private sealed class StuckStream : MemoryStream {

        public TaskCompletionSource Writing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) {
            Writing.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }
}
