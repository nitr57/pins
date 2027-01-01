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
using System;
using System.Linq;

namespace NINA.Equipment.SDK {

    internal static class WandererConnection {

        // A scan retains the ID of a registered port even when another process holds it.
        // Only a new port or a previously unknown ID warrants another blocking Open.
        internal static (bool Available, TError Error) OpenOrFind<TError>(
            int id,
            Func<int, TError> open,
            Func<(TError Error, int[] Ids)> scan,
            Func<int, string> getPort,
            TError success,
            TError invalidId,
            TError communicationError) where TError : struct, Enum {
            var openError = invalidId;
            string failedPort = null;
            if (getPort != null) {
                openError = open(id);
                if (openError.Equals(communicationError)) {
                    failedPort = getPort(id);
                } else if (!openError.Equals(invalidId)) {
                    return (true, openError);
                }

                Logger.Info($"Wanderer device {id} could not be opened ({openError}), scanning for it");
            }

            var (scanError, ids) = scan();
            if (!scanError.Equals(success)) {
                Logger.Error($"Wanderer scan failed: {scanError}");
                return (false, scanError);
            }

            if (!ids.Contains(id)) {
                Logger.Error($"Wanderer device {id} not found after scan ({openError})");
                return (false, openError);
            }

            if (openError.Equals(communicationError)) {
                var currentPort = getPort(id);
                if (string.IsNullOrEmpty(failedPort) || string.IsNullOrEmpty(currentPort) || failedPort == currentPort) {
                    return (true, openError);
                }
            }

            return (true, open(id));
        }
    }
}
