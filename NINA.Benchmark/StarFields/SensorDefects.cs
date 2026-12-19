#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

namespace NINA.Benchmark.StarFields {

    /// <summary>
    /// Sensor defects of the defects variant: isolated hot pixels, adjacent hot pairs and cold pixels that never touch each
    /// other, one hot column and a linear sky gradient.
    /// </summary>
    internal sealed class SensorDefects {
        public const int HotColumnExcessAdu = 1200;
        public const double GradientAmplitude = 0.12;
        public const string GradientFormula = "sky * (1 + amplitude * ((x - W/2) cos(angle) + (y - H/2) sin(angle)) / (diagonal/2))";

        private SensorDefects(uint seed) {
            Seed = seed;
        }

        public uint Seed { get; }

        public List<int[]> Hot { get; } = [];

        public List<int[][]> HotPairs { get; } = [];

        public List<int[]> Cold { get; } = [];

        public int HotColumnX { get; private set; }

        public double Amplitude => GradientAmplitude;

        public double AngleDeg { get; private set; }

        public double Cos { get; private set; }

        public double Sin { get; private set; }

        /// <summary>Final values of the hot and cold pixels by row-major pixel index, ascending.</summary>
        public List<(long Index, int Value)> Overrides { get; } = [];

        public static SensorDefects Create(SensorSpec sensor, int typeIndex, double skyAdu) {
            var defects = new SensorDefects(StarFieldRandom.SeedOf(3, sensor.Mp, typeIndex));
            var random = new StarFieldRandom(defects.Seed);
            var megapixels = (double)sensor.W * sensor.H / 1e6;
            var used = new HashSet<long>();
            int w = sensor.W, h = sensor.H;

            bool IsFree(int x, int y) {
                for (var dy = -1; dy <= 1; dy++) {
                    for (var dx = -1; dx <= 1; dx++) {
                        if (used.Contains((long)(y + dy) * w + x + dx)) {
                            return false;
                        }
                    }
                }

                return true;
            }

            (int X, int Y) Free() {
                while (true) {
                    var x = (int)Math.Floor(random.Uniform(2, w - 2));
                    var y = (int)Math.Floor(random.Uniform(2, h - 2));

                    if (IsFree(x, y)) {
                        return (x, y);
                    }
                }
            }

            int HotValue() {
                return random.Next() < 0.1
                    ? Camera.AdcMax
                    : (int)JsMath.Round(2000 + (Camera.AdcMax - 2000) * Math.Pow(random.Next(), 3));
            }

            for (var i = 0; i < JsMath.Round(20 * megapixels); i++) {
                var (x, y) = Free();
                used.Add((long)y * w + x);
                defects.Hot.Add([x, y, HotValue()]);
            }

            for (var i = 0; i < JsMath.Round(2 * megapixels); i++) {
                var (x, y) = Free();
                var (dx, dy) = random.Next() < 0.5 ? (1, 0) : (0, 1);

                // Keep every defect group apart from the others
                if (!IsFree(x + dx, y + dy)) {
                    i--;

                    continue;
                }

                used.Add((long)y * w + x);
                used.Add((long)(y + dy) * w + x + dx);
                int[] first = [x, y, HotValue()];
                int[] second = [x + dx, y + dy, HotValue()];
                defects.HotPairs.Add([first, second]);
            }

            for (var i = 0; i < JsMath.Round(5 * megapixels); i++) {
                var (x, y) = Free();
                used.Add((long)y * w + x);
                defects.Cold.Add([x, y, random.Next() < 0.2 ? 0 : (int)JsMath.Round(random.Uniform(0, 0.3) * (Camera.Offset + skyAdu))]);
            }

            defects.HotColumnX = (int)Math.Floor(random.Uniform(0.2, 0.8) * w);

            var angle = random.Uniform(0, 2 * Math.PI);
            defects.AngleDeg = JsMath.RoundTo(angle * 180 / Math.PI, 2);
            defects.Cos = Math.Cos(angle);
            defects.Sin = Math.Sin(angle);

            var pixels = defects.Hot.Concat(defects.HotPairs.SelectMany(pair => pair)).Concat(defects.Cold);
            defects.Overrides.AddRange(pixels.Select(p => ((long)p[1] * w + p[0], p[2])).OrderBy(p => p.Item1));

            return defects;
        }
    }
}
