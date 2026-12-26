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
using NINA.Equipment.Equipment.MyDome;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Interfaces.ViewModel;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.ViewModel.Equipment.Telescope;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace NINA.Test.ViewModel {

    /// <summary>
    /// A stop the mount did not confirm still ends the running slew command. In a fixture of its own because TelescopeVMTest
    /// is marked STA, which never runs on Linux.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class TelescopeVMStopSlewTest {

        [TestCase(false)]
        [TestCase(true)]
        public void StopSlew_CancelsTheRunningSlew(bool stopFails) {
            var application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            application.Resources["PuzzlePieceSVG"] = new GeometryGroup();
            application.Resources["TelescopeSVG"] = new GeometryGroup();
            var profileService = new Mock<IProfileService> { DefaultValue = DefaultValue.Mock };
            var domeMediator = new Mock<IDomeMediator>();
            domeMediator.Setup(x => x.GetInfo()).Returns(new DomeInfo());
            var deviceChooser = new Mock<IDeviceChooserVM>();
            deviceChooser.SetupGet(x => x.Devices).Returns(new List<IDevice>());
            deviceChooser.Setup(x => x.GetEquipment()).Returns(Task.CompletedTask);
            var telescope = new Mock<ITelescope>();
            if (stopFails) {
                telescope.Setup(x => x.StopSlew()).Throws(new InvalidOperationException("not confirmed"));
            }
            var vm = new TelescopeVM(profileService.Object, Mock.Of<ITelescopeMediator>(), Mock.Of<IApplicationStatusMediator>(), domeMediator.Object, deviceChooser.Object);
            typeof(TelescopeVM).GetProperty(nameof(TelescopeVM.Telescope))!.GetSetMethod(true)!.Invoke(vm, [telescope.Object]);
            using var slew = new CancellationTokenSource();
            typeof(TelescopeVM).GetField("_cancelSlewTelescopeSource", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, slew);

            Assert.That(vm.StopSlew, Throws.Nothing);

            telescope.Verify(x => x.StopSlew(), Times.Once);
            Assert.That(slew.IsCancellationRequested, Is.True);
        }
    }
}
