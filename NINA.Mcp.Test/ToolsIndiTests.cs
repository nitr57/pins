// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Observatory;
using NINA.Mcp.Test.Fakes;
using NINA.Mcp.Tools;
using NINA.Mcp.Tools.Catalog;
using NUnit.Framework;

namespace NINA.Mcp.Test;

[TestFixture]
public class ToolsIndiTests {

    private ToolsTestCatalog catalog = null!;

    [SetUp]
    public void SetUp() {
        catalog = new ToolsTestCatalog();
    }

    [TearDown]
    public void TearDown() {
        catalog.Dispose();
    }

    [TestCase("""{"device":"camera"}""", "indi_asi_ccd", "indi_old", "indi_new")]
    [TestCase("""{"device":"focuser"}""", "indi_lx200_OnStep", "indi_new")]
    [TestCase("""{"search":"zwo 2600"}""", "indi_asi_ccd")]
    [TestCase("""{"search":"ONSTEP"}""", "indi_lx200_OnStep")]
    [TestCase("""{"detected_only":true}""", "indi_asi_ccd")]
    [TestCase("""{"search":"nothing"}""")]
    public async Task ListDrivers_Filters(string arguments, params string[] expected) {
        var result = await catalog.CallAsync("list_indi_drivers", arguments);
        var drivers = result.Structured!["drivers"]!.AsArray();

        Assert.That(drivers.Select(driver => driver!["name"]!.GetValue<string>()), Is.EqualTo(expected));
        Assert.That(result.Structured["total"]!.GetValue<int>(), Is.EqualTo(expected.Length));
        Assert.That(catalog.Observatory.LastIndiRescan, Is.False);
    }

    [Test]
    public async Task ListDrivers_LimitKeepsTheTotal_AndRescanIsPassedOn() {
        var result = await catalog.CallAsync("list_indi_drivers", """{"limit":1,"rescan":true}""");

        Assert.That(result.Structured!["drivers"]!.AsArray(), Has.Count.EqualTo(1));
        Assert.That(result.Structured["total"]!.GetValue<int>(), Is.EqualTo(4));
        Assert.That(catalog.Observatory.LastIndiRescan, Is.True);
    }

    [Test]
    public async Task Setup_WithoutProblems_HasNone() {
        var result = await catalog.CallAsync("get_indi_setup");

        Assert.That(result.Structured!["serverState"]!.GetValue<string>(), Is.EqualTo("running"));
        Assert.That(result.Structured["problems"]!.AsArray(), Is.Empty);
        Assert.That(result.Structured["serverLog"], Is.Null);
    }

    [Test]
    public void Setup_NamesEveryProblem() {
        var setup = new IndiSetupInfo(
            "port_in_use",
            "PID 12 indiserver",
            null,
            0,
            ["indi_far"],
            ["indi_silent"],
            [new IndiDriverSelection(DeviceKind.Mount, "indi_gone", false), new IndiDriverSelection(DeviceKind.Camera, "indi_there", true)],
            []);

        var problems = string.Join('\n', GetIndiSetupTool.Problems(setup));

        Assert.That(problems, Does.Contain("PID 12"));
        Assert.That(problems, Does.Contain("No INDI driver"));
        Assert.That(problems, Does.Contain("indi_gone"));
        Assert.That(problems, Does.Not.Contain("indi_there"));
        Assert.That(problems, Does.Contain("indi_silent"));
        Assert.That(problems, Does.Contain("indi_far"));
    }

    [Test]
    public void Setup_NotInstalled_NamesTheCommandOnly() {
        var setup = new IndiSetupInfo("not_installed", null, "sudo apt-get install indi-bin", 0, [], [], [], []);

        Assert.That(GetIndiSetupTool.Problems(setup), Is.EqualTo(new[] {
            "indiserver is not installed. The user can install it on the pins box with: sudo apt-get install indi-bin"
        }));
    }

    [Test]
    public async Task Select_RunsAsJobOnTheSlot() {
        var result = await catalog.CallAsync(
            "select_indi_driver",
            """{"device":"filter_wheel","driver":" indi_asi_wheel ","indi_device":"Device A"}""");

        var job = ToolsTestCatalog.Job(result);

        Assert.That(job["resource"]!.GetValue<string>(), Is.EqualTo("filter_wheel"));
        Assert.That(job["outcome"]!["data"]!["selectedDevice"]!.GetValue<string>(), Is.EqualTo("Device A"));
        Assert.That(catalog.Observatory.LastIndiSelection, Is.EqualTo((DeviceKind.FilterWheel, "indi_asi_wheel", (string?)"Device A")));
    }

    [Test]
    public void Select_HasNoGuiderSlot() {
        Assert.That(catalog.ArgumentError("select_indi_driver", """{"device":"guider","driver":"indi_asi_ccd"}"""), Does.Contain("must be one of"));
    }

    [Test]
    public async Task Messages_FilterAndKeepTheNewest() {
        catalog.Observatory.IndiMessages.AddRange([
            new IndiDriverMessage("2026-10-11T20:00:00", "ZWO CCD", "first error"),
            new IndiDriverMessage("2026-10-11T20:00:01", "LX200", "error"),
            new IndiDriverMessage("2026-10-11T20:00:02", "ZWO CCD", "second error"),
            new IndiDriverMessage("2026-10-11T20:00:03", "ZWO CCD", "fine")
        ]);

        var result = await catalog.CallAsync("get_indi_messages", """{"indi_device":"zwo","contains":"ERROR","limit":1}""");
        var message = result.Structured!["messages"]!.AsArray().Single()!;

        Assert.That(message["text"]!.GetValue<string>(), Is.EqualTo("second error"));
        Assert.That(result.Structured["total"]!.GetValue<int>(), Is.EqualTo(2));
    }
}
