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
using NINA.INDI.Catalogue;
using NINA.INDI.Enums;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace NINA.Test.INDI {

    /// <summary>The INDI driver catalogue against a prefix in a temporary folder; the machine's own drivers are not read.</summary>
    [TestFixture]
    public class IndiDriverCatalogueTest {
        private string root = null!;
        private string bin = null!;
        private string share = null!;
        private List<UsbSysfsDevice> usb = null!;

        [SetUp]
        public void SetUp() {
            if (OperatingSystem.IsWindows()) {
                Assert.Ignore("a PATH with ':' and execute bits are a Unix thing");
            }

            root = Path.Combine(Path.GetTempPath(), "pins-indi-catalogue-" + Guid.NewGuid().ToString("N"));
            bin = Path.Combine(root, "bin");
            share = Path.Combine(root, "share", "indi");
            Directory.CreateDirectory(bin);
            Directory.CreateDirectory(share);
            usb = [];
        }

        [TearDown]
        public void TearDown() {
            if (root != null && Directory.Exists(root)) {
                Directory.Delete(root, recursive: true);
            }
        }

        [Test]
        public async Task SeveralModelsOfOneProgram_AreOneEntry() {
            Program("indi_flipflat");
            DriverFile("drivers.xml", Group("Auxiliary",
                Device("Flip Flat", "Alnitak", "indi_flipflat"),
                Device("Flip Man", "Alnitak", "indi_flipflat"),
                Device("Dust Cover", "Other", "indi_flipflat"),
                Device("Fourth", "Other", "indi_flipflat")));

            var driver = (await Drivers()).Single();

            Assert.That(driver.Name, Is.EqualTo("indi_flipflat"));
            Assert.That(driver.Models, Is.EqualTo(new[] { "Flip Flat", "Flip Man", "Dust Cover", "Fourth" }));
            Assert.That(driver.Manufacturers, Is.EqualTo(new[] { "Alnitak", "Other" }));
            Assert.That(driver.Label, Is.EqualTo("Flip Flat / Flip Man / Dust Cover / …"));
            Assert.That(driver.Types, Is.EqualTo(new[] { IndiDeviceTypes.FlatPanel }), "from the hints, Auxiliary says nothing");
            Assert.That(driver.ConfirmedTypes, Is.Empty);
        }

        [Test]
        public async Task DriverFileOfAPackage_IsRead_WithSeveralRootElements() {
            Program("indi_x_ccd");
            Program("indi_x_wheel");
            DriverFile("indi_x.xml", "<?xml version=\"1.0\"?>\n" + Group("CCDs", Device("X CCD", "X", "indi_x_ccd")) + "\n" + Group("Filter Wheels", Device("X Wheel", "X", "indi_x_wheel")));

            var drivers = await Drivers();

            Assert.That(Driver(drivers, "indi_x_ccd").Types, Is.EqualTo(new[] { IndiDeviceTypes.Camera }));
            Assert.That(Driver(drivers, "indi_x_wheel").Types, Is.EqualTo(new[] { IndiDeviceTypes.FilterWheel }));
        }

        [Test]
        public async Task DriverFileOfAnOlderPackage_NamesTheProgramInAnAttribute() {
            Program("indi_old_focus");
            DriverFile("indi_old.xml", Group("Focusers", "<device label=\"Old Focuser\" driver=\"indi_old_focus\" />", "<device label=\"No program\" />"));

            var driver = (await Drivers()).Single();

            Assert.That(driver.Types, Is.EqualTo(new[] { IndiDeviceTypes.Focuser }));
            Assert.That(driver.Label, Is.EqualTo("Old Focuser"));
        }

        [Test]
        public async Task SkeletonFiles_AreNotRead() {
            DriverFile("indi_x_sk.xml", Group("CCDs", Device("X", "X", "indi_x_ccd")));

            Assert.That(await Drivers(), Is.Empty);
        }

        [Test]
        public async Task ProgramWithoutDriverFile_IsListed_ButNoTool() {
            foreach (string name in new[] { "indi_lx200generic", "indi_new_thing", "indi_getprop", "indi_setprop", "indi_eval", "indi_hid_test", "indi_getdevice", "indi_x.dpkg-new" }) {
                Program(name);
            }

            var drivers = await Drivers();

            Assert.That(drivers.Select(d => d.Name), Is.EquivalentTo(new[] { "indi_lx200generic", "indi_new_thing" }));
            Assert.That(Driver(drivers, "indi_lx200generic").Types, Does.Contain(IndiDeviceTypes.Telescope));
            Assert.That(Driver(drivers, "indi_new_thing").Types, Is.Empty, "unknown, but not left out");
            Assert.That(Driver(drivers, "indi_new_thing").Label, Is.EqualTo("indi_new_thing"));
        }

        [TestCase("<devGroup group=\"CCDs\"><device label=\"X\"><driver>indi_x_ccd</driver></device>")]
        [TestCase("<!DOCTYPE x [<!ENTITY e \"indi_x_ccd\">]><devGroup group=\"CCDs\"><device label=\"X\"><driver>&e;</driver></device></devGroup>")]
        [TestCase("")]
        public async Task BrokenDriverFile_IsSkipped_TheOthersAreRead(string content) {
            DriverFile("a.xml", content);
            DriverFile("b.xml", Group("Focusers", Device("B", "B", "indi_b_focus")));

            Assert.That((await Drivers()).Select(d => d.Name), Is.EqualTo(new[] { "indi_b_focus" }));
        }

        [Test]
        public async Task TooLargeDriverFile_IsSkipped() {
            DriverFile("a.xml", Group("CCDs", Device("X", "X", "indi_x_ccd")) + new string(' ', (int)IndiDriverFileReader.MaxFileSize));

            Assert.That(await Drivers(), Is.Empty);
        }

        [TestCase("../indi_x")]
        [TestCase("/bin/sh")]
        [TestCase("indi_x -v")]
        [TestCase("indi_x\nstop indi_y")]
        [TestCase("-f")]
        [TestCase("indi_x|y")]
        [TestCase("")]
        public async Task InvalidProgramName_IsLeftOut(string name) {
            DriverFile("a.xml", Group("CCDs", Device("X", "X", name), Device("Y", "Y", "indi_y_ccd")));

            Assert.That((await Drivers()).Select(d => d.Name), Is.EqualTo(new[] { "indi_y_ccd" }));
        }

        [Test]
        public async Task State_TellsWhetherIndiserverCanStartIt() {
            string other = Path.Combine(root, "other");
            Directory.CreateDirectory(Path.Combine(other, "bin"));
            Directory.CreateDirectory(Path.Combine(other, "share", "indi"));
            Program("indi_a_ccd");
            Program("indi_b_ccd", Path.Combine(other, "bin"));
            File.WriteAllText(Path.Combine(other, "share", "indi", "x.xml"), Group("CCDs",
                Device("A", "", "indi_a_ccd"), Device("B", "", "indi_b_ccd"), Device("C", "", "indi_c_ccd")));

            var drivers = await Catalogue(Sources() with { IndiPrefix = other }).GetDriversAsync();

            Assert.That(Driver(drivers, "indi_a_ccd").State, Is.EqualTo(IndiDriverState.Startable));
            Assert.That(Driver(drivers, "indi_b_ccd").State, Is.EqualTo(IndiDriverState.NotOnPath));
            Assert.That(Driver(drivers, "indi_c_ccd").State, Is.EqualTo(IndiDriverState.NotInstalled));
        }

        [Test]
        public async Task State_FollowsARepairedPermission_WithoutARescan() {
            if (OperatingSystem.IsWindows()) {
                Assert.Ignore("there is no execute permission");
            }

            const UnixFileMode Readable = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Program("indi_a_ccd");
            Program("indi_unlisted");
            DriverFile("a.xml", Group("CCDs", Device("A", "", "indi_a_ccd")));
            File.SetUnixFileMode(Path.Combine(bin, "indi_a_ccd"), Readable);
            File.SetUnixFileMode(Path.Combine(bin, "indi_unlisted"), Readable);
            var catalogue = Catalogue(Sources());

            Assert.That((await catalogue.GetDriversAsync()).Single().State, Is.EqualTo(IndiDriverState.NotInstalled));

            File.SetUnixFileMode(Path.Combine(bin, "indi_a_ccd"), Readable | UnixFileMode.UserExecute);
            File.SetUnixFileMode(Path.Combine(bin, "indi_unlisted"), Readable | UnixFileMode.UserExecute);

            var drivers = await catalogue.GetDriversAsync();

            Assert.That(drivers.Select(d => (d.Name, d.State)), Is.EquivalentTo(new[] {
                ("indi_a_ccd", IndiDriverState.Startable), ("indi_unlisted", IndiDriverState.Startable)
            }));
        }

        // Driver files may name programs that a search for indi_* does not find.
        [TestCase("indi_vendor.py")]
        [TestCase("vendor_ccd")]
        public async Task State_FollowsThePermission_OfAProgramWithAnyName(string program) {
            if (OperatingSystem.IsWindows()) {
                Assert.Ignore("there is no execute permission");
            }

            const UnixFileMode Readable = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            string other = Path.Combine(root, "other");
            Directory.CreateDirectory(Path.Combine(other, "bin"));
            Directory.CreateDirectory(Path.Combine(other, "share", "indi"));
            Program(program);
            Program("beside.py", Path.Combine(other, "bin"));
            File.WriteAllText(Path.Combine(other, "share", "indi", "x.xml"), Group("CCDs", Device("A", "", program), Device("B", "", "beside.py")));
            var catalogue = Catalogue(Sources() with { IndiPrefix = other });

            async Task ExpectAsync(UnixFileMode mode, IndiDriverState onPath, IndiDriverState beside) {
                File.SetUnixFileMode(Path.Combine(bin, program), mode);
                File.SetUnixFileMode(Path.Combine(other, "bin", "beside.py"), mode);
                var drivers = await catalogue.GetDriversAsync();

                Assert.That(Driver(drivers, program).State, Is.EqualTo(onPath));
                Assert.That(Driver(drivers, "beside.py").State, Is.EqualTo(beside));
            }

            await ExpectAsync(Readable, IndiDriverState.NotInstalled, IndiDriverState.NotInstalled);
            await ExpectAsync(Readable | UnixFileMode.UserExecute, IndiDriverState.Startable, IndiDriverState.NotOnPath);
            await ExpectAsync(Readable, IndiDriverState.NotInstalled, IndiDriverState.NotInstalled);
        }

        // INDI's driver file names indi_myfocuserpro2, a program that does not exist.
        [Test]
        public async Task MyFocuserPro2_IsAFocuser_WithoutRegistryAndBeforeItsFirstStart() {
            Program("indi_myfocuserpro2_focus");
            DriverFile("drivers.xml", Group("Focusers", Device("MyFocuserPro2", "", "indi_myfocuserpro2")));

            var driver = Driver(await Drivers(), "indi_myfocuserpro2_focus");

            Assert.That(driver.State, Is.EqualTo(IndiDriverState.Startable));
            Assert.That(driver.Types, Is.EqualTo(new[] { IndiDeviceTypes.Focuser }));
        }

        [Test]
        public async Task LearnedTypes_AddUp_AndSurviveARestart() {
            Program("indi_mount");
            DriverFile("a.xml", Group("Telescopes", Device("Mount", "", "indi_mount")));
            var catalogue = Catalogue(Sources());

            await catalogue.LearnAsync("indi_mount", DeviceInterface.TELESCOPE_INTERFACE | DeviceInterface.FOCUSER_INTERFACE);
            await catalogue.LearnAsync("indi_mount", DeviceInterface.TELESCOPE_INTERFACE | DeviceInterface.ROTATOR_INTERFACE);

            var driver = (await Drivers()).Single();
            Assert.That(driver.Types, Is.EqualTo(new[] { IndiDeviceTypes.Focuser, IndiDeviceTypes.Rotator, IndiDeviceTypes.Telescope }));
            Assert.That(driver.ConfirmedTypes, Is.EqualTo(driver.Types));
        }

        [Test]
        public async Task LearnedTypes_OfAnOlderProgram_StayUntilTheNewOneReports() {
            Program("indi_thing");
            await Catalogue(Sources()).LearnAsync("indi_thing", DeviceInterface.FOCUSER_INTERFACE);
            File.SetLastWriteTimeUtc(Path.Combine(bin, "indi_thing"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            Assert.That((await Drivers()).Single().Types, Is.EqualTo(new[] { IndiDeviceTypes.Focuser }));

            await Catalogue(Sources()).LearnAsync("indi_thing", DeviceInterface.ROTATOR_INTERFACE);

            Assert.That((await Drivers()).Single().Types, Is.EqualTo(new[] { IndiDeviceTypes.Rotator }));
        }

        [Test]
        public async Task BrokenLearnedTypesFile_IsIgnored() {
            Program("indi_thing");
            File.WriteAllText(Sources().LearnedTypesFile, "{ broken");

            Assert.That((await Drivers()).Single().Types, Is.Empty);
        }

        [Test]
        public async Task NewDriver_IsFoundWithoutARescan() {
            var catalogue = Catalogue(Sources());
            Assert.That(await catalogue.GetDriversAsync(), Is.Empty);

            Program("indi_x_ccd");
            DriverFile("x.xml", Group("CCDs", Device("X", "", "indi_x_ccd")));

            Assert.That((await catalogue.GetDriversAsync()).Single().Label, Is.EqualTo("X"));
        }

        [Test]
        public async Task PluggedInDevice_PutsItsDriverFirst_ASerialConverterDoesNot() {
            Program("indi_asi_ccd");
            Program("indi_aaa_ccd");
            usb.Add(new UsbSysfsDevice("1-1", "0403", "6001", "FTDI", "FT232R", ""));
            Assert.That((await Drivers()).Any(d => d.Detected), Is.False);

            usb.Add(new UsbSysfsDevice("1-2", "03c3", "2600", "ZWO", "ASI2600MC", ""));
            var drivers = await Drivers();

            Assert.That(drivers.Select(d => d.Name), Is.EqualTo(new[] { "indi_asi_ccd", "indi_aaa_ccd" }));
            Assert.That(drivers[0].Detected, Is.True);
        }

        [Test]
        public async Task NothingInstalled_IsAnEmptyCatalogue() {
            var sources = new IndiCatalogueSources {
                Path = null,
                IndiPrefix = null,
                DefaultPrefixes = [Path.Combine(root, "missing")],
                LearnedTypesFile = null,
                ReadUsbDevices = () => null
            };

            // PATH unset means /bin:/usr/bin, which may hold drivers on the test machine
            Assert.That(await Catalogue(sources with { Path = Path.Combine(root, "missing", "bin") }).GetDriversAsync(), Is.Empty);
        }

        [TestCase(DeviceInterface.WEATHER_INTERFACE, "weather")]
        [TestCase(DeviceInterface.DUSTCAP_INTERFACE, "flatpanel")]
        [TestCase(DeviceInterface.LIGHTBOX_INTERFACE | DeviceInterface.AUX_INTERFACE, "flatpanel")]
        [TestCase(DeviceInterface.AUX_INTERFACE | DeviceInterface.FOCUSER_INTERFACE, "focuser,switches")]
        [TestCase(DeviceInterface.GPS_INTERFACE, "")]
        public void InterfaceMask_GivesTheTypes(DeviceInterface mask, string expected) {
            Assert.That(string.Join(",", IndiDeviceTypes.FromInterface(mask)), Is.EqualTo(expected));
        }

        [TestCase("indi_x -v", true)]
        [TestCase("/opt/indi/indi_x", true)]
        [TestCase("Telescope Simulator@host:7624", true)]
        [TestCase("indi_x\nstart indi_y", false)]
        [TestCase("indi_x\r", false)]
        public void ProfileNames_MayHoldMore_ButNoLineBreak(string name, bool safe) {
            Assert.That(IndiDriverName.IsSafeForFifo(name), Is.EqualTo(safe));
        }

        private IndiCatalogueSources Sources() => new() {
            Path = bin,
            IndiPrefix = null,
            DefaultPrefixes = [],
            LearnedTypesFile = Path.Combine(root, "types.json"),
            ReadUsbDevices = () => usb
        };

        private static IndiDriverCatalogue Catalogue(IndiCatalogueSources sources) => new(sources);

        private Task<IReadOnlyList<IndiDriverEntry>> Drivers() => Catalogue(Sources()).GetDriversAsync();

        private static IndiDriverEntry Driver(IEnumerable<IndiDriverEntry> drivers, string name) => drivers.Single(d => d.Name == name);

        private void DriverFile(string name, string content) => File.WriteAllText(Path.Combine(share, name), content);

        private static string Group(string group, params string[] devices) => $"<devGroup group=\"{group}\">{string.Concat(devices)}</devGroup>";

        private static string Device(string label, string manufacturer, string program) =>
            $"<device label=\"{label}\" manufacturer=\"{manufacturer}\"><driver name=\"{label}\">{program}</driver><version>1.0</version></device>";

        private void Program(string name, string? dir = null) {
            string file = Path.Combine(dir ?? bin, name);
            File.WriteAllText(file, "#!/bin/sh\n");

            if (!OperatingSystem.IsWindows()) {
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }
}
