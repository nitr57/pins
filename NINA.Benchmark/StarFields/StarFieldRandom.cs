#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.

    Optics model ported from Newton Star Collimation Aid (https://github.com/NeutraleNull/Newton-Star-Collimation-Aid) by its author, contributed under MPL-2.0.
*/

#endregion "copyright"

using System.Numerics;

namespace NINA.Benchmark.StarFields {

    /// <summary>
    /// Seeded xoshiro128** generator with Box-Muller Gaussians and Knuth Poisson draws, port of CollimationNewt's RNG.
    /// The same seed gives the same sequence as the JavaScript original.
    /// </summary>
    internal sealed class StarFieldRandom {
        private uint a;
        private uint b;
        private uint c;
        private uint d;
        private double spareGauss;
        private bool hasSpareGauss;

        public StarFieldRandom(uint seed) {
            var state = seed == 0 ? 1u : seed;

            a = SplitMix32(ref state);
            b = SplitMix32(ref state);
            c = SplitMix32(ref state);
            d = SplitMix32(ref state);
        }

        /// <summary>The FNV-1a hash of the parts, as the generator derives all its seeds.</summary>
        public static uint SeedOf(params int[] parts) {
            var hash = 0x811c9dc5u;

            foreach (var part in parts) {
                hash = (hash ^ (uint)part) * 0x01000193u;
            }

            return hash;
        }

        public uint NextUInt32() {
            var m = b * 5;
            var result = BitOperations.RotateLeft(m, 7) * 9;
            var t = b << 9;

            c ^= a;
            d ^= b;
            b ^= c;
            a ^= d;
            c ^= t;
            d = BitOperations.RotateLeft(d, 11);

            return result;
        }

        /// <summary>Uniform in (0, 1), never 0 or 1.</summary>
        public double Next() {
            return ToUnitInterval(NextUInt32());
        }

        /// <summary>Maps a 32-bit word to the centre of its 1/2³² slot in (0, 1).</summary>
        internal static double ToUnitInterval(uint word) {
            return (word + 0.5) / 4294967296;
        }

        public double Uniform(double low, double high) {
            return low + (high - low) * Next();
        }

        /// <summary>Standard normal; every second call returns the sine half of the previous Box-Muller pair.</summary>
        public double Gauss() {
            if (hasSpareGauss) {
                hasSpareGauss = false;

                return spareGauss;
            }

            var u = Next();
            var v = Next();
            var r = Math.Sqrt(-2 * Math.Log(u));
            var t = 2 * Math.PI * v;
            spareGauss = r * Math.Sin(t);
            hasSpareGauss = true;

            return r * Math.Cos(t);
        }

        public double Poisson(double lambda) {
            if (lambda <= 0) {
                return 0;
            }

            if (lambda > 30) {
                return Math.Max(0, JsMath.Round(lambda + Math.Sqrt(lambda) * Gauss()));
            }

            var limit = Math.Exp(-lambda);
            var k = 0;
            var p = 1.0;

            do {
                k++;
                p *= Next();
            } while (p > limit);

            return k - 1;
        }

        private static uint SplitMix32(ref uint state) {
            state += 0x9e3779b9;

            var z = state;
            z = (z ^ (z >> 16)) * 0x85ebca6b;
            z = (z ^ (z >> 13)) * 0xc2b2ae35;

            return z ^ (z >> 16);
        }
    }
}
