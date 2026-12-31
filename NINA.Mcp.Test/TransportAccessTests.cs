// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Test.Fakes;
using NINA.Mcp.Tools;
using NUnit.Framework;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Test;

/// <summary>Rights that change while the server runs, as Touch-N-Stars changes them.</summary>
[TestFixture]
public class TransportAccessTests {

    private const string List = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";
    private const string Slew = """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"slew"}}""";

    private readonly Rights rights = new();

    private ProtocolTestServer server = null!;

    [SetUp]
    public async Task SetUp() {
        rights.Current = new McpAccess(Enabled: true, ReadOnly: true, TokenHash: null);
        server = await ProtocolTestServer.StartAsync(
            tools: [new ProtocolFakeTool("get_status", ToolAnnotations.Query), new ProtocolFakeTool("slew", ToolAnnotations.Hardware)],
            access: rights);
    }

    [TearDown]
    public async Task TearDown() {
        await server.DisposeAsync();
    }

    private async Task<string> TextAsync(string body, string session) {
        using var response = await server.PostAsync(body, session);

        return await response.Content.ReadAsStringAsync();
    }

    [Test]
    public async Task Control_CanBeGivenAndTakenInARunningSession() {
        var session = await server.InitializeAsync();

        Assert.That(await TextAsync(List, session), Does.Not.Contain("slew"));
        Assert.That(JsonNode.Parse(await TextAsync(Slew, session))!["error"], Is.Not.Null);

        rights.Current = rights.Current with { ReadOnly = false };

        Assert.That(await TextAsync(List, session), Does.Contain("slew"));
        Assert.That(JsonNode.Parse(await TextAsync(Slew, session))!["result"], Is.Not.Null);

        rights.Current = rights.Current with { ReadOnly = true };

        Assert.That(JsonNode.Parse(await TextAsync(Slew, session))!["error"], Is.Not.Null);
    }

    [Test]
    public async Task SwitchedOff_AnswersWith404_AndComesBack() {
        var session = await server.InitializeAsync();

        rights.Current = rights.Current with { Enabled = false };

        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Get, HttpMethod.Delete }) {
            using var response = await server.Client.SendAsync(new HttpRequestMessage(method, server.Endpoint));

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.Empty);
        }

        rights.Current = rights.Current with { Enabled = true };

        Assert.That(await TextAsync(List, session), Does.Contain("get_status"));
    }

    [Test]
    public async Task NewToken_LocksOutAnOpenSession() {
        var session = await server.InitializeAsync();

        rights.Current = rights.Current with { TokenHash = SHA256.HashData(Encoding.UTF8.GetBytes("new")) };

        using var without = await server.PostAsync(List, session);

        var request = server.CreatePost(List, session);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "new");

        using var with = await server.Client.SendAsync(request);

        Assert.That(without.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(with.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    private sealed class Rights : IMcpAccess {

        public McpAccess Current { get; set; } = null!;
    }
}
