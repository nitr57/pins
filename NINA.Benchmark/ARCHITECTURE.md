# NINA.Benchmark Architecture

## Purpose

`NINA.Benchmark` is the solution's BenchmarkDotNet executable for repeatable performance checks. It is developer tooling and is not referenced by, copied into, or packaged with the NINA application.

Build shape:

- Target framework: `net10.0`
- Output type: executable; on Linux it is self-contained with the runtime identifier `linux-x64` or `linux-arm64`, so the compat `System.Windows.dll` replaces the framework facade of the same name, as in `NINA.csproj` and `NINA.Test`
- Platform target: `x64`; `AnyCPU` on Linux, as in `NINA.csproj`

## Sky-Map Benchmarks

`SkyMapRenderingBenchmark` owns the offline framing map comparison. Its synthetic catalogue cardinalities follow the order of magnitude of NINA's seed data and keep the legacy baseline beside the current implementation so benchmark drift remains visible.

- `LegacyFullFrame` covers the prior catalogue scan, mutable annotations, GDI drawing, and copied `BitmapSource` output.
- `NewFullFrame` covers scene construction and the reusable WPF render surface.
- `NewSceneOnly` and the four `*Layer` cases isolate scene calculation.
- `NewRasterOnly` isolates final image generation.
- `NewAltAzDragFramePreparation` measures scene, cached-image, camera-placement and raster preparation for an alternating drag frame.
- `NewAltAzSoftwareDragPreviewPreparation` forces WPF software rendering and measures preparation of the 50% scratch frame plus publication into the full-viewport interaction surface used by the live UI.
- `NewAltAzSoftwareDragPreviewMaterialized` additionally measures binding and synchronous presentation into a reusable full-viewport render target.
- `NewAltAzSoftwarePresentationOnly` isolates the synthetic full-viewport `RenderTargetBitmap` readback from live frame preparation.
- `NewAltAzSoftwareFinalFrameMaterialized` forces WPF software rendering and measures the full-quality frame emitted when an interaction ends.

Run benchmarks in Release mode and treat results as machine-specific comparisons. Keep functional and numerical assertions in `NINA.Test`; benchmarks prove cost, not correctness.

## Target Crossing Prediction

`TargetPredictionColdBenchmark` and `TargetPredictionUpdateBenchmark` compare the production prediction adapter with the preserved `LegacyTargetPrediction` implementation. They separate cold calculations, cache hits and repeated updates. Workloads are fixed independently of the solver; setup uses isolated EOP data and the production x64 native libraries.

`HorizonFilePredictionBenchmark` accepts optional horizon files and locates reference crossings through the full coordinate transform. Input loading and reference searches are outside measurements. Personal inputs and results stay in ignored artifacts.

See [README.md](README.md#target-crossing-prediction) for commands, measurement scope, performance targets and results. Unresolved predictions must not count as successful optimizations.

## Image Pipeline

`ImagePipelineBenchmark` and `ImagePipelineBayerBenchmark` compare the upstream image code paths with the pins pipeline. The `Optimized` parameter selects the path through `NINA.Image.Pipeline.ImagePipeline.Use`; everything else is identical between the two settings. `Program.Main` registers the pins pipeline with `NINA.Performance.PerformanceModule.Register()`, as the application does at startup; the peak-memory child processes run the same executable and register it too.

- `ImagePipelineFrames.cs` names the frames and draws the deterministic synthetic star fields. Optional FITS frames come from `PINS_BENCH_FITS_DIR`.
- `ImagePipelineWorkload.cs` drives the public entry points with the options of a fresh profile: the exposure data factories, statistics, render, debayer, stretch, star detection and saving. `ProcessLightFrame` mirrors one light frame of a headless sequence.
- `ImagePipelinePeakMemory.cs` runs complete light frames in one child process per configuration and reports peak working set, allocation and GC counts, which BenchmarkDotNet does not measure.
- `StarFields/` holds the generator of synthetic star-field FITS frames with JSON ground truth (`--generate-starfields`) and their validator (`--validate-starfields`). `Program.Main` handles both commands before it registers the pins pipeline; the code uses only the base class library, and `NINA.Test` compiles it in for its unit tests. See [StarFields/README.md](StarFields/README.md).
- `AutoFocusReplay.cs` runs the built-in autofocus, `AutoFocusVM.StartAutoFocus`, on a `focus` series of the generator. The view model, the star detection the application registers (`PerformanceModule.CreateStarDetection()`), the contrast detection and the curve fittings are the real classes; the profile service and the camera, focuser, filter wheel, guider and imaging mediators are `DispatchProxy` stubs. Its `PrepareImage` repeats `ImagingVM.PrepareImage` and `ImageControlVM.PrepareImage`, which live in the application project, for the parameters the autofocus passes and the default profile. Each exposure records whether the pins or the upstream code prepared it and, for Star HFR, whether the pins star detection takes it. `NINA.Test` compiles the file in for `AutoFocusEquivalenceTest`.
- `AutoFocusComparison.cs` implements `--compare-autofocus <directory>`. For every series in the directory and every autofocus method it runs the replay with `ImagePipeline.Use(false)` and `Use(true)` and, when the process runs with `PINS_LEGACY_IMAGE_PIPELINE=1`, a third time without a scope. Any difference in the reports, focus points, detected stars or errors, a run that did not take its own code, or a Star HFR run without a focus position sets exit code 1. The replay records the message of every exception that leaves its camera, image preparation or star detection, because `StartAutoFocus` catches and only logs them. `Program.Main` hands this command over before it registers the pins pipeline, because the command first moves `CoreUtil.APPLICATIONTEMPPATH`, where the log and the autofocus reports go, to `PINS_BENCH_SCRATCH_DIR`. See [README.md](README.md#autofocus).

Each measured call works on new image data inside the pipeline scope: image data computes its statistics once, with the pipeline selected when they are first requested, and a rendered image keeps the pipeline that rendered it. Reused image data could carry results of the other setting. Iteration setups build each stage's input outside the measurement. The jobs run in process so the native libraries staged next to the executable load. See [README.md](README.md#image-pipeline) for commands, measurement scope and results.

## Published Application Startup

`Measure-Startup.ps1` separately benchmarks published applications. Its `StartupProbe` project is excluded from the BenchmarkDotNet executable and loaded only through `DOTNET_STARTUP_HOOKS` in the child process. It redirects NINA's existing storage seam to an isolated directory and substitutes an in-memory settings provider. It records the first `MainWindow.ContentRendered` event, process CPU, JIT counters and memory, then publishes an atomic result so the runner can stop the test process without waiting for native SDK shutdown. It does not add hooks to production startup code. See `README.md` for the controlled workload and limitations.

## Contribution Notes

- Benchmark production code directly where possible instead of maintaining a second optimized implementation in this project.
- Keep legacy baselines self-contained and clearly named; they are comparison fixtures, not production alternatives.
- Update `README.md` when the canonical command or reference workload changes.
- Benchmark-only dependencies do not belong in NINA runtime license manifests because this project is not shipped.
