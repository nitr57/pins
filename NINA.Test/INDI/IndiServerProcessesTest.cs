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

        [TestCase("indiserver|-v|-p|7624|-m|1000|-f|" + Fifo, Fifo + "|1a", true, true, TestName = "Own server")]
        [TestCase("indiserver|-v|-p|7624|-m|1000|-f|" + Fifo, null, false, true, TestName = "Own command line, but no marker")]
        [TestCase("indiserver|-v|-p|7624|-m|1000|-f|/tmp/indiFIFO", null, false, false, TestName = "Command line of pins 1.2.0")]
        [TestCase("indiserver|-v|-p|7624|-f|/other/indiFIFO", "/other/indiFIFO|1a", false, false, TestName = "Server of another pins")]
        [TestCase("indiserver|-v|indi_asi_ccd", null, false, false, TestName = "Started by hand")]
        [TestCase("indiserver|-f", null, false, false, TestName = "No FIFO path")]
        [TestCase("tail|-f|" + Fifo, Fifo + "|1a", false, false, TestName = "No indiserver")]
        public void OwnServer_IsToldFromOthers(string commandLine, string? marker, bool own, bool readsFifo) {
            var process = new IndiProcess(1, "1", commandLine.Split('|'), marker);

            Assert.That(IndiServerProcesses.IsOwnServer(process, Fifo), Is.EqualTo(own));
            Assert.That(IndiServerProcesses.ReadsFifo(process, Fifo), Is.EqualTo(readsFifo));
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

        // Port 7624 held by another service, an unrelated indiserver on 7625: only the holder of the port may be named.
        [Test]
        public void ListenersOn_FindsTheProcessOfThePort_NotAnyIndiserver() {
            if (OperatingSystem.IsWindows()) {
                Assert.Ignore("symbolic links to sockets are a Linux thing");
            }

            Process(10, "nginx", "S", "100", "/usr/sbin/nginx\0", "");
            Process(11, "indiserver", "S", "100", "indiserver\0-p\07625\0", "");
            Process(12, "indiserver", "S", "100", "indiserver\0-p\07626\0", "");
            Socket(10, 5001);
            Socket(11, 5002);
            Directory.CreateDirectory(Path.Combine(root, "net"));
            File.WriteAllLines(Path.Combine(root, "net", "tcp"), [
                "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode",
                Row("0100007F:1DC8", "0A", 5001),
                Row("0100007F:1DC9", "01", 5001),
                Row("0100007F:1DCA", "0A", 5003)
            ]);
            File.WriteAllLines(Path.Combine(root, "net", "tcp6"), ["header", Row("00000000000000000000000000000000:1DC9", "0A", 5002)]);

            Assert.That(IndiServerProcesses.ListenersOn(7624, root).Select(process => process.Pid), Is.EqualTo(new[] { 10 }));
            Assert.That(IndiServerProcesses.ListenersOn(7625, root).Select(process => process.Pid), Is.EqualTo(new[] { 11 }));
            Assert.That(IndiServerProcesses.ListenersOn(7626, root), Is.Empty, "its owner can't be read, so nobody is named");
            Assert.That(IndiServerProcesses.ListenersOn(7627, root), Is.Empty);
        }

        [Test]
        public void ListenersOn_FindsThisProcess() {
            if (!OperatingSystem.IsLinux()) {
                Assert.Ignore("reads /proc");
            }

            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();

            try {
                int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

                Assert.That(IndiServerProcesses.ListenersOn(port).Select(process => process.Pid), Is.EqualTo(new[] { Environment.ProcessId }));
            } finally {
                listener.Stop();
            }
        }

        private static string Row(string local, string state, int inode) {
            return $"   0: {local} 00000000:0000 {state} 00000000:00000000 00:00000000 00000000  1000        0 {inode} 1 0 100 0 0 10 0";
        }

        private void Socket(int pid, int inode) {
            string dir = Directory.CreateDirectory(Path.Combine(root, pid.ToString(), "fd")).FullName;
            File.CreateSymbolicLink(Path.Combine(dir, "3"), $"socket:[{inode}]");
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
