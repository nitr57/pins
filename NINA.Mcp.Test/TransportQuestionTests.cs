// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Test.Fakes;
using NINA.Mcp.Tools;
using NUnit.Framework;
using System.Net;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Test;

/// <summary>Questions to the user (elicitation) over a real HTTP connection: out on the call's event stream, back with a POST.</summary>
[TestFixture]
public class TransportQuestionTests {

    private const string Call = """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"risky","arguments":{}}}""";

    private ProtocolTestServer server = null!;

    [TearDown]
    public async Task TearDown() {
        await server.DisposeAsync();
    }

    private async Task StartAsync(TimeSpan? timeout = null, IMcpAccess? access = null) {
        var tool = new ProtocolFakeTool("risky", ToolAnnotations.Hardware, async (_, context, token) => {
            var answer = context.AskUser is null ? "cannot ask" : (await context.AskUser("Really?", token)).ToString();

            return ToolCallResult.Success(answer);
        });

        server = await ProtocolTestServer.StartAsync(new McpServerOptions { QuestionTimeout = timeout ?? TimeSpan.FromSeconds(20) }, [tool], access: access);
    }

    private async Task<string> InitializeAsync(string elicitation = "{}", string version = "2025-11-25") {
        var body = ProtocolTestServer.InitializeBody(version)
            .Replace("\"capabilities\":{}", "\"capabilities\":{\"elicitation\":" + elicitation + "}");

        using var response = await server.PostAsync(body);

        return response.Headers.GetValues("Mcp-Session-Id").Single();
    }

    private async Task<StreamReader> CallAsync(string session) {
        var response = await server.Client.SendAsync(server.CreatePost(Call, session), HttpCompletionOption.ResponseHeadersRead);

        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/event-stream"));

        return new StreamReader(await response.Content.ReadAsStreamAsync());
    }

    private static async Task<JsonNode> ReadEventAsync(StreamReader stream) {
        while (await stream.ReadLineAsync() is { } line) {
            if (line.StartsWith("data: ", StringComparison.Ordinal)) {
                return JsonNode.Parse(line["data: ".Length..])!;
            }
        }

        throw new EndOfStreamException();
    }

    private static string Text(JsonNode response) {
        return response["result"]!["content"]![0]!["text"]!.GetValue<string>();
    }

    private Task<HttpResponseMessage> AnswerAsync(string session, JsonNode question, string body) {
        return server.PostAsync("""{"jsonrpc":"2.0","id":ID,BODY}""".Replace("ID", question["id"]!.ToJsonString()).Replace("BODY", body), session);
    }

    [TestCase("\"result\":{\"action\":\"accept\",\"content\":{}}", "Accepted")]
    [TestCase("\"result\":{\"action\":\"decline\"}", "Declined")]
    [TestCase("\"result\":{\"action\":\"cancel\"}", "None")]
    [TestCase("\"result\":{\"action\":true}", "None")]
    [TestCase("\"error\":{\"code\":-32601,\"message\":\"no\"}", "None")]
    public async Task Question_GoesOut_AndTheAnswerEndsTheCall(string answer, string expected) {
        await StartAsync();

        var session = await InitializeAsync();
        using var stream = await CallAsync(session);
        var question = await ReadEventAsync(stream);

        Assert.That(question["method"]!.GetValue<string>(), Is.EqualTo("elicitation/create"));
        Assert.That(question["params"]!["message"]!.GetValue<string>(), Is.EqualTo("Really?"));
        Assert.That(question["params"]!["requestedSchema"]!["type"]!.GetValue<string>(), Is.EqualTo("object"));

        using var answered = await AnswerAsync(session, question, answer);
        var result = await ReadEventAsync(stream);

        Assert.That(answered.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        Assert.That(result["id"]!.GetValue<int>(), Is.EqualTo(7));
        Assert.That(Text(result), Is.EqualTo(expected));
        Assert.That(await stream.ReadToEndAsync(), Is.Empty.Or.EqualTo("\n"));
    }

    [Test]
    public async Task AnotherSession_CannotAnswer() {
        await StartAsync();

        var session = await InitializeAsync();
        var stranger = await InitializeAsync();
        using var stream = await CallAsync(session);
        var question = await ReadEventAsync(stream);

        using var foreign = await AnswerAsync(stranger, question, "\"result\":{\"action\":\"accept\"}");
        using var own = await AnswerAsync(session, question, "\"result\":{\"action\":\"decline\"}");

        Assert.That(Text(await ReadEventAsync(stream)), Is.EqualTo("Declined"));
    }

    private sealed class Rights : IMcpAccess {

        public McpAccess Current { get; set; } = new(Enabled: true, ReadOnly: false, TokenHash: null);
    }

    /// <summary>The settings are changed while the question is open; the client is still allowed to answer it.</summary>
    [TestCase(false, true, TestName = "Control taken")]
    [TestCase(false, false, TestName = "Control taken and given back")]
    [TestCase(true, false, TestName = "Nothing changed")]
    public async Task YesAfterTheRightsChanged_DoesNotCount(bool unchanged, bool readOnly) {
        var rights = new Rights();
        await StartAsync(access: rights);

        var session = await InitializeAsync();
        using var stream = await CallAsync(session);
        var question = await ReadEventAsync(stream);

        if (!unchanged) {
            rights.Current = rights.Current with { ReadOnly = true };
            rights.Current = rights.Current with { ReadOnly = readOnly };
        }

        using var answered = await AnswerAsync(session, question, "\"result\":{\"action\":\"accept\"}");

        Assert.That(Text(await ReadEventAsync(stream)), Is.EqualTo(unchanged ? "Accepted" : "Revoked"));
    }

    [Test]
    public async Task NoAnswer_EndsAsNone() {
        await StartAsync(TimeSpan.FromMilliseconds(300));

        using var stream = await CallAsync(await InitializeAsync());
        await ReadEventAsync(stream);

        Assert.That(Text(await ReadEventAsync(stream)), Is.EqualTo("None"));
    }

    [TestCase("""{"url":{}}""", "2025-11-25")]
    [TestCase("null", "2025-11-25")]
    [TestCase("{}", "2025-03-26")]
    public async Task ClientWithoutForms_GetsPlainJson(string elicitation, string version) {
        await StartAsync();

        var session = await InitializeAsync(elicitation, version);
        using var response = await server.PostAsync(Call, session);

        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("application/json"));
        Assert.That(Text(JsonNode.Parse(await response.Content.ReadAsStringAsync())!), Is.EqualTo("cannot ask"));
    }

    [Test]
    public async Task ClientThatAcceptsNoEventStream_GetsPlainJson() {
        await StartAsync();

        var request = server.CreatePost(Call, await InitializeAsync("""{"form":{}}"""));
        request.Headers.Accept.Clear();
        request.Headers.Accept.ParseAdd("application/json");

        using var response = await server.Client.SendAsync(request);

        Assert.That(Text(JsonNode.Parse(await response.Content.ReadAsStringAsync())!), Is.EqualTo("cannot ask"));
    }

    [Test]
    public async Task TooManyOpenQuestions_AreNotAsked() {
        await StartAsync();

        var session = await InitializeAsync();
        var open = new List<StreamReader>();

        for (var i = 0; i < 4; i++) {
            open.Add(await CallAsync(session));
        }

        using var fifth = await server.PostAsync(Call, session);

        Assert.That(Text(JsonNode.Parse(await fifth.Content.ReadAsStringAsync())!), Is.EqualTo("None"));

        open.ForEach(stream => stream.Dispose());
    }
}
