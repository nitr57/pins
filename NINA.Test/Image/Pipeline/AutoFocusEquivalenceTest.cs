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
using NINA.WPF.Base.ViewModel.AutoFocus;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// The built-in autofocus, <c>AutoFocusVM.StartAutoFocus</c>, on a generated focus series: every measurement, every
    /// detected star and the focus position are identical with the upstream code and the pins pipeline.
    /// </summary>
    /// <remarks>
    /// The series is generated in memory for a 1936 x 1216 px sensor, wider than 1552 px so the star detection resizes
    /// as it does for real cameras. <c>NINA.Benchmark --compare-autofocus</c> runs the same replay on 26 and 60 MP series.
    /// Each run leaves an autofocus report in <see cref="AutoFocusVM.ReportDirectory"/>, which the test deletes.
    /// </remarks>
    [TestFixture]
    public class AutoFocusEquivalenceTest {
        private static readonly SensorSpec Sensor = new(2, "IMX174", 1936, 1216, 5.86);

        private static readonly Lazy<Dictionary<string, FocusSeries>> Series = new(GenerateSeries);

        private static IEnumerable<TestCaseData> Cases() {
            foreach (var type in StarFieldGenerator.Types) {
                foreach (var autoFocusCase in AutoFocusCase.All) {
                    // Sobel and Laplace barely change with focus on a sparse star field, see NINA.Benchmark/README.md. Star HFR
                    // on OSC detects about 2 stars per MP, too few on this sensor; --compare-autofocus covers 26 and 60 MP.
                    var findsFocus = autoFocusCase.Method == AFMethodEnum.STARHFR
                        ? type == "mono"
                        : autoFocusCase.ContrastMethod == ContrastDetectionMethodEnum.Statistics;

                    yield return new TestCaseData(type, autoFocusCase, findsFocus).SetArgDisplayNames(type, autoFocusCase.ToString());
                }
            }
        }

        [TestCaseSource(nameof(Cases))]
        public async Task StartAutoFocus_IsIdenticalWithBothPipelines(string type, AutoFocusCase autoFocusCase, bool findsFocus) {
            var series = Series.Value[type];

            var (upstream, pins) = await Equivalence.RunBothAsync(() => AutoFocusReplay.RunAsync(series, autoFocusCase));
            DeleteReports(upstream, pins);

            TestContext.Out.WriteLine($"Focus position {upstream.Position}, best focus {series.BestFocusPosition}, {upstream.Points.Count} points");
            pins.Fingerprint.Should().Be(upstream.Fingerprint);
            upstream.Exposures.Should().OnlyContain(exposure => exposure.Pins == false, "the upstream code prepares and measures");
            pins.Exposures.Should().OnlyContain(exposure => exposure.Pins == true, "the pins code prepares and measures");
            upstream.Errors.Should().BeEmpty();
            upstream.Points.Should().NotBeEmpty();

            if (autoFocusCase.Method == AFMethodEnum.STARHFR) {
                upstream.Exposures.Should().Contain(exposure => exposure.Stars > 0);
            }

            if (findsFocus) {
                upstream.Position.Should().BeApproximately(series.BestFocusPosition, series.StepSize / 4d);
            }
        }

        private static void DeleteReports(params AutoFocusResult[] results) {
            foreach (var result in results) {
                foreach (var report in Directory.GetFiles(AutoFocusVM.ReportDirectory, $"*--{result.ProfileId}.json")) {
                    File.Delete(report);
                }
            }
        }

        private static Dictionary<string, FocusSeries> GenerateSeries() {
            var files = new Dictionary<string, MemoryStream>();

            StarFieldGenerator.GenerateSize(
                Sensor,
                [StarFieldGenerator.FocusVariant],
                StarFieldGenerator.Types,
                name => files[name] = new MemoryStream(),
                new ParallelOptions());

            return StarFieldGenerator.Types.ToDictionary(type => type, type => {
                var name = $"{Sensor.Mp}mp_{Sensor.Name}_{type}";
                var fits = files.Keys.Where(file => file.StartsWith(name + "_", StringComparison.Ordinal) && file.EndsWith(".fits", StringComparison.Ordinal));

                return FocusSeries.Read(name, fits, file => new MemoryStream(files[file].ToArray(), writable: false));
            });
        }
    }
}
