# NINA benchmarks

Run the offline sky-map comparison from the repository root in Release mode:

```powershell
dotnet run --project NINA.Benchmark\NINA.Benchmark.csproj -c Release -- --filter *SkyMapRenderingBenchmark*
```

`LegacyFullFrame` models the previous whole-catalogue scan, retained mutable annotations, GDI raster, and full WPF bitmap-copy path. `NewFullFrame` builds one viewport scene and draws it into a reusable WPF surface. The synthetic catalogue sizes mirror the order of magnitude of NINA's checked-in seed data.

Use `--filter *Layer*` to measure constellation/star, DSO, boundary, equatorial-grid, Alt/Az-grid, horizon scene generation, the orientation of 32 cached images and 32 changing camera-rectangle placements individually. `NewRasterOnly` isolates final image generation while `NewAltAzHorizonFullFrame` measures the complete time-dependent view. `NewAltAzDragFramePreparation` measures the normal rendering path's scene generation, cached-image projection and composition, camera-overlay projection, raster generation, grid and horizon. `NewAltAzSoftwareDragPreviewPreparation` forces WPF software rendering and measures the live interaction path that renders a 50% scratch frame and publishes a full-viewport preview surface. `NewAltAzSoftwareDragPreviewMaterialized` additionally forces a synchronous 1200x800 `RenderTargetBitmap` readback. `NewAltAzSoftwarePresentationOnly` isolates that diagnostic readback from frame preparation. `NewAltAzSoftwareFinalFrameMaterialized` measures the full-quality software frame emitted at the end of a drag. Images, bindings and visuals are constructed outside the measured operation.

Reference result from the stable job on an AMD Ryzen 9 7950X, .NET 10.0.10 and a 1200x800 viewport:

| Method | Mean | Allocated |
| --- | ---: | ---: |
| `LegacyFullFrame` | 23.150 ms | 32.25 MB |
| `NewFullFrame` | 12.415 ms | 1.56 MB |
| `NewAltAzHorizonFullFrame` | 3.367 ms | 28.82 KB |
| `NewAltAzDragFramePreparation` | 3.415 ms | 33.88 KB |
| `NewAltAzDragFrameMaterialized` | 20.395 ms | 36.48 KB |

In this comparison `NewFullFrame` is 1.86 times faster than `LegacyFullFrame` and uses 95.2% less managed memory. Preparation and WPF materialization are separate measurements so changes to scene and raster work can be distinguished from presentation cost. The observer snapshot, patterned images, binding, visual and render target are prepared outside each measured operation.

Software-only interaction release gate on the same AMD Ryzen 9 7950X, .NET 10.0.11, .NET SDK 10.0.400 and a 1200x800 viewport:

| Method | Mean | Allocated |
| --- | ---: | ---: |
| Previous retained-WPF materialized frame | 19.512 ms | 36.55 KB |
| `NewAltAzSoftwareDragPreviewPreparation` | 4.161 ms | 37.92 KB |
| `NewAltAzSoftwareDragPreviewMaterialized` | 5.762 ms | 38.31 KB |
| `NewAltAzSoftwarePresentationOnly` | 1.485 ms | 1.45 KB |
| `NewAltAzSoftwareFinalFrameMaterialized` | 5.312 ms | 38.19 KB |

The materialized software drag preview must remain below 16.67 ms on this machine to preserve a 60 FPS interaction budget. Production drag invalidations are coalesced to one preview per 60 Hz interval in both WPF rendering modes so mouse input cannot build a backlog of frames. The preparation and presentation-only cases keep regressions in either half of the path easy to identify.

BenchmarkDotNet is an MIT-licensed development-only dependency of `NINA.Benchmark`; it is not included in NINA's application or installer output.

## Target Crossing Prediction

Build with the repository's [.NET environment setup](../.agents/skills/nina-repository/references/testing-map.md#command-setup), then run from the solution root:

```powershell
dotnet build NINA.Benchmark/NINA.Benchmark.csproj -c Release --no-restore -m:1 `
    -p:UseSharedCompilation=false -p:GeneratePackageOnBuild=false -p:RunPostBuildEvent=Never
dotnet run --project NINA.Benchmark/NINA.Benchmark.csproj -c Release --no-build --no-restore -- `
    --target-diagnostics TestResults/target-prediction/diagnostics.json
dotnet run --project NINA.Benchmark/NINA.Benchmark.csproj -c Release --no-build --no-restore -- `
    --filter '*TargetPrediction*Benchmark*' --artifacts TestResults/target-prediction/BenchmarkDotNet.Artifacts
```

The job uses one launch, three warm-up iterations and eight measured iterations, with managed-memory diagnostics and a median column. Its generated builds disable compiler sharing, package creation and post-build events. Keep CPU-heavy builds and tests idle during measurement. Raw logs, CSV/JSON reports and the coordinate-evaluation diagnostic remain under ignored `TestResults/target-prediction`.

The legacy fixture is copied from the actual `ItemUtility` at `7359a0be18e234ab056c0029c424b6b5364f103a`. It retains rise/meridian bounds, the 1/5/10 minute sampling intervals, horizon rounding and retained predicted times between updates. Its only behavioral setup differences are a deterministic captured clock, counted coordinate transformations and suppressed logging. The production methods call `WaitLoopData.CalculateTargetExpectedTime` directly. Cold benchmarks bind the private cache writer once during setup; measured resets use that delegate without reflection. Both use the same synthetic zero UT1-UTC seed through the existing EOP database/cache path and packaged x64 native DLLs.

Cold methods clear the predicted event while retaining input construction outside measurement. Flat and ordinary terrain horizons include events five minutes and three hours ahead. Other cases cover 720 terrain segments, a narrow visibility window and a circumpolar target. `CachedUpdate` measures one update five seconds after a primed prediction. `Repeated36` measures 36 updates at five-second intervals, including the first cold result and 35 cache hits within the approved 300-second lifetime. Time and allocation for `Repeated36` are totals for the sequence, not per-update values.

Every start timestamp is pinned to the retained `initial-bounded-solver-diagnostics.json` snapshot, including both ordinary-horizon leads. Narrow-window geometry uses the same pinned flat-crossing reference timestamp and the public full coordinate transform. Workload construction never calls the production crossing solver, so changing its accuracy cannot move a workload or alter the legacy sampling count. Start and returned-event predicates are also checked through the full transform.

The adapter cost excludes generated expression getter/offset synchronization, instruction execution and scheduler overhead. Reading an unchanged offset no longer performs a coordinate transform, so repeated expression updates do not hide another production coordinate sample. Changing an offset still refreshes the horizon immediately. Production evaluation counts come from its returned diagnostic; legacy counts include its current-state, analytic-bound and custom-horizon coordinate transformations. The diagnostics record legacy success, qualifying-predicate status and event timestamps so an unresolved `--` result cannot be treated as a speedup. Functional and first-crossing accuracy tests remain in `NINA.Test`.

The accepted targets are at least 90% fewer coordinate evaluations over repeated ordinary-custom-horizon updates and at most 20% median cold-time regression for both flat and ordinary horizons. The near and far workloads must be assessed separately; a cheap failed legacy prediction is reported as a failure rather than a valid speed comparison.

Final reference comparison on 2026-10-08: AMD Ryzen 9 7950X, Windows 11 10.0.26200.9457, .NET SDK 10.0.401 and runtime 10.0.12, x64. Within its bounded search budget, the production contract allows up to 10 seconds of prediction error and detects qualifying windows lasting at least 10 seconds; budget exhaustion returns `Exhausted`. See the [owning astrometry contract](../NINA.Astrometry/ARCHITECTURE.md#fixed-target-crossings) for its limits. All 22 BenchmarkDotNet cases completed successfully with the unchanged captured workload and approved 300-second cache lifetime.

| Cold workload | Legacy median, us | Production median, us | Median change | Legacy allocated, B | Production allocated, B |
| --- | ---: | ---: | ---: | ---: | ---: |
| Flat, five-minute lead | 170.4 | 176.8 | +3.8% | 1704 | 392 |
| Flat, three-hour lead | 597.5 | 172.7 | -71.1% | 4728 | 392 |
| Ordinary terrain, five-minute lead | 312.9 | 266.9 | -14.7% | 2712 | 456 |
| Ordinary terrain, three-hour lead | 659.5 | 491.8 | -25.4% | 5400 | 616 |

All four flat/ordinary cold workloads pass the at-most-20% median regression target. The percentages above use measured medians; BenchmarkDotNet's default Ratio column compares means.

| Update workload | Legacy median, us | Production median, us | Legacy allocated, B | Production allocated, B |
| --- | ---: | ---: | ---: | ---: |
| Cached update, near | 652.78 | 43.70 | 5368 | 264 |
| Cached update, far | 684.03 | 44.47 | 5344 | 264 |
| 36 updates, near | 19701.86 | 1763.12 | 167280 | 10224 |
| 36 updates, far | 23450.33 | 2065.43 | 192440 | 10472 |

The complete repeated sequences reduce median time by 91.05% near and 91.19% far, with managed allocation reduced by 93.89% and 94.56% respectively. They each include one cold calculation and 35 cache hits; the near cold calculation takes 6 coordinate evaluations and the far calculation takes 11. A cached update takes 1 evaluation versus legacy's 15.

| Repeated workload | Legacy evaluations | Production evaluations | Reduction | Mandatory 90% target |
| --- | ---: | ---: | ---: | --- |
| 36 updates, near | 460 | 41 | 91.09% | Pass |
| 36 updates, far | 540 | 46 | 91.48% | Pass |

With 35 cache hits, these unchanged workloads permit at most 11 evaluations for the initial cold calculation near and 19 far. Both pass the mandatory count target, including their initial calculation.

| Difficult cold workload | Legacy median, us | Production median, us | Legacy allocated, B | Production allocated, B | Legacy / production evaluations |
| --- | ---: | ---: | ---: | ---: | ---: |
| Dense terrain | 321.9 | 1374.7 | 2712 | 936 | 7 / 21 |
| Circumpolar | 3872.0 | 5547.2 | 28920 | 4200 | 85 / 123 |
| Narrow visibility window | 3310.3 | 613.2 | 25584 | 680 | 75 / 13 |

Dense and circumpolar cold calculations are 4.27 and 1.43 times the legacy median respectively, with lower managed allocation. These difficult workloads are separate from the flat/ordinary cold acceptance target. Legacy returns an unresolved result for the narrow window while production returns a qualifying event, so its raw costs do not establish a valid speedup. All seven production scenarios returned qualifying events, checked independently through the full coordinate transform.

The final diagnostic is retained as `TestResults/target-prediction/final-diagnostics.json`; full timing reports and console output remain beside it. The historical `initial-bounded-solver-diagnostics.json` preserves the earlier 60-second-cache results: 69.13% and 68.52% fewer repeated evaluations, both below the mandatory target. Its pinned timestamps and geometry were reused without shifting starts or changing the measurement window for the final comparison.

## Optional Horizon Files

`HorizonFilePredictionBenchmark` measures supplied horizon files separately from the ordinary `*TargetPrediction*Benchmark*` filter. Set `NINA_TARGET_HORIZON_FILES` to absolute paths separated by the platform path separator (a semicolon on Windows). Input files and personal paths are not checked in. Run from the solution root after the normal Release build and .NET environment setup:

```powershell
$env:NINA_TARGET_HORIZON_FILES = (Resolve-Path $firstHorizon).Path + ';' + (Resolve-Path $secondHorizon).Path
dotnet run --project NINA.Benchmark/NINA.Benchmark.csproj -c Release --no-build -- --horizon-file-diagnostics TestResults/target-prediction/glasberg/diagnostics.json
dotnet run --project NINA.Benchmark/NINA.Benchmark.csproj -c Release --no-build -- --filter '*HorizonFilePredictionBenchmark*' --artifacts TestResults/target-prediction/glasberg/BenchmarkDotNet.Artifacts
```

The fixture assumes latitude 47 degrees north, longitude 8 degrees east, elevation 450 m, J2000 RA 20 degrees, declination 20 degrees and zero horizon offset. These are comparison assumptions, not metadata read from a file. Two files produce 16 cases: five-minute and three-hour leads, each with legacy/production cold and 36-update measurements. Updates occur every five seconds with an initially empty cache and the production 300-second cache lifetime.

Setup uses the existing horizon parser, including its comma/space handling and header warning. The first rising transition after the fixed UTC seed is located through public full coordinate transformations sampled every second and refined to one millisecond. Each actual lead start receives another independent first-window scan so an earlier opening is not skipped. Setup rejects inaccurate or nonqualifying production predictions. Parsing, reference scanning and input hashing are outside timing. The scan is a workload reference, not a proof that arbitrary subsecond windows cannot occur.

Diagnostics retain input SHA-256, vertex counts, altitude ranges, steep segments, independently refined window boundaries and every legacy/production event with its qualifying status, error and evaluation count. A separate declination-60 diagnostic exercises different geometry on the first file without expanding the timed case count. Treat timings as a valid cost comparison only when both predictions qualify in the independently identified first window; legacy lateness remains visible. Raw reports, console output and diagnostics stay in ignored `TestResults/target-prediction/glasberg`.

## Image Pipeline

`ImagePipelineBenchmark` and `ImagePipelineBayerBenchmark` measure the image pipeline of a light frame before and after the pins rewrite. `Optimized=False` runs the upstream NINA code paths and `Optimized=True` runs the pins pipeline. The setting is applied with `NINA.Image.Pipeline.ImagePipeline.Use` around each measured call and around the setup that prepares its input. Both settings receive the same frames, profile options and save locations.

### Build and Run

Build in Release on Linux. The project is self-contained, so the output directory is `NINA.Benchmark/bin/Release/net10.0/linux-x64` (`linux-arm64` on a Raspberry Pi):

```bash
nice -n 19 ionice -c 3 dotnet build NINA.Benchmark/NINA.Benchmark.csproj -c Release -m:6
```

The benchmarks need native libraries that load on the host: `libOpenCvSharpExtern.so`, `libcfitsio.so`, `libsofa_c.so` and `libnovas_c.so`. `NINA.Benchmark` references no OpenCvSharp runtime package. Copy the libraries into the output directory, or put their directory on `LD_LIBRARY_PATH` as `pins.service` does. The image pipeline benchmarks run in the host process, so they load the libraries next to the executable. BenchmarkDotNet's default toolchain, which the other benchmarks in this project use, builds and starts a generated child project without them; on Linux those benchmarks find the libraries only through `LD_LIBRARY_PATH`.

Run all image pipeline cases from the repository root:

```bash
export PINS_BENCH_SCRATCH_DIR=/path/to/scratch
nice -n 19 ionice -c 3 NINA.Benchmark/bin/Release/net10.0/linux-x64/NINA.Benchmark \
    --filter '*ImagePipeline*' --artifacts TestResults/image-pipeline/BenchmarkDotNet.Artifacts
```

Narrow the filter to a stage or class, for example `'*ImagePipelineBenchmark.LightFrame'`, `'*DetectStars*'` or `'*ImagePipelineBayerBenchmark*'`. The 52 default cases take about 3 minutes on the reference machine. BenchmarkDotNet cannot raise the process priority under `nice` and prints a warning for each case; that warning does not affect the run. The startup log can contain `DllLoader failed to load library libsofa_c.so` or `libcfitsio.so` when the libraries are not on `LD_LIBRARY_PATH`. The preload fails, and P/Invoke then loads the same libraries from the executable's directory.

| Variable | Effect |
| --- | --- |
| `PINS_BENCH_SCRATCH_DIR` | Directory for saved frames and the log file. The default is `TestResults/image-pipeline/scratch` below the current directory; an empty value stops every command except the star-field commands with exit code 2. Each iteration deletes its file, so one saved frame exists at a time: about 125 MB at 61 MP and 205 MB at 102 MP. |
| `PINS_BENCH_102MP` | `1` adds the `Mono102MP` frame to `ImagePipelineBenchmark` and the peak-memory mode. It adds 24 cases and about 3.5 minutes. |
| `PINS_BENCH_FITS_DIR` | Adds every `.fits`, `.fit` and `.fts` file in the directory as a frame named `Fits:<file name>`. A file with a `BAYERPAT` card in its primary header also runs in `ImagePipelineBayerBenchmark`. Pixel size and focal length come from its header. `--generate-starfields` writes reproducible frames of 10 to 120 MP for this; see [Synthetic star fields](StarFields/README.md). |

### Cases

Each case measures one public entry point. The input it receives in the application is built in an iteration setup, outside the measurement, from new image data under the same setting. No case reuses image data, statistics or a rendered image from an earlier iteration.

| Case | Measured | Input built outside the measurement |
| --- | --- | --- |
| `Statistics` | `IImageData.Statistics` of new image data | - |
| `Render` | `IImageData.RenderImage()` | - |
| `Stretch` | Linked `Stretch(0.2, -2.8)` | Rendered image with statistics; a colour frame debayered |
| `DetectStarsNormal`, `DetectStarsHigh` | `DetectStars` with sensitivity Normal or High, no noise reduction, no annotation | Stretched image as in a light frame; a colour frame debayered and stretched unlinked |
| `SaveFitsLegacy`, `SaveFitsCfitsio` | `SaveToDisk` as FITS with the legacy writer or uncompressed cfitsio | Image data with statistics |
| `SaveXisf`, `SaveXisfLz4Shuffle` | `SaveToDisk` as XISF uncompressed or LZ4 with byte shuffling, both with the profile's SHA-256 checksum | Image data with statistics |
| `AscomToImageData` | `CreateFlipped2DExposureData` and `ToImageData` from the driver's column-major `int[,]` | `int[,]` copy of the frame |
| `IndiFitsBlobToImageData` | `FITS.Load` of the in-memory blob an INDI camera sends | FITS blob written by the legacy writer |
| `LightFrame` | One light frame: render, debayer, stretch, star detection with the profile defaults, statistics awaited in parallel, and the FITS save | - |
| `Debayer` (Bayer class) | `Debayer` keeping the colour and luminance channels, as the default profile does | Rendered mosaic |
| `StretchUnlinked` (Bayer class) | Unlinked `Stretch`, including its per-channel statistics | Debayered image with statistics |

`LightFrame` mirrors `TakeExposure.ProcessImageData`. `ImagingVM.PrepareImage` runs on the thread pool while the sequence awaits the statistics, `ImageControlVM.PrepareImage` renders, debayers, stretches and detects stars, and `ImageSaveController` saves once the prepared image is ready. It uses a fresh profile's options: debayer with unlinked stretch for colour, stretch factor 0.2, black clipping -2.8, sensitivity High, no noise reduction, no annotation, and the legacy FITS writer. The `GC.Collect()` that follows every prepared image is included. The frame arrives as the `ushort[]` buffer of a native camera driver, which `ImageArrayExposureData` wraps without copying. INDI and ASCOM cameras add the cost of `IndiFitsBlobToImageData` or `AscomToImageData`.

The job runs 2 warm-up and 15 measured iterations with one invocation each. One invocation per iteration lets every iteration start from fresh inputs. BenchmarkDotNet warns that the iterations of `Statistics` and `Render` are shorter than 100 ms; one invocation is still timed with the high-resolution timer. Compare medians: the `Monitoring` strategy keeps outliers in the mean, such as page-cache writeback during the saves. A method that runs once per invocation is called 17 times per case and does not reach tier-1 compilation; its loops are optimized through on-stack replacement. To rule out a tiering effect, repeat a comparison with `DOTNET_TieredCompilation=0`. For the upstream code that changed medians by less than the noise, except `Statistics`, which ran up to about 20% slower without tiered PGO. `Allocated` counts managed memory on all threads. It excludes the native buffers of OpenCV and cfitsio, which the peak working set includes.

### Frames

The synthetic frames are deterministic: the same name always produces the same pixels. Both 61 MP frames are 9576x6388 like an IMX455, and `Mono102MP` is 11664x8750 like an IMX461. They model 3.76 µm pixels behind a 530 mm focal length, which gives 1.46"/px and selects the 1/3 downscale of High sensitivity. Each frame has:

- A sky background of 1200 ADU with a 400 ADU diagonal gradient.
- Read noise of 12 ADU plus shot noise of the background.
- One Gaussian star per 10,000 pixels, with FWHM from 2.5 to 6 px and a power-law brightness from 250 ADU. About 1% of the stars are saturated.
- One hot pixel per 10,000 pixels, between 20,000 and 65,535 ADU.

`Rggb61MP` is an RGGB mosaic, red at (0, 0), of a scene with a reddish sky and stars of random colour. High sensitivity detects 807 stars in `Mono61MP` and 786 in `Rggb61MP`. A star detection case throws if a synthetic frame yields no stars, and the global cleanup throws if the pipeline modified the shared input frame.

### Peak Memory

BenchmarkDotNet does not report peak memory. The peak-memory mode runs `LightFrame` in a new process for every frame and setting and prints a Markdown table:

```bash
nice -n 19 ionice -c 3 NINA.Benchmark/bin/Release/net10.0/linux-x64/NINA.Benchmark --image-pipeline-peak-memory [light frames]
```

The optional count processes several light frames in each process, as a sequence does. The default is 1. A count below 1, or arguments that cannot be read, print the usage and set exit code 2. Each child process runs the same executable with `--image-pipeline-light-frames <frame> <True|False> [light frames]`; that command can also be run on its own. The environment variables above apply to both.

The child builds the input frame, collects garbage, records the working set (`Before run`), resets the kernel's peak counter through `/proc/self/clear_refs` and then processes the light frames. The table reports:

- The time of each light frame. The first includes JIT compilation.
- `Process.PeakWorkingSet64`. It includes the resident input frame, as a camera buffer would be. On systems without `clear_refs` the value carries an asterisk and also includes the setup.
- `GC.GetTotalAllocatedBytes(true)` and the collections per generation during the light frames.
- The detected stars, the HFR, and whether the input frame is unchanged.

The peak working set of identical runs varies by up to about 10% with GC timing. Compare several runs before attributing a smaller difference to a change. Before trusting a faster star detection, check that the Stars and HFR columns match between the settings.

### Measurement Scope

- Saves write directly into `<PINS_BENCH_SCRATCH_DIR>/PlateSolver`. The benchmark points `CoreUtil.APPLICATIONTEMPPATH` at the scratch directory. In that directory `SaveDurability` skips the `fsync` that pins otherwise forces after every frame. The flush measures the disk and costs both pipelines the same, so the save cases cover serialization and the write into the page cache.
- The profile and the pluggable star detection and annotation behaviors are in-memory stand-ins built on `BenchmarkGetterProxy`. Nothing reads or writes the user's profiles. The log file is written below the scratch directory at warning level.
- The garbage collector runs in the workstation concurrent mode, the default of the pins executable and `pins.service`.

### Baseline

Reference run on 2026-12-19: Intel Core Ultra 7 270K Plus with 24 cores, Fedora Linux 45, .NET SDK 10.0.405 with runtime 10.0.16, BenchmarkDotNet 0.15.8. The run used `nice -n 19 ionice -c 3` while a file indexer and other builds loaded the machine, at a load average of about 4.5.

The pins pipeline did not replace any stage yet, so both settings ran the upstream code. Their difference is the noise of the harness on this machine. CPU-bound stages agree within about 6%; the XISF saves, which depend on the page cache, within about 30%. In later comparisons, treat smaller differences as noise or repeat the run.

| Case | Frame | Median, ms (`False`) | Median, ms (`True`) | Allocated, MB |
| --- | --- | ---: | ---: | ---: |
| `Statistics` | Mono61MP | 42.1 | 42.3 | 2.6 |
| `Render` | Mono61MP | 37.2 | 37.1 | 0.0 |
| `Stretch` | Mono61MP | 110.9 | 112.9 | 0.1 |
| `DetectStarsNormal` | Mono61MP | 512.7 | 507.1 | 600.7 |
| `DetectStarsHigh` | Mono61MP | 505.3 | 478.5 | 886.8 |
| `SaveFitsLegacy` | Mono61MP | 150.3 | 149.6 | 0.0 |
| `SaveFitsCfitsio` | Mono61MP | 69.8 | 70.3 | 0.0 |
| `SaveXisf` | Mono61MP | 83.5 | 80.2 | 233.4 |
| `SaveXisfLz4Shuffle` | Mono61MP | 113.3 | 111.7 | 422.3 |
| `AscomToImageData` | Mono61MP | 127.9 | 126.9 | 233.4 |
| `IndiFitsBlobToImageData` | Mono61MP | 62.6 | 61.6 | 116.7 |
| `LightFrame` | Mono61MP | 820.8 | 797.7 | 889.6 |
| `Statistics` | Rggb61MP | 44.0 | 42.0 | 2.6 |
| `Render` | Rggb61MP | 37.9 | 35.9 | 0.0 |
| `Debayer` | Rggb61MP | 339.4 | 338.5 | 466.7 |
| `Stretch` | Rggb61MP | 311.6 | 314.5 | 0.1 |
| `StretchUnlinked` | Rggb61MP | 393.7 | 385.0 | 8.1 |
| `DetectStarsNormal` | Rggb61MP | 934.9 | 929.4 | 672.2 |
| `DetectStarsHigh` | Rggb61MP | 839.7 | 793.9 | 866.2 |
| `SaveFitsLegacy` | Rggb61MP | 150.2 | 149.2 | 0.0 |
| `SaveFitsCfitsio` | Rggb61MP | 70.7 | 67.9 | 0.0 |
| `SaveXisf` | Rggb61MP | 64.2 | 77.8 | 233.4 |
| `SaveXisfLz4Shuffle` | Rggb61MP | 122.8 | 159.0 | 422.9 |
| `AscomToImageData` | Rggb61MP | 127.2 | 124.4 | 233.4 |
| `IndiFitsBlobToImageData` | Rggb61MP | 62.2 | 62.5 | 116.7 |
| `LightFrame` | Rggb61MP | 1764.5 | 1682.3 | 1343.8 |

Allocation was identical for both settings. Rendered, debayered and stretched images are OpenCV matrices in native memory, so `Allocated` does not show them; the peak working set below includes them.

With `PINS_BENCH_102MP=1`, the 102 MP frame took these medians (`False` / `True`): `Statistics` 70.1 / 72.1 ms, `DetectStarsHigh` 859.2 / 892.3 ms, `SaveFitsLegacy` 250.9 / 250.8 ms and `LightFrame` 1368.9 / 1356.1 ms, with 1507 MB allocated per light frame. The whole run of 76 cases took 10.5 minutes. Repeating the 61 MP cases in that run moved CPU-bound medians by up to 8% and the XISF saves by up to 47%.

Peak memory, one light frame per process (`--image-pipeline-peak-memory`):

| Frame | Optimized | Light frame, ms | Peak working set, MiB | Before run, MiB | Allocated, MiB | GC gen0/1/2 | Stars | HFR |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Mono61MP | False | 1028 | 633 | 173 | 890 | 55/18/7 | 807 | 2.665 |
| Mono61MP | True | 1051 | 632 | 173 | 890 | 56/21/8 | 807 | 2.665 |
| Rggb61MP | False | 2031 | 2175 | 173 | 1344 | 56/19/9 | 786 | 2.800 |
| Rggb61MP | True | 2015 | 2175 | 173 | 1344 | 56/19/9 | 786 | 2.800 |
| Mono102MP | False | 1619 | 973 | 251 | 1508 | 93/27/11 | 1370 | 2.627 |
| Mono102MP | True | 1634 | 977 | 251 | 1508 | 93/27/11 | 1370 | 2.627 |

Three light frames per process (`--image-pipeline-peak-memory 3`) show the heap a sequence keeps between frames:

| Frame | Optimized | Light frames, ms | Peak working set, MiB | Allocated, MiB | GC gen0/1/2 |
| --- | --- | ---: | ---: | ---: | ---: |
| Mono61MP | False | 1024, 796, 804 | 874 | 2669 | 169/63/25 |
| Mono61MP | True | 1024, 808, 819 | 876 | 2669 | 168/62/24 |
| Rggb61MP | False | 2005, 1739, 1808 | 3925 | 4031 | 165/54/24 |
| Rggb61MP | True | 2042, 1824, 1900 | 4029 | 4031 | 165/54/24 |

Every run left the input frame unchanged.

### First Comparison

Run on 2026-12-19 at commit da27d19, same machine and commands as the baseline, at a load average of about 11 from other builds. Stages not listed (star detection, cfitsio, XISF, INDI blob) are not replaced yet; their differences are within the noise described above.

| Case | Frame | Median, ms (`False`) | Median, ms (`True`) | Allocated, MB (`False` / `True`) |
| --- | --- | ---: | ---: | ---: |
| `Statistics` | Mono61MP | 42.8 | 4.7 | 2.6 / 7.5 |
| `Render` | Mono61MP | 36.0 | 0.2 | 0.0 / 0.0 |
| `Stretch` | Mono61MP | 110.7 | 8.2 | 0.1 / 0.1 |
| `Stretch` | Rggb61MP | 303.1 | 17.7 | 0.2 / 0.1 |
| `Debayer` | Rggb61MP | 329.2 | 30.9 | 466.7 / 466.7 |
| `StretchUnlinked` | Rggb61MP | 386.2 | 27.5 | 8.1 / 15.6 |
| `SaveFitsLegacy` | Mono61MP | 147.8 | 21.7 | 0.0 / 0.0 |
| `AscomToImageData` | Mono61MP | 126.0 | 14.8 | 233.4 / 116.7 |
| `LightFrame` | Mono61MP | 772.5 | 487.6 | 889.6 / 893.4 |
| `LightFrame` | Rggb61MP | 1663.5 | 860.8 | 1343.8 / 1355.5 |

Peak memory, one light frame per process: Mono61MP 635 → 519 MiB, Rggb61MP 2176 → 2183 MiB; star detection sets the peak of the colour frame. Both settings found the same stars with the same HFR, and every run left the input frame unchanged.

### Second Comparison

Run on 2026-12-19 at commit fbde90a, which adds the pins star detection and the faster compatibility layer. The load average was 2 to 9.

From this commit on, `Optimized=False` no longer equals the `unstable` branch: the upstream code paths run through the faster `System.Windows.Compat`, which is shared by both settings and by plugins such as Hocus Focus. The columns therefore show three states:

- **unstable**: the `False` column of the first comparison, which matches the `unstable` branch.
- **Upstream code, new compat**: `Optimized=False` in this run.
- **pins pipeline**: `Optimized=True` in this run.

| Case | Frame | unstable, ms | Upstream code, new compat, ms | pins pipeline, ms |
| --- | --- | ---: | ---: | ---: |
| `Render` | Mono61MP | 36.0 | 6.5 | 0.1 |
| `Stretch` | Mono61MP | 110.7 | 25.0 | 7.3 |
| `Stretch` | Rggb61MP | 303.1 | 67.2 | 17.5 |
| `Debayer` | Rggb61MP | 329.2 | 106.9 | 30.0 |
| `StretchUnlinked` | Rggb61MP | 386.2 | 129.0 | 26.3 |
| `DetectStarsNormal` | Mono61MP | 509.1 | 505.3 | 50.5 |
| `DetectStarsNormal` | Rggb61MP | 964.9 | 756.4 | 41.2 |
| `DetectStarsHigh` | Mono61MP | 472.8 | 461.2 | 50.1 |
| `DetectStarsHigh` | Rggb61MP | 838.7 | 610.6 | 38.3 |
| `LightFrame` | Mono61MP | 772.5 | 691.7 | 87.7 |
| `LightFrame` | Rggb61MP | 1663.5 | 1023.8 | 123.3 |

`Statistics`, `SaveFitsLegacy` and `AscomToImageData` match the first comparison. The light frame uses the built-in star detection; with Hocus Focus selected, the detection step runs the plugin instead.

Peak memory, one light frame per process:

| Frame | Optimized | Light frame, ms | Peak working set, MiB | Allocated, MiB | Stars | HFR |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Mono61MP | False | 923 | 633 | 890 | 807 | 2.665 |
| Mono61MP | True | 230 | 373 | 29 | 807 | 2.665 |
| Rggb61MP | False | 1336 | 2174 | 1344 | 786 | 2.800 |
| Rggb61MP | True | 279 | 1448 | 515 | 786 | 2.800 |

The single light frame includes JIT compilation. Every run left the input frame unchanged.

### Final Run

Run on 2026-12-24 at commit 30fe357, with other programs at a higher priority and a load average of 18. Only the pins pipeline was measured; the `unstable` column repeats the values above.

| Case | Frame | unstable, ms | pins pipeline, ms |
| --- | --- | ---: | ---: |
| `Statistics` | Mono61MP | 42.8 | 7.6 |
| `Stretch` | Mono61MP | 110.7 | 8.4 |
| `Stretch` | Rggb61MP | 303.1 | 18.8 |
| `Debayer` | Rggb61MP | 329.2 | 31.0 |
| `DetectStarsNormal` | Mono61MP | 509.1 | 98.2 |
| `DetectStarsNormal` | Rggb61MP | 964.9 | 35.0 |
| `DetectStarsHigh` | Mono61MP | 472.8 | 58.1 |
| `DetectStarsHigh` | Rggb61MP | 838.7 | 40.7 |
| `SaveFitsLegacy` | Mono61MP | 147.8 | 26.4 |
| `AscomToImageData` | Mono61MP | 126.0 | 18.4 |
| `LightFrame` | Mono61MP | 772.5 | 92.6 |
| `LightFrame` | Rggb61MP | 1663.5 | 129.6 |

The times depend on how many cores the other programs leave. `DetectStarsNormal` for the mono frame took between 50 and 125 ms within this run. A second run, while the load average rose from 14 to 25, took 138.0 ms (Mono61MP) and 205.6 ms (Rggb61MP) for `LightFrame`.

Since commit 5875ea8, the parallel loops leave one core and the thread pool free for the internal guider. On 24 cores this makes no measurable difference. The states before and after it ran in turns on 2026-12-25, three times each, at a load average of 18 to 25. The medians of `LightFrame` were 126, 151 and 113 ms before and 106, 120 and 104 ms after it for Mono61MP, and 156, 215 and 134 ms before and 187, 140 and 138 ms after it for Rggb61MP.

On four efficiency cores (`taskset -c 8-11`), the free core counts. Both states measured right after each other on 2026-12-25 at commit 5875ea8. The state of `unstable` is `Optimized=False` at commit da27d19, which still had its compatibility layer:

| Case | Frame | unstable, ms | pins pipeline, ms |
| --- | --- | ---: | ---: |
| `LightFrame` | Mono61MP | 928.1 | 220.0 |
| `LightFrame` | Rggb61MP | 1869.9 | 416.6 |

Peak working set of one light frame: Mono61MP 372 MiB, Rggb61MP 1444 MiB, with the same stars and HFR as before.

## Autofocus

`--compare-autofocus` shows that the built-in autofocus finds the same focus position with the pins pipeline as with the upstream code. It runs `AutoFocusVM.StartAutoFocus` on a focus series from the [star-field generator](StarFields/README.md#variants) instead of a camera and focuser: 13 frames of one star field at focuser positions 9400 to 10600, with best focus at 10030. Each series runs with Star HFR and every curve fitting, and with contrast detection and every contrast measure. Every exposure gets the frame at the position the autofocus asks for; the exposure that validates the calculated position gets the nearest frame. A position outside the series stops the run.

```bash
NINA.Benchmark --generate-starfields /path/to/focus --sizes 26 --sensors mono --variants focus
export PINS_BENCH_SCRATCH_DIR=/path/to/scratch
nice -n 19 ionice -c 3 NINA.Benchmark/bin/Release/net10.0/linux-x64/NINA.Benchmark --compare-autofocus /path/to/focus
PINS_LEGACY_IMAGE_PIPELINE=1 nice -n 19 ionice -c 3 NINA.Benchmark/bin/Release/net10.0/linux-x64/NINA.Benchmark --compare-autofocus /path/to/focus
```

The command takes every series in the directory and runs each autofocus method twice: with `ImagePipeline.Use(false)` (upstream) and `Use(true)` (pins). With `PINS_LEGACY_IMAGE_PIPELINE=1` the output starts with `Default image pipeline of this process: upstream`, and a third run without `Use` shows the rollback path of the field. Per series it prints the measurement of each frame and the focus position of each method. The comparison covers the autofocus report, every focus point with its error, every exposure with its star count, HFR and a hash of all detected stars, and the reason a run stopped. It also checks that each run took its own code: in the pins run the pins pipeline prepared every image, and for Star HFR in a pixel format that the pins star detection takes rather than passing it on to the upstream detection; in the upstream and rollback runs the upstream code prepared every image with the upstream pipeline selected. The exit code is 0 when every run equals the upstream run in all of these and took its own code, and every Star HFR run found a focus position; 1 otherwise; and 2 when the arguments, `PINS_BENCH_SCRATCH_DIR` or the JSON sidecars of the series cannot be read. A FITS file that cannot be read fails the runs that load it, with the error in the notes. A contrast run may stop without a focus position, because Sobel and Laplace can leave the series (see below). Below the table, a note gives the reason for each run without a report: the message of an exception that left the replay's camera, image preparation or star detection, or else whether `AutoFocusVM` stopped before or after its fit. The log has the details. The log and the autofocus reports go to `PINS_BENCH_SCRATCH_DIR`, by default `TestResults/autofocus`.

Run on 2026-12-19 on `perf/image-pipeline`, with the default profile and the series' step size of 100 (4 initial offset steps, R² threshold 0.7). Upstream, pins and rollback gave identical results in every value of every run; each cell shows the focus position and its distance to best focus in steps:

| Method | 26 MP mono | 26 MP OSC | 60 MP mono | 60 MP OSC |
| --- | ---: | ---: | ---: | ---: |
| Star HFR, trendlines | 10024 (−0.06) | 10024 (−0.06) | 10022 (−0.08) | 10022 (−0.08) |
| Star HFR, parabolic | 10026 (−0.04) | 10033 (+0.03) | 10024 (−0.06) | 10026 (−0.04) |
| Star HFR, trend parabolic | 10025 (−0.05) | 10028 (−0.02) | 10023 (−0.07) | 10024 (−0.06) |
| Star HFR, hyperbolic | 10031 (+0.01) | 10030 (0.00) | 10030 (0.00) | 10030 (0.00) |
| Star HFR, trend hyperbolic | 10028 (−0.02) | 10027 (−0.03) | 10026 (−0.04) | 10026 (−0.04) |
| Contrast, Sobel | 10054 (+0.24) | 9981 (−0.49) | stopped at 10700 | 9979 (−0.51) |
| Contrast, Laplace | 10156 (+1.26) | stopped at 9300 | 9759 (−2.71) | 10013 (−0.17) |
| Contrast, Statistics | 10027 (−0.03) | 10026 (−0.04) | 10027 (−0.03) | 10026 (−0.04) |

Repeated on 2026-12-24 at commit 30fe357 with upstream and pins, without the rollback run: the same positions, and again identical values.

Sobel and Laplace measure the gradient of the stretched frame, which on a sparse star field is dominated by background noise: across the series their values change by about 1 % or less, against a factor of about 2 for Statistics on the mono series and 7 to 9 % on the OSC series. Their curves are flat, so their positions scatter and the autofocus can extend the curve beyond the series. This is the same with both pipelines.

Measurements of the 26 MP mono series, identical in all three runs. Stars and HFR come from the Star HFR runs, the contrast values from the contrast runs; `-` marks a position the run did not measure:

| Position | Stars | HFR | Sobel | Laplace | Statistics |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 9400 | - | - | - | - | - |
| 9500 | - | - | - | - | - |
| 9600 | 159 | 8.9654 | - | - | 3.4869 |
| 9700 | 218 | 6.9965 | 102.1071 | 246.4911 | 3.6561 |
| 9800 | 264 | 5.1192 | 102.2224 | 246.5835 | 3.9978 |
| 9900 | 191 | 3.2805 | 102.5546 | 246.4703 | 4.8739 |
| 10000 | 142 | 2.0033 | 102.6182 | 246.5253 | 7.1952 |
| 10100 | 160 | 2.4082 | 102.7935 | 246.5587 | 6.1320 |
| 10200 | 228 | 3.9249 | 102.7125 | 246.5928 | 4.4008 |
| 10300 | 269 | 5.8283 | 101.7980 | 246.5012 | 3.8254 |
| 10400 | 185 | 7.7724 | 102.0793 | 246.5803 | 3.5727 |
| 10500 | - | - | 102.2092 | 246.4520 | - |
| 10600 | - | - | - | 246.5632 | - |

One series per process with upstream, pins and rollback took 68 s at 26 MP mono, 91 s at 26 MP OSC, 146 s at 60 MP mono and 203 s at 60 MP OSC, with a peak working set of 1.9, 2.6, 3.5 and 4.3 GB. Only the frame in use is held in memory.

`NINA.Test` runs the same replay in `AutoFocusEquivalenceTest` on series generated in memory, mono at 1936 × 1216 px and OSC at 3096 × 2080 px, with every method, in about 30 seconds. It requires identical results, each run on its own code, and for Star HFR and Statistics a focus position within a quarter step of best focus.

## Published Application Startup

Run these commands from the solution root in PowerShell 7 using the repository's [.NET environment setup](../.agents/skills/nina-repository/references/testing-map.md#command-setup). Each publish destination must be empty.

```powershell
./.github/scripts/publish-application.ps1 -Mode Baseline -OutputDirectory TestResults/readytorun/baseline
./.github/scripts/publish-application.ps1 -Mode ReadyToRun -OutputDirectory TestResults/readytorun/readytorun
./.github/scripts/publish-application.ps1 -Mode ReadyToRunComposite -OutputDirectory TestResults/readytorun/composite
./NINA.Benchmark/Measure-Startup.ps1 `
    -BaselineDirectory TestResults/readytorun/baseline `
    -ReadyToRunDirectory TestResults/readytorun/readytorun `
    -CompositeDirectory TestResults/readytorun/composite `
    -SeedDirectory TestResults/readytorun/seed `
    -OutputDirectory TestResults/readytorun/measurements -Iterations 12
```

Prepare the seed directory with a copy of `NINA.sqlite` and a `Profiles` directory containing one benchmark profile with no automatic device connections. Do not point it at live user storage. Each launch receives its own copy of the seed. The probe redirects application storage, uses in-memory application settings, suppresses the update check and moves the 1280x800 window off screen. It exits at the first rendered main window. Background operations may still be running at that point.

The runner warms each variant once, then rotates all six launch orders across the measured rounds. No build or other CPU-heavy work should run during the measured series. `startup.csv` retains every observation, including warm-ups with iteration zero; `summary.json` excludes those warm-ups. Per-launch JSON files, logs and isolated state directories are retained for diagnosis.

This measures new-process startup with warm filesystem caches. It does not measure startup after reboot, hardware connection, third-party plugin workloads or steady-state image processing. JIT compilation time is accumulated across JIT threads and must not be subtracted directly from wall time. Working set and private bytes are snapshots at first render, not peak or steady-state memory. The installed NINA application is not replaced. ReadyToRun is intended to reduce startup JIT work; tiered compilation remains enabled so hot methods can still receive optimized JIT code. See Microsoft's [ReadyToRun documentation](https://learn.microsoft.com/en-us/dotnet/core/deploying/ready-to-run).

Reference comparison on 2026-09-30: NINA 3.3.0.1062, AMD Ryzen 9 7950X, Windows 11 Pro 10.0.26200, .NET SDK 10.0.401 and runtime 10.0.12. All three variants used the same optimized Release source, self-contained `win-x64`, one default profile, the same copied database and no external plugins in the timed workload. Twelve measured launches per variant followed one warm-up each.

| Metric | Baseline | ReadyToRun | Composite ReadyToRun |
| --- | ---: | ---: | ---: |
| Median first render | 2667.1 ms | 2020.6 ms | 1782.8 ms |
| Startup reduction | - | 24.2% | 33.2% |
| Observed startup range | 2583.5-2764.6 ms | 1928.5-2119.1 ms | 1724.4-1944.5 ms |
| Median process CPU | 4523.4 ms | 3523.4 ms | 3000.0 ms |
| Median JIT compilation time | 1617.9 ms | 661.1 ms | 432.3 ms |
| Median working set at first render | 340.7 MiB | 337.1 MiB | 338.1 MiB |
| Median private bytes at first render | 381.8 MiB | 384.9 MiB | 384.5 MiB |
| Published bytes excluding PDBs and documentation | 476.4 MiB | 537.2 MiB | 594.6 MiB |
| Compressed unsigned MSI including documentation | 166.7 MiB | 190.3 MiB | 203.2 MiB |

Ordinary ReadyToRun is the release-workflow choice. Composite saves another 237.8 ms in this workload, with another 57.4 MiB of published payload and 12.9 MiB of compressed MSI. Keep composite available for experiments rather than assuming that this machine's warm-cache results apply to cold disk reads or all plugin combinations. Neither result demonstrates a steady-state imaging speedup.

The local check also loaded and initialized a synthetic external MEF plugin in all three variants, built all three MSIs and compared extracted runtime files with their published SHA-256 hashes for ordinary and composite ReadyToRun. This verifies package selection and basic extension loading; it does not replace production certificate signing, installer upgrade tests or hardware testing. Installer builds retain the existing WiX deprecation, file metadata and same-version upgrade warnings. Local raw measurements and package checks are retained under `TestResults/readytorun`.
