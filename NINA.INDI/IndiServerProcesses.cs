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
    /// Finds the indiserver and driver processes pins started, also those an earlier pins left behind when it crashed, and
    /// tells them from the ones of other programs, which are never touched. pins starts its server with an environment
    /// variable that the drivers inherit.
    /// </summary>
    internal static class IndiServerProcesses {
        public const string MarkerVariable = "PINS_INDI_SERVER";

        // Where pins had its FIFO up to 1.2.0. INDI web managers use this path too, so there the whole command line decides.
        private const string FormerFifoPath = "/tmp/indiFIFO";

        /// <summary>The marker of one start of the server; every start gets its own.</summary>
        public static string NewMarker(string fifoPath) => $"{fifoPath}|{Guid.NewGuid():N}";

        public static bool IsMarkerOf(string marker, string fifoPath) {
            return marker != null && marker.StartsWith(fifoPath + "|", StringComparison.Ordinal);
        }

        /// <summary>Whether pins, this version or an earlier one, started this server for this FIFO and port.</summary>
        public static bool IsOwnServer(IndiProcess process, string fifoPath, int port) {
            if (!process.IsIndiServer) {
                return false;
            }

            var arguments = process.CommandLine.Skip(1).ToList();
            int fifo = arguments.IndexOf("-f");

            if (fifo >= 0 && fifo + 1 < arguments.Count && arguments[fifo + 1] == fifoPath) {
                return true;
            }

            string portText = port.ToString(CultureInfo.InvariantCulture);

            return arguments.SequenceEqual(["-v", "-p", portText, "-m", "1000", "-f", FormerFifoPath]);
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
