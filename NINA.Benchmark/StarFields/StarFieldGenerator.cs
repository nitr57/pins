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

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NINA.Benchmark.StarFields {

    /// <summary>A sensor of the reference set; pixel coordinates are 0-based with pixel centres at integers, y = stored row.</summary>
    internal sealed record SensorSpec(int Mp, string Name, int W, int H, double Pix, string? Note = null, string? Instrume = null, bool Synthetic = false) {

        public string Instrument => Instrume ?? Name;

        /// <summary>Pixel position to sensor mm in the CollimationNewt frame.</summary>
        public double[] ToMM(double x, double y) {
            return [(x + 0.5 - W / 2.0) * Pix * 1e-3, (H / 2.0 - y - 0.5) * Pix * 1e-3];
        }

        public double[] ToPx(double[] q) {
            return [W / 2.0 + q[0] / (Pix * 1e-3) - 0.5, H / 2.0 - q[1] / (Pix * 1e-3) - 0.5];
        }
    }

    /// <summary>Camera and sky model. The ADC (not the full well) clips, so saturated stars read exactly 65535.</summary>
    internal static class Camera {
        public const double Gain = 0.75;
        public const double Offset = 300;
        public const double ReadNoise = 3.0;
        public const double FullWell = 51000;
        public const int AdcMax = 65535;

        /// <summary>Mono sky background in e-/px; the exposure time is derived from it.</summary>
        public const double SkyE = 450;

        /// <summary>Peak transmission of the Bayer filters.</summary>
        public const double BayerTransmission = 0.9;

        /// <summary>Colour of a light-polluted sky as fractions of the mono sky.</summary>
        public static readonly double[] SkyRgb = [0.40, 0.37, 0.23];
    }

    /// <summary>
    /// Synthetic 16-bit FITS star fields with JSON ground-truth sidecars, a C# port of the JavaScript generator of the reference set.
    /// The same arguments give byte-identical files on every run and with any thread count.
    /// </summary>
    internal static class StarFieldGenerator {
        public static readonly SensorSpec[] Sensors = [
            new(10, "IMX294", 4144, 2822, 4.63, Note: "ZWO ASI294MC Pro; mono twin ASI294MM (IMX492) in its default 2x2 mode"),
            new(20, "IMX183", 5496, 3672, 2.4),
            new(26, "IMX571", 6248, 4176, 3.76),
            new(40, "IMX094", 7376, 4938, 4.88, Note: "QHY367C Pro (36.4 MP)"),
            new(50, "KAF-50100", 8176, 6132, 6.0),
            new(60, "IMX455", 9576, 6388, 3.76),
            new(80, "SYN80", 10336, 7752, 3.76, Note: "no astro camera sensor found between 66 and 102 MP: synthetic 4:3 sensor with 3.76 um pixels", Instrume: "Synthetic 80MP 4:3 3.76um", Synthetic: true),
            new(100, "IMX461", 11664, 8750, 3.76),
            new(120, "Canon120MXS", 13272, 9176, 2.2, Instrume: "Canon 120MXS"),
        ];

        public static readonly string[] Variants = ["focused", "defects", "defocus", "coma", "tilt"];
        public static readonly string[] Types = ["mono", "osc"];

        /// <summary>The focus series: only on request, so the default set stays the same.</summary>
        public const string FocusVariant = "focus";

        // focus: frames at focuser positions FocusCentre + k * FocusStepSize, k = -FocusSteps..FocusSteps. One step changes the
        // geometric blur diameter by FocusStepBlurPx, and the best focus lies FocusOffsetSteps above the centre frame, between
        // two frames as in a real run. The built-in autofocus starts at the centre and moves 4 steps out by default, and further
        // when its curve needs more points on one side, so the series reaches 6 steps to either side.
        public const int FocusSteps = 6;
        public const int FocusCentre = 10000;
        public const int FocusStepSize = 100;
        public const double FocusStepBlurPx = 5;
        public const double FocusOffsetSteps = 0.3;

        /// <summary>200/750 f/3.75 Newtonian with a 70 mm secondary, 3" focuser and ideal coma corrector, unbinned.</summary>
        public static readonly ScopeSpec Scope = new() {
            Name = "200/750 f/3.75 Newtonian, 70 mm secondary, 3\" focuser, ideal coma corrector",
            F = 750,
            SecMinor = 70,
            SecOffset = 4.7,
            S = 210,
            Bin = 1,
            FocuserRadius = 36,
        };

        private const int StarsPerMp = 400;
        private const double FluxMin = 200;
        private const double FluxMax = 280000;

        // N(<m) ~ 10^(0.35 m)
        private const double CountSlope = 0.35;
        private const double Ln10 = 2.302585092994046;

        // defocus: geometric donut diameter; tilt: geometric blur diameter at the soft corner
        private const double DonutPx = 20;
        private const double TiltBlurPx = 12;

        // coma: the corrector residual gives ComaCornerPx of tangential coma at the corner; the primary tilt moves the
        // minimum-coma point by ComaShift x half-diagonal towards ComaDirection (sensor u, v)
        private const double ComaCornerPx = 10;
        private const double ComaShift = 0.25;
        private static readonly double[] ComaDirection = [0.8, -0.6];

        // defects: saturated stars, flux in units of FluxMax
        private static readonly double[] Boost = [10, 16, 25, 40, 60, 100];
        private const int GridNx = 9;

        // CollimationNewt photometry (render.js CAMERA_DEFAULT)
        private const double QuantumEfficiency = 0.8;
        private const double SkyMag = 19.5;
        private const double ZeroPoint = 1.0e10;

        private const string Coordinates = "0-based pixel indices; the centre of pixel (i, j) is at x = i, y = j; y = row index in stored (file) order, first row = top (ROWORDER TOP-DOWN)";

        public static void Generate(string output, IReadOnlyCollection<int> sizes, IReadOnlyCollection<string> variants, IReadOnlyCollection<string> types, int threads) {
            Directory.CreateDirectory(output);

            var parallel = new ParallelOptions { MaxDegreeOfParallelism = threads };
            var watch = Stopwatch.StartNew();

            foreach (var sensor in Sensors.Where(s => sizes.Contains(s.Mp))) {
                GenerateSize(sensor, variants, types, Create, parallel);
            }

            Console.WriteLine($"all done in {watch.Elapsed.TotalMinutes.ToString("F1", CultureInfo.InvariantCulture)} min");
            StarFieldReadme.Write(output);

            Stream Create(string name) {
                return new FileStream(Path.Combine(output, name), FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
            }
        }

        /// <summary>Writes the frames of one sensor; <paramref name="create"/> opens the output for a file name.</summary>
        internal static void GenerateSize(
            SensorSpec sensor,
            IReadOnlyCollection<string> variants,
            IReadOnlyCollection<string> types,
            Func<string, Stream> create,
            ParallelOptions parallel) {
            var watch = Stopwatch.StartNew();
            var (stars, starSeed) = MakeStars(sensor);
            var probe = new Newtonian(Scope with { Nx = sensor.W, Ny = sensor.H, Pixel = sensor.Pix });
            var exptime = Camera.SkyE / SkyPerPixel(probe, 1);

            // Photons of a magnitude-0 star in this exposure
            var zeroPoint = PhotonsPerSecond(probe, 0) * exptime;
            var imageMono = new float[sensor.W * sensor.H];
            var imageOsc = new float[sensor.W * sensor.H];
            var passes = new[] { "focused", "defocus", "coma", "tilt" }
                .Where(p => variants.Contains(p) || (p == "focused" && variants.Contains("defects")))
                .Select(p => (Pass: p, FocusStep: 0))
                .ToList();
            var boostIds = BoostedStars(sensor, stars);

            if (variants.Contains(FocusVariant)) {
                passes.AddRange(Enumerable.Range(-FocusSteps, 2 * FocusSteps + 1).Select(step => (FocusVariant, step)));
            }

            Console.WriteLine($"{sensor.Mp} MP {sensor.Name} {sensor.W}x{sensor.H}: {stars.Length} stars, exptime {exptime.ToString("F1", CultureInfo.InvariantCulture)} s");

            foreach (var (pass, focusStep) in passes) {
                var passWatch = Stopwatch.StartNew();
                var (scope, optics) = BuildScope(sensor, pass, focusStep);
                var grid = PsfGrid.Compute(scope, sensor, GridNx, parallel);
                Array.Clear(imageMono);
                Array.Clear(imageOsc);

                var (records, kept) = RenderStars(
                    scope,
                    sensor,
                    stars,
                    imageMono,
                    imageOsc,
                    pass == "focused" ? boostIds : new OrderedDictionary<int, double>(),
                    parallel);
                var renderSeconds = passWatch.Elapsed.TotalSeconds;
                var outputVariants = pass == "focused" ? new[] { "focused", "defects" }.Where(variants.Contains).ToArray() : [pass];
                int? focuserPosition = pass == FocusVariant ? FocusCentre + focusStep * FocusStepSize : null;

                foreach (var variant in outputVariants) {
                    if (variant == "defects") {
                        AddBoostedStars(sensor, stars, boostIds, kept, records, imageMono, imageOsc);
                    }

                    for (var typeIndex = 0; typeIndex < Types.Length; typeIndex++) {
                        var type = Types[typeIndex];

                        if (!types.Contains(type)) {
                            continue;
                        }

                        // The focus series draws its noise from its own seed domain, one seed per frame
                        var noiseSeed = focuserPosition != null
                            ? StarFieldRandom.SeedOf(5, sensor.Mp, typeIndex, focusStep + FocusSteps)
                            : StarFieldRandom.SeedOf(2, sensor.Mp, typeIndex, Array.IndexOf(Variants, variant == "defects" ? "focused" : variant));
                        var frame = new FrameRequest(
                            sensor,
                            type,
                            typeIndex,
                            variant,
                            focuserPosition,
                            noiseSeed,
                            starSeed,
                            exptime,
                            zeroPoint,
                            optics,
                            grid,
                            stars,
                            records,
                            boostIds);
                        WriteFrame(frame, type == "mono" ? imageMono : imageOsc, create, parallel);
                    }
                }

                var passName = focuserPosition != null ? $"{pass} {focuserPosition}" : pass;
                var render = renderSeconds.ToString("F1", CultureInfo.InvariantCulture);
                var total = passWatch.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture);
                Console.WriteLine($"  pass {passName}: render {render} s, total {total} s");
            }

            Console.WriteLine($"  {sensor.Mp} MP done in {watch.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s");
        }

        // ---------- scene ----------

        internal static (Star[] Stars, uint Seed) MakeStars(SensorSpec sensor) {
            var seed = StarFieldRandom.SeedOf(1, sensor.Mp);
            var random = new StarFieldRandom(seed);
            var n = (int)JsMath.Round(StarsPerMp * (double)sensor.W * sensor.H / 1e6);
            var k = CountSlope * Ln10;
            var dm = 2.5 * Math.Log10(FluxMax / FluxMin);
            var stars = new Star[n];

            for (var id = 0; id < n; id++) {
                var x = random.Uniform(-0.5, sensor.W - 0.5);
                var y = random.Uniform(-0.5, sensor.H - 0.5);

                // Magnitudes below the brightest star
                var m = Math.Log(1 + random.Next() * (Math.Exp(k * dm) - 1)) / k;
                var bv = Math.Min(2.0, Math.Max(-0.25, 0.75 + 0.35 * random.Gauss()));
                stars[id] = new Star(id, x, y, FluxMax * Math.Pow(10, -0.4 * m), bv, RgbWeights(bv));
            }

            return (stars, seed);
        }

        /// <summary>Photon fractions in R, G, B for a black body with the temperature of colour index B-V (Ballesteros 2012).</summary>
        internal static double[] RgbWeights(double bv) {
            var temperature = 4600 * (1 / (0.92 * bv + 1.7) + 1 / (0.92 * bv + 0.62));
            var p = new[] { 615e-9, 540e-9, 465e-9 }.Select(l => Math.Pow(l, -4) / Expm1(0.014388 / (l * temperature))).ToArray();
            var sum = p[0] + p[1] + p[2];

            return [p[0] / sum, p[1] / sum, p[2] / sum];
        }

        // shortcut: exp(x) - 1 instead of a true expm1; the arguments here are 1.5 to 15, where the two agree to the last bit or two.
        private static double Expm1(double x) {
            return Math.Exp(x) - 1;
        }

        // A few inner stars of the defects variant, brightened to FluxMax times Boost; the order is the boost order
        private static OrderedDictionary<int, double> BoostedStars(SensorSpec sensor, Star[] stars) {
            var random = new StarFieldRandom(StarFieldRandom.SeedOf(4, sensor.Mp));
            var inner = stars.Where(s => s.X > 0.1 * sensor.W && s.X < 0.9 * sensor.W && s.Y > 0.1 * sensor.H && s.Y < 0.9 * sensor.H).ToArray();
            var boosted = new OrderedDictionary<int, double>();

            while (boosted.Count < Boost.Length) {
                var star = inner[(int)Math.Floor(random.Next() * inner.Length)];
                boosted.TryAdd(star.Id, Boost[boosted.Count]);
            }

            return boosted;
        }

        // ---------- photometry (CollimationNewt render.js) ----------

        private static double PhotonsPerSecond(Newtonian scope, double mag) {
            var radius = scope.Sc.D / 2e3;
            var area = Math.PI * (radius * radius);

            return ZeroPoint * area * QuantumEfficiency * Math.Pow(10, -0.4 * mag);
        }

        private static double SkyPerPixel(Newtonian scope, double expTime) {
            var sc = scope.Sc;
            var pixArc = 206265 * scope.PixMM / sc.F;
            var radius = sc.D / 2e3;
            var obstruction = sc.SecMinor / sc.D;
            var area = Math.PI * (radius * radius) * (1 - (obstruction * obstruction));

            return ZeroPoint * area * QuantumEfficiency * Math.Pow(10, -0.4 * SkyMag) * pixArc * pixArc * expTime;
        }

        // ---------- optics ----------

        private static (Newtonian Scope, JsonFields Optics) BuildScope(SensorSpec sensor, string variant, int focusStep) {
            var sc = Scope with { Nx = sensor.W, Ny = sensor.H, Pixel = sensor.Pix };
            var fRatio = sc.F / sc.D;
            var pixMM = sensor.Pix * 1e-3;
            Newtonian scope;
            var info = new JsonFields();

            static Newtonian FocusAtCentre(Newtonian s) {
                return s.With(s.St with { Focus = s.BestFocusAt([0, 0]) });
            }

            switch (variant) {
                case "focused":
                    scope = FocusAtCentre(new Newtonian(sc));
                    break;

                case "defocus": {
                    var f0 = new Newtonian(sc).BestFocusAt([0, 0]);
                    scope = new Newtonian(sc, new MisalignmentState { Focus = f0 + DonutPx * pixMM * fRatio });
                    info.Add("donutDiameterPx", DonutPx);
                    info.Add("defocusMm", JsMath.RoundTo(DonutPx * pixMM * fRatio, 4));
                    info.Add("side", "extra-focal");
                    break;
                }

                case FocusVariant: {
                    // A higher focuser position moves the sensor outwards (extra-focal), as on most focusers
                    var f0 = new Newtonian(sc).BestFocusAt([0, 0]);
                    var stepMm = FocusStepBlurPx * pixMM * fRatio;
                    var defocusMm = (focusStep - FocusOffsetSteps) * stepMm;
                    scope = new Newtonian(sc, new MisalignmentState { Focus = f0 + defocusMm });
                    info.Add("focuser", new JsonFields {
                        { "position", FocusCentre + focusStep * FocusStepSize },
                        { "stepSize", FocusStepSize },
                        { "bestFocusPosition", FocusCentre + FocusOffsetSteps * FocusStepSize },
                        { "stepUm", JsMath.RoundTo(stepMm * 1e3, 3) },
                    });
                    info.Add("defocusMm", JsMath.RoundTo(defocusMm, 4));
                    info.Add("blurDiameterPx", JsMath.RoundTo(Math.Abs(focusStep - FocusOffsetSteps) * FocusStepBlurPx, 2));
                    info.Add("side", defocusMm > 0 ? "extra-focal" : "intra-focal");
                    break;
                }

                case "coma": {
                    // With an ideal corrector the total coma is ~ k (rho q - C): zero at q = C / rho, growing linearly outwards
                    var h = JsMath.Hypot(sensor.W, sensor.H) / 2 * pixMM;
                    var rho = ComaCornerPx * pixMM / (3 * h / (16 * fRatio * fRatio));

                    // Coma-free point offset C (mm)
                    var want = ComaShift * h * rho;
                    Newtonian Tilt(double k) {
                        return new(
                            sc with { CcResidComa = rho },
                            new MisalignmentState { PTiltX = k * ComaDirection[0], PTiltY = k * ComaDirection[1] });
                    }

                    // C is linear in the tilt
                    var c0 = Tilt(1e-3).ComaFreePoint();
                    var k = 1e-3 * want / JsMath.Hypot(c0[0], c0[1]);
                    scope = FocusAtCentre(Tilt(k));

                    var c = scope.ComaFreePoint();
                    info.Add("primaryTiltRad", new[] { JsMath.RoundTo(k * ComaDirection[0], 7), JsMath.RoundTo(k * ComaDirection[1], 7) });
                    info.Add("cornerComaPx", ComaCornerPx);
                    info.Add("minComaPointPx", sensor.ToPx([c[0] / rho, c[1] / rho]).Select(v => JsMath.RoundTo(v, 1)).ToArray());
                    break;
                }

                case "tilt": {
                    (string Name, double[] Q)[] corners = [
                        ("tl", sensor.ToMM(-0.5, -0.5)),
                        ("br", sensor.ToMM(sensor.W - 0.5, sensor.H - 0.5)),
                        ("tr", sensor.ToMM(sensor.W - 0.5, -0.5)),
                        ("bl", sensor.ToMM(-0.5, sensor.H - 0.5)),
                    ];
                    var topLeft = corners[0].Q;
                    var bottomRight = corners[1].Q;
                    var diagonal = JsMath.Hypot(sensor.W, sensor.H) * pixMM;
                    var want = TiltBlurPx * pixMM * fRatio;

                    // Gradient perpendicular to the TR-BL diagonal, so TR and BL get the same focus
                    Newtonian Make(double th, double su, double sv) {
                        return new(sc, new MisalignmentState {
                            CamOwnU = su * th * sensor.H * pixMM / diagonal,
                            CamOwnV = sv * th * sensor.W * pixMM / diagonal,
                        });
                    }

                    // Pick the sign combination that tilts the focal plane along the TL-BR diagonal
                    (double Su, double Sv, double D)? best = null;

                    foreach (var su in new[] { 1.0, -1.0 }) {
                        foreach (var sv in new[] { 1.0, -1.0 }) {
                            var s = Make(want / diagonal, su, sv);
                            var d = s.BestFocusAt(bottomRight) - s.BestFocusAt(topLeft);

                            if (best == null || Math.Abs(d) > Math.Abs(best.Value.D)) {
                                best = (su, sv, d);
                            }
                        }
                    }

                    // One linear rescale to hit the target blur
                    var tilt = want / diagonal * want / Math.Abs(best!.Value.D);
                    var tilted = Make(tilt, best.Value.Su, best.Value.Sv);
                    scope = tilted.With(tilted.St with { Focus = tilted.BestFocusAt(topLeft) });

                    var cornerDefocus = new JsonFields();

                    foreach (var (name, q) in corners) {
                        cornerDefocus.Add(name, JsMath.RoundTo(scope.BestFocusAt(q) - scope.St.Focus, 4));
                    }

                    info.Add("tiltRad", JsMath.RoundTo(tilt, 6));
                    info.Add("sharpCorner", "top-left (x=0, y=0)");
                    info.Add("softCorner", "bottom-right");
                    info.Add("softCornerBlurPx", TiltBlurPx);
                    info.Add("cornerDefocusMm", cornerDefocus);
                    break;
                }

                default:
                    throw new ArgumentException($"Unknown variant '{variant}'.", nameof(variant));
            }

            var comaFreePoint = scope.ComaFreePoint();
            var focalPlaneTilt = scope.FocalPlaneTilt();
            var state = new JsonFields();

            foreach (var (name, value) in scope.St.Entries()) {
                if (value != 0) {
                    state.Add(name, value);
                }
            }

            var optics = new JsonFields {
                {
                    "telescope", new JsonFields {
                        { "name", sc.Name },
                        { "apertureMm", sc.D },
                        { "focalLengthMm", sc.F },
                        { "secondaryMinorMm", sc.SecMinor },
                        { "focuserClearRadiusMm", sc.FocuserRadius },
                    }
                },
                {
                    "seeing", new JsonFields {
                        { "model", "Moffat" },
                        { "fwhmPx", StarRendering.FwhmPx },
                        { "beta", StarRendering.Beta },
                        { "arcsec", JsMath.RoundTo(StarRendering.FwhmPx * 206.265 * sensor.Pix / sc.F, 2) },
                    }
                },
                { "focusMm", JsMath.RoundTo(scope.St.Focus, 5) },
                { "state", state },
                { "ccResidComa", scope.Sc.CcResidComa },
                {
                    "simulatorTruth", new JsonFields {
                        { "comaFreePointPx", sensor.ToPx(comaFreePoint).Select(v => JsMath.RoundTo(v, 1)).ToArray() },
                        { "focalPlaneTiltMrad", focalPlaneTilt.Select(v => JsMath.RoundTo(v * 1e3, 3)).ToArray() },
                    }
                },
            };
            optics.AddRange(info);

            return (scope, optics);
        }

        // ---------- frame composition ----------

        // Renders all stars into the mono and the OSC (mosaic) expectation images, in e-. Stamps are computed in parallel
        // batches and added in star order, so the float sums of overlapping stars do not depend on the thread count.
        private static (StarRecord[] Records, Dictionary<int, KeptStamp> Kept) RenderStars(
            Newtonian scope,
            SensorSpec sensor,
            Star[] stars,
            float[] imageMono,
            float[] imageOsc,
            OrderedDictionary<int, double> keep,
            ParallelOptions parallel) {

            int w = sensor.W, h = sensor.H;
            var records = new StarRecord[stars.Length];
            var kept = new Dictionary<int, KeptStamp>();
            var batch = 64 * Math.Max(1, parallel.MaxDegreeOfParallelism);
            var stamps = new StarStamp?[batch];

            for (var start = 0; start < stars.Length; start += batch) {
                var count = Math.Min(batch, stars.Length - start);
                Parallel.For(0, count, parallel, i => {
                    var star = stars[start + i];
                    stamps[i] = StarRendering.Render(scope, sensor, star.X, star.Y, star.Photons);
                });

                for (var i = 0; i < count; i++) {
                    var star = stars[start + i];
                    var stamp = stamps[i];
                    stamps[i] = null;

                    if (stamp == null) {
                        records[star.Id] = new StarRecord(star.X, star.Y, 0, 0, 0, 0, double.NaN, false);

                        continue;
                    }

                    double fluxMono = 0, fluxOsc = 0, peakMono = 0, peakOsc = 0;
                    double[] colourWeight = [star.Rgb[0] * Camera.BayerTransmission, star.Rgb[1] * Camera.BayerTransmission, star.Rgb[2] * Camera.BayerTransmission];
                    int n = stamp.N, x0 = stamp.X0, y0 = stamp.Y0;

                    for (var yy = Math.Max(0, -y0); yy < n && y0 + yy < h; yy++) {
                        var y = y0 + yy;

                        for (var xx = Math.Max(0, -x0); xx < n && x0 + xx < w; xx++) {
                            var x = x0 + xx;
                            var v = stamp.Re[yy * n + xx];
                            var p = y * w + x;
                            var vo = v * colourWeight[(x & 1) + (y & 1)];

                            // Float32Array semantics: the sum is formed in double and rounded once
                            imageMono[p] = (float)(imageMono[p] + v);
                            imageOsc[p] = (float)(imageOsc[p] + vo);
                            fluxMono += v;
                            fluxOsc += vo;

                            if (v > peakMono) {
                                peakMono = v;
                            }

                            if (vo > peakOsc) {
                                peakOsc = vo;
                            }
                        }
                    }

                    records[star.Id] = new StarRecord(stamp.Cx, stamp.Cy, fluxMono, fluxOsc, peakMono, peakOsc, stamp.HfrPx, false);

                    if (keep.ContainsKey(star.Id)) {
                        kept[star.Id] = new KeptStamp(x0, y0, n, stamp.Re.Select(value => (float)value).ToArray(), colourWeight);
                    }
                }
            }

            return (records, kept);
        }

        // Brightens the boosted stars of the focused pass until they clip
        private static void AddBoostedStars(
            SensorSpec sensor,
            Star[] stars,
            OrderedDictionary<int, double> boostIds,
            Dictionary<int, KeptStamp> kept,
            StarRecord[] records,
            float[] imageMono,
            float[] imageOsc) {

            foreach (var (id, factor) in boostIds) {
                var stamp = kept[id];
                var scale = factor * FluxMax / stars[id].Photons - 1;
                var record = records[id];

                for (var yy = 0; yy < stamp.N; yy++) {
                    for (var xx = 0; xx < stamp.N; xx++) {
                        int x = stamp.X0 + xx, y = stamp.Y0 + yy;

                        if (x < 0 || y < 0 || x >= sensor.W || y >= sensor.H) {
                            continue;
                        }

                        var v = stamp.Re[yy * stamp.N + xx] * scale;
                        var p = y * sensor.W + x;
                        imageMono[p] = (float)(imageMono[p] + v);
                        imageOsc[p] = (float)(imageOsc[p] + v * stamp.ColourWeight[(x & 1) + (y & 1)]);
                    }
                }

                records[id] = record with {
                    FluxMono = record.FluxMono * (scale + 1),
                    FluxOsc = record.FluxOsc * (scale + 1),
                    PeakMono = record.PeakMono * (scale + 1),
                    PeakOsc = record.PeakOsc * (scale + 1),
                    Boosted = true,
                };
            }
        }

        private static void WriteFrame(FrameRequest frame, float[] image, Func<string, Stream> create, ParallelOptions parallel) {
            var (sensor, type, typeIndex, variant, noiseSeed) = (frame.Sensor, frame.Type, frame.TypeIndex, frame.Variant, frame.NoiseSeed);
            var osc = type == "osc";
            var name = $"{sensor.Mp}mp_{sensor.Name}_{type}_{variant}{frame.FocuserPosition?.ToString("D5", CultureInfo.InvariantCulture)}";
            var skyAdu = (osc ? Camera.SkyRgb[1] * Camera.SkyE * Camera.BayerTransmission : Camera.SkyE) / Camera.Gain;
            var defects = variant == "defects" ? SensorDefects.Create(sensor, typeIndex, skyAdu) : null;
            var header = FitsHeader(sensor, osc, frame.Exptime, frame.FocuserPosition, [
                $"PINS synthetic test frame. Variant: {variant}. Sensor type: {type}.",
                $"Seeds: stars {frame.StarSeed}, noise {noiseSeed}{(defects != null ? $", defects {defects.Seed}" : "")}.",
                $"Ground truth: {name}.json",
                "Generator: NINA.Benchmark --generate-starfields (PINS)",
            ]);

            var watch = Stopwatch.StartNew();
            int pixelMin, pixelMax;

            using (var fits = create(name + ".fits")) {
                (pixelMin, pixelMax) = FitsFrameWriter.Write(fits, sensor, !osc, image, noiseSeed, header, defects, parallel);
            }

            var json = Sidecar(frame, name, noiseSeed, defects, pixelMin, pixelMax, out var saturated);

            using (var sidecar = create(name + ".json")) {
                sidecar.Write(Encoding.UTF8.GetBytes(json));
            }

            var seconds = watch.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture);
            Console.WriteLine($"  {name}: {seconds} s write, min {pixelMin} max {pixelMax}, saturated {saturated}");
        }

        private static byte[] FitsHeader(SensorSpec sensor, bool osc, double exptime, int? focuserPosition, string[] comments) {
            var cards = new List<string> {
                FitsFrameWriter.Card("SIMPLE", true, "conforms to FITS standard"),
                FitsFrameWriter.Card("BITPIX", 16, "unsigned 16-bit via BZERO"),
                FitsFrameWriter.Card("NAXIS", 2),
                FitsFrameWriter.Card("NAXIS1", sensor.W, "width"),
                FitsFrameWriter.Card("NAXIS2", sensor.H, "height"),
                FitsFrameWriter.Card("BSCALE", 1),
                FitsFrameWriter.Card("BZERO", 32768),
                FitsFrameWriter.Card("EXPTIME", JsMath.RoundTo(exptime, 3), "[s] exposure time"),
                FitsFrameWriter.Card("INSTRUME", sensor.Instrument, "sensor"),
                FitsFrameWriter.Card("XBINNING", 1),
                FitsFrameWriter.Card("YBINNING", 1),
                FitsFrameWriter.Card("XPIXSZ", sensor.Pix, "[um] pixel size"),
                FitsFrameWriter.Card("YPIXSZ", sensor.Pix, "[um] pixel size"),
                FitsFrameWriter.Card("IMAGETYP", "LIGHT"),
            };

            if (osc) {
                cards.Add(FitsFrameWriter.Card("BAYERPAT", "RGGB", "pixel (0,0) of the first stored row is R"));
                cards.Add(FitsFrameWriter.Card("XBAYROFF", 0));
                cards.Add(FitsFrameWriter.Card("YBAYROFF", 0));
            }

            cards.Add(FitsFrameWriter.Card("ROWORDER", "TOP-DOWN", "first stored row is the top row"));
            cards.Add(FitsFrameWriter.Card("FOCALLEN", Scope.F, "[mm]"));
            cards.Add(FitsFrameWriter.Card("APTDIA", Scope.D, "[mm]"));
            cards.Add(FitsFrameWriter.Card("EGAIN", Camera.Gain, "[e-/ADU]"));

            if (focuserPosition != null) {
                cards.Add(FitsFrameWriter.Card("FOCUSPOS", focuserPosition.Value, "[step] focuser position"));
            }

            cards.AddRange(comments.Select(FitsFrameWriter.CommentCard));

            return FitsFrameWriter.Header(cards);
        }

        private static string Sidecar(FrameRequest frame, string name, uint noiseSeed, SensorDefects? defects, int pixelMin, int pixelMax, out int saturatedCount) {
            var sensor = frame.Sensor;
            var osc = frame.Type == "osc";
            var saturationE = (Camera.AdcMax - Camera.Offset) * Camera.Gain;
            var skyMax = osc ? Camera.SkyRgb[0] * Camera.SkyE * Camera.BayerTransmission : Camera.SkyE;
            var gradient = defects != null ? 1 + defects.Amplitude : 1;
            var stars = new List<JsonFields>(frame.Stars.Length);
            saturatedCount = 0;

            foreach (var star in frame.Stars) {
                var record = frame.Records[star.Id];
                var psf = frame.Grid.At(record.X, record.Y);
                var photons = star.Photons * (record.Boosted ? frame.BoostIds[star.Id] * FluxMax / star.Photons : 1);
                var saturated = (osc ? record.PeakOsc : record.PeakMono) + skyMax * gradient >= saturationE;
                var fields = new JsonFields {
                    { "id", star.Id },
                    { "x", JsMath.RoundTo(record.X, 3) },
                    { "y", JsMath.RoundTo(record.Y, 3) },
                    { "flux", JsMath.RoundTo(osc ? record.FluxOsc : record.FluxMono, 1) },
                    { "mag", JsMath.RoundTo(-2.5 * Math.Log10(photons / frame.ZeroPoint), 3) },
                    { "saturated", saturated },
                    { "hfr", JsMath.RoundTo(psf.Hfr, 3) },
                    { "hfrPx", JsMath.RoundTo(record.HfrPx, 3) },
                    { "fwhm", JsMath.RoundTo(psf.Fwhm, 3) },
                    { "ecc", JsMath.RoundTo(psf.Ecc, 3) },
                };

                if (osc) {
                    fields.Add("bv", JsMath.RoundTo(star.Bv, 2));
                    fields.Add("rgb", star.Rgb.Select(v => JsMath.RoundTo(v, 4)).ToArray());
                }

                if (record.Boosted) {
                    fields.Add("boosted", true);
                }

                if (saturated) {
                    saturatedCount++;
                }

                stars.Add(fields);
            }

            var sensorFields = new JsonFields {
                { "name", sensor.Instrument },
                { "pixelSizeUm", sensor.Pix },
                { "type", frame.Type },
                { "bayerPattern", osc ? "RGGB" : null },
                { "synthetic", sensor.Synthetic },
            };

            // JSON.stringify drops undefined values
            if (sensor.Note != null) {
                sensorFields.Add("note", sensor.Note);
            }

            object skyE = osc
                ? new JsonFields {
                    { "R", JsMath.RoundTo(Camera.SkyRgb[0] * Camera.SkyE * Camera.BayerTransmission, 1) },
                    { "G", JsMath.RoundTo(Camera.SkyRgb[1] * Camera.SkyE * Camera.BayerTransmission, 1) },
                    { "B", JsMath.RoundTo(Camera.SkyRgb[2] * Camera.SkyE * Camera.BayerTransmission, 1) },
                }
                : Camera.SkyE;

            var json = new JsonFields {
                { "file", name + ".fits" },
                { "width", sensor.W },
                { "height", sensor.H },
                { "megapixels", JsMath.RoundTo((double)sensor.W * sensor.H / 1e6, 1) },
                { "sensor", sensorFields },
                { "variant", frame.Variant },
                { "seeds", new JsonFields { { "stars", frame.StarSeed }, { "noise", noiseSeed }, { "defects", defects?.Seed } } },
                {
                    "conventions", new JsonFields {
                        { "coordinates", Coordinates },
                        { "bayer", osc ? "RGGB: (x even, y even) = R, (x odd, y odd) = B, otherwise G" : null },
                        {
                            "flux", osc
                                ? "e- of the star collected by the mosaic inside the frame (noise-free); rgb = photon fractions in R, G, B before the Bayer filters (transmission 0.9)"
                                : "e- of the star collected inside the frame (noise-free, after obstruction and vignetting)"
                        },
                        {
                            "hfr",
                            "half-flux radius (curve of growth around the centroid) of the continuous model PSF incl. pixel integration, "
                                + "interpolated from psfGrid; independent of the sub-pixel position [px]"
                        },
                        {
                            "hfrPx",
                            "curve-of-growth half-flux radius of this noise-free star as rendered, each pixel counted at its centre "
                                + "(what an ideal detector measures; for focused stars 7-9 % below hfr) [px]"
                        },
                        { "fwhm", "2*sqrt(A/pi), A = area of the noise-free model PSF at or above half its maximum [px]" },
                        { "ecc", "sqrt(1 - lambda_min/lambda_max) of flux-weighted second moments (pixels >= 1 % of the PSF maximum)" },
                        { "saturated", "noise-free peak plus sky reaches the 65535 ADU clip" },
                    }
                },
                {
                    "camera", new JsonFields {
                        { "egain", Camera.Gain },
                        { "offsetAdu", Camera.Offset },
                        { "readNoiseE", Camera.ReadNoise },
                        { "fullWellE", Camera.FullWell },
                        { "adcMax", Camera.AdcMax },
                        { "exptime", JsMath.RoundTo(frame.Exptime, 3) },
                        { "skyE", skyE },
                        { "pixelMin", pixelMin },
                        { "pixelMax", pixelMax },
                    }
                },
                { "optics", frame.Optics },
                { "psfGrid", new JsonFields { { "nx", frame.Grid.Nx }, { "ny", frame.Grid.Ny }, { "nodes", frame.Grid.Nodes } } },
                { "defects", defects == null ? null : DefectsJson(defects, frame.BoostIds) },
                { "stars", stars },
            };

            return JsJson.Serialize(json);
        }

        private static JsonFields DefectsJson(SensorDefects defects, OrderedDictionary<int, double> boostIds) {
            return new JsonFields {
                { "hotPixels", defects.Hot },
                { "hotPairs", defects.HotPairs },
                { "coldPixels", defects.Cold },
                { "hotColumn", new JsonFields { { "x", defects.HotColumnX }, { "excessAdu", SensorDefects.HotColumnExcessAdu } } },
                { "saturatedStarIds", boostIds.Keys.ToArray() },
                {
                    "backgroundGradient", new JsonFields {
                        { "amplitude", defects.Amplitude },
                        { "angleDeg", defects.AngleDeg },
                        { "formula", SensorDefects.GradientFormula },
                    }
                },
                { "format", "[x, y, final ADU value]; hot column: ADU added to every pixel of column x before the hot/cold overrides" },
            };
        }
    }

    internal sealed record Star(int Id, double X, double Y, double Photons, double Bv, double[] Rgb);

    /// <summary>What the sidecar reports of a rendered star: flux centroid, flux and peak per sensor type (e-), pixel HFR.</summary>
    internal sealed record StarRecord(double X, double Y, double FluxMono, double FluxOsc, double PeakMono, double PeakOsc, double HfrPx, bool Boosted);

    internal sealed record KeptStamp(int X0, int Y0, int N, float[] Re, double[] ColourWeight);

    internal sealed record FrameRequest(
        SensorSpec Sensor,
        string Type,
        int TypeIndex,
        string Variant,
        int? FocuserPosition,
        uint NoiseSeed,
        uint StarSeed,
        double Exptime,
        double ZeroPoint,
        JsonFields Optics,
        PsfGrid Grid,
        Star[] Stars,
        StarRecord[] Records,
        OrderedDictionary<int, double> BoostIds);
}
