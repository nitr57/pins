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
using NINA.Equipment.Equipment;
using NINA.Equipment.Equipment.MyCamera;
using NINA.Image.Interfaces;
using NINA.INDI;
using NINA.INDI.Enums;
using NINA.INDI.Interfaces;
using NINA.Profile.Interfaces;
using NUnit.Framework;
using System.Collections.Generic;
using System.Reflection;

namespace NINA.Test.Equipment.Camera {

    /// <summary>
    /// CameraVM reads BinX and BinY right after SetBinning, and clients start the next exposure with what it read.
    /// A value from before the change (properties are cached for 100 ms) then goes to the driver as 1x2.
    /// </summary>
    [TestFixture]
    public class IndiCameraBinningTest {

        [Test]
        public void SetBinning_TheNewValuesAreReadOnBothAxesRightAway() {
            var camera = new ConnectedCamera();

            foreach (var bin in new short[] { 2, 1, 2, 1 }) {
                camera.SetBinning(bin, bin);

                Assert.That((camera.BinX, camera.BinY), Is.EqualTo((bin, bin)));
            }
        }

        [Test]
        public void SetBinning_AlsoWhenBothAxesWereReadJustBefore() {
            var camera = new ConnectedCamera();
            Assert.That((camera.BinX, camera.BinY), Is.EqualTo(((short)1, (short)1)));

            camera.SetBinning(2, 2);

            Assert.That((camera.BinX, camera.BinY), Is.EqualTo(((short)2, (short)2)));
        }

        [Test]
        public void SetBinning_SendsOnlyChanges() {
            var camera = new ConnectedCamera();

            camera.SetBinning(1, 1);
            camera.SetBinning(2, 2);
            camera.SetBinning(camera.BinX, camera.BinY);
            camera.SetBinning(1, 1);

            // toupbase restarts the camera on every CCD_BINNING vector
            Assert.That(camera.Sent, Is.EqualTo(new[] { ((short)2, (short)2), ((short)1, (short)1) }));
        }

        /// <summary>An INDI camera without a server: its device is a fake that takes over the binning it is sent.</summary>
        private sealed class ConnectedCamera : IndiCamera {
            public readonly List<(short X, short Y)> Sent = [];
            private short binX = 1;
            private short binY = 1;

            public ConnectedCamera()
                : base(
                    new INDIDeviceInfo { Id = "CCD Simulator", Name = "CCD Simulator", Interface = DeviceInterface.CCD_INTERFACE },
                    Mock.Of<IProfileService>(),
                    Mock.Of<IExposureDataFactory>(),
                    Mock.Of<IImageDataFactory>()) {
                var fake = new Mock<IINDICamera>();
                fake.SetupGet(d => d.BinX).Returns(() => binX);
                fake.SetupGet(d => d.BinY).Returns(() => binY);
                fake.Setup(d => d.SetBinning(It.IsAny<short>(), It.IsAny<short>())).Callback((short x, short y) => {
                    Sent.Add((x, y));
                    (binX, binY) = (x, y);
                });
                device = fake.Object;
                // Set only by a real Connect
                typeof(IndiDevice<IINDICamera>).GetField("connectedExpectation", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(this, true);
            }
        }
    }
}
