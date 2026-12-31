// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Observatory;
using NINA.Mcp.Test.Fakes;
using NINA.Mcp.Tools;
using NUnit.Framework;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Test;

/// <summary>The form of the answers: one error format, short readings with a hint, an output schema for every tool.</summary>
[TestFixture]
public class ToolsAnswerTests {

    private ToolsTestCatalog catalog = null!;

    [SetUp]
    public void SetUp() {
        catalog = new ToolsTestCatalog();
    }

    [TearDown]
    public void TearDown() {
        catalog.Dispose();
    }

    // ----- Errors -----

    [Test]
    public void EveryErrorCode_HasItsOwnNameAndAnAction() {
        var codes = Enum.GetValues<ErrorCode>();

        Assert.That(codes.Select(ErrorCodes.ToName), Is.Unique);
        Assert.That(codes.Select(ErrorCodes.ToName), Has.All.Match("^[a-z_]+$"));
        Assert.That(codes.Select(ErrorCodes.ActionFor), Is.Unique.And.All.Not.Empty);
    }

    [Test]
    public async Task FailureOfTheObservatory_KeepsItsCode() {
        catalog.Observatory.SetResult("SetTracking", OperationResult.Fail("Mount is not connected.", ErrorCode.NotConnected));

        var result = await catalog.CallAsync("set_tracking", """{"enabled":true}""");
        var error = result.Structured!["error"]!;

        Assert.That(result.IsError, Is.True);
        Assert.That(error["code"]!.GetValue<string>(), Is.EqualTo("not_connected"));
        Assert.That(error["reason"]!.GetValue<string>(), Is.EqualTo("Mount is not connected."));
        Assert.That(error["action"]!.GetValue<string>(), Does.Contain("connect_device"));
        Assert.That(result.Text, Does.StartWith("Mount is not connected.\n[not_connected] "));
    }

    // ----- Short answers -----

    [Test]
    public async Task GetStatus_IsShortForAllAndCompleteForOneDevice() {
        catalog.Observatory.Devices.Clear();
        catalog.Observatory.Devices.Add(new DeviceStatus(DeviceKind.Camera, true, "Cam", new Dictionary<string, object?> {
            ["temperature"] = -10.0,
            ["sensorWidth"] = 6248,
            ["brandNewReading"] = 1,
            ["binning"] = null
        }));
        catalog.Observatory.Devices.Add(new DeviceStatus(DeviceKind.FilterWheel, true, "Wheel", new Dictionary<string, object?> {
            ["filters"] = new List<Dictionary<string, object?>> { new() { ["name"] = "Ha", ["focusOffset"] = 12 } }
        }));
        catalog.Observatory.Devices.Add(new DeviceStatus(DeviceKind.Mount, false, null, new Dictionary<string, object?>()));

        var all = (await catalog.CallAsync("get_status")).Structured!;
        var one = (await catalog.CallAsync("get_status", """{"device":"camera"}""")).Structured!;

        Assert.That(all["devices"]![0]!["properties"]!.ToJsonString(), Is.EqualTo("""{"temperature":-10,"brandNewReading":1}"""));
        Assert.That(all["devices"]![1]!["properties"]!.ToJsonString(), Is.EqualTo("""{"filters":["Ha"]}"""));
        Assert.That(all["notConnected"]!.ToJsonString(), Is.EqualTo("""["mount"]"""));
        Assert.That(all["details"]!.GetValue<string>(), Does.Contain("device"));

        Assert.That(one["devices"]!.AsArray(), Has.Count.EqualTo(1));
        Assert.That(one["devices"]![0]!["properties"]!["sensorWidth"]!.GetValue<int>(), Is.EqualTo(6248));
        Assert.That(one.ContainsKey("details"), Is.False);
    }

    [Test]
    public void StatusBrief_ShortensOnlyOnOffSwitches() {
        var hub = new DeviceStatus(DeviceKind.Switch, true, "Hub", new Dictionary<string, object?> {
            ["switches"] = new List<Dictionary<string, object?>> {
                new() { ["deviceId"] = "a", ["index"] = 0, ["name"] = "Power", ["value"] = 1.0, ["min"] = 0.0, ["max"] = 1.0, ["step"] = 1.0 },
                new() { ["deviceId"] = "a", ["index"] = 1, ["name"] = "Dew", ["value"] = 40.0, ["min"] = 0.0, ["max"] = 100.0, ["step"] = 1.0 },
                new() { ["deviceId"] = "a", ["index"] = 2, ["name"] = "Dimmer", ["value"] = 0.4, ["min"] = 0.0, ["max"] = 1.0, ["step"] = 0.1 }
            }
        });

        var switches = ((IEnumerable<Dictionary<string, object?>>)StatusBrief.Of(hub)["switches"]!).ToList();

        Assert.That(switches[0].Keys, Is.EquivalentTo(new[] { "deviceId", "name", "value" }));
        Assert.That(switches[1].Keys, Is.EquivalentTo(new[] { "deviceId", "name", "value", "min", "max", "step" }));
        Assert.That(switches[2].Keys, Is.EquivalentTo(new[] { "deviceId", "name", "value", "min", "max", "step" }));
    }

    // ----- Image -----

    [Test]
    public async Task ImagePreview_IsAnImageBlockNextToTheData() {
        catalog.Observatory.Preview = new ImagePreview([1, 2, 3], 640, 427, 6248, 4176) { Id = 7, Filter = "Ha" };

        var result = await catalog.CallAsync("get_image_preview");
        var content = Protocol.McpDispatcher.SerializeResult(result)["content"]!.AsArray();

        Assert.That(catalog.Observatory.LastPreviewWidth, Is.EqualTo(640));
        Assert.That(content.Select(block => block!["type"]!.GetValue<string>()), Is.EqualTo(new[] { "text", "image" }));
        Assert.That(content[1]!["mimeType"]!.GetValue<string>(), Is.EqualTo("image/jpeg"));
        Assert.That(Convert.FromBase64String(content[1]!["data"]!.GetValue<string>()), Is.EqualTo(new byte[] { 1, 2, 3 }));
        Assert.That(result.Text, Does.Contain("\"filter\":\"Ha\"").And.Not.Contain("jpeg"));
    }

    [Test]
    public async Task ImagePreview_WithoutAnImage_IsAnError() {
        var result = await catalog.CallAsync("get_image_preview", """{"max_width":200}""");

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Structured!["error"]!["code"]!.GetValue<string>(), Is.EqualTo("not_found"));
        Assert.That(Protocol.McpDispatcher.SerializeResult(result)["content"]!.AsArray(), Has.Count.EqualTo(1));
        Assert.That(catalog.ArgumentError("get_image_preview", """{"max_width":5000}"""), Does.Contain("max_width"));
    }

    // ----- Output schema -----

    [Test]
    public void EveryTool_DeclaresAnOutputSchemaThatAllowsErrors() {
        foreach (var tool in catalog.Tools) {
            Assert.That(tool.OutputSchema, Is.Not.Null, tool.Name);
            Assert.That(tool.OutputSchema!["type"]!.GetValue<string>(), Is.EqualTo("object"), tool.Name);
            Assert.That(tool.OutputSchema["properties"]!.AsObject().ContainsKey("error"), Is.True, tool.Name);
            Assert.That(tool.OutputSchema.ContainsKey("required"), Is.False, $"{tool.Name}: nulls are left out");
        }
    }

    [Test]
    public void OutputShape_BecomesJsonSchema() {
        var schema = OutputShape.ToSchema("{ count: integer, items: [{ id: string }], data: any }");

        schema["properties"]!.AsObject().Remove("error");

        Assert.That(JsonNode.DeepEquals(schema, JsonNode.Parse("""
            {"type":"object","properties":{"count":{"type":"integer"},
             "items":{"type":"array","items":{"type":"object","properties":{"id":{"type":"string"}}}},"data":{}}}
            """)), Is.True, schema.ToJsonString());
    }

    [TestCase("string")]
    [TestCase("{ a: text }")]
    [TestCase("{ a string }")]
    [TestCase("{ a: string } x")]
    [TestCase("{ a: [string }")]
    public void OutputShape_RefusesWhatItCannotRead(string shape) {
        Assert.Throws<FormatException>(() => OutputShape.ToSchema(shape));
    }
}
