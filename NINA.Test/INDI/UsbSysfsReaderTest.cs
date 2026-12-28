#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Utility;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;

namespace NINA.Test.INDI {

    [TestFixture]
    public class UsbSysfsReaderTest {
        private string root = null!;

        [SetUp]
        public void SetUp() {
            root = Directory.CreateTempSubdirectory("pins-usb-").FullName;
        }

        [TearDown]
        public void TearDown() {
            Directory.Delete(root, recursive: true);
        }

        [Test]
        public void Devices_AreRead_WithoutHubsAndInterfaces() {
            Device("usb1", ("idVendor", "1d6b"), ("idProduct", "0002"));
            Device("1-1.2", ("idVendor", "03C3\n"), ("idProduct", "2600\n"), ("manufacturer", "ZWO\n"), ("product", "ASI2600MC\n"));
            Device("1-3");

            var device = UsbSysfsReader.Read(root).Single();

            Assert.That(device, Is.EqualTo(new UsbSysfsDevice("1-1.2", "03c3", "2600", "ZWO", "ASI2600MC", "")));
        }

        [Test]
        public void MissingFolder_IsNull() {
            Assert.That(UsbSysfsReader.Read(Path.Combine(root, "missing")), Is.Null);
        }

        private void Device(string busId, params (string Name, string Text)[] files) {
            string dir = Directory.CreateDirectory(Path.Combine(root, busId)).FullName;

            foreach (var (name, text) in files) {
                File.WriteAllText(Path.Combine(dir, name), text);
            }
        }
    }
}
