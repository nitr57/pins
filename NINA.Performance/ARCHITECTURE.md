# NINA.Performance Architecture

`NINA.Performance` holds the pins performance optimizations. It is not present in upstream NINA. [README.md](README.md) lists the NINA bugs found on the way and what pins does about each one.

The upstream code stays compiled and unchanged. It is the reference that every optimization must match, and keeping it untouched keeps upstream merges cheap. The optimizations plug into a few hooks in files that pins already changed.

## How It Plugs In

| Part | Where | Role |
| --- | --- | --- |
| Hook | `NINA.Image/Pipeline/IImagePipeline.cs` | Interface that the call sites below use for statistics, rendering, FITS data and camera arrays |
| Switch | `NINA.Image/Pipeline/ImagePipeline.cs` | `Current` is the registered pipeline, or `null` while the upstream code runs |
| Call sites | `NINA.Image/ImageData/BaseImageData.cs` | `Statistics`, `RenderImage` and `RenderBitmapSource` ask `ImagePipeline.Current` and fall back to upstream |
| Call sites | `NINA.Image/FileFormat/FITS/FITS.cs` | `Write` hands the pixel data of the legacy FITS writer to the pipeline |
| Call sites | `NINA.Equipment/Equipment/MyCamera/AscomCamera.cs` | `DownloadExposure` converts the `[x, y]` image array of ASCOM and Alpaca cameras through `ImagePipeline.CreateFlipped2DExposureData`; pins clamps `int` and `uint` values outside 0 to 65535 instead of wrapping them and logs how many it clamped. The result is the factory's `ImageArrayExposureData`, not a `Flipped2DExposureData`; if the factory returns `null` there, the upstream conversion runs |
| Star detection | `PinsImagePipeline.RenderImage` | Renders with `PinsStarDetection` when the injected detection is exactly the built-in `StarDetection`; a plugin's detection, such as Hocus Focus, is kept |
| Star detection | `NINA/Utility/IoCBindings.cs` | Registers `PerformanceModule.CreateStarDetection()` as the built-in `StarDetection`, which also reaches callers that use it directly, such as the built-in autofocus |
| Registration | `PerformanceModule.Register()` | Called once at startup in `NINA/Program.cs`, which then logs the active path, in `NINA.Test/PerformanceModuleSetup.cs` for the test suite and in `NINA.Benchmark/Program.cs`. It does not log, because the benchmark redirects the log directory after it |
| Compat access | `System.Windows.Compat/Properties/AssemblyInfo.cs` | `InternalsVisibleTo("NINA.Performance")`, to read and wrap pixel `Mat`s without copying |
| Path proof | `PipelineTrace.cs` | Each pins stage records itself once it has produced its result. `Properties/AssemblyInfo.cs` opens the internals to `NINA.Test` and `NINA.Benchmark` |

`NINA.Image` cannot reference this project, because this project builds on the `NINA.Image` types. The hook interface lives in `NINA.Image` for that reason.

`PinsStarDetection` derives from the upstream `StarDetection` and keeps its `ContentId`, because profiles store the selected detection by that id. It runs the pins implementation only while the pins pipeline is selected and the image is Gray16, or Rgb48 for colour; otherwise it runs the upstream detection.

Images rendered by the pins pipeline are `PinsRenderedImage` and `PinsDebayeredImage`. Their stretch, debayer and re-render steps return pins images again, so the upstream orchestration (for example `ImageControlVM.PrepareImage`) stays in the pins pipeline from the raw frame to the stretched bitmap.

## Selecting A Path

- Default: the pins pipeline runs once `PerformanceModule.Register()` has been called. At startup the log states the active path: `Image pipeline: pins …` or `Image pipeline: upstream …`.
- `PINS_LEGACY_IMAGE_PIPELINE=1` makes the upstream code the default for the whole process, as a fallback in the field.
- `ImagePipeline.Use(bool)` selects a path for the current async flow until the returned scope is disposed. Tests and benchmarks use it to run both paths on the same input. `Use(true)` throws when no pipeline is registered, so a comparison cannot run the upstream code on both sides.
- Objects keep the path they were set up with after the scope ends: a `PinsRenderedImage` stretches and debayers with the pins code, and image statistics use the path that is selected when they are first awaited.

### Proving That The Pins Code Ran

Every pins stage falls back to the upstream code for input it does not handle, so an equivalence test alone cannot tell a fast path from a fallback. `PipelineTrace.Record()` collects the stages that ran in the current async flow. `Equivalence.RunBoth*` in `NINA.Test` asserts that the upstream side ran none and that the pins side ran every stage the test names; the autofocus replay records whether `PinsStarDetection` took each image.

### Fall Back To The Upstream Code

The variable is read once when the process starts, so a change needs a restart. For the systemd service from `packaging/systemd/pins.service`:

```bash
sudo systemctl edit pins
```

Add these lines, save, then restart with `sudo systemctl restart pins`:

```ini
[Service]
Environment=PINS_LEGACY_IMAGE_PIPELINE=1
```

When PINS is started from a shell, prefix the command: `PINS_LEGACY_IMAGE_PIPELINE=1 ./NINA`. Remove the line, or set any other value, and restart to return to the pins pipeline.

The variable switches back everything that goes through `IImagePipeline`:

- image statistics, rendering, stretch and debayer
- the FITS writer
- the conversion of ASCOM and Alpaca image arrays, including the clamping of out-of-range values: they wrap again as upstream does
- the built-in star detection
- the upstream bug fixes listed in `NINA.Test/Image/Pipeline/KnownUpstreamBugs.cs`

It does not switch back the changes in `System.Windows.Compat`; to remove them, install the previous PI 'N' Stars package:

- Parallel pixel copies and banded colour remapping produce the same pixels as before.
- `BitmapSource.Format` now reports the format a bitmap was created with, for example `Bgr32` or `Pbgra32` instead of `Bgra32`. The pixel bytes are unchanged, but code that branches on the format can take another branch; see the `System.Windows.Compat` entry in `CHANGELOG.md`.

Plugins that use `CfaLuminance` follow the variable only if they check it themselves.

## Layout

| Folder | Contents |
| --- | --- |
| `Image/` | Statistics, rendering, stretch and debayer of `IImageData`, and the flip of camera arrays |
| `FileFormat/` | Writing image files |
| `StarDetection/` | The built-in star detection: structure image, blob measurement |

## Public API For Plugins

`NINA.Performance.Image.CfaLuminance` gives plugins the luminance of a Bayer mosaic exactly as `ImageUtility.Debayer(..., saveLumChannel: true)` computes it, without the two RGB48 images upstream builds on the way, either as `ushort[]` or as a CV_32FC1 `Mat`. It exists only in PI 'N' Stars, so plugins look it up at runtime and keep the upstream path as the fallback. `CfaLuminanceTest` pins it to the upstream debayer and to `Mat.ConvertTo`.

## Threads

Every parallel loop over pixels, here and in `System.Windows.Compat`, takes its options from `PixelLoops.Options`. It runs on the calling thread and on helper threads that all loops share. One loop uses one thread fewer than there are cores; each further loop at the same time adds its calling thread, for example the statistics of a frame that is being debayered.

The internal guider works next to the image processing. A guide frame needs a core, and most cameras need a thread pool thread to hand it over: the INDI camera decodes its FITS image there, most other drivers download there, and an ASCOM or Alpaca mount gets its pulse there. A loop with the default options takes every core and every thread of the pool, and the guide frame waits until the loop ends.

- The caller works as well and takes back what no helper has started, so it never waits for helpers that work on another loop.
- A caller with a scheduler of its own keeps its loops there. The autofocus analysis of Hocus Focus has such a scheduler, which leaves a core free as well.

`ThreadPoolStaysFreeTest` runs each step while the thread pool is blocked. Add new steps with parallel loops there.

## Contract

Every optimization produces the same result as the upstream code path. Where an exact match is impossible, the tolerance is named in the equivalence tests and explained there.

A bitmap rendered by the pins pipeline shows the raw pixel array itself, where upstream copies it. Code that writes to `RawImageData.Data.FlatArray` after `RenderImage()` therefore changes the bitmap as well. Copy the array before changing it, or change it before rendering.

Upstream bugs are fixed in the pins path on purpose, and only there: the upstream code stays the unchanged reference. Each fix is listed in `NINA.Test/Image/Pipeline/KnownUpstreamBugs.cs`, and its test asserts both the corrected pins result and that upstream still has the bug, so an upstream fix shows up as a failing test.

A bug is kept when a fix would change which stars are detected, or when it is in upstream code that pins doesn't replace. [README.md](README.md#known-upstream-bugs) lists the fixed and the kept bugs with their effect and a suggested fix. Add new findings there.

To add an optimization:

1. Hook it in at the highest call site that pins already changed, so one hook covers the whole chain below it.
2. Put the implementation in this project, in the folder of its area. Give parallel loops `PixelLoops.Options` (see [Threads](#threads)).
3. Add an equivalence test that runs both paths through `ImagePipeline.Use`, and a benchmark case in `NINA.Benchmark`.
