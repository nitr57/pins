// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Observatory;
using NINA.Mcp.Test.Fakes;
using NINA.Mcp.Tools;
using NUnit.Framework;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Test;

/// <summary>Risky calls are refused until they carry confirm: true.</summary>
[TestFixture]
public class ToolsConfirmationTests {

    private static readonly object[] RiskyCalls = [
        new object[] { "slew_mount", """{"ra":5,"dec":5}""" },
        new object[] { "center_target", """{"ra":5,"dec":5}""" },
        new object[] { "park_mount", "{}" },
        new object[] { "unpark_mount", "{}" },
        new object[] { "home_mount", "{}" },
        new object[] { "set_switch", """{"device_id":"hub","channel_id":0,"value":1}""" },
        new object[] { "control_dome", """{"action":"open_shutter"}""" },
        new object[] { "control_dome", """{"action":"Open Shutter"}""" },
        new object[] { "control_dome", """{"action":"park"}""" },
        new object[] { "control_dome", """{"action":"slew_to_azimuth","azimuth":90}""" },
        new object[] { "start_sequence", "{}" },
        new object[] { "load_sequence", """{"name":"Night"}""" },
        new object[] { "clear_targets", "{}" },
        new object[] { "save_sequence", """{"name":"Night","overwrite":true}""" }
    ];

    private static readonly object[] HarmlessCalls = [
        new object[] { "stop_all", "{}" },
        new object[] { "secure_observatory", "{}" },
        new object[] { "stop_sequence", "{}" },
        new object[] { "stop_guiding", "{}" },
        new object[] { "control_dome", """{"action":"close_shutter"}""" },
        new object[] { "control_dome", """{"action":"stop_following"}""" },
        new object[] { "save_sequence", """{"name":"Night"}""" },
        new object[] { "capture_image", """{"exposure_seconds":1}""" },
        new object[] { "get_status", "{}" }
    ];

    private ToolsTestCatalog catalog = null!;

    [SetUp]
    public void SetUp() {
        catalog = new ToolsTestCatalog { ConfirmCalls = false };
        catalog.Observatory.SavedSequences.Add(new SavedSequenceInfo("Night", "Night.json", DateTimeOffset.UnixEpoch));
    }

    [TearDown]
    public void TearDown() {
        catalog.Dispose();
    }

    private static string With(string json, string argument) {
        return json.Insert(1, json.Length > 2 ? argument + "," : argument);
    }

    [TestCaseSource(nameof(RiskyCalls))]
    public async Task Risky_IsRefusedOnce_ThenRunsWithConfirm(string tool, string json) {
        foreach (var unconfirmed in new[] { json, With(json, "\"confirm\":false") }) {
            var refused = await catalog.CallAsync(tool, unconfirmed);

            Assert.That(refused.IsError, Is.True);
            Assert.That(refused.Text, Does.Contain("confirm: true"));
        }

        Assert.That(catalog.Observatory.Calls.Where(call => call != "GetStatus"), Is.Empty);
        Assert.That(catalog.Jobs.List(), Is.Empty);

        var plan = PlanCalls.Cast<object[]>().Any(call => (string)call[0] == tool) ? ",\"plan\":\"plan-a\"" : "";
        var confirmed = await catalog.CallAsync(tool, With(json, "\"confirm\":true" + plan));

        Assert.That(confirmed.IsError, Is.False, confirmed.Text);
    }

    [TestCaseSource(nameof(HarmlessCalls))]
    public async Task Harmless_NeverAsks(string tool, string json) {
        var result = await catalog.CallAsync(tool, json);

        Assert.That(result.IsError, Is.False, result.Text);
    }

    [Test]
    public async Task Force_DoesNotReplaceConfirm() {
        catalog.Observatory.SequenceRunning = true;

        var forced = await catalog.CallAsync("slew_mount", """{"ra":5,"dec":5,"force":true}""");
        var confirmed = await catalog.CallAsync("slew_mount", """{"ra":5,"dec":5,"confirm":true}""");
        var both = await catalog.CallAsync("slew_mount", """{"ra":5,"dec":5,"confirm":true,"force":true}""");

        Assert.That(forced.Text, Does.Contain("confirm: true"));
        Assert.That(confirmed.Text, Does.Contain("advanced sequence is running"));
        Assert.That(both.IsError, Is.False, both.Text);
    }

    private Task<ToolCallResult> SlewAsync(Func<string, CancellationToken, Task<UserAnswer>> askUser, string json = """{"ra":5,"dec":5}""") {
        return catalog.Tool("slew_mount").InvokeAsync(
            new ToolArguments(JsonSerializer.SerializeToElement(JsonNode.Parse(json))),
            new ToolContext(catalog.Jobs, catalog.Options) { AskUser = askUser },
            CancellationToken.None);
    }

    [Test]
    public async Task AskingClient_ShowsWhatWillHappen_AndRunsAfterAYes() {
        string? asked = null;

        var result = await SlewAsync((question, _) => {
            asked = question;
            return Task.FromResult(UserAnswer.Accepted);
        });

        Assert.That(result.IsError, Is.False, result.Text);
        Assert.That(asked, Does.StartWith("Slew the mount").And.Contains("\"ra\":5"));
        Assert.That(catalog.Observatory.Calls, Does.Contain("Slew"));
    }

    [TestCase(UserAnswer.Declined, "declined")]
    [TestCase(UserAnswer.None, "did not answer")]
    public async Task AskingClient_DoesNothingWithoutAYes(UserAnswer answer, string expected) {
        var result = await SlewAsync((_, _) => Task.FromResult(answer));

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Text, Does.Contain(expected));
        Assert.That(catalog.Observatory.Calls, Does.Not.Contain("Slew"));
    }

    [Test]
    public async Task AskingClient_IsNotAskedAgainWithConfirm() {
        var result = await SlewAsync((_, _) => throw new InvalidOperationException("asked"), """{"ra":5,"dec":5,"confirm":true}""");

        Assert.That(result.IsError, Is.False, result.Text);
    }

    [Test]
    public async Task SequenceStartedWhileTheUserThinks_RefusesTheYes() {
        var result = await SlewAsync((_, _) => {
            catalog.Observatory.SequenceRunning = true;
            return Task.FromResult(UserAnswer.Accepted);
        });

        Assert.That(result.Text, Does.Contain("advanced sequence is running"));
        Assert.That(catalog.Observatory.Calls, Does.Not.Contain("Slew"));
    }

    [TestCase("stop_all")]
    [TestCase("stop_sequence")]
    [TestCase("secure_observatory")]
    public async Task StopWhileTheUserThinks_VoidsTheYes(string stop) {
        var answer = new TaskCompletionSource<UserAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<ToolCallResult> StartAsync(Func<string, CancellationToken, Task<UserAnswer>> askUser) {
            return catalog.Tool("start_sequence").InvokeAsync(
                new ToolArguments(null),
                new ToolContext(catalog.Jobs, catalog.Options) { AskUser = askUser },
                CancellationToken.None);
        }

        var start = StartAsync((_, _) => {
            asked.SetResult();
            return answer.Task;
        });

        await asked.Task;
        await catalog.CallAsync(stop);
        answer.SetResult(UserAnswer.Accepted);

        var refused = await start;

        Assert.That(refused.IsError, Is.True);
        Assert.That(refused.Text, Does.Contain("stop was requested").And.Contain("[cancelled]"));
        Assert.That(catalog.Observatory.Calls, Does.Not.Contain("StartSequence"));

        var again = await StartAsync((_, _) => Task.FromResult(UserAnswer.Accepted));

        Assert.That(again.IsError, Is.False, again.Text);
        Assert.That(catalog.Observatory.Calls, Does.Contain("StartSequence"));
    }

    [Test]
    public async Task StopWhileTheUserThinks_VoidsTheYesToASlewToo() {
        var result = await SlewAsync(async (_, _) => {
            await catalog.CallAsync("stop_all");
            return UserAnswer.Accepted;
        });

        Assert.That(result.Text, Does.Contain("[cancelled]"));
        Assert.That(catalog.Observatory.Calls, Does.Not.Contain("Slew"));
    }

    private static readonly object[] PlanCalls = [
        new object[] { "start_sequence", "{}", "StartSequence" },
        new object[] { "load_sequence", """{"name":"Night"}""", "LoadSequence" },
        new object[] { "clear_targets", "{}", "ClearTargets" }
    ];

    [TestCaseSource(nameof(PlanCalls))]
    public async Task SequenceChangedWhileTheUserThinks_VoidsTheYes(string tool, string json, string call) {
        Task<ToolCallResult> CallAsync(Action whileOpen) {
            return catalog.Tool(tool).InvokeAsync(
                new ToolArguments(JsonSerializer.SerializeToElement(JsonNode.Parse(json))),
                new ToolContext(catalog.Jobs, catalog.Options) {
                    AskUser = (_, _) => {
                        whileOpen();
                        return Task.FromResult(UserAnswer.Accepted);
                    }
                },
                CancellationToken.None);
        }

        var refused = await CallAsync(() => catalog.Observatory.SequenceRevision = "plan-b");

        Assert.That(refused.Text, Does.Contain("the sequence changed").And.Contain("[confirmation_required]"));
        Assert.That(catalog.Observatory.Calls, Does.Not.Contain(call));

        var again = await CallAsync(() => { });

        Assert.That(again.IsError, Is.False, again.Text);
        Assert.That(catalog.Observatory.Calls, Does.Contain(call));
    }

    /// <summary>The refusal names the plan, so that a client without questions of its own can bind its confirm to it.</summary>
    [TestCaseSource(nameof(PlanCalls))]
    public async Task ConfirmWithThePlanOfTheRefusal_OnlyCountsForThatPlan(string tool, string json, string call) {
        var refused = await catalog.CallAsync(tool, json);

        Assert.That(refused.Text, Does.Contain("plan: \"plan-a\""));

        catalog.Observatory.SequenceRevision = "plan-b";
        var stale = await catalog.CallAsync(tool, With(json, """
            "confirm":true,"plan":"plan-a"
            """));

        Assert.That(stale.Text, Does.Contain("the sequence changed"));
        Assert.That(catalog.Observatory.Calls, Does.Not.Contain(call));

        var current = await catalog.CallAsync(tool, With(json, """
            "confirm":true,"plan":"plan-b"
            """));

        Assert.That(current.IsError, Is.False, current.Text);
    }

    [TestCaseSource(nameof(PlanCalls))]
    public async Task ConfirmWithoutAPlan_IsRefused(string tool, string json, string call) {
        var refused = await catalog.CallAsync(tool, With(json, "\"confirm\":true"));

        Assert.That(refused.Text, Does.Contain("plan id").And.Contain("[confirmation_required]"));
        Assert.That(catalog.Observatory.Calls, Does.Not.Contain(call));
    }

    /// <summary>Compared once more under the edit lock: the sequence can still change while the call waits for it.</summary>
    [TestCaseSource(nameof(PlanCalls))]
    public async Task TheConfirmedPlan_IsPassedOn(string tool, string json, string call) {
        await catalog.Tool(tool).InvokeAsync(
            new ToolArguments(JsonSerializer.SerializeToElement(JsonNode.Parse(json))),
            new ToolContext(catalog.Jobs, catalog.Options) { AskUser = (_, _) => Task.FromResult(UserAnswer.Accepted) },
            CancellationToken.None);

        Assert.That(catalog.Observatory.Calls, Does.Contain(call));
        Assert.That(catalog.Observatory.LastConfirmedRevision, Is.EqualTo("plan-a"));
    }

    [Test]
    public async Task RightsTakenWhileTheUserThinks_VoidTheYes() {
        var result = await SlewAsync((_, _) => Task.FromResult(UserAnswer.Revoked));

        Assert.That(result.Text, Does.Contain("changed in the settings").And.Contain("[cancelled]"));
        Assert.That(catalog.Observatory.Calls, Does.Not.Contain("Slew"));
    }

    [Test]
    public void BadArguments_AreReportedBeforeTheQuestion() {
        Assert.That(catalog.ArgumentError("slew_mount", """{"ra":25,"dec":5}"""), Does.Contain("ra"));
    }

    [Test]
    public void ConfirmArgument_IsOptionalAndExactlyOnTheToolsWithARule() {
        foreach (var tool in catalog.Tools) {
            var schema = tool.InputSchema;
            var required = schema["required"]?.AsArray().Select(name => name!.GetValue<string>()) ?? [];

            Assert.That(schema["properties"]!.AsObject().ContainsKey("confirm"), Is.EqualTo(ConfirmationRules.Applies(tool.Name)), tool.Name);
            Assert.That(required, Does.Not.Contain("confirm"), tool.Name);
        }

        var names = RiskyCalls.Cast<object[]>().Select(call => (string)call[0]).Distinct();

        Assert.That(catalog.Tools.Select(tool => tool.Name).Where(ConfirmationRules.Applies), Is.EquivalentTo(names));
    }
}
