#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.INDI;
using NINA.INDI.Catalogue;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;

namespace NINA.Test.INDI {

    /// <summary>Which processes pins takes for its own, and the log buffer and setup report built on the client.</summary>
    [TestFixture]
    public class IndiServerProcessesTest {
        private const string Fifo = "/home/pi/.local/share/NINA/indiFIFO";
        private string root = null!;

        [SetUp]
        public void SetUp() {
            root = Directory.CreateTempSubdirectory("pins-proc-").FullName;
        }

        [TearDown]
        public void TearDown() {
            Directory.Delete(root, recursive: true);
        }

        [TestCase("indiserver|-v|-p|7624|-m|1000|-f|" + Fifo, true, TestName = "Own server")]
        [TestCase("/usr/bin/indiserver|-f|" + Fifo + "|-v", true, TestName = "Own FIFO, other options")]
        [TestCase("indiserver|-v|-p|7624|-m|1000|-f|/tmp/indiFIFO", true, TestName = "Server of an earlier pins")]
        [TestCase("indiserver|-p|7624|-m|100|-v|-f|/tmp/indiFIFO", false, TestName = "Same old FIFO, but another program's options")]
        [TestCase("indiserver|-v|-p|7625|-m|1000|-f|/tmp/indiFIFO", false, TestName = "Another port")]
        [TestCase("indiserver|-v|indi_asi_ccd", false, TestName = "Started by hand")]
        [TestCase("indiserver|-f", false, TestName = "No FIFO path")]
        [TestCase("tail|-f|" + Fifo, false, TestName = "No indiserver")]
        public void OwnServer_IsToldFromOthers(string commandLine, bool own) {
            var process = new IndiProcess(1, "1", commandLine.Split('|'), null);

            Assert.That(IndiServerProcesses.IsOwnServer(process, Fifo, 7624), Is.EqualTo(own));
        }

        [Test]
        public void Marker_NamesTheFifo_AndTheStart() {
            string marker = IndiServerProcesses.NewMarker(Fifo);

            Assert.That(IndiServerProcesses.IsMarkerOf(marker, Fifo), Is.True);
            Assert.That(IndiServerProcesses.IsMarkerOf(marker, "/home/pi/.local/share/NINA/indi"), Is.False);
            Assert.That(IndiServerProcesses.IsMarkerOf(null, Fifo), Is.False);
            Assert.That(IndiServerProcesses.NewMarker(Fifo), Is.Not.EqualTo(marker));
        }

        [Test]
        public void Processes_AreReadFromProc() {
            Process(12, "indi (x) y", "S", "777", "indi_x_ccd\0-v\0", "HOME=/x\0PINS_INDI_SERVER=a|b\0");
            Process(13, "indiserver", "Z", "778", "indiserver\0", "");
            Process(14, "kthreadd", "S", "2", "", "");
            Directory.CreateDirectory(Path.Combine(root, "self"));

            var process = IndiServerProcesses.List(root).Single();

            Assert.That(process.Pid, Is.EqualTo(12));
            Assert.That(process.CommandLine, Is.EqualTo(new[] { "indi_x_ccd", "-v" }));
            Assert.That(process.Marker, Is.EqualTo("a|b"));
            Assert.That(IndiServerProcesses.IsRunning(process, root), Is.True);

            Process(12, "other", "S", "999", "other\0", "");
            Assert.That(IndiServerProcesses.IsRunning(process, root), Is.False, "the pid belongs to another process now");
        }

        [Test]
        public void MissingProc_IsNoProcess() {
            Assert.That(IndiServerProcesses.List(Path.Combine(root, "missing")), Is.Empty);
        }

        [Test]
        public void ServerLog_IsBounded() {
            var log = new IndiServerLog();

            for (int i = 0; i < IndiServerLog.MaxLines + 5; i++) {
                log.Add("line " + i);
            }

            log.Add(new string('x', 10_000));

            Assert.That(log.Last(1000), Has.Count.EqualTo(IndiServerLog.MaxLines));
            Assert.That(log.Last(2)[0], Is.EqualTo($"line {IndiServerLog.MaxLines + 4}"));
            Assert.That(log.Last(1).Single(), Has.Length.EqualTo(IndiServerLog.MaxLineLength + 1));
        }

        [Test]
        public void SetupReport_NamesTheInstallCommand_OnlyWithoutServer() {
            using var client = new INDIClient(7626, startServer: false);
            File.WriteAllText(Path.Combine(root, "pins.list"), "");
            IndiDriverEntry[] drivers = [
                new() { Name = "indi_a", Label = "A", State = IndiDriverState.Startable },
                new() { Name = "indi_b", Label = "B", State = IndiDriverState.NotOnPath },
                new() { Name = "indi_c", Label = "C", State = IndiDriverState.NotInstalled }
            ];

            var missing = IndiSetup.Build(client, drivers, serverInstalled: false, root);
            Assert.That(missing.InstallCommand, Is.EqualTo(IndiSetup.InstallPackages));
            Assert.That(missing.InstallsPinsBuild, Is.True);
            Assert.That(missing.StartableDrivers, Is.EqualTo(1));
            Assert.That(missing.DriversNotOnPath, Is.EqualTo(new[] { "indi_b" }));

            Assert.That(IndiSetup.Build(client, drivers, serverInstalled: true, root).InstallCommand, Is.Null);
            Assert.That(IndiSetup.Build(client, drivers, serverInstalled: false, Path.Combine(root, "missing")).InstallCommand, Is.Null, "no apt");
        }

        private void Process(int pid, string name, string state, string startTime, string commandLine, string environment) {
            string dir = Directory.CreateDirectory(Path.Combine(root, pid.ToString())).FullName;
            string between = string.Join(' ', Enumerable.Repeat("0", 18));
            File.WriteAllText(Path.Combine(dir, "stat"), $"{pid} ({name}) {state} {between} {startTime} 0 0\n");
            File.WriteAllText(Path.Combine(dir, "cmdline"), commandLine);
            File.WriteAllText(Path.Combine(dir, "environ"), environment);
        }
    }
}
