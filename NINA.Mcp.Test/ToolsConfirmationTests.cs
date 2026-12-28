// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Observatory;
using NINA.Mcp.Test.Fakes;
using NINA.Mcp.Tools;
using NUnit.Framework;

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

        var confirmed = await catalog.CallAsync(tool, With(json, "\"confirm\":true"));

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
