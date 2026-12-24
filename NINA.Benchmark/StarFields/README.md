# Synthetic star fields

`NINA.Benchmark --generate-starfields` writes 16-bit FITS light frames of a simulated Newtonian telescope, each with a JSON sidecar that holds the ground truth: star positions, fluxes, half-flux radii and the optical state. The frames serve three purposes:

- Before/after benchmarks of rendering, debayering, stretching, statistics and star detection on large images, through `PINS_BENCH_FITS_DIR`.
- Correctness checks of star detection and of Hocus Focus (autofocus, Aberration Inspector) against known values.
- Autofocus runs without a camera: the `focus` series feeds the built-in autofocus through `--compare-autofocus`, see the [benchmark README](../README.md#autofocus).

The frames are not part of the repository. The full set is 90 frames and 9.5 GiB; the generator reproduces every file byte for byte from its arguments. The optics model is ported from [Newton Star Collimation Aid](https://github.com/NeutraleNull/Newton-Star-Collimation-Aid) by its author and contributed under MPL-2.0.

## Generate the frames

Build `NINA.Benchmark` in Release as described in the [benchmark README](../README.md#build-and-run). The generator needs no native libraries. Run it with an output directory, which it creates if needed:

```bash
nice -n 19 ionice -c 3 NINA.Benchmark/bin/Release/net10.0/linux-x64/NINA.Benchmark \
    --generate-starfields /path/to/starfields
```

| Option | Values | Default |
| --- | --- | --- |
| `--sizes` | Comma-separated megapixel labels: `10`, `20`, `26`, `40`, `50`, `60`, `80`, `100`, `120` | All sizes |
| `--variants` | Comma-separated: `focused`, `defects`, `defocus`, `coma`, `tilt`, `focus` | All variants except `focus` |
| `--sensors` | Comma-separated: `mono`, `osc` | Both |
| `--threads` | Worker threads | 6 |

For example, to write the 26 MP and 60 MP frames in focus and with coma:

```bash
NINA.Benchmark --generate-starfields /path/to/starfields --sizes 26,60 --variants focused,coma
```

Existing files of the same name are overwritten. At the end the generator writes `STARFIELDS.md` into the output directory: this page followed by a table of all frames in the directory. It leaves a `README.md` in the directory untouched. A JSON file whose name matches `*mp_*_*_*.json` but that is not the sidecar of a frame in the directory, for example one whose FITS file was deleted, stops this last step with an error and exit code 1; the frames are already written.

The output depends only on the arguments: the thread count and repeated runs do not change a byte. On the reference machine (Linux x64, .NET 10, 6 threads) the full set takes under 2 minutes; the 10 frames of one size take 4 s at 10 MP and 26 s at 120 MP, with a peak working set of 1.3 GB at 120 MP. On Linux x64 the frames match those of the original JavaScript generator pixel for pixel; only the `COMMENT Generator:` card and the last digits of three unrounded `optics.state` values in the sidecars differ. Functions such as `exp`, `pow`, `sin` and `cos` come from the platform's C runtime, so other platforms can differ in the last bit of intermediate values; this has not been checked on Windows or Arm64.

## Validate the frames

`--validate-starfields` reads every `.fits` file in a directory with its own FITS parser and compares it with its sidecar:

```bash
NINA.Benchmark --validate-starfields /path/to/starfields
```

It prints `ok` or `FAIL` per check and frame, ends with `FAILURES: <count>` and exits with 0 when every check passes, otherwise 1. The full set takes about 25 seconds.

A `focus` series fails two checks on some defocused frames. The frames 6 steps from the centre, with a blur diameter of about 30 px, can have fewer than 3 isolated reference stars. OSC frames with a blur diameter from about 13 px can fail the Bayer-phase check, because the colour of a wide donut hardly depends on the phase. In the 10, 26 and 60 MP series every other check passes on every frame.

| Area | Check |
| --- | --- |
| Header | `SIMPLE`, `BITPIX`, `NAXIS`, image size, `BZERO = 32768`, `BSCALE = 1`, `IMAGETYP`, binning, pixel size, `EXPTIME`, `INSTRUME`, `BAYERPAT` (OSC only), the `COMMENT` cards with the variant, sensor type and seeds of the sidecar, word for word, and blanks from the `END` card to the end of the header. |
| Layout | File length is header plus data padded to 2880 bytes; the padding is zero; minimum and maximum pixel value match the sidecar. |
| Background | Median per Bayer channel (mono: the central half of the frame) within 3 % + 3 ADU of offset + sky / gain; 15 % for `defects`, whose sky has a gradient. |
| Reference stars | Up to 25 of the brightest unsaturated stars that are isolated, away from the edges and away from defects. At least 3 are required. |
| Centroid | Each measured centroid within 0.05 px + 4σ of the sidecar position, where σ is the expected centroid noise from photon and read noise; the median error below 1.5σ. The median of a Rayleigh distribution is 0.83σ; 1.5σ leaves room for frames with as few as 3 reference stars across the whole set. Faint neighbours inside the aperture are included in the expected centroid. |
| Bias | Mean centroid offset per axis below 3 standard errors + 0.02 px. |
| Flux and HFR | Median aperture flux / sidecar `flux` within 5 % of 1; median curve-of-growth HFR / sidecar `hfrPx` within 10 % of 1. |
| Bayer phase (OSC) | The RGGB phase explains the colour of at least 60 % of the reference stars best, with a median channel-share error below 0.05. |
| Defects | `defects`: every listed hot and cold pixel has its exact value, the hot column is within 50 ADU of its excess, and the 6 brightened stars clip at 65535. Other variants: the sidecar marks no star as saturated; the pixels are not checked for this. |

## Benchmark the image pipeline with the frames

Point `PINS_BENCH_FITS_DIR` at a directory of frames. Each file becomes a frame named `Fits:<file name>` in the [image pipeline benchmarks](../README.md#image-pipeline); OSC files, which carry a `BAYERPAT` card, also run in `ImagePipelineBayerBenchmark`.

```bash
export PINS_BENCH_FITS_DIR=/path/to/starfields
nice -n 19 ionice -c 3 NINA.Benchmark/bin/Release/net10.0/linux-x64/NINA.Benchmark \
    --filter '*ImagePipeline*' --artifacts TestResults/image-pipeline/BenchmarkDotNet.Artifacts
```

Every file adds its own set of cases, so generate a small subset for a benchmark run, for example `--sizes 26,60 --variants focused`.

## Sensors

| Label | Sensor | Pixels | Pixel size | Notes |
| --- | --- | --- | --- | --- |
| 10 MP | Sony IMX294 | 4144×2822 (11.7 MP) | 4.63 µm | ZWO ASI294MC Pro. Mono twin: ASI294MM (IMX492) in its default 2×2 mode. |
| 20 MP | Sony IMX183 | 5496×3672 (20.2 MP) | 2.4 µm | |
| 26 MP | Sony IMX571 | 6248×4176 (26.1 MP) | 3.76 µm | Basis of the Hocus Focus memory analysis. |
| 40 MP | Sony IMX094 | 7376×4938 (36.4 MP) | 4.88 µm | QHY367C Pro. Chosen over the 40 MP KAF-40000 CCD, for which no current astro camera was found. |
| 50 MP | Kodak/onsemi KAF-50100 | 8176×6132 (50.1 MP) | 6.0 µm | CCD. |
| 60 MP | Sony IMX455 | 9576×6388 (61.2 MP) | 3.76 µm | |
| 80 MP | Synthetic (`SYN80`) | 10336×7752 (80.1 MP) | 3.76 µm | No astro camera sensor was found between 66 MP (Teledyne COSMOS) and 102 MP (IMX461). A 4:3 sensor like the IMX461, marked `sensor.synthetic = true`. |
| 100 MP | Sony IMX461 | 11664×8750 (102.1 MP) | 3.76 µm | |
| 120 MP | Canon 120MXS | 13272×9176 (121.8 MP) | 2.2 µm | |

Each size exists as `mono` (single channel) and `osc` (raw RGGB Bayer mosaic, `BAYERPAT = 'RGGB'`).

## Variants

All variants of one size show the same star field: the same star IDs at the same pixel positions, because the chief ray of every star is placed on its catalogue position in every optical state. The telescope is a 200/750 mm f/3.75 Newtonian with a 70 mm secondary, a 3″ focuser and an ideal coma corrector, traced exactly by the ray tracer. Aberrations are scaled per sensor so that they cover the same number of pixels on every size.

| Variant | What it shows | Parameters |
| --- | --- | --- |
| `focused` | In focus at the field centre, collimated, untilted. | Effective FWHM ≈ 2.6 px, HFR ≈ 1.4 px everywhere. No saturated stars. |
| `defects` | The `focused` frame (same stars, same noise seed) plus sensor defects. | 20 isolated hot pixels per MP (10 % clipped at 65535), 2 adjacent hot pairs per MP, 5 cold or dead pixels per MP (20 % at 0), no two defect groups touching, one hot column (+1200 ADU), 6 stars brightened 10× to 100× the brightest normal star (clipped at 65535), linear sky gradient ±12 %. |
| `defocus` | Donuts, as at an outer autofocus point. | Extra-focal; geometric donut diameter 20 px, HFR ≈ 7.5 px. The 35 % central obstruction gives the hole; the corners show vignetted (cat's-eye) donuts. |
| `coma` | Miscollimated primary mirror plus coma-corrector residual. | With an ideal corrector a tilted primary gives a constant coma. A corrector residual (`ccResidComa`) adds coma that grows linearly towards the edges, 10 px tangential length in the corner. The primary tilt moves the minimum-coma point by a quarter of the half-diagonal (`optics.minComaPointPx`). |
| `tilt` | Sensor tilt; focus varies across the field. | Top-left corner (x = 0, y = 0) sharp, bottom-right corner 12 px geometric blur, the other two corners half of that. Focal-plane tilt and per-corner defocus are in `optics`. |
| `focus` | A focus series: 13 frames at focuser positions 9400 to 10600 in steps of 100. Only generated when named in `--variants`. | One step changes the geometric blur diameter by 5 px, a quarter of the `defocus` donut. Best focus is at position 10030, 0.3 steps above the centre frame, so no frame is exactly in focus. Higher positions are extra-focal. The built-in autofocus starts at the centre and measures 4 steps to either side by default; the series covers 6 steps for runs that extend the curve. Every frame has its own noise seed. |

## Image model

- **Stars:** 400 per megapixel at uniform random positions. Brightness follows N(<m) ∝ 10^(0.35 m) between 200 and 280,000 incident photons, a 7.9 mag range with many faint stars below the detection limit and few bright ones. The colour index B−V ~ N(0.75, 0.35), clipped to −0.25…2.0, is converted to a black-body temperature (Ballesteros 2012) and to photon fractions at 615, 540 and 465 nm for R, G and B.
- **Optics:** each star is a bundle of 500 to 16,000 rays (more for brighter stars) traced through the exact Newtonian with obstruction, spider and vignetting. The throughput is 87 % at the centre; in the corners it is 87 % on the IMX183, 84 % on the IMX294 and down to 57 % on the IMX461 and 54 % on the KAF-50100. The coma corrector is ideal except in `coma`. The mirrors are achromatic, so mono and OSC share one PSF.
- **Seeing:** a long-exposure Moffat profile with β = 4.765 and a FWHM of 2.2 px, the same in pixels on every sensor (1.3″ on the Canon 120MXS to 3.6″ on the KAF-50100, see `optics.seeing`). Rays are splatted bilinearly and convolved with the pixel-integrated Moffat profile, which gives an effective FWHM of about 2.6 px.
- **Exposure:** chosen per sensor so that the mono sky background is 450 e-/px at a sky brightness of 19.5 mag/arcsec². Star magnitudes in the sidecars follow from the photometry for that exposure.
- **OSC:** each mosaic pixel receives the star flux × the colour fraction of its filter × 0.9 filter transmission. The sky colour R : G : B is 0.40 : 0.37 : 0.23 of the mono sky, which gives a visible Bayer pattern in the background.
- **Camera and noise:** gain 0.75 e-/ADU, offset 300 ADU, read noise 3.0 e-, full well 51,000 e-. The 16-bit ADC clips at 65535 before the full well is reached. Per pixel, the expected e- are star light plus sky; the frame adds Poisson noise (a Gaussian approximation above 30 e-) and Gaussian read noise, then converts with ADU = round(e / gain + offset), clipped to 0…65535. The mono background is about 900 ADU; OSC is about 515 (R), 500 (G) and 425 (B) ADU.
- **Seeds:** one for the star field per size, one for the noise per size, sensor type and variant (`defects` reuses the `focused` noise seed; `focus` has one per frame), and one for the defects per size and sensor type. All seeds are in the FITS `COMMENT` cards and the sidecars.

The model leaves out:

- Atmospheric phase screens, scintillation and diffraction spikes; seeing is a fixed Moffat profile.
- Chromatic effects of the optics.
- Dark current and fixed-pattern noise, apart from the `defects` variant.
- Vignetting of the sky: only the star light is vignetted, and the sky is flat apart from the `defects` gradient.

## Conventions

- **Pixel coordinates** in the sidecars are 0-based; the centre of pixel (i, j) is at x = i, y = j. `y` is the row index in stored (file) order, and the first stored row is the top row (`ROWORDER = 'TOP-DOWN'`), as N.I.N.A. writes it. FITS/WCS 1-based coordinates are x + 1, y + 1.
- **Sensor coordinates** of the optics model are in mm from the sensor centre, x to the right and y up: pixel (x, y) is at ((x + 0.5 − W/2) · p, (H/2 − y − 0.5) · p) for the pixel size p in mm.
- **Bayer phase** (OSC): RGGB starting at the first stored pixel. (x even, y even) is R, (x odd, y even) and (x even, y odd) are G, (x odd, y odd) is B. `XBAYROFF = YBAYROFF = 0`.
- **FITS layout:** one primary HDU with `BITPIX = 16`, `BZERO = 32768` and `BSCALE = 1` (unsigned 16-bit), the header padded to 2880 bytes, and big-endian data padded with zeros to 2880 bytes. Keywords: `EXPTIME`, `INSTRUME` (sensor), `XBINNING`, `YBINNING`, `XPIXSZ`, `YPIXSZ`, `IMAGETYP = 'LIGHT'`, `BAYERPAT`, `XBAYROFF` and `YBAYROFF` (OSC only), `ROWORDER`, `FOCALLEN`, `APTDIA`, `EGAIN`, `FOCUSPOS` (`focus` only), and `COMMENT` cards with the variant, the seeds and the sidecar name.
- **File names:** `<MP>mp_<sensor>_<mono|osc>_<variant>.fits` plus a sidecar of the same name with the extension `.json`. Frames of the `focus` series append the focuser position with five digits, for example `26mp_IMX571_mono_focus09400.fits`.

## Sidecar JSON

| Field | Content |
| --- | --- |
| `width`, `height`, `megapixels`, `sensor` | Image size, sensor name, pixel size, `mono` or `osc`, Bayer pattern. |
| `variant`, `seeds` | Variant name; seeds of the stars, the noise and the defects. |
| `conventions` | Short form of the conventions above, per field. |
| `camera` | Gain, offset, read noise, full well, exposure time, sky e- per channel, minimum and maximum pixel value of the file. |
| `optics` | Telescope, seeing, focus position (mm), misalignment state of the simulator, coma-corrector residual, simulator ground truth (coma-free point in px, focal-plane tilt in mrad), and per variant the donut diameter, the primary tilt and minimum-coma point, or the sensor tilt and per-corner defocus. `focus` adds `focuser` (`position`, `stepSize`, `bestFocusPosition`, `stepUm`), `defocusMm`, `blurDiameterPx` and `side` (`intra-focal` or `extra-focal`). |
| `psfGrid` | Model PSF metrics (`hfr`, `fwhm`, `ecc`, `throughput`) on a 9 × 6 or 9 × 7 node grid spanning the full frame: the field map an Aberration Inspector should recover. |
| `stars[]` | `id` (the same star in all variants of a size), `x`, `y` (flux centroid of the noise-free star), `flux` (e- inside the frame; mono: collected e-, OSC: e- collected by the mosaic), `mag`, `saturated`, `hfr` (model, interpolated from `psfGrid`), `hfrPx` (curve-of-growth HFR of this star as rendered, from the pixel flux at pixel centres), `fwhm` and `ecc` (model). OSC adds `bv` and `rgb`. Brightened stars in `defects` carry `boosted: true`. |
| `defects` | `defects` variant only: `hotPixels`, `hotPairs` and `coldPixels` as `[x, y, final ADU]`, `hotColumn` (`x`, ADU added), `saturatedStarIds`, `backgroundGradient`. |

`hfr` and `hfrPx` are half-flux radii from the curve of growth around the centroid. `hfr` does not depend on the sub-pixel position; `hfrPx` is what an ideal detector measures on the noise-free pixels and is 7–9 % smaller for focused stars because of pixel sampling. `fwhm` = 2·√(A/π), where A is the area at or above half the peak (for donuts, the ring area). `ecc` = √(1 − λmin/λmax) of the flux-weighted second moments of the pixels at or above 1 % of the peak, as in N.I.N.A.
