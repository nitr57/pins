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
using NINA.Benchmark.StarFields;
using System.Globalization;
using System.Text.Json;

namespace NINA.Test.Benchmark.StarFields {

    /// <summary>The <c>focus</c> variant of the star-field generator: one frame per focuser position around best focus.</summary>
    [TestFixture]
    public class FocusSeriesTest {
        private static readonly SensorSpec Sensor = new(1, "FOCUS", 320, 240, 3.76, Synthetic: true);

        private static readonly Lazy<Dictionary<string, byte[]>> Files = new(Generate);

        [Test]
        public void Generate_WritesOneFramePerFocuserPositionWithItsDefocus() {
            var steps = Enumerable.Range(-StarFieldGenerator.FocusSteps, 2 * StarFieldGenerator.FocusSteps + 1).ToList();
            var expectedNames = steps.Select(step => $"1mp_FOCUS_mono_focus{StarFieldGenerator.FocusCentre + step * StarFieldGenerator.FocusStepSize:D5}");

            Files.Value.Keys.Should().BeEquivalentTo(expectedNames.SelectMany(name => new[] { name + ".fits", name + ".json" }));

            foreach (var step in steps) {
                var position = StarFieldGenerator.FocusCentre + step * StarFieldGenerator.FocusStepSize;
                var name = $"1mp_FOCUS_mono_focus{position:D5}";
                using var sidecar = JsonDocument.Parse(Files.Value[name + ".json"]);
                var optics = sidecar.RootElement.GetProperty("optics");
                var focuser = optics.GetProperty("focuser");
                var (cards, _, _, _) = StarFieldValidator.ReadHeader(new MemoryStream(Files.Value[name + ".fits"]));

                sidecar.RootElement.GetProperty("variant").GetString().Should().Be(StarFieldGenerator.FocusVariant);
                focuser.GetProperty("position").GetInt32().Should().Be(position);
                focuser.GetProperty("stepSize").GetInt32().Should().Be(StarFieldGenerator.FocusStepSize);
                focuser.GetProperty("bestFocusPosition").GetDouble().Should().Be(10030);
                optics.GetProperty("blurDiameterPx").GetDouble().Should().BeApproximately(Math.Abs(step - 0.3) * 5, 0.005);
                optics.GetProperty("side").GetString().Should().Be(step > 0 ? "extra-focal" : "intra-focal");
                cards["FOCUSPOS"].Should().Be(position.ToString(CultureInfo.InvariantCulture));
            }
        }

        [Test]
        public void Generate_DrawsTheNoiseOfEveryFrameFromItsOwnSeed() {
            var seeds = Files.Value
                .Where(file => file.Key.EndsWith(".json", StringComparison.Ordinal))
                .Select(file => JsonDocument.Parse(file.Value).RootElement.GetProperty("seeds").GetProperty("noise").GetUInt32())
                .ToList();
            var variantSeeds = Enumerable.Range(0, StarFieldGenerator.Variants.Length).Select(index => StarFieldRandom.SeedOf(2, Sensor.Mp, 0, index));

            seeds.Should().OnlyHaveUniqueItems().And.NotIntersectWith(variantSeeds);
        }

        [Test]
        public void Generate_IsDeterministic() {
            var again = Generate();

            again.Keys.Should().BeEquivalentTo(Files.Value.Keys);

            foreach (var (name, bytes) in again) {
                bytes.Should().Equal(Files.Value[name], name);
            }
        }

        [Test]
        public void Generate_LeavesTheFocusSeriesOutOfTheDefaultSet() {
            StarFieldGenerator.Variants.Should().NotContain(StarFieldGenerator.FocusVariant);
        }

        private static Dictionary<string, byte[]> Generate() {
            var files = new Dictionary<string, MemoryStream>();

            StarFieldGenerator.GenerateSize(Sensor, [StarFieldGenerator.FocusVariant], ["mono"], name => files[name] = new MemoryStream(), new ParallelOptions());

            return files.ToDictionary(file => file.Key, file => file.Value.ToArray());
        }
    }
}
