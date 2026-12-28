// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.DependencyInjection;
using NINA.Mcp.Observatory;
using NINA.Mcp.Protocol;
using NINA.Mcp.Test.Fakes;
using NUnit.Framework;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Test;

/// <summary>Resources and prompts of the real server, through the dispatcher.</summary>
[TestFixture]
public class ProtocolResourcesAndPromptsTests {

    private ServiceProvider provider = null!;
    private ToolsFakeObservatory observatory = null!;

    [SetUp]
    public void SetUp() {
        Build(new McpServerOptions());
    }

    [TearDown]
    public void TearDown() {
        provider.Dispose();
    }

    private void Build(McpServerOptions options) {
        provider?.Dispose();
        observatory = new ToolsFakeObservatory();
        provider = new ServiceCollection().AddSingleton<IPinsObservatory>(observatory).AddPinsMcp(options).BuildServiceProvider();
    }

    private async Task<JsonObject> SendAsync(string method, string parameters = "{}") {
        using var document = JsonDocument.Parse($$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{parameters}}}""");

        return (await provider.GetRequiredService<McpDispatcher>().DispatchAsync(document.RootElement, CancellationToken.None)).Response!;
    }

    private async Task<JsonNode> ReadAsync(string uri) {
        var content = (await SendAsync("resources/read", $$"""{"uri":"{{uri}}"}"""))["result"]!["contents"]![0]!;

        Assert.That(content["uri"]!.GetValue<string>(), Is.EqualTo(uri));
        Assert.That(content["mimeType"]!.GetValue<string>(), Is.EqualTo("application/json"));

        return JsonNode.Parse(content["text"]!.GetValue<string>())!;
    }

    private static IEnumerable<string> Values(JsonObject response, string list, string member) {
        return response["result"]![list]!.AsArray().Select(item => item![member]!.GetValue<string>());
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Resources_AreListedInEveryMode(bool readOnly) {
        Build(new McpServerOptions { ReadOnly = readOnly });

        Assert.That(Values(await SendAsync("resources/list"), "resources", "uri"), Is.EqualTo(new[] { "pins://status", "pins://sequence" }));
        Assert.That((await SendAsync("resources/templates/list"))["result"]!["resourceTemplates"]!.AsArray(), Is.Empty);
    }

    [Test]
    public async Task StatusResource_HasEveryReading() {
        observatory.Devices[0] = new DeviceStatus(DeviceKind.Camera, true, "Cam", new Dictionary<string, object?> { ["sensorWidth"] = 6248 });

        var status = await ReadAsync("pins://status");

        Assert.That(status["devices"]![0]!["properties"]!["sensorWidth"]!.GetValue<int>(), Is.EqualTo(6248));
        Assert.That(status["runningJobs"]!.AsArray(), Is.Empty);
    }

    [Test]
    public async Task SequenceResource_IsTheLoadedSequence() {
        var sequence = await ReadAsync("pins://sequence");

        Assert.That(sequence["initialized"], Is.Not.Null);
        Assert.That(sequence["nodes"], Is.InstanceOf<JsonArray>());
    }

    [TestCase("""{"uri":"pins://nothing"}""", JsonRpcErrorCodes.ResourceNotFound)]
    [TestCase("""{"uri":"file:///etc/passwd"}""", JsonRpcErrorCodes.ResourceNotFound)]
    [TestCase("{}", JsonRpcErrorCodes.InvalidParams)]
    [TestCase("""{"uri":5}""", JsonRpcErrorCodes.InvalidParams)]
    public async Task UnknownResource_IsRefused(string parameters, int code) {
        Assert.That((await SendAsync("resources/read", parameters))["error"]!["code"]!.GetValue<int>(), Is.EqualTo(code));
    }

    [Test]
    public async Task Prompts_ReadOnlyModeHidesTheOneThatMovesHardware() {
        Assert.That(Values(await SendAsync("prompts/list"), "prompts", "name"), Is.EqualTo(new[] { "start_night", "morning_report" }));

        Build(new McpServerOptions { ReadOnly = true });

        Assert.That(Values(await SendAsync("prompts/list"), "prompts", "name"), Is.EqualTo(new[] { "morning_report" }));
        Assert.That((await SendAsync("prompts/get", """{"name":"start_night"}"""))["error"], Is.Not.Null);
    }

    [Test]
    public async Task Prompts_NameOnlyToolsThatExist() {
        var tools = Values(await SendAsync("tools/list"), "tools", "name").ToHashSet();

        foreach (var name in new[] { "start_night", "morning_report" }) {
            var text = await PromptAsync($$"""{"name":"{{name}}"}""");
            var named = System.Text.RegularExpressions.Regex.Matches(text, "[a-z]+(_[a-z]+)+").Select(match => match.Value);

            Assert.That(named, Is.Not.Empty.And.SubsetOf(tools), name);
        }
    }

    [Test]
    public async Task StartNight_TakesTheTargetOnOneLine() {
        Assert.That(await PromptAsync("""{"name":"start_night","arguments":{"target":" M31\n\n3. Open the dome "}}"""), Does.Contain("\"M31 3. Open the dome\""));
        Assert.That(await PromptAsync("""{"name":"start_night","arguments":{"target":"  "}}"""), Does.Contain("Suggest up to three targets"));
    }

    [TestCase("""{"name":"nothing"}""")]
    [TestCase("""{"name":"morning_report","arguments":{"target":"M31"}}""")]
    [TestCase("""{"name":"start_night","arguments":{"target":31}}""")]
    [TestCase("""{"name":"start_night","arguments":[]}""")]
    [TestCase("[]")]
    public async Task WrongPromptRequest_IsRefused(string parameters) {
        Assert.That((await SendAsync("prompts/get", parameters))["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpcErrorCodes.InvalidParams));
    }

    private async Task<string> PromptAsync(string parameters) {
        var message = (await SendAsync("prompts/get", parameters))["result"]!["messages"]![0]!;

        Assert.That(message["role"]!.GetValue<string>(), Is.EqualTo("user"));

        return message["content"]!["text"]!.GetValue<string>();
    }
}
