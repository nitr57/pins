#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

namespace NINA.INDI {

    /// <summary>The state of the indiserver pins manages.</summary>
    public enum IndiServerState {

        /// <summary>Being started, or recovered after a loss.</summary>
        Starting,

        Running,

        /// <summary>There is no indiserver on the PATH.</summary>
        NotInstalled,

        /// <summary>Another program's server answers on the port. pins neither uses nor ends it.</summary>
        PortInUse,

        /// <summary>It did not start, or was lost and could not be recovered.</summary>
        Failed
    }
}
