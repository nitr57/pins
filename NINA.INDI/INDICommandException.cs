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

namespace NINA.INDI {

    /// <summary>
    /// A stop or move command did not reach the INDI driver, or the driver did not confirm a stop: the mount or dome may
    /// still be moving. Never answered by sending the command again; that is up to the user.
    /// </summary>
    public class INDICommandException : InvalidOperationException {

        public INDICommandException(string message) : base(message) {
        }
    }

    /// <summary>The guide vector may have reached the server. No second write is safe.</summary>
    public sealed class INDIPulseWriteException : System.IO.IOException {
        public INDIPulseWriteException(Exception cause, TimeSpan elapsed)
            : base($"INDI guide write failed after transmission started: {cause.Message}", cause) {
            Elapsed = elapsed;
        }

        public TimeSpan Elapsed { get; }
    }
}
