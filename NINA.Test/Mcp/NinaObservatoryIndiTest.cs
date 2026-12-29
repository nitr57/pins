// SPDX-License-Identifier: MPL-2.0

using Moq;
using NINA.Equipment.Equipment.MyFocuser;
using NINA.INDI;
using NINA.INDI.Catalogue;
using NINA.INDI.Enums;
using NINA.Mcp.Observatory;
using NINA.Profile.Interfaces;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Test.Mcp {

    /// <summary>INDI drivers in the MCP adapter: choosing one stores it and its device in the active profile.</summary>
    [TestFixture]
    public class NinaObservatoryIndiTest {

        private NinaObservatoryHarness harness = null!;
        private IFocuserSettings focuser = null!;
        private List<string> rescanned = null!;

        [SetUp]
        public void SetUp() {
            harness = new NinaObservatoryHarness();
            rescanned = ["No_Device", "Moonlite"];

            var settings = new Mock<IFocuserSettings>();
            settings.SetupAllProperties();
            focuser = settings.Object;
            focuser.IndiDriver = "indi_before";
            focuser.Id = "Before";
            harness.Profile.SetupGet(service => service.ActiveProfile.FocuserSettings).Returns(focuser);

            harness.Focuser.Setup(mediator => mediator.GetInfo()).Returns(new FocuserInfo());
            harness.Focuser.Setup(mediator => mediator.Rescan()).ReturnsAsync(() => rescanned);
            harness.Indi.Setup(indi => indi.GetDriversAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>())).ReturnsAsync([
                Driver("indi_moonlite_focus", IndiDriverState.Startable, IndiDeviceTypes.Focuser),
                Driver("indi_gone", IndiDriverState.NotInstalled, IndiDeviceTypes.Focuser),
                Driver("indi_power", IndiDriverState.Startable, IndiDeviceTypes.Switches)
            ]);
            Reports("Moonlite");
            harness.Indi.Setup(indi => indi.EnsureServerAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        }

        private void Reports(params string[] focusers) {
            harness.Indi.Setup(indi => indi.GetDevicesOf("indi_moonlite_focus", DeviceInterface.FOCUSER_INTERFACE)).Returns(focusers);
        }

        private static IndiDriverEntry Driver(string name, IndiDriverState state, params string[] types) {
            return new IndiDriverEntry { Name = name, Label = name, State = state, Types = types, ConfirmedTypes = types };
        }

        private Task<IndiSelectionResult> Select(string driver, string? device = null) {
            return harness.Observatory.SelectIndiDriverAsync(DeviceKind.Focuser, driver, device, CancellationToken.None);
        }

        private void VerifyUntouched() {
            Assert.That(focuser.IndiDriver, Is.EqualTo("indi_before"));
            Assert.That(focuser.Id, Is.EqualTo("Before"));
            harness.Focuser.Verify(mediator => mediator.Rescan(), Times.Never);
        }

        [Test]
        public async Task Select_StoresDriverAndItsOnlyDevice() {
            var result = await Select("indi_moonlite_focus");

            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(result.SelectedDevice, Is.EqualTo("Moonlite"));
            Assert.That(focuser.IndiDriver, Is.EqualTo("indi_moonlite_focus"));
            Assert.That(focuser.Id, Is.EqualTo("Moonlite"));

            // Once to start the driver, once so that the list picks the device up.
            harness.Focuser.Verify(mediator => mediator.Rescan(), Times.Exactly(2));
            harness.Focuser.Verify(mediator => mediator.Connect(), Times.Never);
        }

        [TestCase("indi_unknown")]
        [TestCase("indi_moonlite_focus; reboot")]
        [TestCase("indi_gone")]
        public async Task Select_RefusesWhatIndiserverCannotStart(string driver) {
            var result = await Select(driver);

            Assert.That(result.Success, Is.False);
            VerifyUntouched();
        }

        [Test]
        public async Task Select_WithoutServer_SaysSoAndChangesNothing() {
            harness.Indi.Setup(indi => indi.EnsureServerAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);

            var result = await Select("indi_moonlite_focus");

            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("get_indi_setup"));
            VerifyUntouched();
        }

        [Test]
        public async Task Select_RefusesAConnectedSlot() {
            harness.Focuser.Setup(mediator => mediator.GetInfo()).Returns(new FocuserInfo { Connected = true });

            var result = await Select("indi_moonlite_focus");

            Assert.That(result.Success, Is.False);
            VerifyUntouched();
        }

        [Test]
        public async Task Select_SeveralDevices_AsksForOne() {
            rescanned.Add("Moonlite 2");
            Reports("Moonlite", "Moonlite 2", "Not listed");

            var ambiguous = await Select("indi_moonlite_focus");

            Assert.That(ambiguous.Success, Is.False);
            Assert.That(ambiguous.Devices, Is.EqualTo(new[] { "Moonlite", "Moonlite 2" }));
            Assert.That(focuser.Id, Is.EqualTo("Before"));

            var chosen = await Select("indi_moonlite_focus", "Moonlite 2");

            Assert.That(chosen.Success, Is.True, chosen.Message);
            Assert.That(focuser.Id, Is.EqualTo("Moonlite 2"));
        }

        [Test]
        public async Task Select_NoDevice_KeepsTheDriverAndSaysSo() {
            Reports();

            var result = await Select("indi_moonlite_focus");

            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("powered"));
            Assert.That(focuser.IndiDriver, Is.EqualTo("indi_moonlite_focus"));
            Assert.That(focuser.Id, Is.EqualTo("Before"));
        }

        [Test]
        public async Task Select_CancelledWhileTheServerStarts_ChangesNothing() {
            using var cancel = new CancellationTokenSource();
            var server = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Indi.Setup(indi => indi.EnsureServerAsync(It.IsAny<CancellationToken>())).Returns(server.Task);

            var select = harness.Observatory.SelectIndiDriverAsync(DeviceKind.Focuser, "indi_moonlite_focus", null, cancel.Token);
            cancel.Cancel();
            server.SetResult(true);

            Assert.That(async () => await select, Throws.InstanceOf<System.OperationCanceledException>());
            VerifyUntouched();
        }

        // The device list keeps the profile's device as an offline placeholder of the same id.
        [Test]
        public async Task Select_OfflinePlaceholder_IsNoDevice_UntilTheDriverReportsItForTheSlot() {
            const string OnStep = "LX200 OnStep";
            var rotator = new Mock<IRotatorSettings>();
            rotator.SetupAllProperties();
            rotator.Object.Id = OnStep;
            harness.Profile.SetupGet(service => service.ActiveProfile.RotatorSettings).Returns(rotator.Object);
            harness.Rotator.Setup(mediator => mediator.GetInfo()).Returns(new NINA.Equipment.Equipment.MyRotator.RotatorInfo());
            harness.Rotator.Setup(mediator => mediator.Rescan()).ReturnsAsync(["No_Device", OnStep]);
            harness.Indi.Setup(indi => indi.GetDriversAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([Driver("indi_lx200_OnStep", IndiDriverState.Startable, IndiDeviceTypes.Telescope, IndiDeviceTypes.Rotator)]);

            var reported = DeviceInterface.TELESCOPE_INTERFACE;
            harness.Indi.Setup(indi => indi.GetDevicesOf("indi_lx200_OnStep", It.IsAny<DeviceInterface>()))
                .Returns((string _, DeviceInterface asked) => (reported & asked) != 0 ? [OnStep] : []);

            Task<IndiSelectionResult> SelectRotator() {
                return harness.Observatory.SelectIndiDriverAsync(DeviceKind.Rotator, "indi_lx200_OnStep", null, CancellationToken.None);
            }

            Assert.That((await SelectRotator()).Success, Is.False, "only the mount is there");

            reported |= DeviceInterface.ROTATOR_INTERFACE;
            var found = await SelectRotator();

            Assert.That(found.Success, Is.True, found.Message);
            Assert.That(found.SelectedDevice, Is.EqualTo(OnStep));
        }

        [Test]
        public async Task Select_DeviceGoneInTheSecondScan_IsNoSuccess() {
            harness.Focuser.SetupSequence(mediator => mediator.Rescan()).ReturnsAsync(["Moonlite"]).ReturnsAsync(["No_Device"]);

            var result = await Select("indi_moonlite_focus");

            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("no longer reported"));
        }

        [TestCase("None")]
        [TestCase("")]
        public async Task Setup_LeavesOutASlotWithoutDriver(string stored) {
            focuser.IndiDriver = stored;
            harness.Indi.Setup(indi => indi.CheckSetupAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new IndiSetupReport {
                ServerInstalled = true,
                ServerState = IndiServerState.Running
            });

            var setup = await harness.Observatory.GetIndiSetupAsync(CancellationToken.None);

            Assert.That(setup.Selected, Is.Empty);
        }

        [Test]
        public async Task Setup_ReportsAProfileDriverThatIsGone() {
            focuser.IndiDriver = "indi_gone";
            harness.Indi.Setup(indi => indi.CheckSetupAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new IndiSetupReport {
                ServerInstalled = true,
                ServerState = IndiServerState.PortInUse,
                ForeignServer = "PID 5"
            });

            var setup = await harness.Observatory.GetIndiSetupAsync(CancellationToken.None);

            Assert.That(setup.ServerState, Is.EqualTo("port_in_use"));
            Assert.That(setup.Selected.Single(), Is.EqualTo(new IndiDriverSelection(DeviceKind.Focuser, "indi_gone", false)));
        }

        [Test]
        public async Task Drivers_MapEveryTypeToASlot() {
            harness.Indi.Setup(indi => indi.GetDriversAsync(false, It.IsAny<CancellationToken>())).ReturnsAsync([
                Driver("indi_all", IndiDriverState.Startable, IndiDeviceTypes.All.ToArray())
            ]);

            var driver = (await harness.Observatory.GetIndiDriversAsync(false, CancellationToken.None)).Single();

            Assert.That(driver.Kinds, Is.EquivalentTo(System.Enum.GetValues<DeviceKind>().Where(kind => kind != DeviceKind.Guider)));
        }
    }
}
