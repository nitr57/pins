#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.INDI.Catalogue {

    /// <summary>What a user needs to know to get INDI equipment going, as plain data for an API.</summary>
    public sealed record IndiSetupReport {
        public required bool ServerInstalled { get; init; }

        public required IndiServerState ServerState { get; init; }

        /// <summary>The other program's server (PID and command line) while it blocks the port, else null.</summary>
        public string ForeignServer { get; init; }

        /// <summary>The command that installs indiserver, null when it is installed or the system has no apt.</summary>
        public string InstallCommand { get; init; }

        /// <summary>
        /// True on a system set up from the PINS packages. The command then gets PINS' own INDI build; elsewhere the
        /// distribution's, which is older and lacks drivers.
        /// </summary>
        public bool InstallsPinsBuild { get; init; }

        public int StartableDrivers { get; init; }

        /// <summary>Installed, but not on the PATH, so indiserver can't start them.</summary>
        public IReadOnlyList<string> DriversNotOnPath { get; init; } = [];

        /// <summary>Running drivers that have not reported a device.</summary>
        public IReadOnlyList<string> DriversWithoutDevice { get; init; } = [];

        /// <summary>The newest lines indiserver and its drivers wrote, oldest first.</summary>
        public IReadOnlyList<string> ServerLog { get; init; } = [];
    }

    /// <summary>Checks the INDI installation of this machine.</summary>
    public static class IndiSetup {
        internal const string InstallPackages = "sudo apt-get install indi-bin libindi1 libindi-data";
        private const string DpkgInfoPath = "/var/lib/dpkg/info";

        public static async Task<IndiSetupReport> CheckAsync(CancellationToken ct = default) {
            var drivers = await IndiDriverCatalogue.Instance.GetDriversAsync(ct).ConfigureAwait(false);
            var client = INDIClient.Instance;

            // Reads /proc and the disk
            return await Task.Run(() => Build(
                client,
                drivers,
                INDIClient.IsDriverInstalled("indiserver", Environment.GetEnvironmentVariable("PATH")),
                DpkgInfoPath), ct).ConfigureAwait(false);
        }

        internal static IndiSetupReport Build(INDIClient client, IReadOnlyList<IndiDriverEntry> drivers, bool serverInstalled, string dpkgInfoPath) {
            return new IndiSetupReport {
                ServerInstalled = serverInstalled,
                ServerState = client.ServerState,
                ForeignServer = client.GetForeignServer(),
                InstallCommand = !serverInstalled && Directory.Exists(dpkgInfoPath) ? InstallPackages : null,
                InstallsPinsBuild = File.Exists(Path.Combine(dpkgInfoPath, "pins.list")),
                StartableDrivers = drivers.Count(driver => driver.State == IndiDriverState.Startable),
                DriversNotOnPath = drivers.Where(driver => driver.State == IndiDriverState.NotOnPath).Select(driver => driver.Name).ToList(),
                DriversWithoutDevice = client.GetDriversWithoutDevice(),
                ServerLog = client.GetServerLog()
            };
        }
    }
}
