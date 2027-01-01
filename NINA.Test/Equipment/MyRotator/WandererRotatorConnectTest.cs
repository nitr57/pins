#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Equipment.Equipment.MyRotator;
using NUnit.Framework;
using static Wanderer.WandererRotatorSDK;

namespace NINA.Test.Equipment.MyRotator {

    /// <summary>
    /// Connecting a Wanderer rotator: it is opened where the last scan found it, and only scanned for when that fails.
    /// </summary>
    [TestFixture]
    public class WandererRotatorConnectTest {
        private const string SdkVersion = "1.7.0";

        [Test]
        public void Connect_OpensWithoutAScanWhenTheSdkKnowsTheDevice() {
            var result = WandererRotator.OpenOrFind(
                0, SdkVersion,
                _ => WR_ERROR_TYPE.WR_SUCCESS,
                () => throw new AssertionException("Unexpected scan"),
                _ => throw new AssertionException("Unexpected port lookup"));

            Assert.That(result, Is.EqualTo((true, WR_ERROR_TYPE.WR_SUCCESS)));
        }

        [TestCase(WR_ERROR_TYPE.WR_ERROR_INVALID_ID)]
        [TestCase(WR_ERROR_TYPE.WR_ERROR_COMMUNICATION)]
        public void Connect_OpensTheDeviceAfterItMoves(WR_ERROR_TYPE firstError) {
            var opens = 0;
            var scanned = false;
            var result = WandererRotator.OpenOrFind(
                3, SdkVersion,
                id => {
                    Assert.That(id, Is.EqualTo(3));
                    opens++;
                    return scanned ? WR_ERROR_TYPE.WR_SUCCESS : firstError;
                },
                () => {
                    scanned = true;
                    return (WR_ERROR_TYPE.WR_SUCCESS, [1, 3]);
                },
                _ => scanned ? "/dev/serial/by-path/new" : "/dev/serial/by-path/old");

            Assert.That(result, Is.EqualTo((true, WR_ERROR_TYPE.WR_SUCCESS)));
            Assert.That(opens, Is.EqualTo(2));
        }

        [TestCase("/dev/ttyUSB0", "/dev/ttyUSB0")]
        [TestCase(null, "/dev/ttyUSB0")]
        [TestCase("/dev/ttyUSB0", null)]
        public void Connect_DoesNotWaitTwiceUnlessThePortChanged(string? before, string? after) {
            var opens = 0;
            var scans = 0;
            var result = WandererRotator.OpenOrFind(
                0, SdkVersion,
                _ => {
                    opens++;
                    return WR_ERROR_TYPE.WR_ERROR_COMMUNICATION;
                },
                () => {
                    scans++;
                    return (WR_ERROR_TYPE.WR_SUCCESS, [0]);
                },
                _ => (scans == 0 ? before : after)!);

            Assert.That(result, Is.EqualTo((true, WR_ERROR_TYPE.WR_ERROR_COMMUNICATION)));
            Assert.That(scans, Is.EqualTo(1));
            Assert.That(opens, Is.EqualTo(1));
        }

        [TestCase("1.6.0")]
        [TestCase("unknown")]
        public void Connect_OlderSdkScansBeforeOpening(string sdkVersion) {
            var scanned = false;
            var result = WandererRotator.OpenOrFind(
                0, sdkVersion,
                _ => {
                    Assert.That(scanned, Is.True);
                    return WR_ERROR_TYPE.WR_SUCCESS;
                },
                () => {
                    scanned = true;
                    return (WR_ERROR_TYPE.WR_SUCCESS, [0]);
                },
                _ => throw new AssertionException("Older SDKs may not export GetPort"));

            Assert.That(result, Is.EqualTo((true, WR_ERROR_TYPE.WR_SUCCESS)));
        }

        [Test]
        public void Connect_IsNotAvailableWhenTheScanDoesNotFindTheDevice() {
            var opens = 0;
            var result = WandererRotator.OpenOrFind(
                0, SdkVersion,
                _ => {
                    opens++;
                    return WR_ERROR_TYPE.WR_ERROR_COMMUNICATION;
                },
                () => (WR_ERROR_TYPE.WR_SUCCESS, [1]),
                _ => "/dev/ttyUSB0");

            Assert.That(result.Available, Is.False);
            Assert.That(opens, Is.EqualTo(1), "another device must not be opened");
        }

        [Test]
        public void Connect_IsNotAvailableWhenTheScanFails() {
            var result = WandererRotator.OpenOrFind(
                0, SdkVersion,
                _ => WR_ERROR_TYPE.WR_ERROR_INVALID_ID,
                () => (WR_ERROR_TYPE.WR_ERROR_COMMUNICATION, []),
                _ => throw new AssertionException("Invalid ID has no port"));

            Assert.That(result, Is.EqualTo((false, WR_ERROR_TYPE.WR_ERROR_COMMUNICATION)));
        }

        [Test]
        public void Connect_ReportsTheErrorOfTheSecondOpen() {
            var opens = 0;
            var result = WandererRotator.OpenOrFind(
                0, SdkVersion,
                _ => opens++ == 0 ? WR_ERROR_TYPE.WR_ERROR_INVALID_ID : WR_ERROR_TYPE.WR_ERROR_COMMUNICATION,
                () => (WR_ERROR_TYPE.WR_SUCCESS, [0]),
                _ => "/dev/ttyUSB0");

            Assert.That(result, Is.EqualTo((true, WR_ERROR_TYPE.WR_ERROR_COMMUNICATION)));
            Assert.That(opens, Is.EqualTo(2));
        }

        [Test]
        public void Connect_DoesNotScanForAnUnsupportedFirmware() {
            var result = WandererRotator.OpenOrFind(
                0, SdkVersion,
                _ => WR_ERROR_TYPE.WR_ERROR_NOT_SUPPORTED,
                () => throw new AssertionException("Unexpected scan"),
                _ => throw new AssertionException("Unexpected port lookup"));

            Assert.That(result, Is.EqualTo((true, WR_ERROR_TYPE.WR_ERROR_NOT_SUPPORTED)));
        }
    }
}
