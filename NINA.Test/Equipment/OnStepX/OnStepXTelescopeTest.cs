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
using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Equipment.Equipment.MyTelescope;
using NINA.Equipment.Interfaces;
using NINA.Equipment.SDK.TelescopeSDKs.OnStepXSDK;
using NINA.Profile.Interfaces;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Test.Equipment.OnStepX {

    [TestFixture]
    public class OnStepXTelescopeTest {

        // :GU# of the UMi17S: n = not tracking, N = not slewing, p = not parked
        private const string Idle = "nNpEW260#";
        private const string Tracking = "NpEW260#";
        private const string TrackingAndSlewing = "pEW260#";
        private const string ManualMove = "NpgEW260#";

        private static (OnStepXTelescope Telescope, FakeOnStepXPort Port) Create(FakeOnStepXPort port, string serialPort = "/dev/fake", bool timeSync = false,
            NINA.Profile.Profile? profile = null) {
            profile ??= new NINA.Profile.Profile();
            profile.TelescopeSettings.SerialPort = serialPort;
            profile.TelescopeSettings.TimeSync = timeSync;
            profile.ApplicationSettings.DevicePollingInterval = 0.05;
            var profileService = new Mock<IProfileService>();
            profileService.SetupGet(p => p.ActiveProfile).Returns(profile);

            var telescope = new OnStepXTelescope(profileService.Object,
                _ => OnStepXDevice.Connect(new OnStepXTransport(port), TimeSpan.Zero, TimeSpan.Zero));
            return (telescope, port);
        }

        private static async Task<(OnStepXTelescope Telescope, FakeOnStepXPort Port)> Connected(FakeOnStepXPort port, bool timeSync = false) {
            var (telescope, _) = Create(port, timeSync: timeSync);
            Assert.That(await telescope.Connect(CancellationToken.None), Is.True);
            port.Written.Clear();
            return (telescope, port);
        }

        private static IProfileService ProfileWithPort(string serialPort) {
            var profile = new NINA.Profile.Profile();
            profile.TelescopeSettings.SerialPort = serialPort;
            var profileService = new Mock<IProfileService>();
            profileService.SetupGet(p => p.ActiveProfile).Returns(profile);
            return profileService.Object;
        }

        [Test]
        public async Task Discover_NamesTheEntryAfterTheModelAndClosesThePort() {
            var port = FakeOnStepXPort.Umi17S();

            var telescope = await OnStepXTelescope.Discover(ProfileWithPort("/dev/fake-scan"),
                _ => OnStepXDevice.Connect(new OnStepXTransport(port), TimeSpan.Zero, TimeSpan.Zero), _ => false);

            Assert.That(telescope.DisplayName, Is.EqualTo("Proxisky UMi17S (OnStepX)"));
            Assert.That(telescope.Name, Is.EqualTo("OnStepX (serial)"), "the name the profile remembers stays the same");
            Assert.That(telescope.Connected, Is.False);
            Assert.That(port.IsOpen, Is.False);
        }

        [Test]
        public async Task Discover_PortOpenInThisProcess_IsNotTouched() {
            int opened = 0;
            var telescope = await OnStepXTelescope.Discover(ProfileWithPort("/dev/fake-busy"),
                _ => { opened++; throw new IOException("busy"); }, _ => true);

            Assert.That(opened, Is.Zero, "the scan must not open a port this process has open");
            Assert.That(telescope.DisplayName, Is.EqualTo("OnStepX (serial)"));
        }

        [Test]
        public async Task Discover_NothingAnswers_KeepsTheGenericName() {
            var silent = new FakeOnStepXPort { DefaultReply = null };

            var telescope = await OnStepXTelescope.Discover(ProfileWithPort("/dev/fake-silent"),
                _ => OnStepXDevice.Connect(new OnStepXTransport(silent), TimeSpan.Zero, TimeSpan.Zero), _ => false);

            Assert.That(telescope.DisplayName, Is.EqualTo("OnStepX (serial)"));
            Assert.That(silent.IsOpen, Is.False);
        }

        [Test]
        public async Task Discover_WithoutSerialPort_DoesNotScan() {
            int opened = 0;
            var telescope = await OnStepXTelescope.Discover(ProfileWithPort(""),
                _ => { opened++; throw new IOException("no port"); }, _ => false);

            Assert.That(opened, Is.Zero);
            Assert.That(telescope.DisplayName, Is.EqualTo("OnStepX (serial)"));
        }

        [Test]
        public async Task PreferredPierSide_IsSetAtConnect() {
            var profile = new NINA.Profile.Profile();
            profile.TelescopeSettings.PreferredPierSide = "west";
            var port = FakeOnStepXPort.Umi17S().On(":SX96,W#", "1");
            var (telescope, _) = Create(port, profile: profile);

            Assert.That(await telescope.Connect(CancellationToken.None), Is.True);

            Assert.That(port.Written, Does.Contain(":SX96,W#"));
        }

        [Test]
        public async Task PreferredPierSide_Empty_LeavesTheMountsOwn() {
            var (_, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.Written.Clear();

            Assert.That(port.Written.Any(c => c.StartsWith(":SX96")), Is.False);
        }

        [Test]
        public async Task PreferredPierSide_ChangedWhileConnected_IsSetAtOnce() {
            var profile = new NINA.Profile.Profile();
            var port = FakeOnStepXPort.Umi17S().On(":SX96,E#", "1");
            var (telescope, _) = Create(port, profile: profile);
            await telescope.Connect(CancellationToken.None);
            port.Written.Clear();

            profile.TelescopeSettings.PreferredPierSide = "East";

            Assert.That(port.Written, Is.EqualTo(new[] { ":SX96,E#" }));
        }

        [Test]
        public async Task PreferredPierSide_Refused_DoesNotFailTheConnect() {
            var profile = new NINA.Profile.Profile();
            profile.TelescopeSettings.PreferredPierSide = "Best";
            var port = FakeOnStepXPort.Umi17S().On(":SX96,B#", "0").On(":GE#", "04#");
            var (telescope, _) = Create(port, profile: profile);

            Assert.That(await telescope.Connect(CancellationToken.None), Is.True);
            Assert.That(port.Written, Does.Contain(":SX96,B#"));
        }

        [Test]
        public async Task MeridianFlip_EndingOnTheSameSide_IsNotASuccess() {
            // LST 22:43:54 (:GS#), target half an hour past the meridian: NINA expects pierEast ('T'); the mount stays 'W'
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":MS#", "0").On(":GR#", "22:13:54#").On(":GD#", "+20*00:00#"));
            port.DefaultReply = "1";
            port.On(":GU#", "NpEW260#");
            var target = new Coordinates(Angle.ByHours(22 + 43 / 60.0 + 54 / 3600.0 - 0.5), Angle.ByDegree(20), Epoch.JNOW);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));

            Assert.That(async () => await telescope.MeridianFlip(target, cts.Token), Throws.InstanceOf<OperationCanceledException>(),
                "it waits to retry instead of returning success");
            Assert.That(port.Written, Does.Contain(":MS#"));
        }

        [Test]
        public async Task MeridianFlip_EndingOnTheExpectedSide_Succeeds() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":MS#", "0").On(":GR#", "22:13:54#").On(":GD#", "+20*00:00#"));
            port.DefaultReply = "1";
            port.On(":GU#", "NpEW260#", "NpET260#");
            var target = new Coordinates(Angle.ByHours(22 + 43 / 60.0 + 54 / 3600.0 - 0.5), Angle.ByDegree(20), Epoch.JNOW);

            Assert.That(await telescope.MeridianFlip(target, CancellationToken.None), Is.True);
        }

        [Test]
        public async Task Connect_WithoutSerialPort_Fails() {
            var (telescope, port) = Create(FakeOnStepXPort.Umi17S(), serialPort: "");

            Assert.That(await telescope.Connect(CancellationToken.None), Is.False);
            Assert.That(telescope.Connected, Is.False);
            Assert.That(port.Written, Is.Empty);
        }

        [Test]
        public async Task Connect_Umi17S_ReadsItsState() {
            var (telescope, _) = await Connected(FakeOnStepXPort.Umi17S());

            Assert.That(telescope.Connected, Is.True);
            Assert.That(telescope.DisplayName, Is.EqualTo("Proxisky UMi17S (OnStepX)"));
            Assert.That(telescope.Id, Is.EqualTo(OnStepXTelescope.DeviceId));
            Assert.That(telescope.RightAscension, Is.EqualTo(4 + 15 / 3600.0).Within(1e-9));
            Assert.That(telescope.Declination, Is.EqualTo(90.0).Within(1e-9));
            Assert.That(telescope.Altitude, Is.EqualTo(48 + 40 / 60.0).Within(1e-9));
            Assert.That(telescope.SiteLatitude, Is.EqualTo(48 + 40 / 60.0).Within(1e-9));
            Assert.That(telescope.SiteLongitude, Is.EqualTo(8 + 14 / 60.0).Within(1e-9));
            Assert.That(telescope.SideOfPier, Is.EqualTo(PierSide.pierWest));
            Assert.That(telescope.AlignmentMode, Is.EqualTo(AlignmentMode.GermanPolar));
            Assert.That(telescope.TrackingEnabled, Is.False);
            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Stopped));
            Assert.That(telescope.AtPark, Is.False);
            Assert.That(telescope.Slewing, Is.False);
            Assert.That(telescope.GuideRateRightAscensionArcsecPerSec, Is.EqualTo(15.041).Within(0.001));
            Assert.That(telescope.EquatorialSystem, Is.EqualTo(Epoch.JNOW));
        }

        // TelescopeVM's "Sync to mount" sets the site on every connect; the controller keeps it in NV memory
        [Test]
        public async Task TheSiteTheControllerHolds_IsNotWrittenAgain() {
            var port = FakeOnStepXPort.Umi17S().On(":Gv#", "520.0#");
            var (telescope, _) = await Connected(port);
            port.DefaultReply = "1";

            telescope.SiteLatitude = 48 + 40 / 60.0;
            telescope.SiteLongitude = 8 + 14 / 60.0 + 0.5 / 3600;
            telescope.SiteElevation = 520.05;

            Assert.That(port.Written.Where(c => c.StartsWith(":St") || c.StartsWith(":Sg") || c.StartsWith(":Sv")), Is.Empty);
        }

        [Test]
        public async Task AChangedSite_IsWritten() {
            var port = FakeOnStepXPort.Umi17S().On(":Gv#", "520.0#");
            var (telescope, _) = await Connected(port);
            port.DefaultReply = "1";

            telescope.SiteLatitude = 48.5;
            telescope.SiteLongitude = 8 + 14 / 60.0;
            telescope.SiteElevation = 300;

            Assert.That(port.Written.Count(c => c.StartsWith(":St")), Is.EqualTo(1), "the longitude it then sets is the one already written");
            Assert.That(port.Written, Does.Contain(":St+48:30:0.00#"));
            Assert.That(port.Written, Does.Contain(":Sv+300.0#"));
            Assert.That(telescope.SiteLatitude, Is.EqualTo(48.5).Within(1e-9));
        }

        [Test]
        public async Task AnElevationTheControllerDoesNotReport_IsWritten() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.DefaultReply = "1";

            telescope.SiteElevation = telescope.SiteElevation;

            Assert.That(port.Written.Any(c => c.StartsWith(":Sv")), Is.True, "the value shown is the profile's, not the controller's");
        }

        [Test]
        public async Task Connect_WithTimeSync_SetsTheControllerClock() {
            // the clock commands' replies depend on the time; accept them all
            var port = FakeOnStepXPort.Umi17S();
            port.DefaultReply = "1";
            var (telescope, _) = Create(port, timeSync: true);

            await telescope.Connect(CancellationToken.None);

            Assert.That(port.Written.Any(c => c.StartsWith(":SG")), Is.True);
            Assert.That(port.Written.Any(c => c.StartsWith(":SL")), Is.True);
            Assert.That(port.Written.Any(c => c.StartsWith(":SC")), Is.True);
        }

        [Test]
        public async Task State_IsReadOncePerPoll() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            _ = telescope.RightAscension;
            _ = telescope.Declination;
            _ = telescope.AtPark;
            _ = telescope.TrackingEnabled;

            Assert.That(port.Written.Count(c => c == ":GU#"), Is.EqualTo(1));
        }

        [Test]
        public async Task SlewToCoordinates_WhileTracking_GoesAndWaitsForTheEnd() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "0")
                .On(":GR#", "05:00:00#")
                .On(":GD#", "+20*00:00#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking, TrackingAndSlewing, TrackingAndSlewing, Tracking);

            bool done = await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None);

            Assert.That(done, Is.True);
            Assert.That(port.Written, Does.Contain(":MS#"));
            Assert.That(port.Written, Has.None.EqualTo(":Te#"));
            Assert.That(port.Written.Count(c => c == ":GU#"), Is.GreaterThanOrEqualTo(3), "polled until the slew ended");
            Assert.That(telescope.TargetCoordinates, Is.Null);
        }

        [Test]
        public async Task SlewToCoordinates_RightAfterTrackingOn_RetriesABelowHorizonRefusalOnce() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":Te#", "1")
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "1", "0")
                .On(":GR#", "05:00:00#")
                .On(":GD#", "+20*00:00#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Idle, Tracking);

            bool done = await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None);

            Assert.That(done, Is.True);
            Assert.That(port.Written, Does.Contain(":Te#"));
            Assert.That(port.Written.Count(c => c == ":MS#"), Is.EqualTo(2));
        }

        [Test]
        public async Task SlewToCoordinates_Refused_Throws() {
            // TelescopeVM ignores the result: only an exception keeps it from carrying on as if the mount had arrived
            var port = FakeOnStepXPort.Umi17S()
                .On(":GU#", Tracking)
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "6");
            var (telescope, _) = await Connected(port);

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("refused the goto").And.Message.Contains("outside limits"));
            Assert.That(port.Written.Count(c => c == ":MS#"), Is.EqualTo(1));
            Assert.That(telescope.TargetCoordinates, Is.Null);
        }

        [Test]
        public async Task SlewToCoordinates_TargetRefused_Throws() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":GU#", Tracking)
                .On(":Sr05:00:00.0000#", "0");
            var (telescope, _) = await Connected(port);

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None),
                Throws.InvalidOperationException);
            Assert.That(port.Written, Has.None.EqualTo(":MS#"));
        }

        [Test]
        public async Task SlewToCoordinates_Parked_Throws() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", "nNPEW260#"));

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("parked"));
            Assert.That(port.Written, Has.None.EqualTo(":MS#"));
        }

        [Test]
        public async Task SlewToCoordinates_Cancelled_StopsTheMount() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "0");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking, TrackingAndSlewing);
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), cancel.Token),
                Throws.InstanceOf<OperationCanceledException>());
            Assert.That(port.Written.Skip(port.Written.IndexOf(":MS#")), Does.Contain(":Q#"));
        }

        [Test]
        public async Task SlewToCoordinates_PausedAtHome_ThrowsInsteadOfWaiting() {
            // 'w': OnStepX's pause at home on a meridian flip waits for :SX99,1# or a button; not a slew any more
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "0");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking, TrackingAndSlewing, "pwEW260#");
            var clock = System.Diagnostics.Stopwatch.StartNew();

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("waits at home"));
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
        }

        [Test]
        public async Task SlewToCoordinates_StoppedShortOfTheTarget_Throws() {
            // a limit, :Q# from another client or a second :MS# ends the goto like an arrival in :GU# (Goto.cpp)
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "0")
                .On(":GR#", "05:00:00#")
                .On(":GD#", "+35*00:00#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking, TrackingAndSlewing, Tracking);

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("° from the target"));
            Assert.That(telescope.TargetCoordinates, Is.Null);
        }

        [Test]
        public async Task SlewToCoordinates_EndingWithinTheTolerance_Arrives() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "0")
                .On(":GR#", "05:00:01#")
                .On(":GD#", "+20*00:30#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking, TrackingAndSlewing, Tracking);

            Assert.That(await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None), Is.True);
        }

        [Test]
        public async Task SlewToCoordinates_Arrived_LogsHowFarFromTheTarget() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "0")
                .On(":GRH#", "05:00:00.0000#")
                .On(":GDH#", "+20*00:12.500#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking, TrackingAndSlewing, Tracking);

            var log = await CaptureLog(() =>
                telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None));

            Assert.That(log, Has.Some.Contains("goto ended 12.5\" from the target"));
        }

        [Test]
        public async Task SlewToCoordinates_UnansweredGotoThatRuns_GoesOn() {
            // a lost :MS# reply (USB hang) while the controller started the goto: the status decides, as for :hP#
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", (string?)null);
            var (telescope, _) = await Connected(port);
            // away from the target until the goto has run, so only the running goto can confirm it
            port.On(":GU#", Tracking, TrackingAndSlewing, TrackingAndSlewing, Tracking);
            port.On(":GR#", "22:00:00#", "03:00:00#", "04:30:00#", "05:00:00#");
            port.On(":GD#", "+60*00:00#", "+40*00:00#", "+25*00:00#", "+20*00:00#");

            bool done = await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None);

            Assert.That(done, Is.True);
            Assert.That(port.Written, Has.None.EqualTo(":Q#"));
        }

        [Test]
        public async Task SlewToCoordinates_UnansweredGotoAtTheTarget_Arrives() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", (string?)null)
                .On(":GR#", "05:00:00#")
                .On(":GD#", "+20*00:00#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking);

            Assert.That(await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None), Is.True);
        }

        [Test]
        public async Task SlewToCoordinates_UnansweredGotoThatDoesNotStart_StopsAndThrows() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", (string?)null)
                .On(":GR#", "22:00:00#")
                .On(":GD#", "+60*00:00#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking);
            telescope.UnansweredGotoStartTimeout = TimeSpan.FromSeconds(1);

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("no reply to :MS#"));
            Assert.That(port.Written.Skip(port.Written.IndexOf(":MS#")), Does.Contain(":Q#"), "a goto that starts late is stopped");
            Assert.That(telescope.TargetCoordinates, Is.Null);
        }

        [Test]
        public async Task SlewToCoordinates_UnansweredGotoNearTheTarget_DoesNotCountAsArrived() {
            // half a degree away, as before a centering correction: a lost :MS# must not pass for an arrival
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", (string?)null)
                .On(":GR#", "05:00:00#")
                .On(":GD#", "+20*30:00#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking);
            telescope.UnansweredGotoStartTimeout = TimeSpan.FromSeconds(1);

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("no reply to :MS#"));
            Assert.That(port.Written, Does.Contain(":Q#"));
        }

        [Test]
        public async Task SlewToCoordinates_WhileAPulseRuns_WaitsAndTriesAgain() {
            // Goto::validate answers 8 during any guide motion; a pulse or a braking move ends by itself
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "8", "8", "0")
                .On(":GR#", "05:00:00#")
                .On(":GD#", "+20*00:00#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking, "NpGEW260#", "NpGEW260#", Tracking);

            bool done = await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None);

            Assert.That(done, Is.True);
            Assert.That(port.Written.Count(c => c == ":MS#"), Is.EqualTo(3), "the second refusal is a brake that no flag shows");
            Assert.That(port.Written, Has.None.EqualTo(":Q#"));
        }

        [Test]
        public async Task SlewToCoordinates_MotionThatDoesNotEnd_Throws() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "8");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", ManualMove);
            telescope.GotoStandstillTimeout = TimeSpan.FromSeconds(0.5);

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("already in motion"));
        }

        [Test]
        public async Task SlewToCoordinates_CancelledWhileWaitingForStandstill_StopsTheMount() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "8");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", ManualMove);
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), cancel.Token),
                Throws.InstanceOf<OperationCanceledException>());
            Assert.That(port.Written, Does.Contain(":Q#"));
        }

        [TestCase(":MS#")]
        [TestCase(":hP#")]
        [TestCase(":hC#")]
        public async Task PulseGuide_WhileAMotionCommandWaitsForItsReply_IsRefused(string command) {
            // the controller may have started already, and a pulse would abort the motion (Guide::validate)
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "0")
                .On(":GR#", "05:00:00#")
                .On(":GD#", "+20*00:00#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking);
            Exception? refusal = null;
            port.AfterWrite = written => {
                if (written == command) {
                    port.AfterWrite = null;
                    refusal = Assert.Catch(() => telescope.PulseGuideForGuider(GuideDirections.guideNorth, 100));
                    port.On(":GU#", command == ":hP#" ? "nNPEW260#" : command == ":hC#" ? "nNpHEW260#" : Tracking);
                }
            };

            await (command switch {
                ":hP#" => telescope.Park(CancellationToken.None),
                ":hC#" => telescope.FindHome(CancellationToken.None),
                _ => telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None),
            });

            Assert.That(refusal, Is.InstanceOf<InvalidOperationException>().With.Message.Contains("just been started"));
            Assert.That(port.Written.Any(c => c.StartsWith(":Mg")), Is.False);
        }

        [Test]
        public async Task PulseGuide_AfterARefusedGoto_IsSent() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":GU#", Tracking)
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "6");
            var (telescope, _) = await Connected(port);

            Assert.That(async () => await telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None),
                Throws.InvalidOperationException);
            telescope.PulseGuideForGuider(GuideDirections.guideNorth, 100);

            Assert.That(port.Written, Does.Contain(":Mgn0100#"));
        }

        [Test]
        public async Task PulseGuide_RightAfterAGotoStarted_IsRefused() {
            // a pulse aborts a goto (Guide::validate), and the last status may predate :MS#
            var port = FakeOnStepXPort.Umi17S()
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":MS#", "0")
                .On(":GR#", "05:00:00#")
                .On(":GD#", "+20*00:00#");
            var (telescope, _) = await Connected(port);
            port.On(":GU#", Tracking);
            var slew = telescope.SlewToCoordinates(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW), CancellationToken.None);
            await WaitUntil(() => port.Written.Contains(":MS#"));

            Assert.That(() => telescope.PulseGuideForGuider(GuideDirections.guideNorth, 100),
                Throws.InstanceOf<InvalidOperationException>().With.Message.Contains("just been started"));
            Assert.That(port.Written.Any(c => c.StartsWith(":Mg")), Is.False);
            Assert.That(await slew, Is.True);
        }

        [Test]
        public async Task Park_DuringAManualMove_StopsFirst() {
            // Park::request refuses while a guide motion runs (Park.cpp)
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", "NpgEW260#", "NpgEW260#", Tracking, "nIEW260#", "nNPEW260#");

            await telescope.Park(CancellationToken.None);

            var commands = port.Written.Where(c => !c.StartsWith(":G")).ToList();
            Assert.That(commands, Is.EqualTo(new[] { ":Q#", ":hP#" }));
            Assert.That(telescope.AtPark, Is.True);
        }

        [Test]
        public void Park_NotConnected_Throws() {
            var (telescope, _) = Create(FakeOnStepXPort.Umi17S());

            Assert.That(async () => await telescope.Park(CancellationToken.None), Throws.InvalidOperationException.With.Message.Contains("not connected"));
        }

        [Test]
        public async Task Park_WaitsUntilParked() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", Tracking, "nIEW260#", "nIEW260#", "nNPEW260#");

            await telescope.Park(CancellationToken.None);

            Assert.That(port.Written, Does.Contain(":hP#"));
            Assert.That(telescope.AtPark, Is.True);
        }

        [Test]
        public async Task FindHome_EndsWhenTheControllerClearsItsHomingFlag() {
            // OnStepX 10.20a without home sensors: a goto with 'h', then 'h' cleared; after a long slew without 'H'
            // (the UMi17S at 23:28: "nNpET290")
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", Tracking, "nphET290#", "nphET290#", "nNpET290#");
            var clock = System.Diagnostics.Stopwatch.StartNew();

            await telescope.FindHome(CancellationToken.None);

            Assert.That(port.Written, Does.Contain(":hC#"));
            Assert.That(port.Written.Count(c => c == ":GU#"), Is.EqualTo(4));
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)), "no standstill wait once 'h' is gone");
        }

        [Test]
        public async Task FindHome_KeepsWaitingWhileTheHomingFlagIsSet() {
            // homing with sensors runs as a guide, not a goto: no slew, but 'h' until the controller is done
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", Tracking, "nNphEo290#", "nNphEo290#", "nNphEo290#", "nNpHEo290#");

            await telescope.FindHome(CancellationToken.None);

            Assert.That(port.Written.Count(c => c == ":GU#"), Is.EqualTo(5));
            Assert.That(telescope.AtHome, Is.True);
        }

        [Test]
        public async Task FindHome_WithSensors_WaitsForTheOffsetMoveAfterTheFlagClears() {
            // Home::guideDone clears 'h' at the sensors, then moves the sense offset with axis gotos: no flag, pier side
            // still 'W', until the mount arrives at home ('H', pier side 'o'). The UMi17S on 2026-10-10 15:05.
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", Tracking, "nNphEW290#", "nNphEW290#", "nNpEW290#", "nNpEW290#", "nNpEW290#", "nNpHEo290#");

            await telescope.FindHome(CancellationToken.None);

            Assert.That(port.Written.Count(c => c == ":GU#"), Is.EqualTo(7));
            Assert.That(telescope.AtHome, Is.True);
        }

        [Test]
        public async Task FindHome_WithSensors_EndsAtStandstillWithoutTheHomeFlag() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", Tracking, "nNphEW290#", "nNpEW290#");
            var clock = System.Diagnostics.Stopwatch.StartNew();

            await telescope.FindHome(CancellationToken.None);

            Assert.That(clock.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(3)), "waits for the offset move to end");
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(6)));
        }

        [Test]
        public async Task Park_Refused_ThrowsTheReasonAtOnce() {
            // TelescopeVM logs "Mount has parked" unless Park throws; OnStepX 10.24c refused :hP# without a park position
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":hP#", "0").On(":GE#", "12#"));
            port.On(":GU#", Tracking);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            Assert.That(async () => await telescope.Park(CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("refused to park: no park position set"));
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
        }

        [Test]
        public async Task Park_FailedOnTheWay_Throws() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", Tracking, "nIEW260#", "nNFEW260#");

            Assert.That(async () => await telescope.Park(CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("parking failed"));
        }

        [Test]
        public async Task Park_AbortedOnTheWay_ThrowsInsteadOfWaiting() {
            // an aborted park goto returns to unparked, not to park failed (Park::requestAborted)
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", Tracking, "nIEW260#", "nIEW260#", Idle);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            Assert.That(async () => await telescope.Park(CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("park was aborted"));
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
        }

        [Test]
        public async Task Park_AcknowledgedThenUnparked_Throws() {
            // Park::request sets parking before it answers '1', so unparked right after the answer is an abort too
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", Tracking, Idle);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            Assert.That(async () => await telescope.Park(CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("park was aborted"));
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
        }

        [Test]
        public async Task Park_LostAcknowledgement_WaitsForTheParkToStart() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":hP#", (string?)null));
            port.On(":GU#", Tracking, Tracking, "nIEW260#", "nNPEW260#");

            await telescope.Park(CancellationToken.None);

            Assert.That(telescope.AtPark, Is.True);
        }

        [Test]
        public async Task Park_LostAcknowledgementAndNoMotion_Throws() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":hP#", (string?)null));
            port.On(":GU#", Tracking);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            Assert.That(async () => await telescope.Park(CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("parking did not start"));
            Assert.That(clock.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(9)));
        }

        [Test]
        public async Task Setpark_Refused_Throws() {
            var (telescope, _) = await Connected(FakeOnStepXPort.Umi17S().On(":hQ#", "0").On(":GE#", "17#"));

            Assert.That(() => telescope.Setpark(), Throws.InvalidOperationException.With.Message.Contains("standby"));
        }

        [Test]
        public async Task Unpark_Refused_Throws() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":hR#", "0").On(":GE#", "11#"));
            port.On(":GU#", "nNPEW260#");

            Assert.That(async () => await telescope.Unpark(CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("refused to unpark: not parked"));
        }

        [Test]
        public async Task FindHome_Refused_Throws() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GE#", "17#"));
            port.On(":GU#", Tracking);

            Assert.That(async () => await telescope.FindHome(CancellationToken.None),
                Throws.InvalidOperationException.With.Message.Contains("refused to find home"));
        }

        [Test]
        public async Task TrackingOn_Refused_DoesNotThrow() {
            // a property setter: the reason goes to a notification and the log
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":Te#", "0").On(":GE#", "17#"));

            Assert.That(() => telescope.TrackingEnabled = true, Throws.Nothing);
            Assert.That(port.Written, Is.EqualTo(new[] { ":Te#", ":GE#" }));
        }

        [Test]
        public async Task GuideRate_FollowsThePulseRateInGu() {
            // :R1# made 0.5x the pulse-guide rate: the digit before the move rate in :GU#
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", "nNpEW160#");
            await Task.Delay(300);

            Assert.That(telescope.GuideRateRightAscensionArcsecPerSec, Is.EqualTo(0.5 * 15.0410686).Within(1e-6));
        }

        [Test]
        public async Task Unpark_LostAcknowledgement_TheStatusDecides() {
            var port = FakeOnStepXPort.Umi17S().On(":hR#", (string?)null).On(":GU#", Idle);
            var (telescope, _) = await Connected(port);

            await telescope.Unpark(CancellationToken.None);

            Assert.That(port.Written, Does.Contain(":hR#"));
            Assert.That(telescope.AtPark, Is.False);
        }

        [Test]
        public async Task Sync_NotTracking_IsRefusedWithoutACommand() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", Idle));

            Assert.That(telescope.Sync(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW)), Is.False);
            Assert.That(port.Written, Has.None.EqualTo(":CM#"));
        }

        [Test]
        public async Task Sync_WhileTracking() {
            var port = FakeOnStepXPort.Umi17S()
                .On(":GU#", Tracking)
                .On(":Sr05:00:00.0000#", "1")
                .On(":Sd+20*00:00.000#", "1")
                .On(":CM#", "N/A#");
            var (telescope, _) = await Connected(port);

            Assert.That(telescope.Sync(new Coordinates(Angle.ByHours(5), Angle.ByDegree(20), Epoch.JNOW)), Is.True);
        }

        [Test]
        public async Task PulseGuide_SendsTheCommandAndCountsTheAxisBusyForItsDuration() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            telescope.PulseGuide(GuideDirections.guideNorth, 100);

            Assert.That(port.Written, Does.Contain(":Mgn0100#"));
            Assert.That(telescope.IsPulseGuiding, Is.True);
            await Task.Delay(300);
            Assert.That(telescope.IsPulseGuiding, Is.False);
        }

        [Test]
        public async Task IsPulseGuiding_WaitsUntilTheControllerEndsThePulse() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            // the controller still reports the pulse ('G') at the first two checks after its estimated end
            port.On(":GU#", "NpGEW260#", "NpGEW260#", "NpEW260#");

            telescope.PulseGuide(GuideDirections.guideNorth, 10);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (telescope.IsPulseGuiding && clock.ElapsedMilliseconds < 2000) {
                await Task.Delay(2);
            }

            Assert.That(telescope.IsPulseGuiding, Is.False);
            Assert.That(port.Written.Count(c => c == ":GU#"), Is.EqualTo(3));
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(500));
        }

        [Test]
        public async Task IsPulseGuiding_ControllerNeverEndsIt_GivesUpAfterASecond() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", "NpGEW260#");

            telescope.PulseGuide(GuideDirections.guideNorth, 10);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (telescope.IsPulseGuiding && clock.ElapsedMilliseconds < 3000) {
                await Task.Delay(5);
            }

            Assert.That(clock.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(1)).And.LessThan(TimeSpan.FromSeconds(2)));
        }

        [Test]
        public void LatePulseLog_NotesTheFirstLatePulseAtOnce() {
            var log = new OnStepXTelescope.LatePulseLog(TimeSpan.FromMilliseconds(50));

            var note = log.Record(TimeSpan.FromMilliseconds(85), new DateTime(2026, 11, 13, 20, 0, 0, DateTimeKind.Utc));

            Assert.That(note, Does.Contain("a guide pulse 85 ms after its estimated end"));
        }

        [Test]
        public void LatePulseLog_CollectsLatePulsesUntilTheIntervalIsOver() {
            var log = new OnStepXTelescope.LatePulseLog(TimeSpan.FromMilliseconds(50));
            var start = new DateTime(2026, 11, 13, 20, 0, 0, DateTimeKind.Utc);
            log.Record(TimeSpan.FromMilliseconds(85), start);

            var within = OnStepXTelescope.LatePulseLog.Interval - TimeSpan.FromSeconds(1);
            Assert.That(log.Record(TimeSpan.FromMilliseconds(215), start + TimeSpan.FromSeconds(75)), Is.Null);
            Assert.That(log.Record(TimeSpan.FromMilliseconds(70), start + within), Is.Null);

            var note = log.Record(TimeSpan.FromMilliseconds(90), start + OnStepXTelescope.LatePulseLog.Interval);

            Assert.That(note, Does.Contain("3 guide pulses 50 ms or more after their estimated end"));
            Assert.That(note, Does.Contain("the longest for 215 ms"));
        }

        [Test]
        public void LatePulseLog_NotesASingleLatePulseAfterAQuietInterval() {
            var log = new OnStepXTelescope.LatePulseLog(TimeSpan.FromMilliseconds(50));
            var start = new DateTime(2026, 11, 13, 20, 0, 0, DateTimeKind.Utc);
            log.Record(TimeSpan.FromMilliseconds(215), start);

            var note = log.Record(TimeSpan.FromMilliseconds(60), start + TimeSpan.FromMinutes(20));

            Assert.That(note, Does.Contain("a guide pulse 60 ms after its estimated end"));
        }

        [Test]
        public void LatePulseLog_StartsOverAfterANote() {
            var log = new OnStepXTelescope.LatePulseLog(TimeSpan.FromMilliseconds(50));
            var start = new DateTime(2026, 11, 13, 20, 0, 0, DateTimeKind.Utc);
            log.Record(TimeSpan.FromMilliseconds(215), start);
            log.Record(TimeSpan.FromMilliseconds(120), start + TimeSpan.FromMinutes(1));
            log.Record(TimeSpan.FromMilliseconds(60), start + OnStepXTelescope.LatePulseLog.Interval);

            // the next interval counts from the last note, and the earlier pulses are not in it
            var next = start + OnStepXTelescope.LatePulseLog.Interval + OnStepXTelescope.LatePulseLog.Interval;
            Assert.That(log.Record(TimeSpan.FromMilliseconds(70), next - TimeSpan.FromSeconds(1)), Is.Null);

            var note = log.Record(TimeSpan.FromMilliseconds(65), next);

            Assert.That(note, Does.Contain("2 guide pulses"));
            Assert.That(note, Does.Contain("the longest for 70 ms"));
        }

        [TestCase("nNPEW260#", "parked")]
        [TestCase("pEW260#", "goto")]
        [TestCase("NpEW222#", "limit")]
        [TestCase("NpEW261#", "motor fault")]
        public async Task PulseGuide_RefusedByTheController_ThrowsWithoutSending(string status, string reason) {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", status);
            _ = telescope.Slewing;

            Assert.That(() => telescope.PulseGuideForGuider(GuideDirections.guideNorth, 100),
                Throws.InstanceOf<InvalidOperationException>().With.Message.Contains(reason));
            Assert.That(port.Written.Any(c => c.StartsWith(":Mg")), Is.False);
        }

        [Test]
        public async Task PulseGuide_RefusedForAnotherCaller_DoesNotThrow() {
            // the Direct Guider's dither and manual pulses don't expect a throw (as with ASCOM and INDI mounts)
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", "NpEW222#");
            _ = telescope.Slewing;

            Assert.That(() => telescope.PulseGuide(GuideDirections.guideNorth, 100), Throws.Nothing);
            Assert.That(() => telescope.PulseGuide(GuideDirections.guideNorth, 100), Throws.Nothing);
            Assert.That(port.Written.Any(c => c.StartsWith(":Mg")), Is.False);
        }

        [Test]
        public async Task InternalGuider_Pulse_IsWrittenOnTheGuideLoopsThread() {
            // the guide loop pulses from its own thread: the write must not wait for a thread pool thread
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            var mediator = new Mock<NINA.Equipment.Interfaces.Mediator.ITelescopeMediator>();
            mediator.Setup(m => m.GetInfo()).Returns(new TelescopeInfo { Connected = true, CanPulseGuide = true });
            mediator.Setup(m => m.GetDevice()).Returns(telescope);
            var output = new NINA.Equipment.Equipment.MyGuider.Internal.MountPulseOutput(mediator.Object);
            Thread? loopThread = null;
            Thread? continuedOn = null;

            await NINA.GuideEngine.Core.LoopThread.Run(
                async () => {
                    loopThread = Thread.CurrentThread;
                    await output.PulseAsync(NINA.GuideEngine.Core.GuideDirection.North, 100, CancellationToken.None).ConfigureAwait(true);
                    continuedOn = Thread.CurrentThread;
                },
                "test guide loop");

            Assert.That(port.WrittenOn.TryGetValue(":Mgn0100#", out var writtenOn), Is.True, "the pulse was sent");
            Assert.That(writtenOn, Is.SameAs(loopThread));
            Assert.That(continuedOn, Is.SameAs(loopThread), "the waits for the end of the pulse keep the thread");
            mediator.Verify(m => m.PulseGuide(It.IsAny<GuideDirections>(), It.IsAny<int>()), Times.Never);
        }

        [Test]
        public async Task InternalGuider_RefusedPulse_ReachesTheGuider() {
            // the internal guider pulses through PulseGuideForGuider, so a refusal counts as an output failure
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", "NpEW222#");
            _ = telescope.Slewing;
            var mediator = new Mock<NINA.Equipment.Interfaces.Mediator.ITelescopeMediator>();
            mediator.Setup(m => m.GetInfo()).Returns(new TelescopeInfo { Connected = true, CanPulseGuide = true });
            mediator.Setup(m => m.GetDevice()).Returns(telescope);
            var output = new NINA.Equipment.Equipment.MyGuider.Internal.MountPulseOutput(mediator.Object);

            Assert.That(async () => await output.PulseAsync(NINA.GuideEngine.Core.GuideDirection.North, 100, CancellationToken.None),
                Throws.InstanceOf<InvalidOperationException>().With.Message.Contains("limit"));
            mediator.Verify(m => m.PulseGuide(It.IsAny<GuideDirections>(), It.IsAny<int>()), Times.Never);
        }

        [Test]
        public async Task PulseGuideForGuider_NotConnected_Throws() {
            var (telescope, _) = await Connected(FakeOnStepXPort.Umi17S());
            telescope.Disconnect();

            Assert.That(() => telescope.PulseGuideForGuider(GuideDirections.guideNorth, 100),
                Throws.InstanceOf<InvalidOperationException>().With.Message.Contains("not connected"));
        }

        [Test]
        public async Task PulseGuide_LimitErrorAtAFastMoveRate_IsSent() {
            // Guide::validate checks the limits only when the rate index is below 3 (1x or slower)
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", "NpEW262#");
            _ = telescope.Slewing;
            port.Written.Clear();

            telescope.PulseGuide(GuideDirections.guideNorth, 100);

            Assert.That(port.Written, Is.EqualTo(new[] { ":Mgn0100#" }));
        }

        [Test]
        public async Task PulseGuide_DoesNotReadTheStateFirst() {
            // a stale state would otherwise be read again (seven commands) before every pulse
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            telescope.PulseGuide(GuideDirections.guideWest, 100);

            Assert.That(port.Written, Is.EqualTo(new[] { ":Mgw0100#" }));
        }

        [Test]
        public async Task MountPulseOutput_PulsesBothAxesAtOnceOnlyWithOnStepX() {
            var (telescope, _) = await Connected(FakeOnStepXPort.Umi17S());
            var onStepX = new Mock<NINA.Equipment.Interfaces.Mediator.ITelescopeMediator>();
            onStepX.Setup(m => m.GetDevice()).Returns(telescope);
            var other = new Mock<NINA.Equipment.Interfaces.Mediator.ITelescopeMediator>();
            other.Setup(m => m.GetDevice()).Returns(Mock.Of<ITelescope>());

            Assert.That(new NINA.Equipment.Equipment.MyGuider.Internal.MountPulseOutput(onStepX.Object).SupportsSimultaneousPulses, Is.True);
            Assert.That(new NINA.Equipment.Equipment.MyGuider.Internal.MountPulseOutput(other.Object).SupportsSimultaneousPulses, Is.False);
        }

        [Test]
        public async Task PulseGuide_Zero_IsNotSent() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            telescope.PulseGuide(GuideDirections.guideEast, 0);

            Assert.That(port.Written.Any(c => c.StartsWith(":Mg")), Is.False);
            Assert.That(telescope.IsPulseGuiding, Is.False);
        }

        [Test]
        public async Task MoveAxis_PicksTheNearestRateAndDirection() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            // 8x sidereal is :R5#; positive primary is east, negative secondary south; 3.5°/s is the slew speed, :R9#
            telescope.MoveAxis(TelescopeAxes.Primary, 8 * 15.041 / 3600);
            telescope.MoveAxis(TelescopeAxes.Secondary, -3.5);
            telescope.MoveAxis(TelescopeAxes.Primary, 0);

            Assert.That(port.Written.Where(c => c != ":GU#" && !c.StartsWith(":G")),
                Is.EqualTo(new[] { ":R5#", ":Me#", ":R9#", ":Ms#", ":Qe#", ":Qw#" }));
        }

        [Test]
        public async Task SelectedMoveRate_StartsAtTheControllersAndIsSetWithR() {
            // the last-but-one character of :GU# "nNpEW260" is the controller's move rate, 6 = 20x
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            Assert.That(telescope.SelectedMoveRate, Is.EqualTo(6));
            telescope.SelectMoveRate(2);

            Assert.That(telescope.SelectedMoveRate, Is.EqualTo(2));
            Assert.That(port.Written, Is.EqualTo(new[] { ":R2#" }));
            Assert.That(() => telescope.SelectMoveRate(10), Throws.InstanceOf<ArgumentOutOfRangeException>());
        }

        [Test]
        public async Task SelectMoveRate_SlowRate_ChecksWhetherItBecameThePulseRate() {
            // OnStepX also makes :R0# to :R2# the pulse-guide rate (the digit before the move rate in :GU#)
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            _ = telescope.Slewing;
            port.On(":GU#", "nNpEW110#");
            port.Written.Clear();

            telescope.SelectMoveRate(1);

            Assert.That(port.Written, Is.EqualTo(new[] { ":R1#", ":GU#" }));
        }

        [Test]
        public void SelectMoveRate_NotConnected_Throws() {
            var (telescope, _) = Create(FakeOnStepXPort.Umi17S());

            Assert.That(() => telescope.SelectMoveRate(2), Throws.InvalidOperationException.With.Message.Contains("not connected"));
        }

        [Test]
        public async Task MoveAxisDirection_MovesWithoutTouchingTheRate() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", ManualMove);

            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1);
            telescope.MoveAxisDirection(TelescopeAxes.Primary, -1);
            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 0);

            // the stop only for the direction this axis moves in
            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":Mn#", ":Mw#", ":Qn#" }));
            Assert.That(telescope.SelectedMoveRate, Is.EqualTo(6));
        }

        [Test]
        public async Task MoveAxisDirection_StopWithNothingMoving_SendsNothing() {
            // :Qn# and :Qs# would also end a guide pulse on that axis
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 0);

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.Empty);
        }

        [Test]
        public async Task MoveAxisDirection_StopWhileAnotherClientMoves_StopsBothDirections() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", ManualMove));
            _ = telescope.Slewing;

            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 0);

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":Qn#", ":Qs#" }));
        }

        [Test]
        public async Task MoveAxisDirection_KeepaliveAfterTheFirmwareEndedTheMove_StartsItAgain() {
            // the firmware's guide time limit, a limit or another client ends the move: no 'g' any more
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1);
            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1);

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":Mn#", ":Mn#" }));
        }

        [Test]
        public async Task Slewing_DuringASlowManualMoveShownAsAPulse() {
            // a move at 2x or slower runs as a pulse guide in the firmware: 'G', not 'g'
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", "NpGEW222#");

            telescope.MoveAxisDirection(TelescopeAxes.Primary, 1);

            Assert.That(telescope.Slewing, Is.True);
            Assert.That(telescope.IsPulseGuiding, Is.False);
            telescope.MoveAxisDirection(TelescopeAxes.Primary, 0);
            Assert.That(telescope.Slewing, Is.False);
        }

        [Test]
        public async Task Slewing_DuringAManualMoveButNotDuringAPulse() {
            // reported by a tester: manual moves showed "Tracking" in Touch-N-Stars
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", "NpgET290#");
            Assert.That(telescope.Slewing, Is.True);

            port.On(":GU#", "NpGET260#");
            await Task.Delay(300);
            Assert.That(telescope.Slewing, Is.False);
        }

        [Test]
        public async Task Slewing_WhileHomingWithSensors() {
            // homing with home sensors is a guide: neither a goto ('N' stays) nor 'g', only 'h'
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", "nNphEo290#");
            await Task.Delay(300);

            Assert.That(telescope.Slewing, Is.True);
        }

        [Test]
        public async Task Slewing_WhileAStoppedMoveStillBrakes() {
            // after :Qe# the axis brakes (GA_BREAK) without 'g'; only the coordinates show it
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GR#", "04:00:15#", "04:10:15#", "04:10:15#");
            await Task.Delay(300);
            _ = telescope.RightAscension;

            await Task.Delay(600);
            Assert.That(telescope.Slewing, Is.True, "RA moved 2.5° in 0.6 s");

            await Task.Delay(600);
            Assert.That(telescope.Slewing, Is.False);
        }

        [Test]
        public async Task Slewing_NotForTheSiderealDriftOfAMountThatDoesNotTrack() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GR#", "04:00:15#", "04:00:16#", "04:00:16#");
            await Task.Delay(300);
            _ = telescope.RightAscension;

            await Task.Delay(600);
            Assert.That(telescope.Slewing, Is.False);
        }

        [Test]
        public async Task Park_WhileAStoppedMoveStillBrakes_StopsAndWaitsFirst() {
            // Park::request refuses while the guide state is not GU_NONE, which includes braking
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GR#", "04:00:15#", "04:10:15#", "04:20:15#", "04:20:15#");
            port.On(":GU#", Tracking);
            await Task.Delay(300);
            _ = telescope.RightAscension;
            await Task.Delay(600);
            Assert.That(telescope.Slewing, Is.True);
            // still Tracking for the check before the stop; the wait until the coordinates rest then sees it parked
            port.On(":GU#", Tracking, "nNPEW260#");

            await telescope.Park(CancellationToken.None);

            var commands = port.Written.Where(c => !c.StartsWith(":G")).ToList();
            Assert.That(commands, Is.EqualTo(new[] { ":Q#", ":hP#" }));
        }

        [Test]
        public async Task PulseGuide_WhileHoming_IsRefused() {
            // Guide::startAxis1 drops a pulse while homing with sensors runs as a guide
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", "nNphEo290#");
            _ = telescope.Slewing;

            Assert.That(() => telescope.PulseGuideForGuider(GuideDirections.guideNorth, 100),
                Throws.InstanceOf<InvalidOperationException>().With.Message.Contains("homing"));
        }

        [Test]
        public async Task MoveAxisDirection_KeepaliveRepeatsSendNothing() {
            // OnStepX re-reads the pier side on every :Mn#; at home that turned the mount back and forth
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", ManualMove);

            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1);
            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1);
            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1);
            telescope.MoveAxisDirection(TelescopeAxes.Secondary, -1);
            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 0);
            telescope.MoveAxisDirection(TelescopeAxes.Secondary, 1);

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")),
                Is.EqualTo(new[] { ":Mn#", ":Qn#", ":Ms#", ":Qs#", ":Mn#" }));
        }

        [Test]
        public async Task GetAxisRates_SiderealMultiplesThenHalfAndFullSlewSpeed() {
            var (telescope, _) = await Connected(FakeOnStepXPort.Umi17S());

            var rates = telescope.GetAxisRates(TelescopeAxes.Primary);

            Assert.That(rates, Has.Count.EqualTo(10));
            Assert.That(rates[0].Item1, Is.EqualTo(0.25 * 15.0410686 / 3600).Within(1e-9));
            Assert.That(rates[8].Item1, Is.EqualTo(1.75));
            Assert.That(rates[9].Item1, Is.EqualTo(3.5));
        }

        [Test]
        public async Task TrackingMode_Lunar_SelectsTheRateAndStartsTracking() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":Te#", "1").On(":GU#", Idle));

            telescope.TrackingMode = TrackingMode.Lunar;
            port.On(":GU#", "Np(EW260#");
            await Task.Delay(300);

            Assert.That(port.Written, Does.Contain(":TL#"));
            Assert.That(port.Written, Does.Contain(":Te#"));
            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Lunar));
        }

        [Test]
        public async Task TrackingRate_FollowsTheControllersStatus() {
            // a rate chosen on the mount or by another client: '(' lunar, 'O' solar, 'k' King
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            port.On(":GU#", "NpkEW260#");
            await Task.Delay(300);
            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.King));

            port.On(":GU#", "NpOEW260#");
            await Task.Delay(300);
            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Solar));
        }

        [Test]
        public async Task TrackingMode_BackToSidereal_RestoresTheRateCompensation() {
            // :TK# turns refraction compensation off, :TQ# does not turn it back on (Mount.command.cpp)
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":Tr#", "1").On(":T2#", "1"));
            port.On(":GU#", "NprEW260#");
            await Task.Delay(300);

            telescope.TrackingMode = TrackingMode.King;
            port.On(":GU#", "NpkEW260#");
            await Task.Delay(300);
            telescope.TrackingMode = TrackingMode.Sidereal;

            var commands = port.Written.Where(c => !c.StartsWith(":G")).ToList();
            Assert.That(commands, Is.EqualTo(new[] { ":TK#", ":TQ#", ":Tr#", ":T2#" }));
        }

        [Test]
        public async Task SetCustomTrackingRate_SendsOffsetsInOnStepXUnits() {
            // RA 0.1 s of RA per sidereal second = 1.5"/s; Dec 2"/s per SI second = 1.994539"/s per sidereal second
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S()
                .On(":GU#", Tracking).On(":SXTR,1.500000#", "1").On(":SXTD,1.994539#", "1"));

            telescope.SetCustomTrackingRate(0.1, 2.0);

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":SXTR,1.500000#", ":SXTD,1.994539#" }));
            var rate = telescope.TrackingRate;
            Assert.That(rate.TrackingMode, Is.EqualTo(TrackingMode.Custom));
            Assert.That(rate.CustomRightAscensionRate, Is.EqualTo(0.1).Within(1e-9));
            Assert.That(rate.CustomDeclinationRate, Is.EqualTo(2.0).Within(1e-9));
            Assert.That(telescope.TrackingModes, Does.Contain(TrackingMode.Custom));
            Assert.That(telescope.CanSetRightAscensionRate && telescope.CanSetDeclinationRate, Is.True);
        }

        [Test]
        public async Task SetCustomTrackingRate_FromLunar_SelectsSiderealFirst() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", "Np(EW260#"));
            port.DefaultReply = "1";

            telescope.SetCustomTrackingRate(0.0, -0.5);

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":TQ#", ":SXTR,0.000000#", ":SXTD,-0.498635#" }));
        }

        [Test]
        public async Task SetCustomTrackingRate_NotTracking_StartsTracking() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", Idle));
            port.DefaultReply = "1";

            telescope.SetCustomTrackingRate(0.1, 0.0);

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":Te#", ":SXTR,1.500000#", ":SXTD,0.000000#" }));
        }

        [Test]
        public async Task SetCustomTrackingRate_Zero_OnlyClearsTheOffsets() {
            // TelescopeVM sends it after every tracking mode it sets
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S()
                .On(":GU#", Tracking).On(":GXTR#", "1.50000000#"), timeSync: false);
            port.DefaultReply = "1";

            telescope.SetCustomTrackingRate(0, 0);

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":SXTR,0.000000#", ":SXTD,0.000000#" }));
            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Sidereal));
        }

        [Test]
        public async Task Connect_ReadsTheControllersRateOffsets() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", Tracking).On(":GXTR#", "15.00000000#"));

            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Custom));
            Assert.That(telescope.TrackingRate.CustomRightAscensionRate, Is.EqualTo(1.0).Within(1e-9));
        }

        [Test]
        public async Task FindHome_ReadsTheRateOffsetsAgain() {
            // Home::reset clears them
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GXTR#", "15.00000000#", "0.00000000#"));
            port.On(":GU#", Tracking, "nphET290#", "nNpHET290#");

            await telescope.FindHome(CancellationToken.None);
            port.On(":GU#", Tracking);
            await Task.Delay(300);

            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Sidereal));
        }

        [Test]
        public async Task Unpark_ReadsTheRateOffsetsAgain() {
            // Park::restore resets the home state without absolute encoders, which clears them
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":hR#", "1").On(":GXTR#", "15.00000000#", "0.00000000#"));
            port.On(":GU#", Tracking);
            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Custom));

            await telescope.Unpark(CancellationToken.None);

            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Sidereal));
        }

        [Test]
        public async Task Unpark_OffsetsThatSurvive_StayCustom() {
            // with absolute encoders the controller keeps them
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":hR#", "1").On(":GXTR#", "15.00000000#"));
            port.On(":GU#", Tracking);

            await telescope.Unpark(CancellationToken.None);

            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Custom));
        }

        [Test]
        public async Task SetCustomTrackingRate_BeyondTheFirmwareLimit_Throws() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            Assert.That(() => telescope.SetCustomTrackingRate(121, 0), Throws.InstanceOf<ArgumentOutOfRangeException>());
            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.Empty);
        }

        [Test]
        public async Task GetMountSettings_ReadsLimitsGuideRatePierSideAndFirmware() {
            var profile = new NINA.Profile.Profile();
            profile.TelescopeSettings.PreferredPierSide = "west";
            var port = FakeOnStepXPort.Umi17S().On(":SX96,W#", "1");
            var (telescope, _) = Create(port, profile: profile);
            await telescope.Connect(CancellationToken.None);

            var settings = telescope.GetMountSettings();

            Assert.That(settings.HorizonLimit, Is.EqualTo(-10));
            Assert.That(settings.OverheadLimit, Is.EqualTo(85));
            Assert.That(settings.MeridianLimitEast, Is.EqualTo(15.0));
            Assert.That(settings.MeridianLimitWest, Is.EqualTo(10.0));
            Assert.That(settings.PulseGuideRate, Is.EqualTo(1.0));
            Assert.That(settings.PreferredPierSide, Is.EqualTo("East"));
            Assert.That(settings.ProfilePreferredPierSide, Is.EqualTo("West"));
            Assert.That(settings.Model, Is.EqualTo("Proxisky UMi17S"));
            Assert.That(settings.VendorFirmware, Is.EqualTo("1.0.7"));
            Assert.That(settings.FirmwareName, Is.EqualTo("On-Step"));
            Assert.That(settings.FirmwareVersion, Is.EqualTo("10.20a"));
            Assert.That(settings.FirmwareDate, Is.EqualTo("Dec  1 2025 11:55:45"));
        }

        [Test]
        public async Task GetMountSettings_UnansweredValuesAreNull() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":Gh#", "0").On(":GXEA#", "0");

            var settings = telescope.GetMountSettings();

            Assert.That(settings.HorizonLimit, Is.Null);
            Assert.That(settings.OverheadLimit, Is.Null);
            Assert.That(settings.MeridianLimitEast, Is.Null);
        }

        [Test]
        public async Task SetAltitudeLimits_Refused_ThrowsTheReason() {
            var (telescope, _) = await Connected(FakeOnStepXPort.Umi17S().On(":Sh-05#", "0").On(":GE#", "04#"));

            Assert.That(() => telescope.SetAltitudeLimits(-5, 85),
                Throws.InvalidOperationException.With.Message.Contains("refused to set the altitude limits").And.Message.Contains("out of range"));
        }

        [Test]
        public async Task SetMeridianLimits_SendsBothSides() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":SXE9,40#", "1").On(":SXEA,20#", "1"));

            telescope.SetMeridianLimits(10, 5);

            Assert.That(port.Written, Is.EqualTo(new[] { ":SXE9,40#", ":SXEA,20#" }));
        }

        [Test]
        public async Task SetHome_StandingStill_ResetsHomeAndReadsTheRateOffsetsAgain() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", Tracking).On(":GXTR#", "15.00000000#", "0.00000000#"));
            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Custom));

            telescope.SetHome();

            Assert.That(port.Written, Does.Contain(":hF#"));
            Assert.That(telescope.TrackingRate.TrackingMode, Is.EqualTo(TrackingMode.Sidereal));
        }

        [Test]
        public async Task SetHome_WhileMoving_IsRefusedWithoutACommand() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", ManualMove));

            Assert.That(() => telescope.SetHome(), Throws.InvalidOperationException.With.Message.Contains("moves"));
            Assert.That(port.Written, Has.None.EqualTo(":hF#"));
        }

        [Test]
        public async Task HasSetupDialog_AlsoWhileConnected() {
            // the Touch-N-Stars app enables its settings button (port, baud rate) by it, from a device list it does not
            // reload on disconnect; it disables the button itself while connected
            var (telescope, _) = Create(FakeOnStepXPort.Umi17S());
            Assert.That(telescope.HasSetupDialog, Is.True);

            await telescope.Connect(CancellationToken.None);

            Assert.That(telescope.HasSetupDialog, Is.True);
        }

        [Test]
        public void SerialBaudRate_DefaultsToOnStepXs9600AndIgnoresZero() {
            var settings = new NINA.Profile.Profile().TelescopeSettings;

            Assert.That(settings.SerialBaudRate, Is.EqualTo(9600));
            settings.SerialBaudRate = 0;
            Assert.That(settings.SerialBaudRate, Is.EqualTo(9600));
            settings.SerialBaudRate = 115200;
            Assert.That(settings.SerialBaudRate, Is.EqualTo(115200));
        }

        [Test]
        public async Task SetProxiskyPidGains_WhileTracking_IsRefusedWithoutACommand() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":Pbvg#", "UMi20S|1.0.6#").On(":GU#", Tracking));

            Assert.That(() => telescope.SetProxiskyPidGains(ProxiskyAxis.Ra, new ProxiskyPidGains(300, 200, 200, 50)),
                Throws.InvalidOperationException.With.Message.Contains("tracks"));
            Assert.That(port.Written.Where(c => c.StartsWith(":Pnas")), Is.Empty);
        }

        [Test]
        public async Task GetProxiskySettings_OtherOnStepX_IsRefused() {
            var (telescope, _) = await Connected(FakeOnStepXPort.Umi17S().On(":Pbvg#", "0"));

            Assert.That(telescope.IsProxisky, Is.False);
            Assert.That(() => telescope.GetProxiskySettings(), Throws.InvalidOperationException.With.Message.Contains("no Proxisky UMi"));
        }

        [Test]
        public async Task PortFailure_EndsTheConnection() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.FailWrites = new IOException("device unplugged");

            await Task.Delay(300);
            Assert.That(telescope.RightAscension, Is.NaN);
            await WaitUntil(() => !telescope.Connected);

            Assert.That(telescope.Connected, Is.False);
        }

        [Test]
        public async Task WriteTimeout_DoesNotEndTheConnection() {
            // 2026-11-06: one write timed out while two plate solves stalled the Pi, and the mount was disconnected
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.FailWrites = new TimeoutException();

            await Task.Delay(300);
            _ = telescope.RightAscension;
            port.FailWrites = null;
            await Task.Delay(300);

            Assert.That(telescope.RightAscension, Is.Not.NaN);
            Assert.That(telescope.Connected, Is.True);
        }

        [Test]
        public async Task WriteTimeouts_EndTheConnectionAfterRepeatedFailures() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.FailWrites = new TimeoutException();
            var clock = System.Diagnostics.Stopwatch.StartNew();

            for (int i = 0; i < 20 && telescope.Connected; i++) {
                await Task.Delay(300);
                _ = telescope.RightAscension;
            }
            await WaitUntil(() => !telescope.Connected);

            Assert.That(telescope.Connected, Is.False);
            Assert.That(clock.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(2)), "a short stall must not end the connection");
        }

        [Test]
        public async Task SilentController_EndsTheConnectionAfterRepeatedFailures() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", (string?)null);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            for (int i = 0; i < 20 && telescope.Connected; i++) {
                await Task.Delay(300);
                _ = telescope.RightAscension;
            }
            await WaitUntil(() => !telescope.Connected);

            Assert.That(telescope.Connected, Is.False);
            Assert.That(clock.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(2)), "a short stall must not end the connection");
        }

        [Test]
        public async Task UnreadableState_IsNotRetriedByEveryPropertyOfAPoll() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.On(":GU#", (string?)null);
            await Task.Delay(300);

            _ = telescope.RightAscension;
            _ = telescope.Declination;
            _ = telescope.AtPark;

            Assert.That(port.Written.Count(c => c == ":GU#"), Is.EqualTo(1));
            Assert.That(telescope.Connected, Is.True);
        }

        [Test]
        public async Task Disconnect_ClosesThePort() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());

            telescope.Disconnect();

            Assert.That(telescope.Connected, Is.False);
            Assert.That(port.IsOpen, Is.False);
            Assert.That(telescope.RightAscension, Is.NaN);
        }

        [Test]
        public async Task MoveAxisDirection_StopTimedOut_IsSentAgain() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", ManualMove));
            telescope.MoveAxisDirection(TelescopeAxes.Primary, 1);
            port.FailWritesOf(":Qe#", new TimeoutException());

            telescope.MoveAxisDirection(TelescopeAxes.Primary, 0);
            telescope.Disconnect();

            // the stop went out on its second attempt: the disconnect has no move left to stop
            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":Me#", ":Qe#" }));
        }

        [Test]
        public async Task MoveAxis_StopTimedOut_IsSentAgain() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            telescope.MoveAxis(TelescopeAxes.Primary, 3.5);
            port.FailWritesOf(":Qw#", new TimeoutException());

            telescope.MoveAxis(TelescopeAxes.Primary, 0);

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":R9#", ":Me#", ":Qe#", ":Qe#", ":Qw#" }));
            Assert.That(telescope.Connected, Is.True);
        }

        [Test]
        public async Task StopSlew_StopTimedOut_IsSentAgain() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", ManualMove));
            telescope.MoveAxisDirection(TelescopeAxes.Primary, 1);
            port.FailWritesOf(":Q#", new TimeoutException());

            telescope.StopSlew();
            telescope.Disconnect();

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":Me#", ":Q#" }));
        }

        [Test]
        public async Task StopThatNeverGoesOut_EndsTheConnectionAndTheDisconnectStopsTheMove() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", ManualMove));
            telescope.MoveAxisDirection(TelescopeAxes.Primary, 1);
            port.FailWritesOf(":Qe#", new TimeoutException(), times: 2).FailWritesOf(":Q#", new TimeoutException());

            telescope.MoveAxisDirection(TelescopeAxes.Primary, 0);
            // Disconnect clears Connected before CloseDevice sends the stop
            await WaitUntil(() => !telescope.Connected && port.Written.Contains(":Qe#"));

            // :Qe# twice and :Q# timed out; the disconnect sends :Qe# for the move still recorded
            Assert.That(telescope.Connected, Is.False);
            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":Me#", ":Qe#" }));
        }

        [Test]
        public async Task PulseGuide_WriteTimeout_ThrowsTheReasonAndKeepsTheConnection() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.FailWritesOf(":Mgn0100#", new TimeoutException());

            Assert.That(() => telescope.PulseGuideForGuider(GuideDirections.guideNorth, 100),
                Throws.InstanceOf<InvalidOperationException>().With.Message.Contains("guide pulse could not be sent: writing :Mgn0100# timed out"));
            Assert.That(telescope.Connected, Is.True);
        }

        [Test]
        public async Task PulseGuide_WriteTimeoutForAnotherCaller_DoesNotThrow() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S());
            port.FailWritesOf(":Mgn0100#", new TimeoutException());

            Assert.That(() => telescope.PulseGuide(GuideDirections.guideNorth, 100), Throws.Nothing);
            Assert.That(telescope.Connected, Is.True);
        }

        [Test]
        public async Task Disconnect_StopsAManualMove() {
            // a move runs on until the firmware's guide time limit
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", ManualMove));
            telescope.MoveAxisDirection(TelescopeAxes.Primary, 1);

            telescope.Disconnect();

            Assert.That(port.Written.Where(c => !c.StartsWith(":G")), Is.EqualTo(new[] { ":Me#", ":Qe#" }));
        }

        [Test]
        public async Task Connect_ReadsTheControllersElevation() {
            var (telescope, _) = await Connected(FakeOnStepXPort.Umi17S().On(":Gv#", "+350.0#"));

            Assert.That(telescope.SiteElevation, Is.EqualTo(350.0));
        }

        [Test]
        public async Task SiteElevation_IsSetOnTheController() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":Sv+512.5#", "1"));

            telescope.SiteElevation = 512.5;

            Assert.That(port.Written, Is.EqualTo(new[] { ":Sv+512.5#" }));
            Assert.That(telescope.SiteElevation, Is.EqualTo(512.5));
        }

        [Test]
        public async Task PulseGuide_LongerThanTheControllerTakes_IsCutWithAWarning() {
            var (telescope, port) = await Connected(FakeOnStepXPort.Umi17S().On(":GU#", Tracking));

            var log = await CaptureLog(() => {
                telescope.PulseGuideForGuider(GuideDirections.guideNorth, 12000);
                telescope.PulseGuideForGuider(GuideDirections.guideSouth, 40000);
                return Task.CompletedTask;
            });

            Assert.That(port.Written, Is.SupersetOf(new[] { ":Mgn12000#", ":Mgs32767#" }));
            Assert.That(log.Where(m => m.Contains("cut to")), Has.Exactly(1).Contains("40000 ms"));
        }

        /// <summary>The messages logged while <paramref name="action"/> runs.</summary>
        private static async Task<string[]> CaptureLog(Func<Task> action) {
            var sink = new LogSink();
            // NINA's Logger sets Serilog's Log.Logger in its static constructor: run it before the swap
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(NINA.Core.Utility.Logger).TypeHandle);
            var previous = Serilog.Log.Logger;
            Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
            try {
                await action();
            } finally {
                Serilog.Log.Logger = previous;
            }
            return sink.Messages.ToArray();
        }

        private sealed class LogSink : Serilog.Core.ILogEventSink {
            public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

            public void Emit(Serilog.Events.LogEvent logEvent) {
                if (logEvent.Properties.TryGetValue("message", out var message) && message is Serilog.Events.ScalarValue { Value: string text }) {
                    Messages.Enqueue(text);
                }
            }
        }

        private static async Task WaitUntil(Func<bool> condition) {
            for (int i = 0; i < 100 && !condition(); i++) {
                await Task.Delay(20);
            }
        }
    }
}
