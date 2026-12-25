#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using FluentAssertions;
using NINA.Benchmark;
using NINA.Benchmark.StarFields;
using NINA.Core.Enum;
using NINA.Performance;
using NINA.WPF.Base.ViewModel.AutoFocus;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// The built-in autofocus, <c>AutoFocusVM.StartAutoFocus</c>, on a generated focus series: every measurement, every
    /// detected star and the focus position are identical with the upstream code and the pins pipeline.
    /// </summary>
    /// <remarks>
    /// The series are generated in memory for sensors wider than 1552 px, so the star detection resizes as it does for
    /// real cameras. <c>NINA.Benchmark --compare-autofocus</c> runs the same replay on 26 and 60 MP series. The fixture
    /// holds the FITS files of both series in memory until its last case has run; a run decodes one frame per exposure.
    /// Each run leaves an autofocus report in <see cref="AutoFocusVM.ReportDirectory"/>, which the test deletes, also
    /// when the comparison fails.
    /// </remarks>
    [TestFixture]
    public class AutoFocusEquivalenceTest {
        // On a debayered frame the star detection finds about 2 stars per MP, so the colour sensor is larger: on 2 MP some
        // frames have no star, and the autofocus stops there
        private static readonly Dictionary<string, SensorSpec> Sensors = new() {
            ["mono"] = new(2, "IMX174", 1936, 1216, 5.86),
            ["osc"] = new(6, "IMX178", 3096, 2080, 2.4),
        };

        private Dictionary<string, FocusSeries>? series;

        private static IEnumerable<TestCaseData> Cases() {
            foreach (var type in Sensors.Keys) {
                foreach (var autoFocusCase in AutoFocusCase.All) {
                    // Sobel and Laplace barely change with focus on a sparse star field and can walk out of the series, see
                    // NINA.Benchmark/README.md
                    var findsFocus = autoFocusCase.Method == AFMethodEnum.STARHFR
                        || autoFocusCase.ContrastMethod == ContrastDetectionMethodEnum.Statistics;

                    yield return new TestCaseData(type, autoFocusCase, findsFocus).SetArgDisplayNames(type, autoFocusCase.ToString());
                }
            }
        }

        [OneTimeSetUp]
        public void GenerateSeries() {
            series = Sensors.ToDictionary(entry => entry.Key, entry => {
                var (type, sensor) = (entry.Key, entry.Value);
                var files = new Dictionary<string, MemoryStream>();

                StarFieldGenerator.GenerateSize(
                    sensor,
                    [StarFieldGenerator.FocusVariant],
                    [type],
                    name => files[name] = new MemoryStream(),
                    new ParallelOptions());

                return ReadInMemory($"{sensor.Mp}mp_{sensor.Name}_{type}", files.ToDictionary(file => file.Key, file => file.Value.ToArray()));
            });
        }

        [OneTimeTearDown]
        public void ReleaseSeries() {
            series = null;
        }

        [TestCaseSource(nameof(Cases))]
        public async Task StartAutoFocus_IsIdenticalWithBothPipelines(string type, AutoFocusCase autoFocusCase, bool findsFocus) {
            var focusSeries = series![type];
            var results = new List<AutoFocusResult>();
            AutoFocusResult upstream;
            AutoFocusResult pins;

            try {
                (upstream, pins) = await Equivalence.RunBothAsync(
                    async () => {
                        var result = await AutoFocusReplay.RunAsync(focusSeries, autoFocusCase);
                        results.Add(result);

                        return result;
                    },
                    PinsStages(type, autoFocusCase));
            } finally {
                DeleteReports(results);
            }

            TestContext.Out.WriteLine($"Focus position {upstream.Position}, best focus {focusSeries.BestFocusPosition}, {upstream.Points.Count} points");
            pins.Fingerprint.Should().Be(upstream.Fingerprint);
            upstream.Exposures.Should().OnlyContain(exposure => exposure.Pins == false, "the upstream code prepares and measures");
            pins.Exposures.Should().OnlyContain(exposure => exposure.Pins == true, "the pins code prepares and measures");
            upstream.Points.Should().NotBeEmpty();

            if (autoFocusCase.Method == AFMethodEnum.STARHFR) {
                upstream.Exposures.Should().OnlyContain(exposure => exposure.Stars > 0);
            }

            if (findsFocus) {
                upstream.Errors.Should().BeEmpty();
                upstream.Position.Should().BeApproximately(focusSeries.BestFocusPosition, focusSeries.StepSize / 4d);
            }
        }

        /// <summary>
        /// The pins stages a run reaches: every exposure is rendered and measured, a colour one debayered.
        /// </summary>
        private static PipelineStage[] PinsStages(string type, AutoFocusCase autoFocusCase) {
            var stages = new List<PipelineStage> { PipelineStage.Statistics, PipelineStage.Render };

            if (type == "osc") {
                stages.Add(PipelineStage.Debayer);
            }

            // AutoFocusVM.EvaluateExposure stretches unless the contrast is measured on the statistics
            if (autoFocusCase.Method == AFMethodEnum.STARHFR || autoFocusCase.ContrastMethod != ContrastDetectionMethodEnum.Statistics) {
                stages.Add(PipelineStage.Stretch);
            }

            if (autoFocusCase.Method == AFMethodEnum.STARHFR) {
                stages.Add(PipelineStage.StarDetection);
            }

            return [.. stages];
        }

        /// <summary>
        /// Reads a series from exact-size copies of its files; a frame load reads its copy without copying it again.
        /// </summary>
        /// <remarks>
        /// A method of its own, so the reader that the series keeps does not also capture the generator's streams.
        /// </remarks>
        private static FocusSeries ReadInMemory(string name, Dictionary<string, byte[]> files) {
            var fits = files.Keys.Where(file => file.EndsWith(".fits", StringComparison.Ordinal));

            return FocusSeries.Read(name, fits, file => new MemoryStream(files[file], writable: false));
        }

        private static void DeleteReports(IEnumerable<AutoFocusResult> results) {
            foreach (var result in results) {
                foreach (var report in Directory.GetFiles(AutoFocusVM.ReportDirectory, $"*--{result.ProfileId}.json")) {
                    File.Delete(report);
                }
            }
        }
    }
}
