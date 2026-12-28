#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System.Collections.Generic;

namespace NINA.INDI.Catalogue {

    /// <summary>Whether indiserver can start a driver of the catalogue.</summary>
    public enum IndiDriverState {

        /// <summary>The program is on the PATH, where indiserver looks for it.</summary>
        Startable,

        /// <summary>The program exists beside its driver file, but not on the PATH, so indiserver can't start it.</summary>
        NotOnPath,

        /// <summary>A driver file names it, but the program is not there.</summary>
        NotInstalled
    }

    /// <summary>One driver program with everything known about it.</summary>
    public sealed record IndiDriverEntry {

        /// <summary>The program name, which is also what a profile stores and indiserver starts.</summary>
        public required string Name { get; init; }

        /// <summary>For the user: the model names, shortened when there are many; the program name without any.</summary>
        public required string Label { get; init; }

        public required IndiDriverState State { get; init; }

        /// <summary>All models the driver files list for this program.</summary>
        public IReadOnlyList<string> Models { get; init; } = [];

        public IReadOnlyList<string> Manufacturers { get; init; } = [];

        /// <summary>The device groups of the driver files, as INDI names them.</summary>
        public IReadOnlyList<string> Groups { get; init; } = [];

        /// <summary>
        /// <see cref="IndiDeviceTypes"/> from the groups, the learned interfaces and the hints. Empty when nothing is known
        /// yet: such a driver is to be offered under "other", never left out.
        /// </summary>
        public IReadOnlyList<string> Types { get; init; } = [];

        /// <summary>
        /// The types INDI itself gave: from a group or from the driver's own report. Empty when <see cref="Types"/> rests on
        /// a hint alone or is empty.
        /// </summary>
        public IReadOnlyList<string> ConfirmedTypes { get; init; } = [];

        /// <summary>A USB device is plugged in that this driver probably serves.</summary>
        public bool Detected { get; init; }
    }
}
