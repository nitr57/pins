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
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace NINA.INDI {

    /// <summary>A running process as /proc describes it.</summary>
    /// <param name="StartTime">Clock ticks since boot; together with the pid it names one process for good.</param>
    /// <param name="Marker">The value of <see cref="IndiServerProcesses.MarkerVariable"/>, or null.</param>
    internal sealed record IndiProcess(int Pid, string StartTime, IReadOnlyList<string> CommandLine, string Marker) {
        public string CommandLineText => string.Join(' ', CommandLine);

        public bool IsIndiServer => Path.GetFileName(CommandLine[0]) == "indiserver";
    }

    /// <summary>
    /// Finds the indiserver and driver processes pins started, also those a crashed pins left behind, and
    /// tells them from the ones of other programs, which are never touched. pins starts its server with an environment
    /// variable that the drivers inherit.
    /// </summary>
    internal static class IndiServerProcesses {
        public const string MarkerVariable = "PINS_INDI_SERVER";

        /// <summary>The marker of one start of the server; every start gets its own.</summary>
        public static string NewMarker(string fifoPath) => $"{fifoPath}|{Guid.NewGuid():N}";

        public static bool IsMarkerOf(string marker, string fifoPath) {
            return marker != null && marker.StartsWith(fifoPath + "|", StringComparison.Ordinal);
        }

        /// <summary>
        /// Whether pins started this server for this FIFO. Only the marker proves it: anybody can use the same command line, so
        /// also a server that a pins from before the marker left behind counts as another program's.
        /// </summary>
        public static bool IsOwnServer(IndiProcess process, string fifoPath) {
            return process.IsIndiServer && IsMarkerOf(process.Marker, fifoPath);
        }

        /// <summary>Whether this is an indiserver that takes its commands from the FIFO, whoever started it.</summary>
        public static bool ReadsFifo(IndiProcess process, string fifoPath) {
            return process.IsIndiServer
                && process.CommandLine.Zip(process.CommandLine.Skip(1)).Any(pair => pair.First == "-f" && pair.Second == fifoPath);
        }

        /// <summary>All processes this user may look at; empty off Linux.</summary>
        public static IReadOnlyList<IndiProcess> List(string procPath = "/proc") {
            var processes = new List<IndiProcess>();

            if (!Directory.Exists(procPath)) {
                return processes;
            }

            foreach (string dir in Directory.EnumerateDirectories(procPath)) {
                if (int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out int pid)
                    && Read(dir, pid) is { } process) {
                    processes.Add(process);
                }
            }

            return processes;
        }

        /// <summary>
        /// The processes that listen on a TCP port. Empty when they can't be told, since only the sockets of this user's own
        /// processes can be read.
        /// </summary>
        public static IReadOnlyList<IndiProcess> ListenersOn(int port, string procPath = "/proc") {
            var sockets = new[] { "tcp", "tcp6" }
                .SelectMany(table => ListeningSockets(Path.Combine(procPath, "net", table), port))
                .Select(inode => $"socket:[{inode}]")
                .ToHashSet(StringComparer.Ordinal);

            return sockets.Count == 0
                ? []
                : List(procPath).Where(process => HoldsOneOf(process, sockets, procPath)).OrderBy(process => process.Pid).ToList();
        }

        // Columns: number, local address:port (hex), remote address:port, state (0A: listening), queues, timer, retransmits,
        // uid, timeout, inode
        private static IEnumerable<string> ListeningSockets(string table, int port) {
            string[] lines;

            try {
                lines = File.ReadAllLines(table);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return [];
            }

            string portText = ":" + port.ToString("X4", CultureInfo.InvariantCulture);

            return lines
                .Skip(1)
                .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Where(columns => columns.Length > 9 && columns[3] == "0A" && columns[1].EndsWith(portText, StringComparison.Ordinal))
                .Select(columns => columns[9])
                .ToList();
        }

        private static bool HoldsOneOf(IndiProcess process, HashSet<string> sockets, string procPath) {
            string dir = Path.Combine(procPath, process.Pid.ToString(CultureInfo.InvariantCulture), "fd");

            try {
                foreach (string file in Directory.EnumerateFileSystemEntries(dir)) {
                    if (new FileInfo(file).LinkTarget is { } target && sockets.Contains(target)) {
                        return true;
                    }
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // ended meanwhile, or of another user
            }

            return false;
        }

        /// <summary>Whether it still runs: not ended, and its pid not taken by another process.</summary>
        public static bool IsRunning(IndiProcess process, string procPath = "/proc") {
            return ReadStartTime(Path.Combine(procPath, process.Pid.ToString(CultureInfo.InvariantCulture))) == process.StartTime;
        }

        public static void Kill(IndiProcess process) {
            if (!IsRunning(process)) {
                return;
            }

            try {
                using var target = Process.GetProcessById(process.Pid);
                target.Kill();
            } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
                // ended meanwhile
            } catch (Win32Exception ex) {
                Logger.Warning($"INDI: could not end process {process.Pid} ({process.CommandLineText}): {ex.Message}");
            }
        }

        private static IndiProcess Read(string dir, int pid) {
            string startTime = ReadStartTime(dir);

            if (startTime == null) {
                return null;
            }

            var commandLine = ReadStrings(Path.Combine(dir, "cmdline"));

            if (commandLine.Count == 0) {
                // a kernel thread
                return null;
            }

            string marker = ReadStrings(Path.Combine(dir, "environ"))
                .FirstOrDefault(text => text.StartsWith(MarkerVariable + "=", StringComparison.Ordinal))?[(MarkerVariable.Length + 1)..];

            return new IndiProcess(pid, startTime, commandLine, marker);
        }

        // null when the process is gone or only waits for its parent to collect it
        private static string ReadStartTime(string dir) {
            try {
                string stat = File.ReadAllText(Path.Combine(dir, "stat"));

                // The name in parentheses may hold spaces and parentheses; the state follows it, the start time is 19 further
                string[] fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);

                return fields.Length > 19 && fields[0] is not ("Z" or "X") ? fields[19] : null;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return null;
            }
        }

        private static List<string> ReadStrings(string file) {
            try {
                // Arguments may be empty, only the end mark is dropped
                string text = Encoding.UTF8.GetString(File.ReadAllBytes(file));

                return text.Length == 0 ? [] : [.. (text[^1] == '\0' ? text[..^1] : text).Split('\0')];
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return [];
            }
        }
    }
}
