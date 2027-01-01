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
        [Test]
        public void Connect_OpensWithoutAScanWhenTheSdkKnowsTheDevice() {
            var scans = 0;
            var result = WandererRotator.OpenOrFind(0, _ => WR_ERROR_TYPE.WR_SUCCESS, () => { scans++; return (WR_ERROR_TYPE.WR_SUCCESS, [0]); });

            Assert.That(result, Is.EqualTo((true, WR_ERROR_TYPE.WR_SUCCESS)));
            Assert.That(scans, Is.Zero, "a scan takes seconds");
        }

        [TestCase(WR_ERROR_TYPE.WR_ERROR_INVALID_ID)]
        [TestCase(WR_ERROR_TYPE.WR_ERROR_COMMUNICATION)]
        public void Connect_ScansAndOpensAgainWhenTheFirstOpenFails(WR_ERROR_TYPE firstError) {
            var opens = 0;
            var result = WandererRotator.OpenOrFind(3, _ => opens++ == 0 ? firstError : WR_ERROR_TYPE.WR_SUCCESS, () => (WR_ERROR_TYPE.WR_SUCCESS, [1, 3]));

            Assert.That(result, Is.EqualTo((true, WR_ERROR_TYPE.WR_SUCCESS)));
            Assert.That(opens, Is.EqualTo(2));
        }

        [Test]
        public void Connect_IsNotAvailableWhenTheScanDoesNotFindTheDevice() {
            var opens = 0;
            var result = WandererRotator.OpenOrFind(0, _ => { opens++; return WR_ERROR_TYPE.WR_ERROR_COMMUNICATION; }, () => (WR_ERROR_TYPE.WR_SUCCESS, [1]));

            Assert.That(result.Available, Is.False);
            Assert.That(opens, Is.EqualTo(1), "another device must not be opened");
        }

        [Test]
        public void Connect_IsNotAvailableWhenTheScanFails() {
            var result = WandererRotator.OpenOrFind(0, _ => WR_ERROR_TYPE.WR_ERROR_INVALID_ID, () => (WR_ERROR_TYPE.WR_ERROR_COMMUNICATION, []));

            Assert.That(result, Is.EqualTo((false, WR_ERROR_TYPE.WR_ERROR_COMMUNICATION)));
        }

        [Test]
        public void Connect_ReportsTheErrorOfTheSecondOpen() {
            var result = WandererRotator.OpenOrFind(0, _ => WR_ERROR_TYPE.WR_ERROR_COMMUNICATION, () => (WR_ERROR_TYPE.WR_SUCCESS, [0]));

            Assert.That(result, Is.EqualTo((true, WR_ERROR_TYPE.WR_ERROR_COMMUNICATION)));
        }

        [Test]
        public void Connect_DoesNotScanForAnUnsupportedFirmware() {
            var scans = 0;
            var result = WandererRotator.OpenOrFind(0, _ => WR_ERROR_TYPE.WR_ERROR_NOT_SUPPORTED, () => { scans++; return (WR_ERROR_TYPE.WR_SUCCESS, [0]); });

            Assert.That(result, Is.EqualTo((true, WR_ERROR_TYPE.WR_ERROR_NOT_SUPPORTED)));
            Assert.That(scans, Is.Zero);
        }
    }
}
