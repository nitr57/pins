#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NUnit.Framework;
using System.Runtime.InteropServices;
using static Nitecrawler.NitecrawlerSDK;

namespace NINA.Test.Equipment.MyRotator {

    /// <summary>
    /// The parts of the Nitecrawler binding that have to match NitecrawlerSDK.h. Uses only constants and structs, so the
    /// native library is not loaded.
    /// </summary>
    [TestFixture]
    public class NitecrawlerBindingTest {

        [TestCase(103u, "1.3")]
        [TestCase(110u, "1.10")]
        [TestCase(212u, "2.12")]
        [TestCase(0u, "0.0")]
        public void FirmwareVersion_IsMajorTimes100PlusMinor(uint firmware, string expected) {
            var version = new NC_VERSION { firmware = firmware };

            Assert.That(version.FirmwareVersion, Is.EqualTo(expected));
        }

        [Test]
        public void AllMasks_CoverEveryField() {
            Assert.That(MASK_DEVICE_ALL, Is.EqualTo(MASK_DEVICE_BRIGHTNESS | MASK_DEVICE_SLEEP_BRIGHTNESS
                | MASK_DEVICE_VOLTAGE_OFFSET | MASK_DEVICE_ENCODERS | MASK_DEVICE_FLIP_DISPLAY));
            Assert.That(MASK_FOCUSER_ALL, Is.EqualTo(MASK_FOCUSER_MAX_STEP | MASK_FOCUSER_BACKLASH
                | MASK_FOCUSER_BACKLASH_DIRECTION | MASK_FOCUSER_REVERSE_DIRECTION | MASK_FOCUSER_STEP_RATE
                | MASK_FOCUSER_TEMPERATURE_OFFSET));
            Assert.That(MASK_ROTATOR_ALL, Is.EqualTo(MASK_ROTATOR_REVERSE_DIRECTION | MASK_ROTATOR_STEP_RATE));
        }

        [Test]
        public void Structs_HaveTheNativeSize() {
            Assert.That(Marshal.SizeOf<NC_VERSION>(), Is.EqualTo(8));
            Assert.That(Marshal.SizeOf<NC_DEVICE_CONFIG>(), Is.EqualTo(24));
            Assert.That(Marshal.SizeOf<NC_DEVICE_STATUS>(), Is.EqualTo(4));
            Assert.That(Marshal.SizeOf<NC_FOCUSER_CONFIG>(), Is.EqualTo(28));
            Assert.That(Marshal.SizeOf<NC_FOCUSER_STATUS>(), Is.EqualTo(20));
            Assert.That(Marshal.SizeOf<NC_ROTATOR_CONFIG>(), Is.EqualTo(12));
            Assert.That(Marshal.SizeOf<NC_ROTATOR_STATUS>(), Is.EqualTo(16));
        }
    }
}
