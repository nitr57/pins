#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System.Globalization;
using System.Numerics;
using System.Text;

namespace NINA.Benchmark.StarFields {

    /// <summary>
    /// The JavaScript number semantics the reference generator relied on, where .NET differs: Math.round, Math.hypot as V8
    /// computes it, Number.prototype.toFixed and Number-to-string conversion.
    /// </summary>
    internal static class JsMath {

        /// <summary>Math.round: the nearest integer, ties towards +infinity (.NET's Math.Round rounds ties to even).</summary>
        public static double Round(double x) {
            var up = Math.Ceiling(x);

            return up - 0.5 > x ? up - 1 : up;
        }

        /// <summary>Math.hypot(x, y) as V8 computes it: scaled by the larger value, Kahan-summed squares.</summary>
        public static double Hypot(double x, double y) {
            x = Math.Abs(x);
            y = Math.Abs(y);

            var max = Max(0, x, y);

            if (double.IsPositiveInfinity(max)) {
                return max;
            }

            if (double.IsNaN(x) || double.IsNaN(y)) {
                return double.NaN;
            }

            if (max == 0) {
                return 0;
            }

            double sum = 0;
            double compensation = 0;
            Add(x / max, ref sum, ref compensation);
            Add(y / max, ref sum, ref compensation);

            return Math.Sqrt(sum) * max;
        }

        /// <summary>Math.hypot(x, y, z) as V8 computes it.</summary>
        public static double Hypot(double x, double y, double z) {
            x = Math.Abs(x);
            y = Math.Abs(y);
            z = Math.Abs(z);

            var max = Max(Max(0, x, y), z, 0);

            if (double.IsPositiveInfinity(max)) {
                return max;
            }

            if (double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(z)) {
                return double.NaN;
            }

            if (max == 0) {
                return 0;
            }

            double sum = 0;
            double compensation = 0;
            Add(x / max, ref sum, ref compensation);
            Add(y / max, ref sum, ref compensation);
            Add(z / max, ref sum, ref compensation);

            return Math.Sqrt(sum) * max;
        }

        /// <summary>
        /// Number.prototype.toFixed: the exact binary value rounded to <paramref name="digits"/> decimals, ties away from zero.
        /// </summary>
        public static string ToFixed(double value, int digits) {
            if (!double.IsFinite(value) || Math.Abs(value) >= 1e21) {
                return ToJsString(value);
            }

            var bits = BitConverter.DoubleToInt64Bits(Math.Abs(value));
            var exponent = (int)((bits >> 52) & 0x7FF);
            var mantissa = bits & 0xFFFFFFFFFFFFFL;

            if (exponent == 0) {
                exponent = 1;
            } else {
                mantissa |= 1L << 52;
            }

            exponent -= 1075;

            // |value| * 10^digits = mantissa * 10^digits * 2^exponent, rounded half up
            var scaled = mantissa * BigInteger.Pow(10, digits);
            BigInteger n;

            if (exponent >= 0) {
                n = scaled << exponent;
            } else {
                var divisor = BigInteger.One << -exponent;
                n = BigInteger.DivRem(scaled, divisor, out var remainder);

                if (remainder * 2 >= divisor) {
                    n += 1;
                }
            }

            var text = n.ToString(CultureInfo.InvariantCulture);

            if (digits > 0) {
                text = text.PadLeft(digits + 1, '0');
                text = text[..^digits] + "." + text[^digits..];
            }

            return value < 0 ? "-" + text : text;
        }

        /// <summary>The generator's round(v, d) = Number(v.toFixed(d)).</summary>
        public static double RoundTo(double value, int digits) {
            return double.Parse(ToFixed(value, digits), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        /// <summary>Number-to-string conversion of ECMAScript (String(x), JSON.stringify): shortest round-trip digits.</summary>
        public static string ToJsString(double value) {
            if (double.IsNaN(value)) {
                return "NaN";
            }

            if (value == 0) {
                return "0";
            }

            if (double.IsInfinity(value)) {
                return value > 0 ? "Infinity" : "-Infinity";
            }

            // .NET also produces the shortest round-trip digits, but formats them differently
            var shortest = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
            var exponentAt = shortest.IndexOf('E');
            var mantissa = exponentAt < 0 ? shortest : shortest[..exponentAt];
            var exponent = exponentAt < 0 ? 0 : int.Parse(shortest[(exponentAt + 1)..], CultureInfo.InvariantCulture);
            var pointAt = mantissa.IndexOf('.');
            var digits = pointAt < 0 ? mantissa : mantissa.Remove(pointAt, 1);

            // value = 0.digits * 10^n
            var n = exponent + (pointAt < 0 ? mantissa.Length : pointAt);
            var leadingZeros = digits.Length - digits.TrimStart('0').Length;
            digits = digits[leadingZeros..].TrimEnd('0');
            n -= leadingZeros;

            var k = digits.Length;
            var text = new StringBuilder(value < 0 ? "-" : "");

            if (k <= n && n <= 21) {
                text.Append(digits).Append('0', n - k);
            } else if (0 < n && n <= 21) {
                text.Append(digits, 0, n).Append('.').Append(digits, n, k - n);
            } else if (-6 < n && n <= 0) {
                text.Append("0.").Append('0', -n).Append(digits);
            } else {
                text.Append(digits[0]);

                if (k > 1) {
                    text.Append('.').Append(digits, 1, k - 1);
                }

                text.Append('e').Append(n - 1 >= 0 ? "+" : "-").Append(Math.Abs(n - 1));
            }

            return text.ToString();
        }

        // Ignores NaN, as V8 does before it checks for NaN
        private static double Max(double max, double a, double b) {
            if (a > max) {
                max = a;
            }

            return b > max ? b : max;
        }

        private static void Add(double normalized, ref double sum, ref double compensation) {
            var summand = normalized * normalized - compensation;
            var preliminary = sum + summand;
            compensation = (preliminary - sum) - summand;
            sum = preliminary;
        }
    }
}
