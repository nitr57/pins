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

    /// <summary>JavaScript number semantics the generator relies on; expected values from Node.js v24.</summary>
    [TestFixture]
    public class JsMathTest {

        [TestCase(2.5, 3.0)]
        [TestCase(-2.5, -2.0)]
        [TestCase(0.49999999999999994, 0.0)]
        [TestCase(1.4999999999999998, 1.0)]
        [TestCase(-0.4, 0.0)]
        public void Round_RoundsHalfTowardsPositiveInfinity(double value, double expected) {
            JsMath.Round(value).Should().Be(expected);
        }

        [Test]
        public void Round_KeepsTheSignOfNegativeZero() {
            double.IsNegative(JsMath.Round(-0.4)).Should().BeTrue();
        }

        [TestCase(3.0, 4.0, 5.0)]
        [TestCase(0.1, 0.2, 0.223606797749979)]
        [TestCase(4144.0, 2822.0, 5013.6234401877455)]
        public void Hypot2_MatchesV8(double x, double y, double expected) {
            JsMath.Hypot(x, y).Should().Be(expected);
        }

        [TestCase(1e-3, 7.5, 2.25, 7.830229945537997)]
        [TestCase(0.30000000000000004, 1.1, 0.7, 1.3379088160259651)]
        public void Hypot3_MatchesV8(double x, double y, double z, double expected) {
            JsMath.Hypot(x, y, z).Should().Be(expected);
        }

        [Test]
        public void Hypot_IgnoresNaNOnlyWhenAnotherArgumentIsInfinite() {
            JsMath.Hypot(double.NaN, 1).Should().Be(double.NaN);
            JsMath.Hypot(double.NaN, double.PositiveInfinity).Should().Be(double.PositiveInfinity);
        }

        [TestCase(1.005, 2, "1.00")]
        [TestCase(0.125, 2, "0.13")]
        [TestCase(2.5, 0, "3")]
        [TestCase(-0.0001, 3, "-0.000")]
        [TestCase(123.4567, 1, "123.5")]
        [TestCase(-2.345, 2, "-2.35")]
        [TestCase(1e-7, 7, "0.0000001")]
        [TestCase(0.000001234, 7, "0.0000012")]
        [TestCase(99.95, 1, "100.0")]
        public void ToFixed_MatchesJavaScript(double value, int digits, string expected) {
            JsMath.ToFixed(value, digits).Should().Be(expected);
        }

        [TestCase(1e21, "1e+21")]
        [TestCase(1.5e-7, "1.5e-7")]
        [TestCase(0.000001, "0.000001")]
        [TestCase(123456789012345680000.0, "123456789012345680000")]
        [TestCase(4.63, "4.63")]
        [TestCase(6.0, "6")]
        [TestCase(-0.0, "0")]
        [TestCase(0.1 + 0.2, "0.30000000000000004")]
        [TestCase(2166136261.0, "2166136261")]
        [TestCase(1.2345e-7, "1.2345e-7")]
        public void ToJsString_MatchesJavaScript(double value, string expected) {
            JsMath.ToJsString(value).Should().Be(expected);
        }
    }
}
