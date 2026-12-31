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
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace NINA.INDI.Catalogue {

    /// <summary>Where the catalogue looks. The defaults are those of the running system; tests use their own.</summary>
    internal sealed record IndiCatalogueSources {
        public string Path { get; init; } = Environment.GetEnvironmentVariable("PATH");

        public string IndiPrefix { get; init; } = Environment.GetEnvironmentVariable("INDIPREFIX");

        public IReadOnlyList<string> DefaultPrefixes { get; init; } = ["/usr", "/usr/local"];

        public string LearnedTypesFile { get; init; } = System.IO.Path.Combine(CoreUtil.APPLICATIONTEMPPATH, "indi-driver-types.json");

        public Func<IReadOnlyList<UsbSysfsDevice>> ReadUsbDevices { get; init; } = () => UsbSysfsReader.Read();
    }

    /// <summary>
    /// Finds the INDI drivers of this machine: the driver files of INDI and of driver packages (share/indi/*.xml of every
    /// prefix) and the indi_* programs on the PATH. The disk is only read on a pool thread; the result is kept until a
    /// searched folder or driver file changes, or <see cref="RescanAsync"/> is called. Without indiserver, without driver
    /// files and off Linux the catalogue is empty.
    /// </summary>
    public sealed class IndiDriverCatalogue {
        private static readonly Lazy<IndiDriverCatalogue> LazyInstance = new(() => new IndiDriverCatalogue(new IndiCatalogueSources()));

        // indi_* programs INDI installs that are no drivers. indi_lx200generic is one, and most LX200 drivers link to it.
        private static readonly HashSet<string> Tools = new(StringComparer.Ordinal) {
            "indi_eval", "indi_getdevice", "indi_getprop", "indi_hid_test", "indi_setprop"
        };

        private const int MaxModelsInLabel = 3;

        private readonly IndiCatalogueSources sources;
        private readonly IndiLearnedTypes learned;
        private readonly SemaphoreSlim scanLock = new(1, 1);
        private readonly object learnLock = new();
        private Task learning = Task.CompletedTask;
        private Scan lastScan;

        internal IndiDriverCatalogue(IndiCatalogueSources sources) {
            this.sources = sources;
            learned = new IndiLearnedTypes(sources.LearnedTypesFile);
        }

        public static IndiDriverCatalogue Instance => LazyInstance.Value;

        // What a scan of the disk found. Types and USB devices are added per request, since they change without the disk.
        private sealed record Scan(string Fingerprint, IReadOnlyList<ScannedDriver> Drivers);

        // ProgramFolders: the bin folders beside the driver files that name it
        private sealed record ScannedDriver(string Name, IndiDriverState State, IReadOnlyList<IndiDriverFileEntry> Devices, IReadOnlyList<string> ProgramFolders);

        /// <summary>
        /// Whether indiserver can start a driver by this name, for one the catalogue does not list, e.g. from a profile. It
        /// may hold a path and arguments; a driver of a chained server ("name@host") can't be checked and counts as startable.
        /// </summary>
        public static bool IsStartable(string driver) {
            return !string.IsNullOrWhiteSpace(driver)
                && IndiDriverName.IsSafeForFifo(driver)
                && INDIClient.IsDriverInstalled(driver, Environment.GetEnvironmentVariable("PATH"));
        }

        /// <summary>All drivers, sorted by label, those of a plugged in USB device first.</summary>
        public Task<IReadOnlyList<IndiDriverEntry>> GetDriversAsync(CancellationToken ct = default) {
            return GetDriversAsync(rescan: false, ct);
        }

        /// <summary>As <see cref="GetDriversAsync(CancellationToken)"/>, reading the disk again in any case.</summary>
        public Task<IReadOnlyList<IndiDriverEntry>> RescanAsync(CancellationToken ct = default) {
            return GetDriversAsync(rescan: true, ct);
        }

        private Task<IReadOnlyList<IndiDriverEntry>> GetDriversAsync(bool rescan, CancellationToken ct) {
            return Task.Run(async () => {
                Scan scan;
                await scanLock.WaitAsync(ct).ConfigureAwait(false);

                try {
                    var folders = SearchFolders();
                    string fingerprint = Fingerprint(folders);

                    if (rescan || lastScan?.Fingerprint != fingerprint || lastScan.Drivers.Any(driver => StateOf(driver.Name, driver.ProgramFolders) != driver.State)) {
                        lastScan = new Scan(fingerprint, ScanDisk(folders));
                        Logger.Info($"INDI: the driver catalogue has {lastScan.Drivers.Count} drivers, {lastScan.Drivers.Count(d => d.State == IndiDriverState.Startable)} of them can be started");
                    }

                    scan = lastScan;
                } finally {
                    scanLock.Release();
                }

                return Describe(scan);
            }, ct);
        }

        /// <summary>
        /// Remembers the interfaces a running driver reported. Returns at once, since the INDI receive thread calls it; the
        /// file is written on a pool thread, in the order of the reports.
        /// </summary>
        internal Task LearnAsync(string driver, DeviceInterface reported) {
            lock (learnLock) {
                learning = learning.ContinueWith(_ => {
                    try {
                        if (learned.Learn(driver, reported, ProgramStamp(driver))) {
                            Logger.Info($"INDI: driver '{driver}' serves {string.Join(", ", IndiDeviceTypes.FromInterface(learned.Get(driver)))} ({learned.Get(driver)})");
                        }
                    } catch (Exception ex) {
                        Logger.Error($"INDI: could not remember the types of driver '{driver}': {ex.Message}");
                    }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

                return learning;
            }
        }

        #region Scan

        private sealed record Folders(IReadOnlyList<string> Programs, IReadOnlyList<string> Prefixes);

        private Folders SearchFolders() {
            var programs = (sources.Path ?? "/bin:/usr/bin")
                .Split(':', StringSplitOptions.RemoveEmptyEntries)
                .Where(System.IO.Path.IsPathRooted)
                .Select(System.IO.Path.TrimEndingDirectorySeparator)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var prefixes = new[] { sources.IndiPrefix }
                .Concat(sources.DefaultPrefixes)
                .Concat(programs.Where(dir => System.IO.Path.GetFileName(dir) == "bin").Select(System.IO.Path.GetDirectoryName))
                .Where(prefix => !string.IsNullOrWhiteSpace(prefix) && System.IO.Path.IsPathRooted(prefix))
                .Select(System.IO.Path.TrimEndingDirectorySeparator)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            return new Folders(programs, prefixes);
        }

        private static IEnumerable<string> DriverFiles(string prefix) {
            string dir = System.IO.Path.Combine(prefix, "share", "indi");

            try {
                return Directory.Exists(dir)
                    ? Directory.GetFiles(dir, "*.xml")
                        // property skeletons, no driver lists
                        .Where(file => !file.EndsWith("_sk.xml", StringComparison.OrdinalIgnoreCase))
                        .Order(StringComparer.Ordinal)
                        .ToList()
                    : [];
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Logger.Warning($"INDI: could not list {dir}: {ex.Message}");
                return [];
            }
        }

        // Changes when a package adds, replaces or removes a driver or a driver file, and when a program no file names becomes
        // executable or stops being so, which leaves every time as it was; GetDriversAsync compares the state of the known ones
        // itself, whatever their name. Only compared for equality, so a wrong system clock does not matter.
        private static string Fingerprint(Folders folders) {
            var text = new StringBuilder();

            foreach (string dir in folders.Programs) {
                text.Append(dir).Append('|').Append(Directory.GetLastWriteTimeUtc(dir).Ticks).Append('\n');
            }

            foreach (string file in folders.Prefixes.SelectMany(DriverFiles)) {
                text.Append(file).Append('|').Append(File.GetLastWriteTimeUtc(file).Ticks).Append('\n');
            }

            foreach (string dir in folders.Programs.Concat(folders.Prefixes.Select(prefix => System.IO.Path.Combine(prefix, "bin"))).Distinct(StringComparer.Ordinal)) {
                text.Append(dir).Append(':').AppendJoin(' ', DriverPrograms([dir]).Order(StringComparer.Ordinal)).Append('\n');
            }

            return text.ToString();
        }

        private IReadOnlyList<ScannedDriver> ScanDisk(Folders folders) {
            var devices = new Dictionary<string, List<IndiDriverFileEntry>>(StringComparer.Ordinal);
            var programFolders = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            foreach (string prefix in folders.Prefixes) {
                foreach (string file in DriverFiles(prefix)) {
                    IReadOnlyList<IndiDriverFileEntry> entries;

                    try {
                        entries = IndiDriverFileReader.Read(file);
                    } catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException or UnauthorizedAccessException) {
                        Logger.Warning($"INDI: skipping the driver file {file}: {ex.Message}");
                        continue;
                    }

                    foreach (var entry in entries) {
                        if (!IndiDriverName.IsValidCatalogueName(entry.Program)) {
                            Logger.Warning($"INDI: skipping a driver with an invalid program name in {file}");
                            continue;
                        }

                        if (!devices.TryGetValue(entry.Program, out var list)) {
                            devices[entry.Program] = list = [];
                            programFolders[entry.Program] = [];
                        }

                        list.Add(entry);

                        string folder = System.IO.Path.Combine(prefix, "bin");

                        if (!programFolders[entry.Program].Contains(folder)) {
                            programFolders[entry.Program].Add(folder);
                        }
                    }
                }
            }

            foreach (string program in DriverPrograms(folders.Programs)) {
                devices.TryAdd(program, []);
            }

            return devices
                .Select(pair => {
                    IReadOnlyList<string> beside = programFolders.TryGetValue(pair.Key, out var found) ? found : [];

                    return new ScannedDriver(pair.Key, StateOf(pair.Key, beside), pair.Value, beside);
                })
                .ToList();
        }

        private IndiDriverState StateOf(string program, IReadOnlyList<string> programFolders) {
            return INDIClient.IsDriverInstalled(program, sources.Path) ? IndiDriverState.Startable
                : programFolders.Any(folder => INDIClient.IsDriverInstalled(program, folder)) ? IndiDriverState.NotOnPath
                : IndiDriverState.NotInstalled;
        }

        private static IEnumerable<string> DriverPrograms(IReadOnlyList<string> dirs) {
            foreach (string dir in dirs) {
                string[] files;

                try {
                    files = Directory.Exists(dir) ? Directory.GetFiles(dir, "indi_*") : [];
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    Logger.Warning($"INDI: could not list {dir}: {ex.Message}");
                    continue;
                }

                foreach (string name in files.Select(System.IO.Path.GetFileName)) {
                    // a '.' marks scripts and leftovers (indi_x.sh, indi_x.dpkg-new)
                    if (!Tools.Contains(name) && !name.Contains('.') && IndiDriverName.IsValidCatalogueName(name)
                        && INDIClient.IsDriverInstalled(name, dir)) {
                        yield return name;
                    }
                }
            }
        }

        private long ProgramStamp(string driver) {
            foreach (string dir in SearchFolders().Programs) {
                string file = System.IO.Path.Combine(dir, driver);

                if (File.Exists(file)) {
                    // Many drivers are links to one program, which is what an update replaces
                    string target = File.ResolveLinkTarget(file, returnFinalTarget: true)?.FullName ?? file;

                    return File.GetLastWriteTimeUtc(target).Ticks;
                }
            }

            return 0;
        }

        #endregion

        private IReadOnlyList<IndiDriverEntry> Describe(Scan scan) {
            var detected = DetectedDrivers();

            return scan.Drivers
                .Select(driver => Describe(driver, detected))
                .OrderByDescending(entry => entry.Detected)
                .ThenBy(entry => entry.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.Name, StringComparer.Ordinal)
                .ToList();
        }

        private IndiDriverEntry Describe(ScannedDriver driver, HashSet<string> detected) {
            var groups = Texts(driver.Devices.Select(device => device.Group));
            var models = Texts(driver.Devices.Select(device => device.Label));

            var confirmed = groups
                .Select(IndiDeviceTypes.FromGroup)
                .Where(type => type != null)
                .Concat(IndiDeviceTypes.FromInterface(learned.Get(driver.Name)))
                .ToHashSet(StringComparer.Ordinal);

            var types = confirmed
                .Concat(IndiDriverHints.TypesOf(driver.Name))
                .ToHashSet(StringComparer.Ordinal);

            return new IndiDriverEntry {
                Name = driver.Name,
                Label = LabelOf(driver.Name, models),
                State = driver.State,
                Models = models,
                Manufacturers = Texts(driver.Devices.Select(device => device.Manufacturer)),
                Groups = groups,
                Types = types.Order(StringComparer.Ordinal).ToList(),
                ConfirmedTypes = confirmed.Order(StringComparer.Ordinal).ToList(),
                Detected = driver.State == IndiDriverState.Startable && detected.Contains(driver.Name)
            };
        }

        private static string LabelOf(string name, IReadOnlyList<string> models) {
            if (models.Count == 0) {
                return name;
            }

            string label = string.Join(" / ", models.Take(MaxModelsInLabel));

            return models.Count > MaxModelsInLabel ? label + " / …" : label;
        }

        private HashSet<string> DetectedDrivers() {
            try {
                return (sources.ReadUsbDevices() ?? [])
                    .SelectMany(device => IndiDriverHints.DriversForUsbVendor(device.VendorId))
                    .ToHashSet(StringComparer.Ordinal);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Logger.Debug($"INDI: could not read the USB devices: {ex.Message}");
                return [];
            }
        }

        private static List<string> Texts(IEnumerable<string> texts) {
            return texts.Where(text => !string.IsNullOrWhiteSpace(text)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
