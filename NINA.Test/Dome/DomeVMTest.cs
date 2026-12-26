#region "copyright"
/*
    Copyright © 2016 - 2026 Stefan Berg <isbeorn86+NINA@googlemail.com> and the N.I.N.A. contributors 

    This file is part of N.I.N.A. - Nighttime Imaging 'N' Astronomy.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/
#endregion "copyright"
using Moq;
using NINA.Equipment.Equipment.MyDome;
using NINA.Equipment.Equipment.MyTelescope;
using NINA.Profile.Interfaces;
using NINA.Astrometry;
using NINA.Equipment.Interfaces.Mediator;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.Core.Utility;
using NINA.Core.Model;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.ViewModel;
using NINA.WPF.Base.ViewModel.Equipment.Dome;
using NUnit.Framework.Legacy;

namespace NINA.Test.Dome {

    [TestFixture]
    public class DomeVMTest {
        private Mock<IProfileService> mockProfileService;
        private Mock<IDeviceChooserVM> mockDomeDeviceChooserVM;
        private Mock<IApplicationStatusMediator> mockApplicationStatusMediator;
        private Mock<IDomeMediator> mockDomeMediator;
        private Mock<ITelescopeMediator> mockTelescopeMediator;
        private Mock<ISafetyMonitorMediator> mockSafetyMonitorMediator;
        private Mock<IDomeFollower> mockDomeFollower;
        private Mock<IDeviceUpdateTimerFactory> mockDeviceUpdateTimerFactory;
        private Mock<IDeviceUpdateTimer> mockDeviceUpdateTimer;
        private Mock<IApplicationResourceDictionary> mockResourceDictionary;
        private Mock<IDome> mockDome;

        private string domeId;
        private bool domeConnected;
        private ShutterState domeShutterState;
        private bool domeDriverCanFollow;
        private bool domeCanSetShutter;
        private bool domeCanSetPark;
        private bool domeCanSetAzimuth;
        private bool domeCanSyncAzimuth;
        private bool domeCanPark;
        private bool domeCanFindHome;
        private double domeAzimuth;
        private double domeAltitude;
        private Angle domeTargetAzimuth;
        private Angle domeTargetAltitude;
        private bool domeAtPark;
        private bool domeAtHome;
        private bool domeSlewing;
        private bool domeDriverFollowing;
        private int closedCount;
        private Func<Dictionary<string, object>> getValues;
        private Action<Dictionary<string, object>> updateValues;

        [SetUp]
        public void Init() {
            domeId = "ID";
            domeConnected = false;
            domeShutterState = ShutterState.ShutterOpen;
            domeDriverCanFollow = true;
            domeCanSetShutter = true;
            domeCanSetPark = true;
            domeCanSetAzimuth = true;
            domeCanSyncAzimuth = true;
            domeCanPark = true;
            domeCanFindHome = true;
            domeAzimuth = 20.0;
            domeAltitude = 10.0;
            domeTargetAzimuth = Angle.ByDegree(0.0);
            domeTargetAltitude = Angle.ByDegree(0.0);
            domeAtPark = true;
            domeAtHome = false;
            domeSlewing = false;
            domeDriverFollowing = false;

            mockProfileService = new Mock<IProfileService>();
            mockDomeDeviceChooserVM = new Mock<IDeviceChooserVM>();
            mockApplicationStatusMediator = new Mock<IApplicationStatusMediator>();
            mockDomeMediator = new Mock<IDomeMediator>();
            mockTelescopeMediator = new Mock<ITelescopeMediator>();
            mockSafetyMonitorMediator = new Mock<ISafetyMonitorMediator>();
            mockDomeFollower = new Mock<IDomeFollower>();
            mockDomeFollower.Setup(x => x.GetSynchronizedDomeCoordinates(It.IsAny<TelescopeInfo>())).Returns(
                () => new TopocentricCoordinates(azimuth: domeTargetAzimuth, altitude: domeTargetAltitude, latitude: Angle.ByDegree(0), longitude: Angle.ByDegree(0), elevation: 0));
            mockDeviceUpdateTimer = new Mock<IDeviceUpdateTimer>();
            mockDeviceUpdateTimerFactory = new Mock<IDeviceUpdateTimerFactory>();
            mockDeviceUpdateTimerFactory
                .Setup(x => x.Create(It.IsAny<Func<Dictionary<string, object>>>(), It.IsAny<Action<Dictionary<string, object>>>(), It.IsAny<double>(), It.IsAny<string>()))
                .Callback<Func<Dictionary<string, object>>, Action<Dictionary<string, object>>, double, string>((get, update, _, _) => {
                    getValues = get;
                    updateValues = update;
                })
                .Returns(mockDeviceUpdateTimer.Object);
            mockResourceDictionary = new Mock<IApplicationResourceDictionary>();
            mockProfileService.SetupProperty(p => p.ActiveProfile.DomeSettings.Id);
            mockProfileService.SetupGet(p => p.ActiveProfile.ApplicationSettings.DevicePollingInterval).Returns(1);

            mockApplicationStatusMediator.Setup(x => x.StatusUpdate(It.IsAny<ApplicationStatus>()));
            mockDome = new Mock<IDome>();
        }

        private async Task<DomeVM> CreateSUT() {
            var domeVM = new DomeVM(mockProfileService.Object, mockDomeMediator.Object, mockApplicationStatusMediator.Object, mockTelescopeMediator.Object,
                mockDomeDeviceChooserVM.Object, mockDomeFollower.Object, mockSafetyMonitorMediator.Object, mockResourceDictionary.Object, mockDeviceUpdateTimerFactory.Object);

            mockDome = new Mock<IDome>();
            mockDome.SetupGet(x => x.Id).Returns(() => domeId);
            mockDome.SetupGet(x => x.Connected).Returns(() => domeConnected);
            mockDome.SetupGet(x => x.ShutterStatus).Returns(() => domeShutterState);
            mockDome.SetupGet(x => x.DriverCanFollow).Returns(() => domeDriverCanFollow);
            mockDome.SetupGet(x => x.CanSetShutter).Returns(() => domeCanSetShutter);
            mockDome.SetupGet(x => x.CanSetPark).Returns(() => domeCanSetPark);
            mockDome.SetupGet(x => x.CanSetAzimuth).Returns(() => domeCanSetAzimuth);
            mockDome.SetupGet(x => x.CanSyncAzimuth).Returns(() => domeCanSyncAzimuth);
            mockDome.SetupGet(x => x.CanPark).Returns(() => domeCanPark);
            mockDome.SetupGet(x => x.CanFindHome).Returns(() => domeCanFindHome);
            mockDome.SetupGet(x => x.Azimuth).Returns(() => domeAzimuth);
            mockDome.SetupGet(x => x.Altitude).Returns(() => domeAltitude);
            mockDome.SetupGet(x => x.AtPark).Returns(() => domeAtPark);
            mockDome.SetupGet(x => x.AtHome).Returns(() => domeAtHome);
            mockDome.SetupGet(x => x.Slewing).Returns(() => domeSlewing);
            mockDome.SetupGet(x => x.DriverFollowing).Returns(() => domeDriverFollowing);
            mockDome.SetupSet(x => x.DriverFollowing = It.IsAny<bool>()).Callback<bool>(v => {
                if (!domeDriverCanFollow) {
                    throw new InvalidOperationException("Dome cannot slave");
                }
                domeDriverFollowing = v;
            });
            mockDome.Setup(x => x.Connect(It.IsAny<CancellationToken>())).Callback<CancellationToken>(ct => {
                domeConnected = true;
            }).ReturnsAsync(true);
            mockDomeDeviceChooserVM.SetupGet(x => x.SelectedDevice).Returns(mockDome.Object);

            var connectionResult = await domeVM.Connect();
            Assert.That(connectionResult, Is.True);
            return domeVM;
        }

        /// <summary>
        /// Verifies that a successful dome connection broadcasts the populated connected info snapshot.
        /// This protects mediator consumers that need dome state immediately after Connect completes.
        /// </summary>
        [Test]
        public async Task Test_Connect_BroadcastsConnectedInfo() {
            await CreateSUT();

            mockDomeMediator.Verify(x => x.Broadcast(It.Is<DomeInfo>(info => info.Connected && info.DeviceId == domeId)), Times.AtLeastOnce);
        }

        [Test]
        public async Task Test_DomeFollowEnabled_Starts() {
            var sut = await CreateSUT();
            sut.FollowEnabled = true;
            mockDomeFollower.Verify(x => x.Start(), Times.Once);
        }

        [Test]
        public async Task Test_DomeDisconnected_DomeFollowEnabled_NoStart() {
            var sut = await CreateSUT();
            await sut.Disconnect();
            domeConnected = false;
            sut.FollowEnabled = true;
            mockDomeFollower.Verify(x => x.Start(), Times.Never);
        }

        [Test]
        public async Task Test_DomeFollowStops_ToggleSwitchedOff() {
            var sut = await CreateSUT();
            sut.FollowEnabled = true;
            mockDomeFollower.Verify(x => x.Start(), Times.Once);
            mockDomeFollower.SetupGet(f => f.IsFollowing).Returns(false);
            mockDomeFollower.Raise(f => f.PropertyChanged += null, new PropertyChangedEventArgs(nameof(IDomeFollower.IsFollowing)));
            mockDomeFollower.Verify(x => x.Stop(), Times.Once);
        }

        [Test]
        public async Task Test_OpenShutter_IfEnabled() {
            domeCanSetShutter = true;
            domeShutterState = ShutterState.ShutterClosed;
            var sut = await CreateSUT();            
            mockDome.Setup(x => x.OpenShutter(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask).Verifiable();
            var result = await sut.OpenShutter(CancellationToken.None);
            Assert.That(result, Is.True);
            mockDome.Verify();
        }

        [Test]
        public async Task Test_OpenShutter_NotIfDisabled() {
            domeCanSetShutter = false;
            var sut = await CreateSUT();
            var result = await sut.OpenShutter(CancellationToken.None);
            Assert.That(result, Is.False);
            mockDome.Verify(x => x.OpenShutter(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task Test_CloseShutter_IfEnabled() {
            domeCanSetShutter = true;
            var sut = await CreateSUT();
            CountClosed(sut);
            mockDome.Setup(x => x.CloseShutter(It.IsAny<CancellationToken>()))
                .Callback(() => PollAfterClose(ShutterState.ShutterClosed))
                .Returns(Task.CompletedTask).Verifiable();
            var result = await sut.CloseShutter(CancellationToken.None);
            Assert.That(result, Is.True);
            Assert.That(closedCount, Is.EqualTo(1));
            mockDome.Verify();
        }

        // What the driver reports once its CloseShutter has returned without an exception: still open (AscomDome only logs
        // it), an error, and a shutter that was stopped on its way (no state, or reported as moving)
        [TestCase(ShutterState.ShutterOpen)]
        [TestCase(ShutterState.ShutterError)]
        [TestCase(ShutterState.ShutterNone)]
        [TestCase(ShutterState.ShutterClosing)]
        public async Task Test_CloseShutter_NotClosedAfterwards_ReportsFailure(ShutterState stateAfterClosing) {
            var sut = await CreateSUT();
            CountClosed(sut);
            mockDome.Setup(x => x.CloseShutter(It.IsAny<CancellationToken>()))
                .Callback(() => PollAfterClose(stateAfterClosing))
                .Returns(Task.CompletedTask);

            var result = await sut.CloseShutter(CancellationToken.None);

            Assert.That(result, Is.False);
            Assert.That(closedCount, Is.Zero);
            mockDome.Verify(x => x.CloseShutter(It.IsAny<CancellationToken>()), Times.Once, "a failed close is not repeated");
        }

        // A slow poll read the shutter while it was still closing, but ended only after the close returned
        [Test]
        public async Task Test_CloseShutter_ThePollIsOlderThanTheClosedShutter_ReportsSuccess() {
            var sut = await CreateSUT();
            CountClosed(sut);
            mockDome.Setup(x => x.CloseShutter(It.IsAny<CancellationToken>()))
                .Callback(() => {
                    PollAfterClose(ShutterState.ShutterClosing);
                    var slowPoll = getValues();
                    mockDeviceUpdateTimer.Setup(x => x.WaitForNextUpdate(It.IsAny<CancellationToken>()))
                        .Callback(() => updateValues(slowPoll))
                        .Returns(Task.CompletedTask);
                    domeShutterState = ShutterState.ShutterClosed;
                })
                .Returns(Task.CompletedTask);

            Assert.That(await sut.CloseShutter(CancellationToken.None), Is.True);
            Assert.That(closedCount, Is.EqualTo(1));
            mockDome.Verify(x => x.CloseShutter(It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task Test_CloseShutter_StoppedWhileClosing_ReportsFailure() {
            var sut = await CreateSUT();
            CountClosed(sut);
            var closing = new TaskCompletionSource();
            mockDome.Setup(x => x.CloseShutter(It.IsAny<CancellationToken>()))
                .Callback(() => domeShutterState = ShutterState.ShutterClosing)
                .Returns(closing.Task);
            mockDome.Setup(x => x.StopAll()).Returns(Task.CompletedTask);

            var close = sut.CloseShutter(CancellationToken.None);
            sut.StopCommand.Execute(null);
            PollAfterClose(ShutterState.ShutterOpen);
            closing.SetResult();

            Assert.That(await close, Is.False);
            Assert.That(closedCount, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task Test_StopCommand_ReportsWhetherTheDomeWasStopped(bool fails) {
            var sut = await CreateSUT();
            mockDome.Setup(x => x.StopAll()).Returns(fails ? Task.FromException(new InvalidOperationException("not confirmed")) : Task.CompletedTask);

            var stop = (AsyncCommand<bool>)sut.StopCommand;
            await stop.ExecuteAsync(null);

            Assert.That(stop.Execution.Result, Is.EqualTo(!fails));
        }

        [Test]
        public async Task Test_CloseShutter_DisconnectedWhileClosing_ReportsFailure() {
            var sut = await CreateSUT();
            CountClosed(sut);
            var closing = new TaskCompletionSource();
            mockDome.Setup(x => x.CloseShutter(It.IsAny<CancellationToken>())).Returns(closing.Task);

            var close = sut.CloseShutter(CancellationToken.None);
            domeConnected = false;
            await sut.Disconnect();
            closing.SetResult();

            Assert.That(await close, Is.False);
            Assert.That(closedCount, Is.Zero);
        }

        // The last known state can still be "closed" when the connection drops: that is no proof
        [Test]
        public async Task Test_CloseShutter_ConnectionLost_DoesNotTrustTheLastState() {
            var sut = await CreateSUT();
            CountClosed(sut);
            mockDome.Setup(x => x.CloseShutter(It.IsAny<CancellationToken>()))
                .Callback(() => {
                    domeConnected = false;
                    PollAfterClose(ShutterState.ShutterClosed);
                })
                .Returns(Task.CompletedTask);

            Assert.That(await sut.CloseShutter(CancellationToken.None), Is.False);
            Assert.That(closedCount, Is.Zero);
        }

        [Test]
        public async Task Test_CloseShutter_NotIfDisabled() {
            domeCanSetShutter = false;
            var sut = await CreateSUT();
            var result = await sut.CloseShutter(CancellationToken.None);
            Assert.That(result, Is.False);
            mockDome.Verify(x => x.CloseShutter(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task Test_Park_IfEnabled() {
            domeCanPark = true;
            var sut = await CreateSUT();
            mockDome.Setup(x => x.Park(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask).Verifiable();
            var result = await sut.Park(CancellationToken.None);
            Assert.That(result, Is.True);
            mockDome.Verify();
        }

        [Test]
        public async Task Test_Park_NotIfDisabled() {
            domeCanPark = false;
            var sut = await CreateSUT();
            var result = await sut.Park(CancellationToken.None);
            Assert.That(result, Is.False);
            mockDome.Verify(x => x.Park(It.IsAny<CancellationToken>()), Times.Never);
        }

        private void CountClosed(DomeVM sut) {
            closedCount = 0;
            sut.Closed += (_, _) => {
                closedCount++;
                return Task.CompletedTask;
            };
        }

        /// <summary>
        /// The device reports <paramref name="state"/> from now on, and the update that CloseShutter waits for reads it.
        /// </summary>
        private void PollAfterClose(ShutterState state) {
            domeShutterState = state;
            mockDeviceUpdateTimer.Setup(x => x.WaitForNextUpdate(It.IsAny<CancellationToken>()))
                .Callback(() => updateValues(getValues()))
                .Returns(Task.CompletedTask);
            mockDeviceUpdateTimer.Setup(x => x.UpdateNow(It.IsAny<CancellationToken>()))
                .Callback(() => updateValues(getValues()))
                .Returns(Task.CompletedTask);
        }
    }
}
