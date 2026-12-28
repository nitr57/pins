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
using NINA.INDI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace NINA.INDI.Catalogue {

    /// <summary>
    /// The interfaces the drivers reported in DRIVER_INTERFACE, kept in a file so that a driver is offered for all its
    /// device types before it runs again. Some interfaces are only reported once the device is connected (OnStep's
    /// rotator), so the reports for one build of a program add up. After the program changed, the old types stay until
    /// the new build reports, which then replaces them.
    /// </summary>
    internal sealed class IndiLearnedTypes {
        private const int MaxDrivers = 2000;
        private readonly string file;
        private readonly object sync = new();
        private Dictionary<string, Entry> entries;

        /// <param name="file">The JSON file, or null to keep the types in memory only.</param>
        public IndiLearnedTypes(string file) {
            this.file = file;
        }

        internal sealed class Entry {
            public int Interface { get; set; }

            /// <summary>Last write time of the program (UTC ticks) that reported it. Only compared for equality.</summary>
            public long ProgramStamp { get; set; }
        }

        public DeviceInterface Get(string driver) {
            lock (sync) {
                return Load().TryGetValue(driver, out var entry) ? (DeviceInterface)entry.Interface : 0;
            }
        }

        /// <returns>True when this changed what is known about the driver.</returns>
        public bool Learn(string driver, DeviceInterface reported, long programStamp) {
            if (reported == 0 || !IndiDriverName.IsValidCatalogueName(driver)) {
                return false;
            }

            lock (sync) {
                var all = Load();
                bool known = all.TryGetValue(driver, out var entry);

                if (!known && all.Count >= MaxDrivers) {
                    return false;
                }

                int merged = known && entry.ProgramStamp == programStamp
                    ? entry.Interface | (int)reported
                    : (int)reported;

                if (known && entry.Interface == merged && entry.ProgramStamp == programStamp) {
                    return false;
                }

                all[driver] = new Entry { Interface = merged, ProgramStamp = programStamp };
                Save(all);
                return true;
            }
        }

        private Dictionary<string, Entry> Load() {
            if (entries != null) {
                return entries;
            }

            entries = new Dictionary<string, Entry>(StringComparer.Ordinal);

            try {
                if (file != null && File.Exists(file)) {
                    var stored = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file)) ?? [];

                    foreach (var (driver, entry) in stored.Where(pair => pair.Value != null && IndiDriverName.IsValidCatalogueName(pair.Key))) {
                        entries[driver] = entry;
                    }
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
                // They are learned again
                Logger.Warning($"INDI: could not read the learned driver types from {file}: {ex.Message}");
            }

            return entries;
        }

        private void Save(Dictionary<string, Entry> all) {
            if (file == null) {
                return;
            }

            try {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string temp = file + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(all));
                File.Move(temp, file, overwrite: true);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Logger.Warning($"INDI: could not save the learned driver types to {file}: {ex.Message}");
            }
        }
    }
}
