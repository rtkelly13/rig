# Image stack evaluation

The measurements behind [ADR 0024](adr/0024-image-pipeline-in-csharp.md), which decided to port `image_drift` to C#
with two renderers that cross-check each other. The harness was `experiments/image-stack-eval/`, deleted with
`image_drift` once the port absorbed it (ADR 0024 item 6; it is in git history). Every number below is in its
generated [results](image-stack-evaluation-results.md).

## Results

Measured on macOS arm64, .NET 10, the same Chromium (headless shell rev 1248) for Python and .NET, two projects
(rtkelly-labs, parquet-source-generator), 23 renders.

| Criterion | 1. ImageSharp + Playwright | 2. SkiaSharp + Svg.Skia | 3. ImageSharp + Svg.Skia |
|---|---|---|---|
| Render max abs diff vs Python (0..255) | 0 | 1 to 76 | 1 to 76 |
| Render mean abs diff | 0 | 0.02 to 0.60 | 0.02 to 0.60 |
| Differing pixels | 0% on all 23 | 2.6% to 14.2% on 21 of 23 (0% on the two autotraced SVGs) | same as 2 |
| Committed PNG cuts reproduced exactly | 11 of 18 (identical to Python's own result) | 0 of 18 | 0 of 18 |
| Worst metric error: RMSE % / SSIM / PSNR dB | 0.014 / 0.00018 / 0.022 | 0.307 / 0.0058 / 0.474 (cubic); 0.042 / 0.00041 / 0.076 (mipmap) | 0.021 / 0.00032 / 0.033 |
| Worst luminance / chrominance RMSE % | 0.0015 / 0.0090 | 0.397 / 0.0047 (cubic) | 0.030 / 0.0083 |
| Worst edge correlation / composite % | 0.017 / 0.022 | 0.879 / 0.462 (cubic) | 0.182 / 0.042 |
| Promotion verdicts flipped (of 5 per stack) | 0 | 0 | 0 |
| Narrowest promotion margin shift | under 0.001pp | up to 0.18pp (composite), 0.05pp (feature) | up to 0.04pp |
| Native deps | Chromium (already required by Python) plus the Playwright driver | SkiaSharp natives per OS | SkiaSharp natives per OS (Svg.Skia needs them) |
| Package size (nupkgs) | Playwright 211 MB, ImageSharp 1.4 MB, plus Chromium (203 MB headless shell) | SkiaSharp 9 MB plus natives (7 MB macOS, 79 MB win32 nupkg), Svg.Skia 0.8 MB plus Svg.* 3 MB | as 2 plus ImageSharp 1.4 MB |
| Cold start, whole process (3 runs, Debug build via `dotnet <dll>`) | 0.7 to 2.9 s (first run 2.9 s) | 0.4 to 0.7 s | 0.34 s |
| Warm 500 px render | 0.085 s (Python: 0.20 s) | 0.014 s | 0.014 s |
| Licence | Playwright MIT, ImageSharp Six Labors Split | SkiaSharp, Svg.Skia, Svg.Model, Svg.Scenegraph MIT; **Svg.Custom MS-PL** (in the Svg.Skia dependency tree) | as 2, plus ImageSharp Six Labors Split |
| ICO writer | ImageSharp has an `IcoEncoder` (single-frame probe works); Pillow builds the 32 and 16 entries with a Lanczos thumbnail and ImageSharp Lanczos3 matches the rtkelly-labs entries to within 2 levels (not exactly; 19% of pixels differ by 1 to 2); a hand-written PNG-in-ICO container also works | none in SkiaSharp (Encode returns null); hand-written container; resize differs by up to 100 levels | as 1 |

The SkiaSharp row also has a mipmap-resize variant (2b). Metric deltas in the table are the cubic variant unless
stated. Every row's metrics are compared with Python's own float values: the control rows (C# metrics over Python
PNGs) bound the error that is not the renderer, per raster library. ImageSharp: at most 0.014 RMSE percentage points
and 0.00018 SSIM. SkiaSharp cubic: 0.288 and 0.00544. SkiaSharp mipmap: 0.062 and 0.00069. That residual is the sum
of the metric port, the resize and the JPEG decode of the second reference file; the harness does not separate them.

### vtracer

Pinned release: **vtracer 0.6.4** CLI (visioncortex/vtracer GitHub release).

| Artifact | SHA-256 |
|---|---|
| `vtracer-aarch64-apple-darwin.tar.gz` | `4a597fd2df8b961d60620df40a7436109427d86e5c028758e6e8796b02d3d996` |
| `vtracer-x86_64-pc-windows-msvc.zip` | `6b5bc17a6b017129ee40461df254f65d16f3b494c001a8541d41861066b716bf` |
| extracted macOS `vtracer` | `77e495bbe212448240387fba3b6d8bc62ba20ecfb6f3c22967e51600f1cc6e66` |
| extracted Windows `vtracer.exe` | `4ad8d35e566cd15caf582063b8349bd082b8fa2bd461e99d116fc63ad8fdeca0` |

Run on macOS arm64 with the flag mapping in `Program.cs`, 0.8 to 0.9 s per image, the output is identical to the
Python binding's apart from the one-line `Generator:` comment, for both projects. 1.0.0-alpha.4 has a different
flag set and a different output, so it is not a drop-in. Windows x64 execution was not measured (hash only).

## Where the size split comes from

The measurements behind the split: the macOS report in [the results](image-stack-evaluation-results.md) has parquet favicon.16 at 0.5977 mean
abs and 13.67% differing pixels, inside the thresholds below, so the favicon exception is a policy choice for small
cuts rather than a threshold breach measured there. A 1.43 mean abs figure for parquet favicon.16 (with more than
20% differing pixels at 16 and 32 px) was quoted from Linux and Windows runs that are not recorded in
the results. At 180 px on Linux and Windows parquet differs on 24.1% of pixels with mean abs inside its limit.
Neither is a visible fault, and neither flips a verdict.

## The evaluation's recommendation

Superseded by the ADR's decision, and kept for the record: stack 1, ImageSharp + Microsoft.Playwright, is the only
pixel-identical stack. The reasons stand and are why Chromium is authoritative.

**Stack 1: ImageSharp + Microsoft.Playwright.**

- It is the only stack that is pixel-identical to Python: 0 differing pixels on all 23 renders, because the
  renderer is the same Chromium. That covers the render path. The ICO path is not yet bit-exact: ImageSharp's
  Lanczos3 resize is within 2 levels of Pillow's, so `favicon.ico` entries below 48 px would change by a
  rounding step unless the resize is matched exactly. The harness compares decoded RGBA pixels, not encoded PNG
  bytes, so [ADR 0009](adr/0009-deterministic-svg-render-pipeline.md)'s byte-identical guarantee is not yet shown for
  renders or for the 32 and 16 px icon entries.
- Svg.Skia is a different renderer. It differs on 3 to 14% of pixels (up to 76 levels at 180 px) and reproduces
  none of the committed cuts. No promotion verdict flips, so it would pass the current gate, but every production
  cut would change, which is the cost ADR 0022 named.
- Between the Svg.Skia stacks, ImageSharp (3) tracks Pillow's resize more closely than SkiaSharp (2) does
  (composite error 0.042 versus 0.46), so if a browser-free stack is ever wanted, choose 3 over 2.
- Cost of stack 1: a 211 MB Playwright package and a Chromium download. Python already carries both, so this is
  no regression. Cold start is slower but the pipeline is an offline tool.

If the owner accepts this, ADR 0022 item 7 is superseded for `image_drift`. vtracer stays a pinned process.

## Not measured, and why

- **Windows and Linux rendering.** Only macOS arm64 was available. Svg.Skia and Skia output may differ per OS;
  Chromium certainly does (see below). SkiaSharp needs `SkiaSharp.NativeAssets.Linux` on Linux, which was not restored here.
- **Windows x64 vtracer execution.** Hash recorded, binary not run.
- **The `fitted` pathway.** It needs a scorer and is skipped by the Python reference too.
- **`scour` and `shapely`.** `image_drift` also uses them (SVG optimisation, regularising, parametric geometry).
  This evaluation covers render, raster and metrics, not those two; a port needs its own answer for each.
- **Inline test-fixture SVGs.** Only the committed brand SVGs and pathway outputs were rendered.
- **A baseline caveat.** Python/Chromium reproduces only 11 of 18 committed PNG cuts, and the same 11 under
  stack 1. The seven it misses (rtkelly-labs favicon-512, parquet avatar 500 and 180, apple-touch-icon, favicon
  48/32/16) are not renderer noise: the builder SVGs are byte-identical to the committed ones, and the committed
  rtkelly-labs favicon-512 shows different artwork (different gradients on the loops), so those files are stale
  against the current builders. The committed parquet `favicon.ico` is stale the same way, which makes its
  entries unusable as an ICO oracle; the rtkelly-labs ICO is the usable one. Stack 1 equals Python, not those bytes.
- **pathways.py thresholds.** It has no score threshold to flip. The only comparison on a score is the strict
  `loss < best_loss` tie-break in the `fitted` pathway's parameter walk, which is the pathway that was not run.
  Its sensitivity to metric noise is unmeasured.
