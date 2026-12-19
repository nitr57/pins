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

namespace NINA.Benchmark.StarFields {

    /// <summary>Geometry of the telescope and camera (mm; pixel size in µm). The defaults are CollimationNewt's DEFAULT_SCOPE.</summary>
    internal sealed record ScopeSpec {
        public string Name { get; init; } = "200/1000 Newton";
        public double D { get; init; } = 200;
        public double F { get; init; } = 1000;
        public double SecMinor { get; init; } = 58;
        public double SecOffset { get; init; } = 2.9;
        public double HolderRadius { get; init; }
        public int SpiderVanes { get; init; } = 4;
        public double SpiderWidth { get; init; } = 1.0;
        public double SpiderAngle { get; init; }
        public double TubeRadius { get; init; } = 115;
        public double FocuserRadius { get; init; } = 24;
        public double FocuserLength { get; init; } = 70;

        /// <summary>Secondary (holder axis) to the focal plane along the focuser axis.</summary>
        public double S { get; init; } = 230;

        public double SecPivotHeight { get; init; } = 30;
        public double PrimaryPivotDepth { get; init; } = 20;
        public double Pixel { get; init; } = 3.76;
        public double Bin { get; init; } = 2;
        public double Nx { get; init; } = 6248;
        public double Ny { get; init; } = 4176;
        public double CamRot { get; init; }

        /// <summary>Coma corrector attached to the camera, ideal unless residuals are set.</summary>
        public bool Cc { get; init; } = true;

        public double CcBackfocusErr { get; init; }
        public double CcComaPerMM { get; init; } = -0.03;
        public double CcFieldPerMM { get; init; } = 0.12;
        public double CcResidComa { get; init; }
        public double CcResidField { get; init; }
    }

    /// <summary>Misalignment of the telescope: tilts in rad, decentres and focus in mm.</summary>
    internal sealed record MisalignmentState {
        public double PTiltX { get; init; }
        public double PTiltY { get; init; }
        public double STiltX { get; init; }
        public double STiltY { get; init; }
        public double SecDecX { get; init; }
        public double SecDecY { get; init; }
        public double CamTiltY { get; init; }
        public double CamTiltZ { get; init; }
        public double CamOwnU { get; init; }
        public double CamOwnV { get; init; }
        public double CamDecY { get; init; }
        public double CamDecZ { get; init; }
        public double Focus { get; init; }

        public bool IsZero => Entries().All(entry => entry.Value == 0);

        /// <summary>All fields under their JavaScript names, in the order of CollimationNewt's ZERO_STATE.</summary>
        public IEnumerable<(string Name, double Value)> Entries() {
            yield return ("pTiltX", PTiltX);
            yield return ("pTiltY", PTiltY);
            yield return ("sTiltX", STiltX);
            yield return ("sTiltY", STiltY);
            yield return ("secDecX", SecDecX);
            yield return ("secDecY", SecDecY);
            yield return ("camTiltY", CamTiltY);
            yield return ("camTiltZ", CamTiltZ);
            yield return ("camOwnU", CamOwnU);
            yield return ("camOwnV", CamOwnV);
            yield return ("camDecY", CamDecY);
            yield return ("camDecZ", CamDecZ);
            yield return ("focus", Focus);
        }
    }

    /// <summary>Entrance-pupil sample points in mm.</summary>
    internal sealed record Pupil(double[] X, double[] Y) {
        public int N => X.Length;

        /// <summary>Uniform "sunflower" sampling of a disc of radius r with n points.</summary>
        public static Pupil Sunflower(double r, int n) {
            var x = new double[n];
            var y = new double[n];
            var goldenAngle = Math.PI * (3 - Math.Sqrt(5));

            for (var i = 0; i < n; i++) {
                var radius = r * Math.Sqrt((i + 0.5) / n);
                var angle = i * goldenAngle;
                x[i] = radius * Math.Cos(angle);
                y[i] = radius * Math.Sin(angle);
            }

            return new Pupil(x, y);
        }

        public static Pupil Ring(double r, int n) {
            var x = new double[n];
            var y = new double[n];

            for (var i = 0; i < n; i++) {
                var angle = 2 * Math.PI * i / n;
                x[i] = r * Math.Cos(angle);
                y[i] = r * Math.Sin(angle);
            }

            return new Pupil(x, y);
        }
    }

    /// <summary>Rays of one star on the sensor: positions (mm), in-plane slopes, which rays arrived, and the chief ray.</summary>
    internal sealed record StarTrace(double[] U, double[] V, double[] SU, double[] SV, bool[] Ok, double[] Chief) {
        public int N => U.Length;
    }

    /// <summary>
    /// Exact 3D ray tracer of a Newtonian telescope with misalignments and an ideal coma corrector, port of the parts of
    /// CollimationNewt's optics.js the star-field generator uses. Expressions keep the JavaScript operation order.
    /// </summary>
    /// <remarks>
    /// Telescope frame (mm): z = tube axis, primary vertex at the origin, sky towards +z; x = towards the focuser. The sensor
    /// frame has e_u = +y and e_v = +z for camRot = 0; pixel column = W/2 + u/pix, row = H/2 - v/pix.
    /// </remarks>
    internal sealed class Newtonian {
        private const int Obstruction = 1;
        private const int Vignetting = 2;

        private readonly double[] primaryRotation;
        private readonly double[] primaryPivot;
        private readonly double[] secondaryNormal;
        private readonly double[] secondaryPoint;
        private readonly double[] secondaryCentre;
        private readonly double[] secondaryMajor;
        private readonly double[] secondaryMinor;
        private readonly double secondaryHalfMajor;
        private readonly double secondaryHalfMinor;
        private readonly double[] holderCentre;
        private readonly double spiderZ;
        private readonly double[] cameraPoint;
        private readonly double[] cameraNormal;
        private readonly double[] cameraU;
        private readonly double[] cameraV;
        private readonly (double Cos, double Sin)[] vanes;

        private readonly Lazy<Newtonian> reference;
        private readonly Lazy<double[]> inversePlateScale;

        public Newtonian(ScopeSpec sc, MisalignmentState? st = null) {
            Sc = sc;
            St = st ?? new MisalignmentState();
            reference = new Lazy<Newtonian>(() => St.IsZero ? this : new Newtonian(Sc));
            inversePlateScale = new Lazy<double[]>(ComputeInversePlateScale);

            var zs = Zs;

            // Primary
            primaryRotation = RotationYX(St.PTiltX, St.PTiltY);
            primaryPivot = [0, 0, -sc.PrimaryPivotDepth];
            PVertex = Add(Multiply(primaryRotation, Subtract([0, 0, 0], primaryPivot)), primaryPivot);
            PAxis = Multiply(primaryRotation, [0, 0, 1]);

            // Secondary, rotated about a pivot on the holder axis above the mirror centre
            var secondaryRotation = RotationYX(St.STiltX, St.STiltY);
            double[] pivot = [St.SecDecX, St.SecDecY, zs + sc.SecPivotHeight];
            double[] Tilted(double[] p) => Add(Multiply(secondaryRotation, Subtract(p, pivot)), pivot);
            double[] onAxis = [St.SecDecX, St.SecDecY, zs];
            var offset = sc.SecOffset;
            secondaryPoint = Tilted(onAxis);
            secondaryNormal = Multiply(secondaryRotation, Normalize([1, 0, -1]));
            secondaryCentre = Tilted([onAxis[0] - offset, onAxis[1], onAxis[2] - offset]);
            secondaryMajor = Multiply(secondaryRotation, Normalize([1, 0, 1]));
            secondaryMinor = Multiply(secondaryRotation, [0, 1, 0]);
            secondaryHalfMajor = sc.SecMinor / Math.Sqrt(2);
            secondaryHalfMinor = sc.SecMinor / 2;
            holderCentre = [St.SecDecX, St.SecDecY];
            spiderZ = zs + sc.SecPivotHeight;

            // Camera
            var cameraRotation = RotationZY(St.CamTiltY, St.CamTiltZ);
            cameraPoint = [sc.S + St.Focus, St.CamDecY, zs + St.CamDecZ];
            var normal = Multiply(cameraRotation, [1, 0, 0]);
            var u0 = Multiply(cameraRotation, [0, 1, 0]);
            var v0 = Multiply(cameraRotation, [0, 0, 1]);
            var rotation = sc.CamRot * Math.PI / 180;
            var cosRotation = Math.Cos(rotation);
            var sinRotation = Math.Sin(rotation);
            var u = Add(Scale(u0, cosRotation), Scale(v0, sinRotation));
            var v = Add(Scale(u0, -sinRotation), Scale(v0, cosRotation));

            // Own tilt of the camera: small rotations about its u and v axes
            if (St.CamOwnU != 0 || St.CamOwnV != 0) {
                var ku = u;
                var kv = v;
                normal = Rotate(Rotate(normal, kv, St.CamOwnU), ku, -St.CamOwnV);
                u = Rotate(Rotate(u, kv, St.CamOwnU), ku, -St.CamOwnV);
                v = Rotate(Rotate(v, kv, St.CamOwnU), ku, -St.CamOwnV);
            }

            cameraNormal = normal;
            cameraU = u;
            cameraV = v;

            vanes = new (double, double)[sc.SpiderVanes];

            for (var k = 0; k < sc.SpiderVanes; k++) {
                var angle = (sc.SpiderAngle + k * 360.0 / sc.SpiderVanes) * Math.PI / 180;
                vanes[k] = (Math.Cos(angle), Math.Sin(angle));
            }
        }

        public ScopeSpec Sc { get; }

        public MisalignmentState St { get; }

        public double[] PVertex { get; }

        public double[] PAxis { get; }

        public double Zs => Sc.F - Sc.S;

        public double PixMM => Sc.Pixel * Sc.Bin * 1e-3;

        public double Width => Math.Floor(Sc.Nx / Sc.Bin);

        public double Height => Math.Floor(Sc.Ny / Sc.Bin);

        /// <summary>The perfectly aligned system with the same optics, which the ideal coma corrector is computed from.</summary>
        public Newtonian Reference => reference.Value;

        public Newtonian With(MisalignmentState state) {
            return new Newtonian(Sc, state);
        }

        /// <summary>
        /// Traces one ray from p in unit direction d (travelling down the tube). Flags: 1 = obstruction, 2 = vignetting.
        /// Returns 0 when the ray reaches the sensor (u, v in mm and the in-plane slopes in hit), otherwise where it was lost:
        /// 1 obstruction, 2 primary, 3 secondary, 4 drawtube.
        /// </summary>
        public int TraceFrom(double px, double py, double pz, double dx, double dy, double dz, int flags, Span<double> hit) {
            var sc = Sc;

            if ((flags & Obstruction) != 0) {
                // Spider and holder plane
                var t0 = (spiderZ - pz) / dz;
                var x0 = px + t0 * dx - holderCentre[0];
                var y0 = py + t0 * dy - holderCentre[1];

                if (sc.HolderRadius > 0 && x0 * x0 + y0 * y0 < sc.HolderRadius * sc.HolderRadius) {
                    return 1;
                }

                var halfWidth = sc.SpiderWidth / 2;

                foreach (var (cv, sv) in vanes) {
                    var along = x0 * cv + y0 * sv;
                    var across = -x0 * sv + y0 * cv;

                    if (along > 0 && Math.Abs(across) < halfWidth && along < sc.TubeRadius) {
                        return 1;
                    }
                }

                // Back of the secondary
                var n = secondaryNormal;
                var q = secondaryPoint;
                var dn = dx * n[0] + dy * n[1] + dz * n[2];
                var t1 = ((q[0] - px) * n[0] + (q[1] - py) * n[1] + (q[2] - pz) * n[2]) / dn;

                if (t1 > 0 && SecondaryOutline(px + t1 * dx, py + t1 * dy, pz + t1 * dz) <= 1) {
                    return 1;
                }
            }

            // Primary: paraboloid in its local frame
            var r = primaryRotation;
            var pv = primaryPivot;
            var lx0 = px - pv[0];
            var ly0 = py - pv[1];
            var lz0 = pz - pv[2];
            var lx = r[0] * lx0 + r[3] * ly0 + r[6] * lz0 + pv[0];
            var ly = r[1] * lx0 + r[4] * ly0 + r[7] * lz0 + pv[1];
            var lz = r[2] * lx0 + r[5] * ly0 + r[8] * lz0 + pv[2];
            var ldx = r[0] * dx + r[3] * dy + r[6] * dz;
            var ldy = r[1] * dx + r[4] * dy + r[7] * dz;
            var ldz = r[2] * dx + r[5] * dy + r[8] * dz;
            var f4 = 4 * sc.F;
            var a = ldx * ldx + ldy * ldy;
            var b = 2 * (lx * ldx + ly * ldy) - f4 * ldz;
            var c = lx * lx + ly * ly - f4 * lz;
            double t;

            if (a < 1e-14) {
                t = -c / b;
            } else {
                var discriminant = b * b - 4 * a * c;

                if (discriminant < 0) {
                    return 2;
                }

                var root = -0.5 * (b + (b >= 0 ? 1 : -1) * Math.Sqrt(discriminant));
                var ta = root / a;
                var tb = c / root;
                t = Math.Min(ta > 1e-9 ? ta : double.PositiveInfinity, tb > 1e-9 ? tb : double.PositiveInfinity);

                if (!double.IsFinite(t)) {
                    return 2;
                }
            }

            lx += t * ldx;
            ly += t * ldy;
            lz += t * ldz;

            if ((flags & Vignetting) != 0 && lx * lx + ly * ly > (sc.D / 2) * (sc.D / 2)) {
                return 2;
            }

            var nx = -lx / (2 * sc.F);
            var ny = -ly / (2 * sc.F);
            var nz = 1.0;
            var nl = Math.Sqrt(nx * nx + ny * ny + 1);
            nx /= nl;
            ny /= nl;
            nz /= nl;

            var dd = ldx * nx + ldy * ny + ldz * nz;
            ldx -= 2 * dd * nx;
            ldy -= 2 * dd * ny;
            ldz -= 2 * dd * nz;

            // Back to the telescope frame
            var wx0 = lx - pv[0];
            var wy0 = ly - pv[1];
            var wz0 = lz - pv[2];
            px = r[0] * wx0 + r[1] * wy0 + r[2] * wz0 + pv[0];
            py = r[3] * wx0 + r[4] * wy0 + r[5] * wz0 + pv[1];
            pz = r[6] * wx0 + r[7] * wy0 + r[8] * wz0 + pv[2];
            dx = r[0] * ldx + r[1] * ldy + r[2] * ldz;
            dy = r[3] * ldx + r[4] * ldy + r[5] * ldz;
            dz = r[6] * ldx + r[7] * ldy + r[8] * ldz;

            // Secondary
            {
                var n = secondaryNormal;
                var q = secondaryPoint;
                var dn = dx * n[0] + dy * n[1] + dz * n[2];
                var t1 = ((q[0] - px) * n[0] + (q[1] - py) * n[1] + (q[2] - pz) * n[2]) / dn;

                if (!(t1 > 0)) {
                    return 3;
                }

                px += t1 * dx;
                py += t1 * dy;
                pz += t1 * dz;

                if ((flags & Vignetting) != 0 && SecondaryOutline(px, py, pz) > 1) {
                    return 3;
                }

                var d2 = dx * n[0] + dy * n[1] + dz * n[2];
                dx -= 2 * d2 * n[0];
                dy -= 2 * d2 * n[1];
                dz -= 2 * d2 * n[2];
            }

            // Focuser drawtube: its inner and outer end
            if ((flags & Vignetting) != 0 && dx > 0) {
                var zs = Zs;

                foreach (var xp in (ReadOnlySpan<double>)[sc.TubeRadius, sc.TubeRadius + sc.FocuserLength]) {
                    var tt = (xp - px) / dx;
                    var yy = py + tt * dy;
                    var zz = pz + tt * dz - zs;

                    if (yy * yy + zz * zz > sc.FocuserRadius * sc.FocuserRadius) {
                        return 4;
                    }
                }
            }

            // Sensor
            var cn = cameraNormal;
            var cp = cameraPoint;
            var dnSensor = dx * cn[0] + dy * cn[1] + dz * cn[2];
            var t2 = ((cp[0] - px) * cn[0] + (cp[1] - py) * cn[1] + (cp[2] - pz) * cn[2]) / dnSensor;
            var hx = px + t2 * dx - cp[0];
            var hy = py + t2 * dy - cp[1];
            var hz = pz + t2 * dz - cp[2];
            hit[0] = hx * cameraU[0] + hy * cameraU[1] + hz * cameraU[2];
            hit[1] = hx * cameraV[0] + hy * cameraV[1] + hz * cameraV[2];

            // In-plane slope of the ray, needed to refocus analytically
            var du = dx * cameraU[0] + dy * cameraU[1] + dz * cameraU[2];
            var dv = dx * cameraV[0] + dy * cameraV[1] + dz * cameraV[2];
            hit[2] = du / dnSensor;
            hit[3] = dv / dnSensor;

            return 0;
        }

        /// <summary>Ray from a star in direction u (unit vector towards the star) through the entrance pupil point (px, py).</summary>
        public int TracePupil(double px, double py, double[] u, int flags, Span<double> hit) {
            var length = (Zs + 400) / u[2];

            return TraceFrom(px + u[0] * length, py + u[1] * length, u[2] * length, -u[0], -u[1], -u[2], flags, hit);
        }

        /// <summary>Chief ray through the pupil centre, without obstruction or vignetting: [u, v] in mm.</summary>
        public double[] ImageOf(double[] u) {
            Span<double> hit = stackalloc double[4];
            TracePupil(PVertex[0], PVertex[1], u, 0, hit);

            return [hit[0], hit[1]];
        }

        /// <summary>Direction of the star whose chief ray lands at sensor position q = [u, v] (mm).</summary>
        public double[] DirectionFor(double[] q) {
            var inverse = inversePlateScale.Value;
            var ax = inverse[0] * q[0] + inverse[1] * q[1];
            var ay = inverse[2] * q[0] + inverse[3] * q[1];

            for (var i = 0; i < 4; i++) {
                var image = ImageOf(Normalize([ax, ay, 1]));
                var eu = q[0] - image[0];
                var ev = q[1] - image[1];
                ax += inverse[0] * eu + inverse[1] * ev;
                ay += inverse[2] * eu + inverse[3] * ev;

                if (Math.Abs(eu) + Math.Abs(ev) < 1e-9) {
                    break;
                }
            }

            return Normalize([ax, ay, 1]);
        }

        /// <summary>Traces a bundle of rays for one star; flags as in <see cref="TraceFrom"/>.</summary>
        public StarTrace TraceStar(double[] u, Pupil pupil, int flags = Obstruction | Vignetting) {
            var n = pupil.N;
            var us = new double[n];
            var vs = new double[n];
            var sus = new double[n];
            var svs = new double[n];
            var ok = new bool[n];
            Span<double> hit = stackalloc double[4];

            for (var i = 0; i < n; i++) {
                if (TracePupil(pupil.X[i], pupil.Y[i], u, flags, hit) == 0) {
                    us[i] = hit[0];
                    vs[i] = hit[1];
                    sus[i] = hit[2];
                    svs[i] = hit[3];
                    ok[i] = true;
                }
            }

            var chief = ImageOf(u);

            if (Sc.Cc) {
                ApplyIdealCorrector(chief, pupil, us, vs, ok);
            }

            return new StarTrace(us, vs, sus, svs, ok, chief);
        }

        /// <summary>Image of a star on the axis of the paraboloid: the coma-free point (sensor mm).</summary>
        public double[] ComaFreePoint() {
            var u = PAxis;
            Span<double> hit = stackalloc double[4];
            var length = (Zs + 400) / u[2];
            var p = Add(PVertex, Scale(u, length));
            TraceFrom(p[0], p[1], p[2], u[0] * -1, u[1] * -1, u[2] * -1, 0, hit);

            return [hit[0], hit[1]];
        }

        /// <summary>Best-focus offset (mm along the focuser axis) at sensor position q.</summary>
        public double BestFocusAt(double[] q, Pupil? ring = null) {
            var u = DirectionFor(q);
            var trace = TraceStar(u, ring ?? Pupil.Ring(Sc.D / 2 * 0.75, 24), flags: 0);
            double mu = 0, mv = 0, msu = 0, msv = 0;
            var n = 0;

            for (var i = 0; i < trace.N; i++) {
                if (trace.Ok[i]) {
                    mu += trace.U[i];
                    mv += trace.V[i];
                    msu += trace.SU[i];
                    msv += trace.SV[i];
                    n++;
                }
            }

            mu /= n;
            mv /= n;
            msu /= n;
            msv /= n;

            double numerator = 0, denominator = 0;

            for (var i = 0; i < trace.N; i++) {
                if (trace.Ok[i]) {
                    double a = trace.U[i] - mu, b = trace.V[i] - mv, c = trace.SU[i] - msu, d = trace.SV[i] - msv;
                    numerator += a * c + b * d;
                    denominator += c * c + d * d;
                }
            }

            // Positions move by slope * dn when the sensor moves by dn along its normal
            return St.Focus - numerator / denominator;
        }

        /// <summary>Tilt (rad, per sensor axis) of the best-focus plane fitted over 80 % of the sensor on a 5 x 5 grid.</summary>
        public double[] FocalPlaneTilt() {
            const double fraction = 0.8;
            const int n = 5;
            var w = Width * PixMM / 2 * fraction;
            var h = Height * PixMM / 2 * fraction;
            var ring = Pupil.Ring(Sc.D / 2 * 0.75, 24);
            var rows = new List<double[]>();
            var rhs = new List<double>();

            for (var i = 0; i < n; i++) {
                for (var j = 0; j < n; j++) {
                    double[] q = [-w + 2 * w * i / (n - 1), -h + 2 * h * j / (n - 1)];
                    rows.Add([1, q[0], q[1], q[0] * q[0] + q[1] * q[1]]);
                    rhs.Add(BestFocusAt(q, ring));
                }
            }

            var solution = LeastSquares(rows, rhs);

            return [solution[1], solution[2]];
        }

        /// <summary>Small dense least squares through the normal equations.</summary>
        public static double[] LeastSquares(List<double[]> rows, List<double> rhs) {
            var m = rows[0].Length;
            var a = new double[m][];
            var b = new double[m];

            for (var i = 0; i < m; i++) {
                a[i] = new double[m];
            }

            for (var k = 0; k < rows.Count; k++) {
                const double w = 1;
                var row = rows[k];

                for (var i = 0; i < m; i++) {
                    b[i] += w * row[i] * rhs[k];

                    for (var j = 0; j < m; j++) {
                        a[i][j] += w * row[i] * row[j];
                    }
                }
            }

            return Solve(a, b);
        }

        /// <summary>Gaussian elimination with partial pivoting; a singular system yields non-finite unknowns instead of throwing.</summary>
        public static double[] Solve(double[][] a, double[] b) {
            var n = b.Length;
            var m = a.Select(row => (double[])row.Clone()).ToArray();
            var x = (double[])b.Clone();

            for (var c = 0; c < n; c++) {
                var p = c;

                for (var r = c + 1; r < n; r++) {
                    if (Math.Abs(m[r][c]) > Math.Abs(m[p][c])) {
                        p = r;
                    }
                }

                (m[c], m[p]) = (m[p], m[c]);
                (x[c], x[p]) = (x[p], x[c]);

                var pivot = m[c][c];

                if (Math.Abs(pivot) < 1e-300) {
                    continue;
                }

                for (var r = c + 1; r < n; r++) {
                    var factor = m[r][c] / pivot;

                    if (factor == 0) {
                        continue;
                    }

                    for (var k = c; k < n; k++) {
                        m[r][k] -= factor * m[c][k];
                    }

                    x[r] -= factor * x[c];
                }
            }

            for (var c = n - 1; c >= 0; c--) {
                var s = x[c];

                for (var k = c + 1; k < n; k++) {
                    s -= m[c][k] * x[k];
                }

                x[c] = s / m[c][c];
            }

            return x;
        }

        public static double[] Normalize(double[] a) {
            var length = JsMath.Hypot(a[0], a[1], a[2]);

            return [a[0] / length, a[1] / length, a[2] / length];
        }

        // The ideal corrector removes exactly the aberrations the aligned system has at the same sensor position; a
        // residual leaves the coma part (quadratic in the pupil) and the field part (linear). Misalignment effects remain.
        private void ApplyIdealCorrector(double[] chief, Pupil pupil, double[] us, double[] vs, bool[] ok) {
            var aligned = Reference;
            var uref = aligned.DirectionFor(chief);
            var c0 = aligned.ImageOf(uref);
            var residualComa = Sc.CcResidComa + Sc.CcComaPerMM * Sc.CcBackfocusErr;
            var residualField = Sc.CcResidField + Sc.CcFieldPerMM * Sc.CcBackfocusErr;
            var a = Sc.D / 2;
            var poly = residualComa != 0 || residualField != 0 ? CorrectorPolynomial(aligned, uref, c0) : null;
            Span<double> hit = stackalloc double[4];

            for (var i = 0; i < pupil.N; i++) {
                if (!ok[i]) {
                    continue;
                }

                aligned.TracePupil(pupil.X[i], pupil.Y[i], uref, 0, hit);

                var eu = hit[0] - c0[0];
                var ev = hit[1] - c0[1];

                if (poly != null) {
                    var x = pupil.X[i] / a;
                    var y = pupil.Y[i] / a;
                    double lin0 = x, lin1 = y, quad0 = x * x, quad1 = x * y, quad2 = y * y;

                    for (var c = 0; c < 2; c++) {
                        var p = poly[c];
                        var linear = p[1] * lin0 + p[2] * lin1;
                        var quadratic = p[3] * quad0 + p[4] * quad1 + p[5] * quad2;
                        var keep = residualField * linear + residualComa * quadratic;

                        if (c == 0) {
                            eu -= keep;
                        } else {
                            ev -= keep;
                        }
                    }
                }

                us[i] -= eu;
                vs[i] -= ev;
            }
        }

        // Transverse aberrations of the aligned system at one field point as e(x, y) = p0 + p1 x + p2 y + p3 x² + p4 xy + p5 y²
        // per sensor component, with the pupil normalised to the unit disc.
        private double[][] CorrectorPolynomial(Newtonian aligned, double[] uref, double[] c0) {
            var a = Sc.D / 2;
            Span<double> hit = stackalloc double[4];
            var rows = new List<double[]>();
            var ru = new List<double>();
            var rv = new List<double>();

            for (var i = 0; i < 9; i++) {
                for (var j = 0; j < 9; j++) {
                    var x = -1 + 2.0 * i / 8;
                    var y = -1 + 2.0 * j / 8;

                    if (x * x + y * y > 1) {
                        continue;
                    }

                    aligned.TracePupil(x * a * 0.999, y * a * 0.999, uref, 0, hit);
                    rows.Add([1, x, y, x * x, x * y, y * y]);
                    ru.Add(hit[0] - c0[0]);
                    rv.Add(hit[1] - c0[1]);
                }
            }

            return [LeastSquares(rows, ru), LeastSquares(rows, rv)];
        }

        // Plate scale of the aligned system (mm on the sensor per rad of star direction), inverted
        private double[] ComputeInversePlateScale() {
            var aligned = Reference;
            const double h = 1e-4;
            var q0 = aligned.ImageOf([0, 0, 1]);
            var qx = aligned.ImageOf(Normalize([h, 0, 1]));
            var qy = aligned.ImageOf(Normalize([0, h, 1]));
            double[] m = [(qx[0] - q0[0]) / h, (qy[0] - q0[0]) / h, (qx[1] - q0[1]) / h, (qy[1] - q0[1]) / h];
            var determinant = m[0] * m[3] - m[1] * m[2];

            return [m[3] / determinant, -m[1] / determinant, -m[2] / determinant, m[0] / determinant];
        }

        private double SecondaryOutline(double x, double y, double z) {
            var ex = x - secondaryCentre[0];
            var ey = y - secondaryCentre[1];
            var ez = z - secondaryCentre[2];
            var a1 = ex * secondaryMajor[0] + ey * secondaryMajor[1] + ez * secondaryMajor[2];
            var b1 = ex * secondaryMinor[0] + ey * secondaryMinor[1] + ez * secondaryMinor[2];

            return (a1 * a1) / (secondaryHalfMajor * secondaryHalfMajor) + (b1 * b1) / (secondaryHalfMinor * secondaryHalfMinor);
        }

        // R = Ry(ay) * Rx(ax), row major
        private static double[] RotationYX(double ax, double ay) {
            double cx = Math.Cos(ax), sx = Math.Sin(ax), cy = Math.Cos(ay), sy = Math.Sin(ay);

            return [cy, sy * sx, sy * cx, 0, cx, -sx, -sy, cy * sx, cy * cx];
        }

        // R = Rz(az) * Ry(ay), row major
        private static double[] RotationZY(double ay, double az) {
            double cy = Math.Cos(ay), sy = Math.Sin(ay), cz = Math.Cos(az), sz = Math.Sin(az);

            return [cz * cy, -sz, cz * sy, sz * cy, cz, sz * sy, -sy, 0, cy];
        }

        // Rodrigues rotation of v about the unit axis k by angle a
        private static double[] Rotate(double[] v, double[] k, double a) {
            double c = Math.Cos(a), s = Math.Sin(a), kv = Dot(k, v);
            double[] kx = [k[1] * v[2] - k[2] * v[1], k[2] * v[0] - k[0] * v[2], k[0] * v[1] - k[1] * v[0]];

            return Add(Add(Scale(v, c), Scale(kx, s)), Scale(k, kv * (1 - c)));
        }

        private static double[] Multiply(double[] r, double[] v) {
            return [r[0] * v[0] + r[1] * v[1] + r[2] * v[2], r[3] * v[0] + r[4] * v[1] + r[5] * v[2], r[6] * v[0] + r[7] * v[1] + r[8] * v[2]];
        }

        private static double[] Subtract(double[] a, double[] b) {
            return [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
        }

        private static double[] Add(double[] a, double[] b) {
            return [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
        }

        private static double[] Scale(double[] a, double k) {
            return [a[0] * k, a[1] * k, a[2] * k];
        }

        private static double Dot(double[] a, double[] b) {
            return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        }
    }
}
