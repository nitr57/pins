#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Enum;
using NINA.Core.Utility;
using NINA.Image.Pipeline;
using NINA.Performance;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace NINA.Benchmark {

    /// <summary>
    /// <c>--compare-autofocus</c>: runs the built-in autofocus on every focus series of a directory with the upstream image
    /// code and with the pins pipeline, and prints the measurements and the focus positions.
    /// </summary>
    /// <remarks>
    /// Under <c>PINS_LEGACY_IMAGE_PIPELINE=1</c> a third column runs without <c>ImagePipeline.Use</c>, on the process
    /// default: the rollback path of the field. The exit code is 1 when any run differs from the upstream run in any value,
    /// or when Star HFR finds no focus position. Contrast detection may stop without one: on a sparse star field Sobel and
    /// Laplace can leave the series.
    /// </remarks>
    internal static partial class AutoFocusComparison {
        public const string Argument = "--compare-autofocus";

        // The runs of a row, and whether each one must run on the pins code
        private static readonly string[] ColumnNames = ["upstream", "pins", "rollback"];
        private static readonly bool[] ColumnRunsPins = [false, true, false];

        public static int Run(string[] args) {
            if (args.Length != 1 || !Directory.Exists(args[0])) {
                Console.Error.WriteLine($"Usage: NINA.Benchmark {Argument} <directory with focus series from --generate-starfields --variants focus>");

                return 2;
            }

            // Before the logger starts and before AutoFocusVM's static constructor: both write below this directory
            CoreUtil.APPLICATIONTEMPPATH = Path.GetFullPath(Environment.GetEnvironmentVariable(ImagePipelineWorkload.ScratchDirectoryVariable)
                ?? Path.Combine("TestResults", "autofocus"));

            // As at application startup
            PerformanceModule.Register();
            Logger.SetLogLevel(LogLevelEnum.WARNING);

            List<FocusSeries> series;

            try {
                series = FindSeries(args[0]);
            } catch (Exception e) when (e is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or System.Text.Json.JsonException
                or KeyNotFoundException
                or InvalidOperationException
                or FormatException) {

                // A missing or malformed sidecar, or a sidecar field of the wrong type
                Console.Error.WriteLine($"Cannot read the focus series: {e.Message}");

                return 2;
            }

            if (series.Count == 0) {
                Console.Error.WriteLine($"No focus series in {args[0]}.");

                return 2;
            }

            var rollback = !ImagePipeline.Optimized;
            Console.WriteLine(rollback
                ? "Default image pipeline of this process: upstream (PINS_LEGACY_IMAGE_PIPELINE=1). The rollback column runs on it."
                : "Default image pipeline of this process: pins.");
            Console.WriteLine($"Log and autofocus reports: {CoreUtil.APPLICATIONTEMPPATH}");

            var differences = 0;
            var failures = 0;

            foreach (var focusSeries in series) {
                var (seriesDifferences, seriesFailures) = CompareAsync(focusSeries, rollback).GetAwaiter().GetResult();
                differences += seriesDifferences;
                failures += seriesFailures;
            }

            Console.WriteLine();
            Console.WriteLine(differences == 0 ? "All runs are identical." : $"DIFFERENCES: {differences} runs differ from upstream.");

            if (failures > 0) {
                Console.WriteLine($"FAILURES: Star HFR found no focus position in {failures} runs.");
            }

            return differences == 0 && failures == 0 ? 0 : 1;
        }

        // The series of a directory, one per sensor and type: <MP>mp_<sensor>_<type>_focus<position>.fits
        private static List<FocusSeries> FindSeries(string directory) {
            return Directory.EnumerateFiles(directory, "*.fits")
                .Select(path => FocusFrameName().Match(Path.GetFileName(path)))
                .Where(match => match.Success)
                .GroupBy(match => match.Groups["series"].Value, match => match.Value)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => FocusSeries.Read(group.Key, group, name => File.OpenRead(Path.Combine(directory, name))))
                .ToList();
        }

        [GeneratedRegex(@"^(?<series>.+)_focus\d{5}\.fits$")]
        private static partial Regex FocusFrameName();

        private static async Task<(int Differences, int Failures)> CompareAsync(FocusSeries series, bool rollback) {
            var watch = Stopwatch.StartNew();
            var rows = new List<(AutoFocusCase Case, AutoFocusResult[] Columns)>();

            foreach (var autoFocusCase in AutoFocusCase.All) {
                var columns = new List<AutoFocusResult> {
                    await RunAsync(series, autoFocusCase, optimized: false),
                    await RunAsync(series, autoFocusCase, optimized: true)
                };

                if (rollback) {
                    columns.Add(await RunAsync(series, autoFocusCase, optimized: null));
                }

                rows.Add((autoFocusCase, columns.ToArray()));
            }

            var columnNames = string.Join(" / ", ColumnNames.Take(rollback ? 3 : 2));

            Console.WriteLine();
            Console.WriteLine(
                FormattableString.Invariant($"## {series.Name}: {series.Width}x{series.Height}, {series.Frames.Count} frames, ")
                    + FormattableString.Invariant($"step {series.StepSize}, best focus at {series.BestFocusPosition}"));
            Console.WriteLine();
            Console.WriteLine($"Measurements per frame ({columnNames}). Stars and HFR from Star HFR, contrast from contrast detection:");
            Console.WriteLine();
            PrintMeasurements(series, rows);
            Console.WriteLine();
            Console.WriteLine($"Focus position ({columnNames}). Identical: every value is equal, and each run took its own code:");
            Console.WriteLine();

            var (differences, failures) = PrintPositions(series, rows);

            Console.WriteLine();
            Console.WriteLine(FormattableString.Invariant(
                $"{series.Name}: {differences} runs differ, {failures} Star HFR runs without focus position, {watch.Elapsed.TotalSeconds:F0} s."));

            return (differences, failures);
        }

        private static async Task<AutoFocusResult> RunAsync(FocusSeries series, AutoFocusCase autoFocusCase, bool? optimized) {
            if (optimized is not bool pipeline) {
                return await AutoFocusReplay.RunAsync(series, autoFocusCase);
            }

            using (ImagePipeline.Use(pipeline)) {
                return await AutoFocusReplay.RunAsync(series, autoFocusCase);
            }
        }

        private static void PrintMeasurements(FocusSeries series, List<(AutoFocusCase Case, AutoFocusResult[] Columns)> rows) {
            // Every Star HFR run measures the same frames; the first one stands for all
            var starHfr = rows.First(row => row.Case.Method == AFMethodEnum.STARHFR).Columns;
            var contrast = rows.Where(row => row.Case.Method == AFMethodEnum.CONTRASTDETECTION).ToList();

            Console.WriteLine($"| Position | Stars | HFR | {string.Join(" | ", contrast.Select(row => row.Case.ContrastMethod))} |");
            Console.WriteLine($"| ---: | ---: | ---: |{string.Concat(contrast.Select(_ => " ---: |"))}");

            foreach (var frame in series.Frames) {
                var exposures = starHfr.Select(result => result.Exposures.FirstOrDefault(e => e.RequestedPosition == frame.Position)).ToArray();
                var stars = Cell(exposures.Select(e => e?.Stars.ToString(CultureInfo.InvariantCulture)));
                var hfr = Cell(exposures.Select(e => e?.Hfr.ToString("F4", CultureInfo.InvariantCulture)));
                var contrasts = contrast.Select(row => Cell(row.Columns.Select(result => result.Points
                    .Where(p => p.X == frame.Position)
                    .Select(p => p.Y.ToString("F4", CultureInfo.InvariantCulture))
                    .FirstOrDefault())));

                Console.WriteLine($"| {frame.Position} | {stars} | {hfr} | {string.Join(" | ", contrasts)} |");
            }
        }

        private static (int Differences, int Failures) PrintPositions(
            FocusSeries series,
            List<(AutoFocusCase Case, AutoFocusResult[] Columns)> rows) {

            var differences = 0;
            var failures = 0;
            var notes = new List<string>();

            Console.WriteLine("| Method | Focus position | Distance to best focus, steps | Identical |");
            Console.WriteLine("| --- | ---: | ---: | --- |");

            foreach (var (autoFocusCase, columns) in rows) {
                // Equal results prove nothing if two runs took the same code
                var wrongPath = Enumerable.Range(0, columns.Length)
                    .Where(i => columns[i].Exposures.Any(exposure => exposure.Pins != ColumnRunsPins[i]))
                    .ToList();
                var identical = wrongPath.Count == 0 && columns.All(result => result.Fingerprint == columns[0].Fingerprint);
                var upstream = columns[0];
                var distance = upstream.Position is double position
                    ? ((position - series.BestFocusPosition) / series.StepSize).ToString("+0.00;-0.00", CultureInfo.InvariantCulture)
                    : "-";

                if (!identical) {
                    differences++;
                }

                // Identical failures would pass the comparison; the replay's frames are made for Star HFR to find focus
                if (autoFocusCase.Method == AFMethodEnum.STARHFR && upstream.Report == null) {
                    failures++;
                }

                Console.WriteLine($"| {autoFocusCase} | {Cell(columns.Select(Describe))} | {distance} | {(identical ? "yes" : "NO")} |");

                foreach (var i in wrongPath) {
                    var code = ColumnRunsPins[i] ? "pins" : "upstream";
                    notes.Add($"{autoFocusCase}: the {ColumnNames[i]} run did not prepare and measure every exposure with the {code} code");
                }

                foreach (var result in columns.Where(result => result.Report == null)) {
                    notes.Add($"{autoFocusCase}: {result.Errors.FirstOrDefault() ?? NoReport(result)}");
                }

                foreach (var exposure in columns.SelectMany(result => result.Exposures).Where(e => e.Stars == 0)) {
                    notes.Add($"{autoFocusCase}: no stars detected at {exposure.RequestedPosition}");
                }
            }

            foreach (var note in notes.Distinct()) {
                Console.WriteLine($"- {note}");
            }

            return (differences, failures);
        }

        // The replay sees only the exceptions that leave its stubs; the log has the reason for everything else
        private static string NoReport(AutoFocusResult result) {
            var fit = result.FinalFocusPoint.X;

            if (fit == 0) {
                return "AutoFocusVM returned no report and did not reach a fit; see the log";
            }

            return FormattableString.Invariant(
                $"AutoFocusVM returned no report for the fit at {fit}, for example for R² below the threshold; see the log");
        }

        private static string Describe(AutoFocusResult result) {
            if (result.Position is double position) {
                return position.ToString(CultureInfo.InvariantCulture);
            }

            return FormattableString.Invariant($"failed (fit {result.FinalFocusPoint.X})");
        }

        private static string Cell(IEnumerable<string?> values) {
            return string.Join(" / ", values.Select(value => value ?? "-"));
        }
    }
}
