#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using Newtonsoft.Json;
using NINA.Benchmark.StarFields;
using NINA.Core.Enum;
using NINA.Core.Interfaces;
using NINA.Core.Model;
using NINA.Core.Model.Equipment;
using NINA.Core.Utility;
using NINA.Equipment.Equipment;
using NINA.Equipment.Equipment.MyCamera;
using NINA.Equipment.Equipment.MyFocuser;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Image.ImageAnalysis;
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Image.Pipeline;
using NINA.Performance;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Utility.AutoFocus;
using NINA.WPF.Base.ViewModel.AutoFocus;
using OxyPlot;
using OxyPlot.Series;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;

namespace NINA.Benchmark {

    /// <summary>
    /// A frame of a focus series: the focuser position it shows and a loader that returns a new copy of its pixels.
    /// </summary>
    public sealed record FocusFrame(int Position, Func<ushort[]> LoadPixels);

    /// <summary>
    /// Frames of one star field at evenly spaced focuser positions, as <c>--generate-starfields --variants focus</c> writes them.
    /// </summary>
    public sealed record FocusSeries(
        string Name,
        int Width,
        int Height,
        SensorType SensorType,
        double PixelSize,
        double FocalLength,
        int StepSize,
        double BestFocusPosition,
        IReadOnlyList<FocusFrame> Frames) {

        public bool IsBayered => SensorType != SensorType.Monochrome;

        public int CentrePosition => Frames[Frames.Count / 2].Position;

        /// <summary>
        /// Reads a series from its FITS files and sidecars. The pixels are read with the generator's own FITS reader each
        /// time a frame is loaded, so only the frame in use is held in memory.
        /// </summary>
        /// <param name="open">Opens a file of the series by name for reading.</param>
        /// <exception cref="InvalidDataException">The frames are not evenly spaced by the step size of their sidecars.</exception>
        public static FocusSeries Read(string name, IEnumerable<string> fitsNames, Func<string, Stream> open) {
            var frames = new List<FocusFrame>();
            JsonElement truth = default;

            foreach (var fits in fitsNames) {
                using (var json = open(Path.ChangeExtension(fits, ".json"))) {
                    using var document = JsonDocument.Parse(json);
                    truth = document.RootElement.Clone();
                }

                var pixelCount = truth.GetProperty("width").GetInt32() * truth.GetProperty("height").GetInt32();
                var position = truth.GetProperty("optics").GetProperty("focuser").GetProperty("position").GetInt32();
                frames.Add(new FocusFrame(position, () => ReadPixels(open, fits, pixelCount)));
            }

            if (frames.Count < 3) {
                throw new InvalidDataException($"{name}: a focus series needs at least 3 frames, found {frames.Count}.");
            }

            frames.Sort((a, b) => a.Position.CompareTo(b.Position));

            var focuser = truth.GetProperty("optics").GetProperty("focuser");
            var sensor = truth.GetProperty("sensor");
            var stepSize = focuser.GetProperty("stepSize").GetInt32();

            for (var i = 1; i < frames.Count; i++) {
                if (frames[i].Position - frames[i - 1].Position != stepSize) {
                    throw new InvalidDataException($"{name}: the frames at {frames[i - 1].Position} and {frames[i].Position} are not {stepSize} steps apart.");
                }
            }

            return new FocusSeries(
                name,
                truth.GetProperty("width").GetInt32(),
                truth.GetProperty("height").GetInt32(),
                sensor.GetProperty("type").GetString() == "osc" ? SensorType.RGGB : SensorType.Monochrome,
                sensor.GetProperty("pixelSizeUm").GetDouble(),
                truth.GetProperty("optics").GetProperty("telescope").GetProperty("focalLengthMm").GetDouble(),
                stepSize,
                focuser.GetProperty("bestFocusPosition").GetDouble(),
                frames);
        }

        private static ushort[] ReadPixels(Func<string, Stream> open, string fits, int pixelCount) {
            using var stream = open(fits);
            var (_, _, headerLength, _) = StarFieldValidator.ReadHeader(stream);

            return StarFieldValidator.ReadImage(stream, headerLength, pixelCount);
        }
    }

    /// <summary>
    /// The autofocus method of a run: Star HFR with a curve fitting, or contrast detection with a contrast measure.
    /// </summary>
    public sealed record AutoFocusCase(AFMethodEnum Method, AFCurveFittingEnum Fitting, ContrastDetectionMethodEnum ContrastMethod) {

        /// <summary>
        /// Star HFR with every curve fitting, then contrast detection with every contrast measure.
        /// </summary>
        public static IReadOnlyList<AutoFocusCase> All { get; } = [
            .. Enum.GetValues<AFCurveFittingEnum>()
                .Select(fitting => new AutoFocusCase(AFMethodEnum.STARHFR, fitting, ContrastDetectionMethodEnum.Statistics)),
            .. Enum.GetValues<ContrastDetectionMethodEnum>()
                .Select(contrast => new AutoFocusCase(AFMethodEnum.CONTRASTDETECTION, AFCurveFittingEnum.HYPERBOLIC, contrast)),
        ];

        public override string ToString() {
            // Contrast detection always fits a Gaussian, whatever the profile's curve fitting
            return Method == AFMethodEnum.STARHFR ? $"Star HFR, {Fitting}" : $"Contrast, {ContrastMethod}";
        }
    }

    /// <summary>
    /// One exposure of a run: the focuser position the autofocus asked for, the frame it got and, for Star HFR, what the
    /// star detection returned. <see cref="StarList"/> is a hash of every detected star.
    /// </summary>
    public sealed record AutoFocusExposure(int RequestedPosition, int FramePosition) {
        public int Stars { get; init; } = -1;

        public double Hfr { get; init; } = double.NaN;

        public double HfrStdDev { get; init; } = double.NaN;

        public string StarList { get; init; } = "";

        /// <summary>
        /// True when the pins pipeline prepared the image and, for Star HFR, the pins star detection takes it; false when the
        /// upstream code prepared it with the upstream pipeline selected; null for a mix, for example a pins image that the
        /// star detection passes on to the upstream code. Not part of the fingerprint: it differs between the pipelines by
        /// design.
        /// </summary>
        [JsonIgnore]
        public bool? Pins { get; init; }
    }

    /// <summary>
    /// The outcome of one autofocus run.
    /// </summary>
    /// <param name="Report">The report of <c>AutoFocusVM.StartAutoFocus</c>; null when the autofocus failed.</param>
    /// <param name="FinalFocusPoint">The point the fitting chose, also when the validation then rejected it.</param>
    /// <param name="Points">Every focus point the autofocus measured: position, HFR or contrast, and its error.</param>
    /// <param name="Exposures">Every exposure in the order the autofocus took them.</param>
    /// <param name="Errors">
    /// The messages of the exceptions that left the replay's camera, image preparation or star detection, for example a
    /// position outside the series. <c>StartAutoFocus</c> catches these and only logs them.
    /// </param>
    /// <param name="Fingerprint">All of the above as text at full precision; runs are equivalent when it is equal.</param>
    /// <param name="ProfileId">The id of the run's profile, which names the report file of <c>AutoFocusVM</c>.</param>
    public sealed record AutoFocusResult(
        AutoFocusReport? Report,
        DataPoint FinalFocusPoint,
        IReadOnlyList<ScatterErrorPoint> Points,
        IReadOnlyList<AutoFocusExposure> Exposures,
        IReadOnlyList<string> Errors,
        string Fingerprint,
        Guid ProfileId) {

        public double? Position => Report?.CalculatedFocusPoint.Position;
    }

    /// <summary>
    /// Runs the built-in autofocus, <c>AutoFocusVM.StartAutoFocus</c>, on a focus series instead of a camera and focuser.
    /// </summary>
    /// <remarks>
    /// The view model, the star detection the application registers, the contrast detection and the curve fittings are
    /// the real classes. The mediators are stubs: the focuser moves a number, the camera returns the frame at that number as
    /// a native driver's buffer, and <c>PrepareImage</c> repeats what <c>ImagingVM.PrepareImage</c> and
    /// <c>ImageControlVM.PrepareImage</c> do, which live in the application project. The profile is a fresh one with the
    /// series' step size and otherwise the defaults, so the autofocus starts 4 steps out. A run uses the image pipeline
    /// selected for the current async flow, see <c>ImagePipeline.Use</c>.
    /// </remarks>
    public sealed class AutoFocusReplay {
        private readonly FocusSeries series;
        private readonly Profile.Profile profile = new();
        private readonly IProfileService profileService;
        private readonly IStarDetection starDetection = PerformanceModule.CreateStarDetection();
        private readonly ExposureDataFactory exposureDataFactory;
        private readonly List<AutoFocusExposure> exposures = [];
        private readonly List<ScatterErrorPoint> points = [];
        private readonly List<string> errors = [];
        private AutoFocusVM? viewModel;
        private int position;

        private AutoFocusReplay(FocusSeries series, AutoFocusCase autoFocusCase) {
            this.series = series;
            position = series.CentrePosition;

            var focuser = profile.FocuserSettings;
            focuser.AutoFocusMethod = autoFocusCase.Method;
            focuser.AutoFocusCurveFitting = autoFocusCase.Fitting;
            focuser.ContrastDetectionMethod = autoFocusCase.ContrastMethod;
            focuser.AutoFocusStepSize = series.StepSize;

            profileService = Stub.Create<IProfileService>((method, _) => method == "get_ActiveProfile"
                ? profile
                : Unexpected(nameof(IProfileService), method));

            var imageDataFactory = new ImageDataFactory(
                profileService,
                Selector(starDetection),
                Selector<IStarAnnotator>(new StarAnnotator()));
            exposureDataFactory = new ExposureDataFactory(
                imageDataFactory,
                profileService,
                Selector(starDetection),
                Selector<IStarAnnotator>(new StarAnnotator()));
        }

        /// <summary>
        /// Starts the autofocus at the centre frame of the series and returns what it produced.
        /// </summary>
        public static async Task<AutoFocusResult> RunAsync(FocusSeries series, AutoFocusCase autoFocusCase) {
            var replay = new AutoFocusReplay(series, autoFocusCase);
            var viewModel = replay.viewModel = new AutoFocusVM(
                replay.profileService,
                Stub.Create<ICameraMediator>(replay.Camera),
                Stub.Create<IFilterWheelMediator>(replay.FilterWheel),
                Stub.Create<IFocuserMediator>(replay.Focuser),
                Stub.Create<IGuiderMediator>((method, _) => replay.Unexpected(nameof(IGuiderMediator), method)),
                Stub.Create<IImagingMediator>(replay.Imaging),
                replay.Selector<IStarDetection>(new RecordingStarDetection(replay.starDetection, replay)),
                replay.Selector<IStarAnnotator>(new StarAnnotator()));

            var report = await viewModel.StartAutoFocus(null, CancellationToken.None, new Progress<ApplicationStatus>());

            if (report != null) {
                // They differ between any two runs
                report.Timestamp = default;
                report.Duration = default;
            }

            var finalFocusPoint = viewModel.FinalFocusPoint;
            var fingerprint = JsonConvert.SerializeObject(new {
                report,
                finalFocusPoint = new[] { finalFocusPoint.X, finalFocusPoint.Y },
                points = replay.points.Select(p => new[] { p.X, p.Y, p.ErrorY }),
                replay.exposures,
                replay.errors
            });

            return new AutoFocusResult(report, finalFocusPoint, replay.points, replay.exposures, replay.errors, fingerprint, replay.profile.Id);
        }

        private object? Focuser(string method, object?[] args) {
            switch (method) {
                case "GetInfo":
                    return new FocuserInfo { Connected = true, Position = position };

                case "MoveFocuser":
                    position = (int)args[0]!;
                    return Task.FromResult(position);

                case "MoveFocuserRelative":
                    position += (int)args[0]!;
                    return Task.FromResult(position);

                case "BroadcastNewAutoFocusPoint":
                    // AutoFocusVM.GetFocusPoints adds the point with its error just before, and empties its list if the run fails
                    var point = (DataPoint)args[0]!;
                    points.Add(viewModel!.FocusPoints.Last(p => p.X == point.X));
                    return null;

                case "BroadcastAutoFocusRunStarting":
                case "BroadcastSuccessfulAutoFocusRun":
                    return null;

                default:
                    return Unexpected(nameof(IFocuserMediator), method);
            }
        }

        private object? Camera(string method, object?[] args) {
            if (method != "GetInfo") {
                return Unexpected(nameof(ICameraMediator), method);
            }

            // CanSubSample stays false, as for a camera without subframes
            var info = DeviceInfo.CreateDefaultInstance<CameraInfo>();
            info.Connected = true;
            info.XSize = series.Width;
            info.YSize = series.Height;

            return info;
        }

        private object? FilterWheel(string method, object?[] args) {
            // The autofocus restores the imaging filter at the end; there is no filter wheel
            return method == "ChangeFilter" ? Task.FromResult(args[0] as FilterInfo) : Unexpected(nameof(IFilterWheelMediator), method);
        }

        private object? Imaging(string method, object?[] args) {
            return method switch {
                "CaptureImage" => Observe(() => Task.FromResult(Capture())),
                "PrepareImage" when args[0] is IImageData imageData => Observe(() => PrepareImage(imageData, (PrepareImageParameters)args[1]!)),
                _ => Unexpected(nameof(IImagingMediator), method)
            };
        }

        private IExposureData Capture() {
            var frame = FrameAt(position);

            // Read before the exposure is listed: a listed exposure that is never prepared counts as a run on the wrong code
            var pixels = frame.LoadPixels();

            var metaData = new ImageMetaData();
            metaData.Image.ImageType = "SNAPSHOT";
            metaData.Camera.PixelSize = series.PixelSize;
            metaData.Camera.SensorType = series.SensorType;
            metaData.Telescope.FocalLength = series.FocalLength;
            metaData.Focuser.Position = frame.Position;

            lock (exposures) {
                metaData.Image.ExposureNumber = exposures.Count;
                exposures.Add(new AutoFocusExposure(position, frame.Position));
            }

            return exposureDataFactory.CreateImageArrayExposureData(
                pixels,
                series.Width,
                series.Height,
                bitDepth: 16,
                series.IsBayered,
                metaData);
        }

        // The autofocus moves in whole steps from the centre, so the only exposure between two frames is the one that
        // validates the result at the calculated position. It gets the nearest frame; its HFR is only used when the
        // profile's R² threshold is 0 (AutoFocusVM.ValidateCalculatedFocusPosition).
        private FocusFrame FrameAt(int requested) {
            var nearest = series.Frames.MinBy(frame => Math.Abs(frame.Position - requested))!;

            if (Math.Abs(nearest.Position - requested) > series.StepSize / 2) {
                Fail(
                    $"The autofocus asked for focuser position {requested}, outside the series "
                        + $"({series.Frames[0].Position} to {series.Frames[^1].Position}).");
            }

            return nearest;
        }

        // ImagingVM.PrepareImage(IImageData, ...) runs ImageControlVM.PrepareImage on the thread pool; this repeats its
        // render, debayer and stretch for DetectStars = false, the default profile and a Bayer pattern in the image's
        // metadata (profile Bayer pattern Auto). It leaves out the semaphore that serialises the calls, which only matters
        // for more than one frame per focus point, and the image statistics view.
        private Task<IRenderedImage> PrepareImage(IImageData data, PrepareImageParameters parameters) {
            return Task.Run(async () => {
                var settings = profile.ImageSettings;

                // AutoFocusVM.EvaluateExposure passes both values, so the image view's own switches never apply
                var detectStars = parameters.DetectStars!.Value;

                if (detectStars) {
                    Fail("The autofocus asked PrepareImage to detect stars, which the replay does not repeat.");
                }

                var autoStretch = detectStars || parameters.AutoStretch!.Value;
                var rendered = data.RenderImage();

                if (data.Properties.IsBayered && settings.DebayerImage) {
                    var camera = data.MetaData.Camera;
                    var bayerPattern = BayerPatternUtility.ApplyOffsets(camera.SensorType, camera.BayerOffsetX, camera.BayerOffsetY);
                    rendered = rendered.Debayer(
                        saveColorChannels: settings.UnlinkedStretch,
                        saveLumChannel: settings.DebayeredHFR && detectStars,
                        bayerPattern: bayerPattern);
                }

                if (autoStretch) {
                    var unlinked = data.Properties.IsBayered && settings.DebayerImage && settings.UnlinkedStretch;
                    rendered = await rendered.Stretch(settings.AutoStretchFactor, settings.BlackClipping, unlinked);
                }

                var pins = rendered.GetType().Assembly == typeof(PerformanceModule).Assembly;
                var index = data.MetaData.Image.ExposureNumber;

                lock (exposures) {
                    exposures[index] = exposures[index] with { Pins = pins == ImagePipeline.Optimized ? pins : null };
                }

                // ImageControlVM.ProcessAndUpdateImage collects after every prepared image
                GC.Collect();

                return rendered;
            });
        }

        private object? Unexpected(string type, string method) {
            Fail($"The autofocus replay does not stub {type}.{method}.");

            return null;
        }

        // StartAutoFocus catches and only logs every exception, so the replay keeps the message of each one that leaves its
        // camera, its image preparation or its star detection
        private async Task<T> Observe<T>(Func<Task<T>> action) {
            try {
                return await action();
            } catch (Exception e) {
                Record(e.Message);
                throw;
            }
        }

        private void Fail(string message) {
            Record(message);

            throw new InvalidOperationException(message);
        }

        private void Record(string message) {
            lock (errors) {
                // A failure of the replay itself also passes Observe
                if (!errors.Contains(message)) {
                    errors.Add(message);
                }
            }
        }

        private IPluggableBehaviorSelector<T> Selector<T>(T behavior) where T : class {
            return Stub.Create<IPluggableBehaviorSelector<T>>((method, _) => method == "GetBehavior"
                ? behavior
                : Unexpected(nameof(IPluggableBehaviorSelector<T>), method));
        }

        /// <summary>
        /// Records the result of every detection with the exposure it belongs to, found by the exposure number that
        /// <see cref="Capture"/> wrote into the image's metadata, and the message of an exception it throws.
        /// </summary>
        private sealed class RecordingStarDetection(IStarDetection inner, AutoFocusReplay replay) : IStarDetection {

            public string Name => inner.Name;

            public string ContentId => inner.ContentId;

            public async Task<StarDetectionResult> Detect(
                IRenderedImage image,
                PixelFormat pf,
                StarDetectionParams p,
                IProgress<ApplicationStatus> progress,
                CancellationToken token) {

                StarDetectionResult result;
                bool fast;

                // Observed rather than predicted: PinsStarDetection also passes an image on when its check throws
                using (var recording = PipelineTrace.Record()) {
                    result = await replay.Observe(() => inner.Detect(image, pf, p, progress, token));
                    fast = recording.Saw(PipelineStage.StarDetection);
                }

                var index = image.RawImageData.MetaData.Image.ExposureNumber;
                var exposures = replay.exposures;

                lock (exposures) {
                    var exposure = exposures[index];
                    exposures[index] = exposure with {
                        Stars = result.DetectedStars,
                        Hfr = result.AverageHFR,
                        HfrStdDev = result.HFRStdDev,
                        StarList = Hash(result.StarList),
                        Pins = exposure.Pins == fast ? fast : null
                    };
                }

                return result;
            }

            public IStarDetectionAnalysis CreateAnalysis() {
                return inner.CreateAnalysis();
            }

            public void UpdateAnalysis(IStarDetectionAnalysis analysis, StarDetectionParams p, StarDetectionResult result) {
                inner.UpdateAnalysis(analysis, p, result);
            }

            private static string Hash(IEnumerable<DetectedStar>? stars) {
                var text = new StringBuilder();

                foreach (var star in stars ?? []) {
                    text.Append(CultureInfo.InvariantCulture, $"{star.Position.X:R},{star.Position.Y:R},{star.HFR:R},{star.FWHM:R},{star.Eccentricity:R},")
                        .Append(CultureInfo.InvariantCulture, $"{star.AverageBrightness:R},{star.MaxBrightness:R},{star.Background:R},{star.BoundingBox};");
                }

                return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
            }
        }
    }

    /// <summary>
    /// An interface implementation that hands every call to one function, with the method name and the arguments.
    /// </summary>
    public class Stub : DispatchProxy {
        private Func<string, object?[], object?> handler = null!;

        public static T Create<T>(Func<string, object?[], object?> handler) where T : class {
            var proxy = Create<T, Stub>();
            ((Stub)(object)proxy).handler = handler;

            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) {
            return handler(targetMethod!.Name, args ?? []);
        }
    }
}
