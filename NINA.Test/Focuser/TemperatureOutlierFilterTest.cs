#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Equipment.Equipment.MyFocuser;
using NUnit.Framework;
using System;

namespace NINA.Test.Focuser {

    [TestFixture]
    public class TemperatureOutlierFilterTest {
        private long nowMs;
        private TemperatureOutlierFilter sut = null!;

        [SetUp]
        public void Setup() {
            nowMs = 1000;
            sut = new TemperatureOutlierFilter(maxStepCelsius: 3.0, confirmAfter: TimeSpan.FromSeconds(30), monotonicMs: () => nowMs);
        }

        private double Read(double reading, out TemperatureOutlierChange change, int afterMs = 2000) {
            nowMs += afterMs;
            return sut.Filter(reading, out change);
        }

        private double Read(double reading, int afterMs = 2000) => Read(reading, out _, afterMs);

        [Test]
        public void The_first_reading_is_passed_on() {
            Assert.That(Read(16.0, out var change), Is.EqualTo(16.0));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.None));
            Assert.That(sut.Accepted, Is.EqualTo(16.0));
        }

        [Test]
        public void A_slow_change_is_followed_reading_by_reading() {
            Read(-0.68);

            Assert.That(Read(-0.55), Is.EqualTo(-0.55));
            Assert.That(Read(-0.24), Is.EqualTo(-0.24));
            Assert.That(Read(2.5, out var change), Is.EqualTo(2.5));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.None));
        }

        [Test]
        public void A_single_wrong_reading_is_held_back_and_the_night_goes_on() {
            // the readings of 2026-12-06: -0.24, then 16.00 once, then 0.00
            Read(-0.24);

            Assert.That(Read(16.0, out var change), Is.EqualTo(-0.24));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.HoldStarted));

            Assert.That(Read(0.0, out change), Is.EqualTo(0.0));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.None));
            Assert.That(sut.Accepted, Is.EqualTo(0.0));
        }

        [Test]
        public void A_jump_that_stays_is_accepted_after_the_confirmation_time() {
            Read(-0.24);

            Assert.That(Read(16.0, out var change), Is.EqualTo(-0.24));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.HoldStarted));

            // 28 s of the same value: still held back, and reported only once
            for (int i = 0; i < 14; i++) {
                Assert.That(Read(16.0 + i * 0.01, out change), Is.EqualTo(-0.24));
                Assert.That(change, Is.EqualTo(TemperatureOutlierChange.None));
            }

            Assert.That(Read(16.2, out change), Is.EqualTo(16.2));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.JumpConfirmed));
            Assert.That(sut.Accepted, Is.EqualTo(16.2));
        }

        [Test]
        public void A_held_back_value_that_jumps_again_starts_its_time_anew() {
            Read(0.0);
            Read(16.0);
            for (int i = 0; i < 10; i++) {
                Read(16.0);
            }

            // 22 s in, the wrong value changes to another wrong value
            Assert.That(Read(40.0, out var change), Is.EqualTo(0.0));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.None));

            for (int i = 0; i < 14; i++) {
                Assert.That(Read(40.0), Is.EqualTo(0.0));
            }

            Assert.That(Read(40.0, out change), Is.EqualTo(40.0));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.JumpConfirmed));
        }

        [Test]
        public void A_reading_after_a_long_pause_is_passed_on() {
            Read(-0.24);

            // nothing to judge a jump against once the last reading is older than the confirmation time
            Assert.That(Read(16.0, out var change, afterMs: 31000), Is.EqualTo(16.0));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.None));
        }

        [Test]
        public void A_missing_reading_is_passed_on_and_ends_a_hold() {
            Read(0.0);
            Read(16.0);

            Assert.That(Read(double.NaN, out var change), Is.NaN);
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.None));
            Assert.That(sut.Accepted, Is.EqualTo(0.0));

            // the jump is judged anew against the accepted value
            Assert.That(Read(16.0, out change), Is.EqualTo(0.0));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.HoldStarted));
        }

        [Test]
        public void A_reading_that_is_infinite_is_passed_on_and_leaves_the_accepted_value() {
            Read(0.0);

            Assert.That(Read(double.PositiveInfinity, out var change), Is.EqualTo(double.PositiveInfinity));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.None));
            Assert.That(sut.Accepted, Is.EqualTo(0.0));
        }

        [Test]
        public void A_step_of_exactly_the_limit_is_passed_on() {
            Read(0.0);

            Assert.That(Read(3.0, out var change), Is.EqualTo(3.0));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.None));
        }

        [Test]
        public void A_reading_exactly_the_confirmation_time_after_the_last_one_is_still_judged() {
            Read(-0.24);

            Assert.That(Read(16.0, out var change, afterMs: 30000), Is.EqualTo(-0.24));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.HoldStarted));
        }

        [Test]
        public void Reset_forgets_the_accepted_value() {
            Read(0.0);
            sut.Reset();

            Assert.That(sut.Accepted, Is.NaN);
            Assert.That(Read(16.0, out var change), Is.EqualTo(16.0));
            Assert.That(change, Is.EqualTo(TemperatureOutlierChange.None));
        }

        [Test]
        public void A_step_size_of_zero_or_less_is_refused() {
            Assert.That(() => new TemperatureOutlierFilter(maxStepCelsius: 0), Throws.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(() => new TemperatureOutlierFilter(maxStepCelsius: double.NaN), Throws.TypeOf<ArgumentOutOfRangeException>());
        }
    }
}
