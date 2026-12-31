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
using System.Linq;

namespace NINA.INDI.Catalogue {

    /// <summary>
    /// Checks driver names before they reach indiserver's FIFO, where a line is a command, or a process search.
    /// </summary>
    public static class IndiDriverName {
        private const int MaxLength = 128;

        /// <summary>
        /// For names read from driver files and folders: a plain file name of ASCII letters, digits, '_', '-', '+' and
        /// '.', starting with a letter or digit. No path, no arguments, no white space.
        /// </summary>
        public static bool IsValidCatalogueName(string name) {
            return !string.IsNullOrEmpty(name)
                && name.Length <= MaxLength
                && char.IsAsciiLetterOrDigit(name[0])
                && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '+' or '.');
        }

        /// <summary>
        /// For names from a profile, which may also hold a path, arguments or a driver of a chained server
        /// ("Telescope Simulator@host:7624"). Only control characters are refused: a line break would add a command.
        /// </summary>
        public static bool IsSafeForFifo(string name) {
            return name != null && !name.Any(char.IsControl);
        }
    }
}
