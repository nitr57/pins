#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using Moq;
using NINA.Core.Enum;
using NINA.Equipment.Equipment.MyDome;
using NINA.Equipment.Equipment.MyTelescope;
using NINA.INDI;
using NINA.INDI.Devices;
using NINA.INDI.Enums;
using NINA.INDI.Interfaces;
using NINA.INDI.Protocol;
using NINA.Profile.Interfaces;
using NUnit.Framework;
using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Test.INDI {

    /// <summary>
    /// A stop or move command that doesn't reach the driver fails instead of returning as if it had worked, and a stop only
    /// counts once the driver answered it. Nothing is ever sent twice. Runs an INDITelescope and an INDIDome against a fake indiserver.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class INDIStopCommandTest {
        private const string Mount = "Telescope Simulator";
        private const string Dome = "Dome Simulator";
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        private FakeIndiServer server = null!;
        private INDIClient client = null!;
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Structure", "NUnit1032", Justification = "Borrowed singleton, restored in TearDown")]
        private INDIClient? previousInstance;
        private FakeIndiServer.Connection main = null!;

        [SetUp]
        public async Task SetUp() {
            server = new FakeIndiServer();
            client = new INDIClient(server.Port, startServer: false);
            // INDIDevice talks to INDIClient.Instance
            previousInstance = INDIClient.SetInstanceForTests(client);
            Assert.That(await client.Connect(), Is.True);
            main = await server.NextConnectionAsync(Timeout);
        }

        [TearDown]
        public void TearDown() {
            client.Dispose();
            // Keep the disposed test client rather than restoring null, as in INDITelescopeParkTest:
            // a real client would kill the machine's indiserver.
            INDIClient.SetInstanceForTests(previousInstance ?? client);
            server.Dispose();
        }

        private static readonly TestCaseData[] MountStops = [
            new TestCaseData((Action<INDITelescope>)(t => t.AbortSlew())).SetArgDisplayNames("AbortSlew"),
            new TestCaseData((Action<INDITelescope>)(t => t.MoveAxis(TelescopeAxes.Secondary, 0))).SetArgDisplayNames("MoveAxis"),
            new TestCaseData((Action<INDITelescope>)(t => t.MoveAxisDirection(TelescopeAxes.Secondary, 0))).SetArgDisplayNames("MoveAxisDirection"),
        ];

        [TestCaseSource(nameof(MountStops))]
        public async Task A_mount_stop_right_after_the_connection_dropped_fails_at_once(Action<INDITelescope> stop) {
            var telescope = await MovingNorthAsync();

            main.Close();
            var watch = Stopwatch.StartNew();

            Assert.That(() => stop(telescope), Throws.TypeOf<INDICommandException>());
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)), "the loss ends the wait, not its timeout");
        }

        [TestCaseSource(nameof(MountStops))]
        public async Task A_mount_stop_after_the_loss_was_noticed_fails(Action<INDITelescope> stop) {
            var telescope = await MovingNorthAsync();

            main.Close();
            await WaitUntilAsync(() => telescope.ServerConnectionLost, "the loss is noticed");

            Assert.That(() => stop(telescope), Throws.TypeOf<INDICommandException>().With.Message.Contains("lost"));
        }

        [TestCaseSource(nameof(MountStops))]
        public async Task An_unanswered_mount_stop_is_reported_and_sent_only_once(Action<INDITelescope> stop) {
            var telescope = await MovingNorthAsync();
            telescope.StopAnswerTimeout = TimeSpan.FromMilliseconds(500);
            var before = Commands();

            Assert.That(() => stop(telescope), Throws.TypeOf<INDICommandException>().With.Message.Contains("not confirmed"));

            await Task.Delay(500);
            Assert.That(Commands() - before, Is.EqualTo(1));
        }

        [Test]
        public async Task The_next_stop_after_an_unanswered_one_is_sent_too() {
            var telescope = await MovingNorthAsync();
            telescope.StopAnswerTimeout = TimeSpan.FromMilliseconds(300);
            var before = Commands();

            Assert.That(() => telescope.MoveAxisDirection(TelescopeAxes.Secondary, 0), Throws.TypeOf<INDICommandException>());
            Assert.That(() => telescope.MoveAxisDirection(TelescopeAxes.Secondary, 0), Throws.TypeOf<INDICommandException>());

            await WaitUntilAsync(() => Commands() - before == 2, "both stops the user asked for are sent");
        }

        [Test]
        public async Task An_abort_succeeds_when_the_driver_answers() {
            var telescope = await MovingNorthAsync();

            var abort = Task.Run(telescope.AbortSlew);
            await main.WaitForAsync("name=\"TELESCOPE_ABORT_MOTION\">", Timeout);
            Assert.That(abort.IsCompleted, Is.False, "written is not yet confirmed");
            main.Send(SetAbort(Mount, "TELESCOPE_ABORT_MOTION", "Ok"));

            Assert.That(async () => await abort.WaitAsync(Timeout), Throws.Nothing);
        }

        [Test]
        public async Task An_abort_the_driver_refuses_fails() {
            var telescope = await MovingNorthAsync();

            var abort = Task.Run(telescope.AbortSlew);
            await main.WaitForAsync("name=\"TELESCOPE_ABORT_MOTION\">", Timeout);
            main.Send(SetAbort(Mount, "TELESCOPE_ABORT_MOTION", "Alert"));

            Assert.That(async () => await abort.WaitAsync(Timeout), Throws.TypeOf<INDICommandException>().With.Message.Contains("reported an error"));
        }

        [Test]
        public async Task The_late_answer_to_the_move_does_not_confirm_the_stop() {
            var telescope = await MovingNorthAsync();
            var before = Commands();

            var stop = Task.Run(() => telescope.MoveAxisDirection(TelescopeAxes.Secondary, 0));
            await WaitUntilAsync(() => Commands() > before, "the stop is sent");
            main.Send(SetMotionNs("Busy", north: true));
            await Task.Delay(300);
            Assert.That(stop.IsCompleted, Is.False);
            main.Send(SetMotionNs("Idle", north: false));

            Assert.That(async () => await stop.WaitAsync(Timeout), Throws.Nothing);
        }

        [Test]
        public async Task A_new_definition_does_not_confirm_a_stop() {
            var telescope = await MovingNorthAsync();

            var abort = Task.Run(telescope.AbortSlew);
            await main.WaitForAsync("name=\"TELESCOPE_ABORT_MOTION\">", Timeout);
            main.Send(DefineAbort(Mount, "TELESCOPE_ABORT_MOTION"));
            await Task.Delay(300);
            Assert.That(abort.IsCompleted, Is.False);
            main.Send(SetAbort(Mount, "TELESCOPE_ABORT_MOTION", "Ok"));

            Assert.That(async () => await abort.WaitAsync(Timeout), Throws.Nothing);
        }

        [Test]
        public async Task A_second_stop_while_the_first_waits_does_not_succeed_before_the_driver_answers() {
            var telescope = await MovingNorthAsync();
            var before = Commands();

            var first = Task.Run(() => telescope.MoveAxisDirection(TelescopeAxes.Secondary, 0));
            await WaitUntilAsync(() => Commands() > before, "the first stop is sent");
            var second = Task.Run(() => telescope.MoveAxisDirection(TelescopeAxes.Secondary, 0));
            await Task.Delay(300);
            Assert.That(second.IsCompleted, Is.False);
            main.Send(SetMotionNs("Idle", north: false));

            Assert.That(async () => await Task.WhenAll(first, second).WaitAsync(Timeout), Throws.Nothing);
        }

        [Test]
        public async Task A_move_started_while_a_stop_waits_is_not_overwritten_when_that_stop_times_out() {
            var telescope = await MovingNorthAsync();
            telescope.StopAnswerTimeout = TimeSpan.FromSeconds(1);
            var before = Commands();

            var stop = Task.Run(() => telescope.MoveAxisDirection(TelescopeAxes.Secondary, 0));
            await WaitUntilAsync(() => Commands() > before, "the stop is sent");
            telescope.MoveAxisDirection(TelescopeAxes.Secondary, -1);

            Assert.That(async () => await stop.WaitAsync(Timeout), Throws.TypeOf<INDICommandException>());
            var motion = telescope.GetSwitchProperty("TELESCOPE_MOTION_NS");
            Assert.That(motion.Switches.Single(sw => sw.Value).Name, Is.EqualTo("MOTION_SOUTH"));
        }

        [Test]
        public async Task An_answer_counts_when_the_property_was_defined_anew_just_before_the_stop() {
            StopProbe probe = null!;
            var telescope = await RegisterTelescopeAsync(info => probe = new StopProbe(info));
            var old = telescope.GetSwitchProperty("TELESCOPE_ABORT_MOTION");
            main.Send(DefineAbort(Mount, "TELESCOPE_ABORT_MOTION"));
            await WaitUntilAsync(() => !ReferenceEquals(telescope.GetSwitchProperty("TELESCOPE_ABORT_MOTION"), old), "the property is defined anew");

            var stop = Task.Run(() => probe.Stop(old));
            await main.WaitForAsync("name=\"TELESCOPE_ABORT_MOTION\">", Timeout);
            main.Send(SetAbort(Mount, "TELESCOPE_ABORT_MOTION", "Ok"));

            Assert.That(async () => await stop.WaitAsync(Timeout), Throws.Nothing);
        }

        [Test]
        public async Task An_axis_at_rest_is_not_stopped_again() {
            var telescope = await RegisterTelescopeAsync();
            var before = Commands();

            telescope.MoveAxisDirection(TelescopeAxes.Primary, 0);
            telescope.MoveAxis(TelescopeAxes.Primary, 0);

            await Task.Delay(200);
            Assert.That(Commands(), Is.EqualTo(before));
        }

        [Test]
        public async Task A_move_does_not_wait_for_an_answer() {
            var telescope = await MovingNorthAsync();
            var watch = Stopwatch.StartNew();

            // The keepalive of the hand control; libindi doesn't answer it
            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1);

            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)));
        }

        [Test]
        public async Task A_failed_write_fails_the_move_and_counts_as_a_lost_connection() {
            var telescope = await RegisterTelescopeAsync();
            BreakSending();

            Assert.That(() => telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1), Throws.InstanceOf<InvalidOperationException>());

            await WaitUntilAsync(() => telescope.ServerConnectionLost, "the loss is reported to the device");
            await server.NextConnectionAsync(Timeout);
        }

        [Test]
        public async Task Another_command_still_returns_after_a_failed_write_but_the_connection_counts_as_lost() {
            var telescope = await RegisterTelescopeAsync();
            BreakSending();

            Assert.That(() => telescope.SetNumberValue("EQUATORIAL_EOD_COORD", "RA", 6), Throws.Nothing);

            await WaitUntilAsync(() => telescope.ServerConnectionLost, "the loss is reported to the device");
        }

        [Test]
        public async Task A_text_that_XML_cannot_carry_is_not_sent_and_keeps_the_connection() {
            var telescope = await RegisterTelescopeAsync();
            var text = new System.Xml.Linq.XElement("newTextVector", new System.Xml.Linq.XElement("oneText", "a\u0001b"));

            Assert.That(client.SendElement(text), Is.False);

            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1);
            await main.WaitForAsync("name=\"TELESCOPE_MOTION_NS\">", Timeout);
            Assert.That(telescope.ServerConnectionLost, Is.False);
        }

        [Test]
        public async Task A_cancelled_slew_stays_cancelled_when_its_abort_is_not_confirmed() {
            var telescope = await RegisterTelescopeAsync();
            telescope.StopAnswerTimeout = TimeSpan.FromMilliseconds(300);
            using var cts = new CancellationTokenSource();

            var slew = telescope.SlewToCoordinatesTaskAsync(5.5, 22.0, cts.Token);
            await main.WaitForAsync("name=\"EQUATORIAL_EOD_COORD\">", Timeout);
            cts.Cancel();

            Assert.That(async () => await slew.WaitAsync(Timeout), Throws.InstanceOf<OperationCanceledException>());
        }

        // As after waiting for another slew: neither the target may go out nor an abort, which would stop that other slew
        [TestCase(false)]
        [TestCase(true)]
        public async Task A_slew_that_is_already_cancelled_sends_nothing(bool altAz) {
            var telescope = await RegisterTelescopeAsync();
            telescope.StopAnswerTimeout = TimeSpan.FromMilliseconds(300);
            var before = main.Received;
            var cancelled = new CancellationToken(canceled: true);

            var slew = altAz ? telescope.SlewToAltAzTaskAsync(180, 45, cancelled) : telescope.SlewToCoordinatesTaskAsync(5.5, 22.0, cancelled);

            Assert.That(async () => await slew.WaitAsync(Timeout), Throws.InstanceOf<OperationCanceledException>());
            await Task.Delay(200);
            Assert.That(main.Received, Is.EqualTo(before));
        }

        [Test]
        public async Task A_dome_stop_right_after_the_connection_dropped_fails_at_once() {
            var dome = await RegisterDomeAsync();

            main.Close();
            var watch = Stopwatch.StartNew();

            Assert.That(dome.Abort, Throws.TypeOf<INDICommandException>());
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
        }

        [Test]
        public async Task A_dome_stop_after_the_loss_was_noticed_fails() {
            var dome = await RegisterDomeAsync();

            main.Close();
            await WaitUntilAsync(() => dome.ServerConnectionLost, "the loss is noticed");

            Assert.That(dome.Abort, Throws.TypeOf<INDICommandException>());
        }

        [Test]
        public async Task A_dome_stop_is_confirmed_by_the_driver() {
            var dome = await RegisterDomeAsync();
            dome.StopAnswerTimeout = TimeSpan.FromSeconds(1);

            var stop = Task.Run(dome.Abort);
            await main.WaitForAsync("name=\"DOME_ABORT_MOTION\">", Timeout);
            main.Send(SetAbort(Dome, "DOME_ABORT_MOTION", "Ok"));
            Assert.That(async () => await stop.WaitAsync(Timeout), Throws.Nothing);

            Assert.That(dome.Abort, Throws.TypeOf<INDICommandException>().With.Message.Contains("not confirmed"), "no answer to the second one");
        }

        [Test]
        public void StopSlew_passes_the_failure_on_and_the_mount_can_still_slew() {
            var fake = new Mock<IINDITelescope>();
            fake.Setup(d => d.AbortSlew()).Throws(new INDICommandException("not confirmed"));
            var telescope = new TestIndiTelescope(fake.Object);

            Assert.That(telescope.StopSlew, Throws.TypeOf<INDICommandException>());
            Assert.That(telescope.CanSlew, Is.True);
        }

        [Test]
        public void StopSlew_after_the_loss_fails_and_the_mount_can_still_slew() {
            var fake = new Mock<IINDITelescope>();
            fake.SetupGet(d => d.ServerConnectionLost).Returns(true);
            var telescope = new TestIndiTelescope(fake.Object);

            Assert.That(telescope.StopSlew, Throws.InvalidOperationException);
            Assert.That(telescope.CanSlew, Is.True);
        }

        [Test]
        public void Every_dome_stop_passes_the_failure_on() {
            var fake = new Mock<IINDIDome>();
            fake.Setup(d => d.Abort()).Throws(new INDICommandException("not confirmed"));
            var dome = new TestIndiDome(fake.Object);

            Assert.That(async () => await dome.StopAll(), Throws.TypeOf<INDICommandException>());
            Assert.That(async () => await dome.StopSlewing(), Throws.TypeOf<INDICommandException>());
            Assert.That(async () => await dome.StopShutter(), Throws.TypeOf<INDICommandException>());
        }

        /// <summary>Stops with a property that was looked up earlier, as a caller that a new definition overtook does.</summary>
        private sealed class StopProbe(INDIDeviceInfo info) : INDITelescope(info) {
            public void Stop(INDISwitchProperty prop) => SendStop("Stopping", prop, sw => sw.Value = true, _ => true);
        }

        private sealed class TestIndiTelescope : IndiTelescope {
            public TestIndiTelescope(IINDITelescope fake)
                : base(new INDIDeviceInfo { Id = Mount, Name = Mount, Interface = DeviceInterface.TELESCOPE_INTERFACE }, Mock.Of<IProfileService>()) {
                device = fake;
            }
        }

        private sealed class TestIndiDome : IndiDome {
            public TestIndiDome(IINDIDome fake) : base(new INDIDeviceInfo { Id = Dome, Name = Dome, Interface = DeviceInterface.DOME_INTERFACE }) {
                device = fake;
            }
        }

        // The next write fails while the server's side stays open, so only the write can reveal the loss
        private void BreakSending() {
            var tcp = (TcpClient)typeof(INDIClient).GetField("_tcpClient", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(client)!;
            // Not Socket.Shutdown: it marks the socket as disconnected, and then nothing is written at all
            Assert.That(shutdown((int)tcp.Client.Handle, 1), Is.Zero);
        }

        [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
        private static extern int shutdown(int socket, int how);

        private int Commands() {
            return main.Received.Split("<newSwitchVector").Length - 1;
        }

        private async Task<INDITelescope> MovingNorthAsync() {
            var telescope = await RegisterTelescopeAsync();
            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1);
            await main.WaitForAsync("name=\"TELESCOPE_MOTION_NS\">", Timeout);
            main.Send(SetMotionNs("Busy", north: true));
            await WaitUntilAsync(() => telescope.GetSwitchProperty("TELESCOPE_MOTION_NS").State == PropertyState.Busy, "the mount moves");
            return telescope;
        }

        private async Task<INDITelescope> RegisterTelescopeAsync(Func<INDIDeviceInfo, INDITelescope>? make = null) {
            var info = new INDIDeviceInfo { Id = Mount, Name = Mount, Interface = DeviceInterface.TELESCOPE_INTERFACE };
            var create = Task.Run(() => make?.Invoke(info) ?? new INDITelescope(info));
            await main.WaitForAsync($"<getProperties version=\"1.7\" device=\"{Mount}\" />", Timeout);
            main.Send(DefineConnection(Mount)
                + DefineAbort(Mount, "TELESCOPE_ABORT_MOTION")
                + $"<defSwitchVector device=\"{Mount}\" name=\"ON_COORD_SET\" label=\"On Set\" group=\"Main Control\" state=\"Idle\" perm=\"rw\" rule=\"OneOfMany\" timeout=\"60\">"
                + "<defSwitch name=\"TRACK\" label=\"Track\">On</defSwitch><defSwitch name=\"SLEW\" label=\"Slew\">Off</defSwitch><defSwitch name=\"SYNC\" label=\"Sync\">Off</defSwitch></defSwitchVector>\n"
                + $"<defNumberVector device=\"{Mount}\" name=\"EQUATORIAL_EOD_COORD\" label=\"Eq. Coordinates\" group=\"Main Control\" state=\"Idle\" perm=\"rw\" timeout=\"60\" timestamp=\"2026-11-01T20:00:00\">"
                + "<defNumber name=\"RA\" label=\"RA\" format=\"%010.6m\" min=\"0\" max=\"24\" step=\"0\">5.5</defNumber><defNumber name=\"DEC\" label=\"DEC\" format=\"%010.6m\" min=\"-90\" max=\"90\" step=\"0\">22</defNumber></defNumberVector>\n"
                + $"<defNumberVector device=\"{Mount}\" name=\"HORIZONTAL_COORD\" label=\"Horizontal Coordinates\" group=\"Main Control\" state=\"Idle\" perm=\"rw\" timeout=\"60\" timestamp=\"2026-11-01T20:00:00\">"
                + "<defNumber name=\"ALT\" label=\"Alt\" format=\"%010.6m\" min=\"-90\" max=\"90\" step=\"0\">40</defNumber><defNumber name=\"AZ\" label=\"Az\" format=\"%010.6m\" min=\"0\" max=\"360\" step=\"0\">170</defNumber></defNumberVector>\n"
                + $"<defSwitchVector device=\"{Mount}\" name=\"TELESCOPE_MOTION_WE\" label=\"Motion W/E\" group=\"Motion Control\" state=\"Idle\" perm=\"rw\" rule=\"AtMostOne\" timeout=\"60\">"
                + "<defSwitch name=\"MOTION_WEST\" label=\"West\">Off</defSwitch><defSwitch name=\"MOTION_EAST\" label=\"East\">Off</defSwitch></defSwitchVector>\n"
                + $"<defSwitchVector device=\"{Mount}\" name=\"TELESCOPE_MOTION_NS\" label=\"Motion N/S\" group=\"Motion Control\" state=\"Idle\" perm=\"rw\" rule=\"AtMostOne\" timeout=\"60\">"
                + "<defSwitch name=\"MOTION_NORTH\" label=\"North\">Off</defSwitch><defSwitch name=\"MOTION_SOUTH\" label=\"South\">Off</defSwitch></defSwitchVector>\n");
            var telescope = await create.WaitAsync(Timeout);
            await WaitUntilAsync(() => telescope.GetSwitchProperty("TELESCOPE_MOTION_NS") != null, "the properties are defined");
            return telescope;
        }

        private async Task<INDIDome> RegisterDomeAsync() {
            var create = Task.Run(() => new INDIDome(new INDIDeviceInfo { Id = Dome, Name = Dome, Interface = DeviceInterface.DOME_INTERFACE }));
            await main.WaitForAsync($"<getProperties version=\"1.7\" device=\"{Dome}\" />", Timeout);
            main.Send(DefineConnection(Dome) + DefineAbort(Dome, "DOME_ABORT_MOTION"));
            var dome = await create.WaitAsync(Timeout);
            await WaitUntilAsync(() => dome.GetSwitchProperty("DOME_ABORT_MOTION") != null, "the properties are defined");
            // The connect handshake is not under test here
            dome.Connected = true;
            return dome;
        }

        private static string DefineConnection(string device) {
            return $"<defSwitchVector device=\"{device}\" name=\"CONNECTION\" label=\"Connection\" group=\"Main\" state=\"Idle\" perm=\"rw\" rule=\"OneOfMany\" timeout=\"60\">"
                + "<defSwitch name=\"CONNECT\" label=\"Connect\">On</defSwitch><defSwitch name=\"DISCONNECT\" label=\"Disconnect\">Off</defSwitch></defSwitchVector>\n";
        }

        private static string DefineAbort(string device, string property) {
            return $"<defSwitchVector device=\"{device}\" name=\"{property}\" label=\"Abort Motion\" group=\"Main Control\" state=\"Idle\" perm=\"rw\" rule=\"AtMostOne\" timeout=\"60\">"
                + "<defSwitch name=\"ABORT\" label=\"Abort\">Off</defSwitch></defSwitchVector>\n";
        }

        private static string SetAbort(string device, string property, string state) {
            return $"<setSwitchVector device=\"{device}\" name=\"{property}\" state=\"{state}\" timeout=\"60\" timestamp=\"2026-11-01T20:00:05\"><oneSwitch name=\"ABORT\">Off</oneSwitch></setSwitchVector>\n";
        }

        private static string SetMotionNs(string state, bool north) {
            return $"<setSwitchVector device=\"{Mount}\" name=\"TELESCOPE_MOTION_NS\" state=\"{state}\" timeout=\"60\" timestamp=\"2026-11-01T20:00:05\">"
                + $"<oneSwitch name=\"MOTION_NORTH\">{(north ? "On" : "Off")}</oneSwitch><oneSwitch name=\"MOTION_SOUTH\">Off</oneSwitch></setSwitchVector>\n";
        }

        private static async Task WaitUntilAsync(Func<bool> condition, string because) {
            var deadline = DateTime.UtcNow + Timeout;
            while (!condition()) {
                if (DateTime.UtcNow > deadline) {
                    Assert.Fail($"Timed out waiting until {because}");
                }
                await Task.Delay(10);
            }
        }
    }
}
