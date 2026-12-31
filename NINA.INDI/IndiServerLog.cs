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
using System.Linq;

namespace NINA.INDI {

    /// <summary>The last lines indiserver and its drivers wrote, with a bound on their number and length.</summary>
    internal sealed class IndiServerLog {
        internal const int MaxLines = 200;
        internal const int MaxLineLength = 500;
        private readonly Queue<string> lines = new();

        public void Add(string line) {
            if (string.IsNullOrEmpty(line)) {
                return;
            }

            lock (lines) {
                if (lines.Count >= MaxLines) {
                    lines.Dequeue();
                }

                lines.Enqueue(line.Length > MaxLineLength ? line[..MaxLineLength] + "…" : line);
            }
        }

        /// <summary>Up to <paramref name="limit"/> of the newest lines, oldest first.</summary>
        public IReadOnlyList<string> Last(int limit) {
            lock (lines) {
                return lines.TakeLast(limit).ToList();
            }
        }
    }
}
