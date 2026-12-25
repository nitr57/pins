#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using Moq;
using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Core.Model;
using NINA.Image.ImageAnalysis;
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Performance;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// <c>IRenderedImage.DetectStars</c> and <c>StarDetection.Detect</c>: the analysis, every star and the
    /// annotated image.
    /// </summary>
    /// <remarks>
    /// Most frames are wider than 1552 px: only then does the detection resize the image, reduce noise and read
    /// the image scale, so the sensitivity, noise reduction and image scale cases take distinct paths. The small
    /// frames cover the detection without these steps.
    /// Stars are compared with <see cref="StarDetectionTolerance.Current"/>.
    /// </remarks>
    [TestFixture]
    [Parallelizable(ParallelScope.All)]
    public class StarDetectionEquivalenceTest {

        private const int Width = 1920;
        private const int Height = 1200;
        private const int SmallWidth = 1280;
        private const int SmallHeight = 960;

        // Rows of 1922 px and 2,310,244 px in total leave tails after vector loops of 8 or more lanes
        private const int OddWidth = 1922;
        private const int OddHeight = 1202;

        // Wide enough for the resize factors 2/3 and 1/2, which only apply above 2328 and 3104 px
        private const int WideWidth = 3200;
        private const int WideHeight = 600;

        private static readonly Lazy<ushort[]> MonoFrame = new(() => SyntheticFrames.Mono(Width, Height, 16, seed: 101));
        private static readonly Lazy<ushort[]> SmallMonoFrame = new(() => SyntheticFrames.Mono(SmallWidth, SmallHeight, 16, seed: 102));
        private static readonly Lazy<ushort[]> ColourFrame = new(() => SyntheticFrames.Bayer(Width, Height, SensorType.RGGB, 16, seed: 103));
        private static readonly Lazy<ushort[]> OddMonoFrame = new(() => SyntheticFrames.Mono(OddWidth, OddHeight, 16, seed: 104));
        private static readonly Lazy<ushort[]> WideMonoFrame = new(() => SyntheticFrames.Mono(WideWidth, WideHeight, 16, seed: 107));
        private static readonly Lazy<ushort[]> OddColourFrame = new(() => SyntheticFrames.Bayer(OddWidth, OddHeight, SensorType.RGGB, 16, seed: 105));

        public sealed record Scenario(
            string Name,
            bool Colour = false,
            bool Small = false,
            bool OddSize = false,
            bool Wide = false,
            StarSensitivityEnum Sensitivity = StarSensitivityEnum.Normal,
            NoiseReductionEnum NoiseReduction = NoiseReductionEnum.None,
            double ArcsecPerPixel = 1.2,
            bool SaveColorChannels = true,
            bool SaveLumChannel = true,
            bool Annotate = false,
            PipelineProfile? Profile = null) {

            public override string ToString() => Name;
        }

        private static IEnumerable<TestCaseData> Scenarios() {
            foreach (var sensitivity in Enum.GetValues<StarSensitivityEnum>()) {
                foreach (var noiseReduction in Enum.GetValues<NoiseReductionEnum>()) {
                    yield return Case(new Scenario($"mono {sensitivity} {noiseReduction}", Sensitivity: sensitivity, NoiseReduction: noiseReduction));
                }

                yield return Case(new Scenario($"mono below 1552 px {sensitivity}", Small: true, Sensitivity: sensitivity));
                yield return Case(new Scenario($"mono below 1552 px {sensitivity} Normal", Small: true, Sensitivity: sensitivity, NoiseReduction: NoiseReductionEnum.Normal));
            }

            // The image scale is only read under High sensitivity.
            foreach (var scale in new[] { double.NaN, 0.4, 1.0, 2.0, 3.0 }) {
                yield return Case(new Scenario(FormattableString.Invariant($"mono High at {scale} arcsec per px"), Sensitivity: StarSensitivityEnum.High, ArcsecPerPixel: scale));
                yield return Case(new Scenario(FormattableString.Invariant($"mono High Normal at {scale} arcsec per px"), Sensitivity: StarSensitivityEnum.High, NoiseReduction: NoiseReductionEnum.Normal, ArcsecPerPixel: scale));
            }

            yield return Case(new Scenario($"mono {WideWidth} px wide Highest", Wide: true, Sensitivity: StarSensitivityEnum.Highest));
            yield return Case(new Scenario($"mono {WideWidth} px wide High at 2 arcsec per px", Wide: true, Sensitivity: StarSensitivityEnum.High, ArcsecPerPixel: 2.0));
            yield return Case(new Scenario($"mono {WideWidth} px wide High without an image scale", Wide: true, Sensitivity: StarSensitivityEnum.High, ArcsecPerPixel: double.NaN));

            foreach (var sensitivity in Enum.GetValues<StarSensitivityEnum>()) {
                foreach (var noiseReduction in new[] { NoiseReductionEnum.None, NoiseReductionEnum.Normal }) {
                    yield return Case(new Scenario($"debayered {sensitivity} {noiseReduction}", Colour: true, Sensitivity: sensitivity, NoiseReduction: noiseReduction));
                }
            }

            // Without a saved luminance plane the measurement reads the raw mosaic.
            yield return Case(new Scenario("debayered without saved planes", Colour: true, SaveColorChannels: false, SaveLumChannel: false));
            yield return Case(new Scenario("debayered with colour planes only", Colour: true, SaveLumChannel: false));
            yield return Case(new Scenario("debayered High at 1.0 arcsec per px", Colour: true, Sensitivity: StarSensitivityEnum.High, ArcsecPerPixel: 1.0));

            foreach (var (sensitivity, noiseReduction) in new[] { (StarSensitivityEnum.Normal, NoiseReductionEnum.None), (StarSensitivityEnum.Highest, NoiseReductionEnum.Normal) }) {
                yield return Case(new Scenario($"mono {OddWidth} x {OddHeight} {sensitivity} {noiseReduction}", OddSize: true, Sensitivity: sensitivity, NoiseReduction: noiseReduction));
                yield return Case(new Scenario($"debayered {OddWidth} x {OddHeight} {sensitivity} {noiseReduction}", Colour: true, OddSize: true, Sensitivity: sensitivity, NoiseReduction: noiseReduction));
            }

            yield return Case(new Scenario("ROI inner 0.5", Profile: new PipelineProfile { InnerCropRatio = 0.5 }));
            yield return Case(new Scenario("ROI donut 0.3 to 0.8", Profile: new PipelineProfile { InnerCropRatio = 0.3, OuterCropRatio = 0.8 }));
            yield return Case(new Scenario("10 brightest stars", Profile: new PipelineProfile { BrightestStars = 10 }));
            yield return Case(new Scenario("ROI inner 0.6 with 15 brightest stars", Profile: new PipelineProfile { InnerCropRatio = 0.6, BrightestStars = 15 }));
            yield return Case(new Scenario("debayered ROI inner 0.5", Colour: true, Profile: new PipelineProfile { InnerCropRatio = 0.5 }));

            yield return Case(new Scenario("annotated mono", Annotate: true));
            yield return Case(new Scenario("annotated mono with unlimited stars", Annotate: true, Profile: new PipelineProfile { AnnotateUnlimitedStars = true }));
            yield return Case(new Scenario("annotated mono with ROI donut", Annotate: true, Profile: new PipelineProfile { InnerCropRatio = 0.3, OuterCropRatio = 0.8 }));
            yield return Case(new Scenario("annotated debayered", Colour: true, Annotate: true));
        }

        private static TestCaseData Case(Scenario scenario) {
            return new TestCaseData(scenario).SetArgDisplayNames(scenario.Name);
        }

        [TestCaseSource(nameof(Scenarios))]
        public async Task DetectStars_IsIdentical(Scenario scenario) {
            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment(scenario.Profile);
                var rendered = Render(environment, scenario);
                var result = await rendered.DetectStars(scenario.Annotate, scenario.Sensitivity, scenario.NoiseReduction);

                return (
                    Analysis: StarDetectionSnapshot.Of(rendered.RawImageData.StarDetectionAnalysis),
                    Image: BitmapSnapshot.Of(result.Image),
                    Original: BitmapSnapshot.Of(result.OriginalImage),
                    ReturnsItself: ReferenceEquals(result, rendered));
            }, PipelineStage.StarDetection);

            StarDetectionComparison.AssertEquivalent(upstream.Analysis, pins.Analysis, scenario.Name);
            BitmapSnapshot.AssertEqual(upstream.Image, pins.Image, scenario.Annotate ? "annotated image" : "image");
            BitmapSnapshot.AssertEqual(upstream.Original, pins.Original, "original image");
            Assert.That(pins.ReturnsItself, Is.EqualTo(upstream.ReturnsItself), "DetectStars returns the image it ran on");
            Assert.That(upstream.Analysis.DetectedStars, Is.GreaterThan(0), "the reference finds stars");

            if (scenario.Annotate) {
                Assert.That(upstream.Image.Pixels, Is.Not.EqualTo(upstream.Original.Pixels), "the reference annotates the image");
            }
        }

        /// <summary>
        /// A frame of sky background and noise only, as under clouds.
        /// </summary>
        [Test]
        public async Task DetectStars_OnAFrameWithoutStars_FindsNone() {
            var random = new Random(106);
            var sky = Enumerable.Range(0, Width * Height).Select(_ => (ushort)random.Next(2950, 3051)).ToArray();

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var rendered = new PipelineTestEnvironment().CreateImageData(sky, Width, Height, 16, isBayered: false).RenderImage();
                await rendered.DetectStars(annotateImage: false, StarSensitivityEnum.Normal, NoiseReductionEnum.None);

                return StarDetectionSnapshot.Of(rendered.RawImageData.StarDetectionAnalysis);
            }, PipelineStage.StarDetection);

            StarDetectionComparison.AssertEquivalent(upstream, pins, "frame without stars");
            Assert.That(upstream.DetectedStars, Is.Zero, "the reference finds no stars");
        }

        /// <summary>
        /// Structures of up to 150 px still count as stars, for example those of a strongly defocused telescope.
        /// </summary>
        [Test]
        public async Task DetectStars_OnVeryLargeStars_IsIdentical() {
            var stars = StarGrid(spacing: 300, offset: 150).Select(center => new SyntheticFrames.PlacedStar(center.X, center.Y, Radius: 60, Disc: true));

            var (upstream, pins) = await DetectBoth(SyntheticFrames.Stars(Width, Height, seed: 108, stars));

            StarDetectionComparison.AssertEquivalent(upstream, pins, "very large stars");
            Assert.That(upstream.Stars, Has.Some.Matches<DetectedStar>(star => star.BoundingBox.Width > 100), "the reference finds stars wider than 100 px");
        }

        /// <summary>
        /// Stars whose centre lies closer to the edge of the frame than the smallest measurement radius. The frame is not
        /// resized, because small stars at the edge get lost then.
        /// </summary>
        [Test]
        public async Task DetectStars_OnStarsAtTheEdge_IsIdentical() {
            var random = new Random(109);
            var stars = new List<SyntheticFrames.PlacedStar>();

            for (var along = 20; along < SmallWidth - 20; along += 15) {
                stars.Add(new(along + random.NextDouble(), Offset(), Radius()));
                stars.Add(new(along + random.NextDouble(), SmallHeight - 1 - Offset(), Radius()));
            }

            for (var along = 35; along < SmallHeight - 35; along += 15) {
                stars.Add(new(Offset(), along + random.NextDouble(), Radius()));
                stars.Add(new(SmallWidth - 1 - Offset(), along + random.NextDouble(), Radius()));
            }

            double Offset() => (3 * random.NextDouble()) - 1;
            double Radius() => 0.5 + (0.6 * random.NextDouble());

            var (upstream, pins) = await DetectBoth(SyntheticFrames.Stars(SmallWidth, SmallHeight, seed: 109, stars), SmallWidth, SmallHeight);

            StarDetectionComparison.AssertEquivalent(upstream, pins, "stars at the edge");
            Assert.That(upstream.Stars.Count(star => DistanceToTheEdge(star) < 1.5), Is.GreaterThan(10), "the reference finds stars less than 1.5 px from the edge");

            static double DistanceToTheEdge(DetectedStar star) {
                return Math.Min(Math.Min(star.Position.X, SmallWidth - 1 - star.Position.X), Math.Min(star.Position.Y, SmallHeight - 1 - star.Position.Y));
            }
        }

        /// <summary>
        /// The sums behind the threshold of the structure image exceed 32 bits when a frame is full of stars.
        /// </summary>
        [Test]
        public async Task DetectStars_OnACrowdedField_IsIdentical() {
            var stars = StarGrid(spacing: 13, offset: 8).Select(center => new SyntheticFrames.PlacedStar(center.X, center.Y, Radius: 2));

            var (upstream, pins) = await DetectBoth(SyntheticFrames.Stars(Width, Height, seed: 110, stars));

            StarDetectionComparison.AssertEquivalent(upstream, pins, "crowded field");
            Assert.That(upstream.DetectedStars, Is.GreaterThan(5000), "the reference finds the crowded field");
        }

        /// <summary>
        /// A cancelled detection returns an empty result instead of throwing, and both report the same progress.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task Detect_ReportsProgressAndEndsOnCancellation_TheSameWay(bool cancelled) {
            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment(starDetection: PerformanceModule.CreateStarDetection());
                var rendered = Render(environment, new Scenario("progress", Small: true));
                var progress = new RecordingProgress();
                var result = await environment.StarDetection.Detect(rendered, rendered.Image.Format, new StarDetectionParams(), progress, new CancellationToken(cancelled));

                return (Result: StarDetectionSnapshot.Of(result), progress.Statuses);
            }, PipelineStage.Render, PipelineStage.StarDetection);

            StarDetectionComparison.AssertEquivalent(upstream.Result, pins.Result, "detection with progress");
            Assert.That(pins.Statuses, Is.EqualTo(upstream.Statuses), "progress reports");
            Assert.That(upstream.Result.DetectedStars, cancelled ? Is.Zero : Is.GreaterThan(0), "the reference result");
        }

        private sealed class RecordingProgress : IProgress<ApplicationStatus> {
            public List<string> Statuses { get; } = [];

            public void Report(ApplicationStatus value) => Statuses.Add(value.Status);
        }

        private static IEnumerable<(int X, int Y)> StarGrid(int spacing, int offset) {
            for (var y = offset; y < Height; y += spacing) {
                for (var x = offset; x < Width; x += spacing) {
                    yield return (x, y);
                }
            }
        }

        private static Task<(StarDetectionSnapshot Upstream, StarDetectionSnapshot Pins)> DetectBoth(ushort[] pixels, int width = Width, int height = Height) {
            return Equivalence.RunBothAsync(async () => {
                var rendered = new PipelineTestEnvironment().CreateImageData(pixels, width, height, 16, isBayered: false, TestMetaData.Create()).RenderImage();
                await rendered.DetectStars(annotateImage: false, StarSensitivityEnum.Normal, NoiseReductionEnum.None);

                return StarDetectionSnapshot.Of(rendered.RawImageData.StarDetectionAnalysis);
            }, PipelineStage.StarDetection);
        }

        [TestCase(double.NaN)]
        [TestCase(0.4)]
        [TestCase(1.0)]
        [TestCase(2.0)]
        [TestCase(3.0)]
        public void TestMetaData_HasTheIntendedImageScale(double arcsecPerPixel) {
            var metaData = TestMetaData.Create(arcsecPerPixel);
            var scale = AstroUtil.ArcsecPerPixel(metaData.Camera.PixelSize, metaData.Telescope.FocalLength);

            Assert.That(scale, double.IsNaN(arcsecPerPixel) ? Is.NaN : Is.EqualTo(arcsecPerPixel).Within(1e-9));
        }

        /// <summary>
        /// Autofocus calls the detection directly: the first exposure picks the brightest stars, later ones follow
        /// those positions. The detection is the one the application registers for injection.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task StarDetectionDetect_ForAutofocus_IsIdentical(bool colour) {
            var scenario = new Scenario("autofocus", Colour: colour);
            PipelineStage[] pinsStages = colour
                ? [PipelineStage.Render, PipelineStage.Debayer, PipelineStage.StarDetection]
                : [PipelineStage.Render, PipelineStage.StarDetection];

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment(starDetection: PerformanceModule.CreateStarDetection());
                var rendered = Render(environment, scenario);
                var first = await environment.StarDetection.Detect(rendered, rendered.Image.Format, AutofocusParams(matchStarPositions: null), null, CancellationToken.None);

                var next = Render(environment, scenario);
                var following = await environment.StarDetection.Detect(next, next.Image.Format, AutofocusParams(first.BrightestStarPositions), null, CancellationToken.None);

                return (First: StarDetectionSnapshot.Of(first), Following: StarDetectionSnapshot.Of(following));
            }, pinsStages);

            StarDetectionComparison.AssertEquivalent(upstream.First, pins.First, "first autofocus exposure");
            StarDetectionComparison.AssertEquivalent(upstream.Following, pins.Following, "following autofocus exposure");
            Assert.That(upstream.First.BrightestStarPositions, Has.Count.EqualTo(8), "the reference picks the brightest stars");
            Assert.That(upstream.Following.Stars, Has.Count.EqualTo(8), "the reference follows the picked stars");
        }

        /// <summary>
        /// Profiles store the selected star detection by its ContentId, and the options list it by name.
        /// </summary>
        [Test]
        public void RegisteredStarDetection_KeepsTheUpstreamIdentity() {
            IStarDetection registered = PerformanceModule.CreateStarDetection();
            IStarDetection reference = new StarDetection();

            Assert.That(registered.ContentId, Is.EqualTo(reference.ContentId));
            Assert.That(registered.ContentId, Is.EqualTo(typeof(StarDetection).FullName));
            Assert.That(registered.Name, Is.EqualTo(reference.Name));
        }

        /// <summary>
        /// A plugin's star detection and annotator replace the built-in ones, under both settings.
        /// </summary>
        [Test]
        public async Task DetectStars_UsesInjectedPluginBehaviours_InBothSettings() {
            var pixels = SmallMonoFrame.Value;

            // Only the render is a pins stage here: the plugin's detection replaces the pins detection
            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var canned = new StarDetectionResult {
                    AverageHFR = 2.5,
                    HFRStdDev = 0.25,
                    DetectedStars = 1,
                    StarList = [new DetectedStar { HFR = 2.5, Position = new Accord.Point(10, 20), AverageBrightness = 1000 }]
                };
                var pluginAnalysis = new StarDetectionAnalysis();
                var detectedImages = new List<(IRenderedImage Image, PixelFormat Format, StarDetectionParams Params)>();

                var plugin = new Mock<IStarDetection>();
                plugin.Setup(p => p.CreateAnalysis()).Returns(pluginAnalysis);
                plugin
                    .Setup(p => p.Detect(It.IsAny<IRenderedImage>(), It.IsAny<PixelFormat>(), It.IsAny<StarDetectionParams>(), It.IsAny<IProgress<ApplicationStatus>>(), It.IsAny<CancellationToken>()))
                    .Callback<IRenderedImage, PixelFormat, StarDetectionParams, IProgress<ApplicationStatus>, CancellationToken>((image, format, p, _, _) => detectedImages.Add((image, format, p)))
                    .ReturnsAsync(canned);
                plugin
                    .Setup(p => p.UpdateAnalysis(It.IsAny<IStarDetectionAnalysis>(), It.IsAny<StarDetectionParams>(), It.IsAny<StarDetectionResult>()))
                    .Callback<IStarDetectionAnalysis, StarDetectionParams, StarDetectionResult>((analysis, _, result) => {
                        analysis.HFR = result.AverageHFR * 10;
                        analysis.DetectedStars = result.DetectedStars;
                    });

                var annotatedBitmap = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Gray8, null, new byte[16], 4);
                var annotator = new Mock<IStarAnnotator>();
                annotator
                    .Setup(a => a.GetAnnotatedImage(It.IsAny<StarDetectionParams>(), It.IsAny<StarDetectionResult>(), It.IsAny<BitmapSource>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(annotatedBitmap);

                var environment = new PipelineTestEnvironment(new PipelineProfile { InnerCropRatio = 0.5, BrightestStars = 4 }, plugin.Object, annotator.Object);
                var imageData = environment.CreateImageData(pixels, SmallWidth, SmallHeight, 16, isBayered: false);
                var rendered = imageData.RenderImage();
                var result = await rendered.DetectStars(annotateImage: true, StarSensitivityEnum.Highest, NoiseReductionEnum.Median);

                var call = detectedImages.Single();

                return (
                    DetectCalls: detectedImages.Count,
                    DetectedTheRenderedImage: ReferenceEquals(call.Image, rendered),
                    Format: call.Format.ToString(),
                    Params: (call.Params.Sensitivity, call.Params.NoiseReduction, call.Params.IsAutoFocus, call.Params.UseROI, call.Params.InnerCropRatio, call.Params.OuterCropRatio, call.Params.NumberOfAFStars),
                    UsesPluginAnalysis: ReferenceEquals(imageData.StarDetectionAnalysis, pluginAnalysis),
                    Analysis: (pluginAnalysis.HFR, pluginAnalysis.DetectedStars),
                    AnnotatorCalls: annotator.Invocations.Count,
                    ShowsAnnotation: ReferenceEquals(result.Image, annotatedBitmap));
            }, PipelineStage.Render);

            Assert.That(pins, Is.EqualTo(upstream));
            Assert.That(upstream.DetectCalls, Is.EqualTo(1), "upstream calls the plugin once");
            Assert.That(upstream.DetectedTheRenderedImage, Is.True, "upstream hands the rendered image to the plugin");
            Assert.That(upstream.UsesPluginAnalysis, Is.True, "the image data carries the plugin's analysis");
            Assert.That(upstream.Analysis, Is.EqualTo((25d, 1)), "the plugin fills the analysis");
            Assert.That(upstream.ShowsAnnotation, Is.True, "the plugin's annotation is shown");
        }

        private static IRenderedImage Render(PipelineTestEnvironment environment, Scenario scenario) {
            if (scenario.Colour) {
                var (mosaic, mosaicWidth, mosaicHeight) = scenario.OddSize ? (OddColourFrame.Value, OddWidth, OddHeight) : (ColourFrame.Value, Width, Height);
                var imageData = environment.CreateImageData(mosaic, mosaicWidth, mosaicHeight, 16, isBayered: true, TestMetaData.Create(scenario.ArcsecPerPixel, SensorType.RGGB));

                return imageData.RenderImage().Debayer(scenario.SaveColorChannels, scenario.SaveLumChannel, SensorType.RGGB);
            }

            var (pixels, width, height) = scenario switch {
                { Small: true } => (SmallMonoFrame.Value, SmallWidth, SmallHeight),
                { OddSize: true } => (OddMonoFrame.Value, OddWidth, OddHeight),
                { Wide: true } => (WideMonoFrame.Value, WideWidth, WideHeight),
                _ => (MonoFrame.Value, Width, Height)
            };

            return environment.CreateImageData(pixels, width, height, 16, isBayered: false, TestMetaData.Create(scenario.ArcsecPerPixel)).RenderImage();
        }

        private static StarDetectionParams AutofocusParams(List<Accord.Point>? matchStarPositions) {
            return new StarDetectionParams {
                IsAutoFocus = true,
                Sensitivity = StarSensitivityEnum.Normal,
                NoiseReduction = NoiseReductionEnum.None,
                NumberOfAFStars = 8,
                MatchStarPositions = matchStarPositions ?? new List<Accord.Point>()
            };
        }
    }
}
