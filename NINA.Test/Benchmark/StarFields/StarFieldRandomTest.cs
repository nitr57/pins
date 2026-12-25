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

namespace NINA.Test.Benchmark.StarFields {

    /// <summary>
    /// The generator must reproduce CollimationNewt's random.js draw for draw. The expected values were produced once with the
    /// JavaScript RNG under Node.js v24 for the same seeds.
    /// </summary>
    [TestFixture]
    public class StarFieldRandomTest {

        [Test]
        public void SeedOf_MatchesJavaScript() {
            StarFieldRandom.SeedOf(1, 10).Should().Be(3849589746u);
            StarFieldRandom.SeedOf(2, 120, 1, 4).Should().Be(3535168706u);
            StarFieldRandom.SeedOf(3, 26, 0).Should().Be(226419432u);
        }

        [Test]
        public void Sequence_MatchesJavaScript() {
            var random = new StarFieldRandom(StarFieldRandom.SeedOf(1, 10));

            uint[] words = [random.NextUInt32(), random.NextUInt32(), random.NextUInt32(), random.NextUInt32()];
            words.Should().Equal(770360552u, 3754067046u, 1642690866u, 2031738488u);

            random.Next().Should().Be(0.8699036428006366);
            random.Next().Should().Be(0.0046211191220209);

            // Box-Muller uses log, cos and sin; their last bit may differ between C runtimes
            random.Gauss().Should().BeApproximately(0.1572097543450751, 1e-15);
            random.Gauss().Should().BeApproximately(0.5655942564706793, 1e-15);
            random.Gauss().Should().BeApproximately(0.5353953954654767, 1e-15);

            double[] counts = [random.Poisson(3.5), random.Poisson(0.2), random.Poisson(12), random.Poisson(-1)];
            counts.Should().Equal(6, 0, 8, 0);
        }

        [Test]
        public void SeedZero_ActsAsSeedOne() {
            new StarFieldRandom(0).NextUInt32().Should().Be(2442144158u);
            new StarFieldRandom(1).NextUInt32().Should().Be(2442144158u);
        }

        [Test]
        public void ToUnitInterval_MapsTheExtremeWordsInsideTheOpenUnitInterval() {
            StarFieldRandom.ToUnitInterval(0).Should().Be(0.5 / 4294967296).And.BeGreaterThan(0);
            StarFieldRandom.ToUnitInterval(uint.MaxValue).Should().Be(1 - 0.5 / 4294967296).And.BeLessThan(1);
        }
    }
}
