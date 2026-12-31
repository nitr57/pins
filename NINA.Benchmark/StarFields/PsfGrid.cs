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
    /// Model PSF metrics on a 9 x 6 or 9 x 7 node grid spanning the full frame, and their bilinear interpolation: the field map an
    /// Aberration Inspector should recover.
    /// </summary>
    internal sealed class PsfGrid {
        private readonly SensorSpec sensor;
        private readonly double[] hfr;
        private readonly double[] fwhm;
        private readonly double[] ecc;

        private PsfGrid(SensorSpec sensor, int nx, int ny) {
            this.sensor = sensor;
            Nx = nx;
            Ny = ny;
            hfr = new double[nx * ny];
            fwhm = new double[nx * ny];
            ecc = new double[nx * ny];
        }

        public int Nx { get; }

        public int Ny { get; }

        /// <summary>The sidecar nodes, values rounded as written.</summary>
        public List<JsonFields> Nodes { get; } = [];

        public static PsfGrid Compute(Newtonian scope, SensorSpec sensor, int nx, ParallelOptions parallel) {
            var ny = (int)Math.Max(3, JsMath.Round(nx * (double)sensor.H / sensor.W));
            var grid = new PsfGrid(sensor, nx, ny);
            var metrics = new PsfMetrics[nx * ny];

            Parallel.For(0, nx * ny, parallel, index => {
                var (x, y) = grid.NodePosition(index);
                metrics[index] = StarRendering.PsfAt(scope, sensor, x, y);
            });

            for (var index = 0; index < metrics.Length; index++) {
                var (x, y) = grid.NodePosition(index);
                var p = metrics[index];
                grid.hfr[index] = JsMath.RoundTo(p.Hfr, 3);
                grid.fwhm[index] = JsMath.RoundTo(p.Fwhm, 3);
                grid.ecc[index] = JsMath.RoundTo(p.Ecc, 3);
                grid.Nodes.Add(new JsonFields {
                    { "x", JsMath.RoundTo(x, 1) },
                    { "y", JsMath.RoundTo(y, 1) },
                    { "hfr", grid.hfr[index] },
                    { "fwhm", grid.fwhm[index] },
                    { "ecc", grid.ecc[index] },
                    { "throughput", JsMath.RoundTo(p.Throughput, 3) },
                });
            }

            return grid;
        }

        /// <summary>Bilinear interpolation of the rounded node metrics at pixel (x, y).</summary>
        public (double Hfr, double Fwhm, double Ecc) At(double x, double y) {
            var gx = Math.Min(Nx - 1.000001, Math.Max(0, x / (sensor.W - 1) * (Nx - 1)));
            var gy = Math.Min(Ny - 1.000001, Math.Max(0, y / (sensor.H - 1) * (Ny - 1)));
            var i = (int)Math.Floor(gx);
            var j = (int)Math.Floor(gy);
            var fx = gx - i;
            var fy = gy - j;

            double Interpolate(double[] values) {
                return values[j * Nx + i] * (1 - fx) * (1 - fy)
                    + values[j * Nx + i + 1] * fx * (1 - fy)
                    + values[(j + 1) * Nx + i] * (1 - fx) * fy
                    + values[(j + 1) * Nx + i + 1] * fx * fy;
            }

            return (Interpolate(hfr), Interpolate(fwhm), Interpolate(ecc));
        }

        private (double X, double Y) NodePosition(int index) {
            var i = index % Nx;
            var j = index / Nx;

            return ((double)i / (Nx - 1) * (sensor.W - 1), (double)j / (Ny - 1) * (sensor.H - 1));
        }
    }
}
