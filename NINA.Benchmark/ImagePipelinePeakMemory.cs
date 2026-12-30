#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Image.Pipeline;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace NINA.Benchmark {

    /// <summary>
    /// Measures peak memory of complete light frames, which BenchmarkDotNet does not report: one fresh process per configuration.
    /// </summary>
    internal static class ImagePipelinePeakMemory {
        public const string RunAllArgument = "--image-pipeline-peak-memory";
        public const string RunOneArgument = "--image-pipeline-light-frames";

        public const string Usage = """
            Usage:
              NINA.Benchmark --image-pipeline-peak-memory [light frames, at least 1]
              NINA.Benchmark --image-pipeline-light-frames <frame> <True|False> [light frames, at least 1]
            """;

        private const string ResultPrefix = "RESULT ";
        private const double MiB = 1024 * 1024;

        /// <summary>
        /// Runs every frame with both settings, each in its own child process of this executable, and prints a Markdown table.
        /// </summary>
        public static void RunAll(int lightFrames) {
            var rows = new List<Dictionary<string, string>>();

            foreach (var frameName in BenchmarkFrames.All()) {
                foreach (var optimized in new[] { false, true }) {
                    Console.Error.WriteLine($"Running {frameName}, Optimized={optimized} ...");
                    rows.Add(RunChild(frameName, optimized, lightFrames));
                }
            }

            Console.WriteLine();
            Console.WriteLine("| Frame | Optimized | Light frames, ms | Peak working set, MiB | Before run, MiB | Allocated, MiB | GC gen0/1/2 | Stars | HFR | Input unchanged |");
            Console.WriteLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |");

            foreach (var row in rows) {
                Console.WriteLine(
                    $"| {row["frame"]} | {row["optimized"]} | {row["elapsed_ms"]} | {row["peak_ws_mib"]} | {row["before_mib"]} " +
                    $"| {row["allocated_mib"]} | {row["gc"]} | {row["stars"]} | {row["hfr"]} | {row["input_unchanged"]} |");
            }
        }

        /// <summary>
        /// Processes the given number of light frames in this process and prints one RESULT line.
        /// </summary>
        /// <remarks>
        /// The peak working set is reset after the input frame is built, so it covers the light frames plus the
        /// resident input, as a camera buffer would be. The first light frame includes JIT compilation.
        /// </remarks>
        public static void RunLightFrames(string frameName, bool optimized, int lightFrames) {
            var workload = ImagePipelineWorkload.Shared;
            var frame = BenchmarkFrames.Get(frameName, workload.ImageDataFactory);
            var checksum = frame.Checksum();

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            var before = WorkingSet();
            var peakReset = ResetPeakWorkingSet();
            var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var collectionsBefore = CollectionCounts();
            var elapsed = new List<double>();
            LightFrameResult? lightFrame = null;

            using (ImagePipeline.Use(optimized)) {
                for (var i = 0; i < lightFrames; i++) {
                    var stopwatch = Stopwatch.StartNew();
                    lightFrame = workload.ProcessLightFrame(frame).GetAwaiter().GetResult();
                    elapsed.Add(stopwatch.Elapsed.TotalMilliseconds);

                    File.Delete(lightFrame.Path);
                }
            }

            var peak = PeakWorkingSet();
            var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
            var collections = CollectionCounts().Zip(collectionsBefore, (after, start) => after - start);
            var stars = lightFrame!.Analysis.DetectedStars;

            if (frame.SeededStars > 0 && stars <= 0) {
                throw new InvalidOperationException($"{frameName}: star detection found no stars.");
            }

            var fields = new Dictionary<string, string> {
                ["frame"] = frameName,
                ["optimized"] = optimized.ToString(),
                ["elapsed_ms"] = string.Join(";", elapsed.Select(value => value.ToString("F0", CultureInfo.InvariantCulture))),
                ["peak_ws_mib"] = (peak / MiB).ToString("F0", CultureInfo.InvariantCulture) + (peakReset ? "" : "*"),
                ["before_mib"] = (before / MiB).ToString("F0", CultureInfo.InvariantCulture),
                ["allocated_mib"] = (allocated / MiB).ToString("F0", CultureInfo.InvariantCulture),
                ["gc"] = string.Join("/", collections),
                ["stars"] = stars.ToString(CultureInfo.InvariantCulture),
                ["hfr"] = lightFrame.Analysis.HFR.ToString("F3", CultureInfo.InvariantCulture),
                ["input_unchanged"] = (frame.Checksum() == checksum).ToString(),
                ["checksum"] = checksum.ToString("x16", CultureInfo.InvariantCulture)
            };

            // Tab-separated: a frame name from PINS_BENCH_FITS_DIR can contain spaces
            Console.WriteLine(ResultPrefix + string.Join('\t', fields.Select(field => $"{field.Key}={field.Value}")));
        }

        private static Dictionary<string, string> RunChild(string frameName, bool optimized, int lightFrames) {
            // The child runs this same assembly, so its module initializers and staged native libraries apply as well.
            var processPath = Environment.ProcessPath!;
            var start = new ProcessStartInfo(processPath) {
                RedirectStandardOutput = true,
                UseShellExecute = false
            };

            if (Path.GetFileNameWithoutExtension(processPath) == "dotnet") {
                start.ArgumentList.Add(typeof(ImagePipelinePeakMemory).Assembly.Location);
            }

            start.ArgumentList.Add(RunOneArgument);
            start.ArgumentList.Add(frameName);
            start.ArgumentList.Add(optimized.ToString());
            start.ArgumentList.Add(lightFrames.ToString(CultureInfo.InvariantCulture));

            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            var line = output.Split('\n').LastOrDefault(text => text.StartsWith(ResultPrefix, StringComparison.Ordinal));

            if (process.ExitCode != 0 || line == null) {
                throw new InvalidOperationException($"{frameName}, Optimized={optimized} failed with exit code {process.ExitCode}:\n{output}");
            }

            return line[ResultPrefix.Length..]
                .Trim()
                .Split('\t')
                .Select(field => field.Split('=', 2))
                .ToDictionary(pair => pair[0], pair => pair[1]);
        }

        private static long WorkingSet() {
            using var process = Process.GetCurrentProcess();

            return process.WorkingSet64;
        }

        private static long PeakWorkingSet() {
            using var process = Process.GetCurrentProcess();

            return process.PeakWorkingSet64;
        }

        // Linux resets VmHWM, which PeakWorkingSet64 reads, when "5" is written to clear_refs. Elsewhere the peak includes the setup.
        private static bool ResetPeakWorkingSet() {
            try {
                File.WriteAllText("/proc/self/clear_refs", "5");

                return true;
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                return false;
            }
        }

        private static int[] CollectionCounts() {
            return [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        }
    }
}
