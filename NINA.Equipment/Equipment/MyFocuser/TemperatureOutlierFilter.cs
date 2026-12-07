#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System;

namespace NINA.Equipment.Equipment.MyFocuser {

    /// <summary>What <see cref="TemperatureOutlierFilter.Filter"/> did with a reading.</summary>
    public enum TemperatureOutlierChange {

        /// <summary>The reading was passed on, or a jump already held back is still held back.</summary>
        None,

        /// <summary>The reading jumped away from the last accepted one and is held back from now on.</summary>
        HoldStarted,

        /// <summary>A jump that was held back has stayed and is accepted now.</summary>
        JumpConfirmed
    }

    /// <summary>
    /// Holds back a temperature reading that jumps away from the last accepted one until the new value has stayed for a
    /// while. A probe reports ambient temperature, which does not change by degrees between two polls; a single wrong
    /// reading would otherwise become the reference of the temperature compensation and move the focuser by
    /// slope × jump at the next compensation step.
    /// </summary>
    public sealed class TemperatureOutlierFilter {
        public const double DefaultMaxStepCelsius = 3.0;
        public static readonly TimeSpan DefaultConfirmAfter = TimeSpan.FromSeconds(30);

        private readonly double maxStepCelsius;
        private readonly long confirmAfterMs;
        private readonly Func<long> monotonicMs;
        private readonly object gate = new object();

        private double accepted = double.NaN;
        private double candidate = double.NaN;
        private long candidateSinceMs;
        private long lastReadingMs;
        private bool hasReading;

        /// <param name="maxStepCelsius">Largest change against the last accepted reading that is passed on at once.</param>
        /// <param name="confirmAfter">Time a larger change has to stay before it is accepted.</param>
        /// <param name="monotonicMs">Monotonic clock in ms; the system clock of a headless box can jump by months.</param>
        public TemperatureOutlierFilter(double maxStepCelsius = DefaultMaxStepCelsius, TimeSpan? confirmAfter = null, Func<long> monotonicMs = null) {
            if (!(maxStepCelsius > 0)) {
                throw new ArgumentOutOfRangeException(nameof(maxStepCelsius));
            }

            this.maxStepCelsius = maxStepCelsius;
            this.confirmAfterMs = (long)(confirmAfter ?? DefaultConfirmAfter).TotalMilliseconds;
            this.monotonicMs = monotonicMs ?? (() => Environment.TickCount64);
        }

        /// <summary>The last accepted reading, NaN before the first one.</summary>
        public double Accepted {
            get {
                lock (gate) {
                    return accepted;
                }
            }
        }

        /// <summary>Forgets everything; the next reading is accepted as it is.</summary>
        public void Reset() {
            lock (gate) {
                accepted = double.NaN;
                candidate = double.NaN;
                hasReading = false;
            }
        }

        /// <summary>
        /// Returns the reading to use: the reading itself, or the last accepted one while a jump is held back. A reading
        /// that is no number is passed on, ends a hold and leaves the accepted value untouched. A caller that wants the
        /// confirmation time to run on while the probe is away keeps such readings out, as the Oasis driver does.
        /// </summary>
        public double Filter(double reading, out TemperatureOutlierChange change) {
            lock (gate) {
                return FilterCore(reading, out change);
            }
        }

        private double FilterCore(double reading, out TemperatureOutlierChange change) {
            change = TemperatureOutlierChange.None;

            if (double.IsNaN(reading) || double.IsInfinity(reading)) {
                candidate = double.NaN;
                return reading;
            }

            long now = monotonicMs();
            bool continuous = hasReading && now - lastReadingMs <= confirmAfterMs;
            hasReading = true;
            lastReadingMs = now;

            // Without a recent reading there is nothing to judge a jump against
            if (double.IsNaN(accepted) || !continuous || Math.Abs(reading - accepted) <= maxStepCelsius) {
                accepted = reading;
                candidate = double.NaN;
                return reading;
            }

            if (double.IsNaN(candidate) || Math.Abs(reading - candidate) > maxStepCelsius) {
                // a new jump, or the held-back value jumped again
                change = double.IsNaN(candidate) ? TemperatureOutlierChange.HoldStarted : TemperatureOutlierChange.None;
                candidate = reading;
                candidateSinceMs = now;
                return accepted;
            }

            candidate = reading;
            if (now - candidateSinceMs < confirmAfterMs) {
                return accepted;
            }

            change = TemperatureOutlierChange.JumpConfirmed;
            accepted = reading;
            candidate = double.NaN;
            return reading;
        }
    }
}
