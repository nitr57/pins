#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.INDI;
using NINA.INDI.Devices;
using NINA.INDI.Enums;
using NUnit.Framework;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Test.INDI {

    /// <summary>
    /// Kills a real indiserver under the client and checks the recovery end to end: the devices report the
    /// loss, the server and its drivers are restarted (a rescan right after readiness finds them), and new
    /// device objects, as the equipment layer builds after a loss, connect without a rescan and get images. Needs indiserver and the INDI simulator drivers, and kills every indiserver
    /// on the machine, so it only runs when selected explicitly.
    /// </summary>
    [TestFixture]
    [Explicit("Starts and kills a real indiserver; needs indiserver and the INDI simulator drivers")]
    [NonParallelizable]
    public class INDIClientRealServerRecoveryTest {
        private const int Port = 7625;
        private const string FocuserDriver = "indi_simulator_focus";
        private const string CameraDriver = "indi_simulator_ccd";
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

        private INDIClient client = null!;
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Structure", "NUnit1032", Justification = "Borrowed singleton, restored in TearDown")]
        private INDIClient? previousInstance;

        [SetUp]
        public void SetUp() {
            client = new INDIClient(Port, startServer: true);
            // INDIDevice talks to INDIClient.Instance
            previousInstance = INDIClient.SetInstanceForTests(client);
        }

        [TearDown]
        public void TearDown() {
            client.Dispose();
            INDIClient.SetInstanceForTests(previousInstance ?? client);
        }

        [Test]
        public async Task KilledServer_IsRestartedWithItsDrivers_AndTheEquipmentConnectsAgain() {
            Assert.That(await client.WaitForServerReadyAsync(Timeout), Is.True, "indiserver started");
            var focuserInfo = (await client.GetDevices(DeviceInterface.FOCUSER_INTERFACE, FocuserDriver, "Focuser")).Single();
            var cameraInfo = (await client.GetDevices(DeviceInterface.CCD_INTERFACE, CameraDriver, "Camera")).Single();

            var focuser = new INDIFocuser(focuserInfo);
            var camera = new INDICamera(cameraInfo);
            await ConnectAndExposeAsync(focuser, camera, "before the loss");

            KillAllIndiServers();

            await WaitUntilAsync(() => !focuser.Connected && !camera.Connected, "both devices report the loss");
            Assert.That(focuser.ServerConnectionLost, Is.True);
            Assert.That(camera.ServerConnectionLost, Is.True);

            Assert.That(await client.WaitForServerReadyAsync(Timeout), Is.True, "indiserver was restarted");
            // Readiness only comes once the restarted drivers have described themselves
            Assert.That(await client.GetDevices(DeviceInterface.FOCUSER_INTERFACE, FocuserDriver, "Focuser"), Has.Count.EqualTo(1), "a rescan right after readiness finds the focuser");
            Assert.That(await client.GetDevices(DeviceInterface.CCD_INTERFACE, CameraDriver, "Camera"), Has.Count.EqualTo(1), "a rescan right after readiness finds the camera");
            // The old drivers end once their server is gone; a second instance would fight the first for the device
            await WaitUntilAsync(() => CountProcesses(FocuserDriver) == 1, "the focuser driver runs once");
            await WaitUntilAsync(() => CountProcesses(CameraDriver) == 1, "the camera driver runs once");
            Assert.That(CountProcesses("indiserver"), Is.EqualTo(1), "one indiserver");

            // The equipment layer disposes the lost device objects and builds new ones on the next connect
            focuser.Dispose();
            camera.Dispose();
            var newFocuser = new INDIFocuser(focuserInfo);
            var newCamera = new INDICamera(cameraInfo);
            await ConnectAndExposeAsync(newFocuser, newCamera, "after the recovery");
            Assert.That(newFocuser.ServerConnectionLost, Is.False);
            Assert.That(newCamera.ServerConnectionLost, Is.False);
        }

        // The restart fails for lack of an indiserver on the PATH; a port taken meanwhile fails at the same place.
        [Test]
        public async Task FailedRestart_KeepsTheDriversForTheNextTry() {
            Assert.That(await client.WaitForServerReadyAsync(Timeout), Is.True, "indiserver started");
            Assert.That(await client.GetDevices(DeviceInterface.FOCUSER_INTERFACE, FocuserDriver, "Focuser"), Has.Count.EqualTo(1));
            Assert.That(await client.GetDevices(DeviceInterface.CCD_INTERFACE, CameraDriver, "Camera"), Has.Count.EqualTo(1));

            string path = Environment.GetEnvironmentVariable("PATH")!;

            try {
                Environment.SetEnvironmentVariable("PATH", "/nonexistent");
                KillAllIndiServers();
                await WaitUntilAsync(() => client.ServerState == IndiServerState.NotInstalled, "the restart has failed");
                Assert.That(await client.RetryServerStartAsync(), Is.False, "a second failure must not lose them either");
            } finally {
                Environment.SetEnvironmentVariable("PATH", path);
            }

            Assert.That(await client.RetryServerStartAsync(), Is.True);

            var drivers = client.GetDeviceSnapshots().Select(device => device.DriverExec).Distinct();
            Assert.That(drivers, Is.EquivalentTo(new[] { FocuserDriver, CameraDriver }), "back without a rescan");
        }

        [Test]
        public async Task PortOfAnUnrelatedProgram_DoesNotBlameAnotherIndiserver() {
            Assert.That(await client.WaitForServerReadyAsync(Timeout), Is.True, "indiserver started");
            client.Dispose();

            using var unrelated = Process.Start(new ProcessStartInfo("indiserver", $"-p {Port + 1} {FocuserDriver}") { UseShellExecute = false })!;
            var holder = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, Port);
            holder.Start();

            try {
                using var pins = new INDIClient(Port, startServer: true);

                Assert.That(await pins.WaitForServerReadyAsync(Timeout), Is.False);
                Assert.That(pins.ServerState, Is.EqualTo(IndiServerState.PortInUse));
                Assert.That(pins.GetForeignServer(), Does.StartWith($"PID {Environment.ProcessId}:"));
            } finally {
                holder.Stop();
                unrelated.Kill();
                await unrelated.WaitForExitAsync();
            }
        }

        [Test]
        public async Task ServerOfACrashedPins_IsReplaced() {
            Assert.That(await client.WaitForServerReadyAsync(Timeout), Is.True, "indiserver started");
            Assert.That(await client.GetDevices(DeviceInterface.FOCUSER_INTERFACE, FocuserDriver, "Focuser"), Has.Count.EqualTo(1));

            // A crashed pins does not recover its server, which goes on running with its driver
            client.BeginShutdown();
            using var second = new INDIClient(Port, startServer: true);

            Assert.That(await second.WaitForServerReadyAsync(Timeout), Is.True, "the new pins gets a server of its own");
            Assert.That(second.ServerState, Is.EqualTo(IndiServerState.Running));
        }

        [Test]
        public async Task ServerOfAnotherProgram_IsLeftAlone_UntilItIsGone() {
            Assert.That(await client.WaitForServerReadyAsync(Timeout), Is.True, "indiserver started");
            client.Dispose();

            using var foreign = Process.Start(new ProcessStartInfo("indiserver", $"-p {Port} {FocuserDriver}") { UseShellExecute = false })!;
            await Task.Delay(1000);

            using var pins = new INDIClient(Port, startServer: true);
            Assert.That(await pins.WaitForServerReadyAsync(Timeout), Is.False);
            Assert.That(pins.ServerState, Is.EqualTo(IndiServerState.PortInUse));
            Assert.That(pins.GetForeignServer(), Does.Contain(foreign.Id.ToString()));
            Assert.That(pins.IsConnected, Is.False, "not connected to it silently");
            Assert.That(foreign.HasExited, Is.False);

            foreign.Kill();
            await foreign.WaitForExitAsync();

            Assert.That(await pins.RetryServerStartAsync(), Is.True, "started once the port is free");
            Assert.That(await pins.GetDevices(DeviceInterface.FOCUSER_INTERFACE, FocuserDriver, "Focuser"), Has.Count.EqualTo(1));
            Assert.That(pins.GetServerLog(), Is.Not.Empty);
            Assert.That(pins.GetDriversWithoutDevice(), Is.Empty);
        }

        /// <summary>The command line pins itself uses, but without its marker: nobody can tell who started it.</summary>
        [TestCase(Port, TestName = "UnmarkedServerWithTheFifoOfPins_OnItsPort_IsLeftAlone")]
        [TestCase(Port + 1, TestName = "UnmarkedServerWithTheFifoOfPins_OnAnotherPort_IsLeftAlone")]
        public async Task UnmarkedServerWithTheFifoOfPins_IsLeftAlone(int port) {
            Assert.That(await client.WaitForServerReadyAsync(Timeout), Is.True, "indiserver started");
            client.Dispose();

            string fifo = System.IO.Path.Combine(NINA.Core.Utility.CoreUtil.APPLICATIONTEMPPATH, "indiFIFO");
            using (var mkfifo = Process.Start("mkfifo", fifo)) {
                await mkfifo.WaitForExitAsync();
            }

            using var foreign = Process.Start(new ProcessStartInfo("indiserver", $"-v -p {port} -m 1000 -f {fifo}") { UseShellExecute = false })!;

            try {
                await Task.Delay(1000);

                using (var pins = new INDIClient(Port, startServer: true)) {
                    Assert.That(await pins.WaitForServerReadyAsync(Timeout), Is.False);
                    Assert.That(pins.ServerState, Is.EqualTo(IndiServerState.PortInUse));
                    Assert.That(pins.GetForeignServer(), Does.Contain(foreign.Id.ToString()));
                }

                Assert.That(foreign.HasExited, Is.False);
                Assert.That(System.IO.File.Exists(fifo), Is.True, "its FIFO is still there after pins ended");
            } finally {
                foreign.Kill();
                await foreign.WaitForExitAsync();
                System.IO.File.Delete(fifo);
            }
        }

        /// <summary>The server of pins ends, another program's takes over the FIFO, and the same client fails to restart.</summary>
        [TestCase(Port, TestName = "FifoTakenOverAfterALoss_OnThePortOfPins_StaysUsable")]
        [TestCase(Port + 1, TestName = "FifoTakenOverAfterALoss_OnAnotherPort_StaysUsable")]
        public async Task FifoTakenOverAfterALoss_StaysUsable(int port) {
            Assert.That(await client.WaitForServerReadyAsync(Timeout), Is.True, "indiserver started");
            string path = Environment.GetEnvironmentVariable("PATH")!;
            string fifo = System.IO.Path.Combine(NINA.Core.Utility.CoreUtil.APPLICATIONTEMPPATH, "indiFIFO");

            try {
                Environment.SetEnvironmentVariable("PATH", "/nonexistent");
                KillAllIndiServers();
                await WaitUntilAsync(() => client.ServerState == IndiServerState.NotInstalled, "the restart has failed");
            } finally {
                Environment.SetEnvironmentVariable("PATH", path);
            }

            using var foreign = Process.Start(new ProcessStartInfo("indiserver", $"-v -p {port} -m 1000 -f {fifo}") { UseShellExecute = false })!;

            try {
                await Task.Delay(1000);

                Assert.That(await client.RetryServerStartAsync(), Is.False);
                Assert.That(client.ServerState, Is.EqualTo(IndiServerState.PortInUse));
                Assert.That(await client.GetDevices(DeviceInterface.FOCUSER_INTERFACE, FocuserDriver, "Focuser"), Is.Empty);
                await Task.Delay(1000);
                Assert.That(CountProcesses(FocuserDriver), Is.Zero, "pins gives the other server no commands");

                client.Dispose();

                await System.IO.File.WriteAllTextAsync(fifo, $"start {CameraDriver}\n");
                await WaitUntilAsync(() => CountProcesses(CameraDriver) == 1, "the other server still takes commands");
                await System.IO.File.WriteAllTextAsync(fifo, $"stop {CameraDriver}\n");
                await WaitUntilAsync(() => CountProcesses(CameraDriver) == 0, "and further ones");
                Assert.That(foreign.HasExited, Is.False);
            } finally {
                foreign.Kill();
                await foreign.WaitForExitAsync();
            }
        }

        private async Task ConnectAndExposeAsync(INDIFocuser focuser, INDICamera camera, string when) {
            Assert.That(await focuser.Connect(CancellationToken.None), Is.True, $"the focuser connects {when}");
            Assert.That(await camera.Connect(CancellationToken.None), Is.True, $"the camera connects {when}");
            await WaitUntilAsync(() => camera.GetNumberProperty("CCD_EXPOSURE") != null, $"CCD_EXPOSURE is defined {when}");

            // As IndiCamera.PostConnect does
            client.EnableBLOB(camera.DeviceName);
            camera.StartExposure(1, 1, 1, false, 0, 0, 0, 0, -1, -1);
            using var cts = new CancellationTokenSource(Timeout);
            await camera.WaitUntilExposureIsReady(cts.Token);
            Assert.That(camera.GetLastBlobData(), Is.Not.Null.And.Not.Empty, $"the image arrives {when}");
        }

        private static void KillAllIndiServers() {
            using var pkill = Process.Start(new ProcessStartInfo("/usr/bin/pkill", "-9 -x indiserver") { UseShellExecute = false });
            pkill!.WaitForExit();
        }

        // By command line: Linux cuts process names to 15 characters, which both simulators share
        private static int CountProcesses(string name) {
            var startInfo = new ProcessStartInfo("pgrep", $"-c -f \"^{name}( |$)\"") {
                UseShellExecute = false,
                RedirectStandardOutput = true
            };
            using var pgrep = Process.Start(startInfo);
            var output = pgrep!.StandardOutput.ReadToEnd();
            pgrep.WaitForExit();
            return int.Parse(output.Trim());
        }

        private static async Task WaitUntilAsync(Func<bool> condition, string because) {
            var deadline = DateTime.UtcNow + Timeout;
            while (!condition()) {
                if (DateTime.UtcNow > deadline) {
                    Assert.Fail($"Timed out waiting until {because}");
                }

                await Task.Delay(50);
            }
        }
    }
}
