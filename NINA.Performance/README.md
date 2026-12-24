# NINA.Performance

`NINA.Performance` makes the image pipeline of pins faster: image statistics, rendering, stretch, debayer, the built-in star detection, the FITS writer and the conversion of ASCOM and Alpaca camera arrays. It is not part of upstream NINA.

| Topic | Document |
| --- | --- |
| Hooks, the switch back to the upstream code, rules for new optimizations | [ARCHITECTURE.md](ARCHITECTURE.md) |
| Measuring, and the results so far | [NINA.Benchmark/README.md](../NINA.Benchmark/README.md#image-pipeline) |

## Known Upstream Bugs

pins returns the same results as the upstream code it replaces. That includes results that are wrong because of a bug in NINA. This section lists the NINA bugs found while the pipeline was ported, what pins does about each one and how to fix it upstream.

- **Fixed:** pins replaces the code, and the upstream result is unusable, such as a white image.
- **Kept:** a fix would change which stars are detected, or the bug is in a NINA file that pins leaves unchanged to keep upstream merges cheap.
- **No effect:** the bug can't occur in pins, or nothing calls the code.

"The same results" compares pins with the upstream code running on `System.Windows.Compat`, not with NINA on Windows.

File names and line numbers refer to NINA `develop` at `d85f0ca` (3.3.0.1074). Every bug was reproduced in pins, except where an entry says that it was read from the code.

| Bug | Where in NINA | In pins |
| --- | --- | --- |
| [Saturated frames have a median of 0](#saturated-frames-have-a-median-of-0) | `ImageStatistics.cs:98` | Fixed |
| [Unlinked stretch returns a white image](#unlinked-stretch-returns-a-white-image) | `DebayeredImage.cs:71` | Fixed |
| [Camera values outside 0 to 65535 wrap](#camera-values-outside-0-to-65535-wrap) | `ExposureData.cs:178`, `:197` | Fixed |
| [Autofocus fails when a frame has no stars](#autofocus-fails-when-a-frame-has-no-stars) | `AutoFocusVM.cs:562` | Kept |
| [High sensitivity never uses the ½ resize factor](#high-sensitivity-never-uses-the--resize-factor) | `StarDetection.cs:95` | Kept |
| [Noise reduction removes the smoothing on small frames](#noise-reduction-removes-the-smoothing-on-small-frames) | `StarDetection.cs:940`, `:959` | Kept |
| [The edge detector reads the unprocessed border](#the-edge-detector-reads-the-unprocessed-border) | `NoBlurCannyEdgeDetector.cs:227` | Kept |
| [Bitmaps become exposure data with a wrong bit depth or length](#bitmaps-become-exposure-data-with-a-wrong-bit-depth-or-length) | `ImageArrayExposureData.cs:78`, `:114` | Kept |
| [Debayer fails on frames 1 px wide or high](#debayer-fails-on-frames-1-px-wide-or-high) | `BayerFilter16bpp.cs:317` | Kept |
| [Stretch ignores the row padding](#bugs-without-effect-in-pins) | `ColorRemappingGeneral.cs:101` | No effect |
| [Red and blue weights are swapped in star detection](#bugs-without-effect-in-pins) | `StarDetection.cs:114` | No effect |
| [The 32-bit option for ASCOM cameras does nothing](#bugs-without-effect-in-pins) | `ExposureData.cs:78` | No effect |
| [Negative 32-bit values become white](#bugs-without-effect-in-pins) | `ImageArray.cs:74` | No effect |
| [The `float` FITS writer reads past the array](#bugs-without-effect-in-pins) | `CFitsioFITS.cs:49` | No effect |

## Fixed Bugs

[`KnownUpstreamBugs.cs`](../NINA.Test/Image/Pipeline/KnownUpstreamBugs.cs) names these three. Their tests assert the corrected result in pins and that upstream still has the bug, so a fix in NINA shows up as a failing test. `PINS_LEGACY_IMAGE_PIPELINE=1` switches the fixes off.

### Saturated Frames Have A Median Of 0

The search for the median stops at 65534. A frame whose median is 65535, such as an overexposed flat, reports a median of 0, and everything that uses the median works with that value. pins includes 65535 in the search.

### Unlinked Stretch Returns A White Image

`DebayeredImage.Stretch` falls back to a linked stretch only when no colour planes object exists. When just the luminance was saved, the object exists with empty red, green and blue planes, and the stretch computed from them turns the image white. pins falls back to the linked stretch in this case too.

### Camera Values Outside 0 To 65535 Wrap

ASCOM and Alpaca cameras deliver their frames as 32-bit values, which NINA casts to 16 bit unchecked: 70000 becomes 4464, and -5 becomes 65531, almost white. pins limits `int` and `uint` values to 0 to 65535 and logs how many it changed.

`short` arrays keep the upstream reinterpretation as unsigned values, because a driver can send unsigned 16-bit data in that type.

## Kept Bugs

The first four are in the built-in autofocus and star detection. pins uses Hocus Focus for both whenever the plugin is loaded, so they matter only without it.

### Autofocus Fails When A Frame Has No Stars

The autofocus is meant to ignore a frame without stars. It recognizes one by a measurement of 0 and gives it a very high deviation. The star detection reports `NaN` for such a frame, though (`IStarDetection.cs:59`), so the check never matches and `NaN` goes into the curve fit.

One frame without stars is enough to make the run fail. All 14 simulated runs with such frames failed, some of them only after 41 exposures instead of 10. With 0 in place of `NaN`, all 14 found the focus.

**Fix:** treat `NaN` like 0 in `AutoFocusVM.GetFocusPoints` and store the point as 0, which the later checks for `Y == 0` expect.

### High Sensitivity Never Uses The ½ Resize Factor

With High sensitivity, the image scale decides how far the frame is reduced before the star search. The last check, `if (imageScale > 1.5)`, also matches 1.5 to 2.5″/px and overwrites the ½ that was just set. Between those scales the factor is ⅔ or more, so the search runs on at least 1.7 times as many pixels as intended.

`DetectionState` copies this rule. When NINA changes it, `StarDetectionEquivalenceTest` fails at 2.0″/px.

**Fix:** `if (imageScale > 2.5)`.

### Noise Reduction Removes The Smoothing On Small Frames

`ReduceNoise` smooths only frames wider than 1552 px. For Normal, High and Highest, the next step still picks the edge detector without its own blur, because it assumes that the frame was already smoothed. Small frames therefore get no smoothing at all, less than with noise reduction off. On a 1280 × 960 test frame, None finds 146 stars; Normal, High and Highest all find the same 86.

`DetectionImage` copies this rule. When NINA changes it, `StarDetectionEquivalenceTest` fails for the frames below 1552 px.

**Fix:** smooth regardless of the width, or use the regular `CannyEdgeDetector` when `ReduceNoise` did nothing.

### The Edge Detector Reads The Unprocessed Border

`NoBlurCannyEdgeDetector` works in place and doesn't process the outermost pixel of each side. Its hysteresis step still reads those pixels and finds image values where it expects edge strengths. A weak edge next to a bright border pixel is kept although it should be removed. The effect on detected stars was not measured. pins uses the NINA filter unchanged.

**Fix:** clear the border before the hysteresis step instead of after it.

### Bitmaps Become Exposure Data With A Wrong Bit Depth Or Length

`ImageArrayExposureData.FromBitmapSource` scales every 8-bit value to 16 bit but records the bit depth of the source format. Statistics and stretch then work with the wrong range:

| Source | Result |
| --- | --- |
| 8 bit | The background is stretched to black |
| 24 bit | The brightest pixels come out darker than they should |
| 32 bit | The whole image is black, and the histogram has a single bin |
| 16 bit | The bit depth is right, but the array is twice as long as the image and its second half is 0, so mean and median are wrong |

In NINA, only the sky survey mode of the simulator camera uses this conversion. Real cameras deliver arrays.

**Fix:** record a bit depth of 16, and allocate the 16-bit array with one element per pixel.

### Debayer Fails On Frames 1 px Wide Or High

Such a frame has no sample for at least one colour, and `ProcessBorders` divides by zero. pins hands these frames to the NINA code, which throws the same `DivideByZeroException`. For frames 2 px wide, NINA also reads past the end of the image; pins doesn't, and the result is the same.

**Fix:** reject frames below 2 × 2 px with a clear message, and skip the inner pass below 3 px.

## Bugs Without Effect In pins

- **Stretch ignores the row padding.** `ColorRemappingGeneral` walks through the image as if rows had no padding. Windows pads 16-bit rows of an odd width, so the last pixels of such a mono frame stay unstretched, and the colours of an unlinked stretch shift from row to row. Images in pins have no padding. Reproduced with a padded buffer in pins, not on Windows.
- **Red and blue weights are swapped in star detection.** On Windows, the conversion of a colour frame to gray gives blue the weight of red and red the weight of blue. `System.Windows.Compat` stores the channels in the order the filter expects. Read from the code.
- **The 32-bit option for ASCOM cameras does nothing.** The constructor of `Flipped2DExposureData` reads `Create32BitData` before it is set. The option is also switched off in `CameraSettings` and `AscomCamera`. Repairing only the constructor changes nothing.
- **Negative 32-bit values become white.** `ImageArray.FlatArray` turns them into 65535 instead of 0. Only the 32-bit option would create such data.
- **The `float` FITS writer reads past the array.** The `CFitsioFITS` constructor for `float[]` announces `double` values, so cfitsio reads twice the size of the array. NINA and pins never call it, but a plugin could. Read from the code.
