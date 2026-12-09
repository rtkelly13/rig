# ADR 0024: The Image Pipeline in C# Has Two Renderers That Cross-Check Each Other

- **Status:** Accepted; the full port is amended by [ADR 0029](0029-brand-masters-are-committed-files.md): only the cut export was ported, and `image_drift` is deleted
- **Applies to:** `image_drift` (the brand-asset pipeline), rig issues #85 and #317
- **Supersedes:** item 7 of [ADR 0022](0022-csharp-is-rigs-primary-language.md) (`image_drift` stays Python)

## Context

[ADR 0022](0022-csharp-is-rigs-primary-language.md) item 7 kept `image_drift` in Python because "no .NET library
reproduces those bytes". Issue #317 asks whether that is still true by measuring three C# stacks against the
Python/Playwright pipeline. The harness was `experiments/image-stack-eval/` (deleted by ADR 0029; its results are in [the results page](../image-stack-evaluation-results.md))
(not in `rig.slnx` or CI); its results, the vtracer checksums, the evaluation's own recommendation and what was not
measured are in [the image stack evaluation](../image-stack-evaluation.md).

Two axes were separated: the renderer (Chromium or Svg.Skia) and the raster library that decodes, resizes and
encodes (ImageSharp or SkiaSharp). Stacks 2 and 3 share Svg.Skia pixels and differ only in the raster library.
Control rows run the C# metrics over the Python-rendered PNGs, to isolate implementation error.

Already decided: vectorising runs a pinned vtracer CLI as a process, and ImageSharp's Six
Labors Split License is acceptable (moot: amended item 2 drops ImageSharp).

## Decision

The owner decided to support **both** renderers and use each to cross-check the other.

1. **A renderer port with two implementations.** `ISvgRenderer` (the name the harness uses) renders an SVG to
   straight-alpha RGBA at a given size. One implementation drives Chromium through Microsoft.Playwright (stack 1's
   renderer); the other draws with Svg.Skia (stacks 2 and 3's renderer). Renderers are interchangeable behind the
   port.
2. **SkiaSharp does all raster work on both** (amended; this item first chose ImageSharp): decode, PNG encode and
   ICO through SkiaSharp, and the `load_normalised` resize through `PillowResize`, a port of Pillow's separable
   resampling filters over SkiaSharp pixel buffers. Stack 2 lost to stack 3 only because SkiaSharp's own filters
   are not Pillow's (composite error 0.46 against 0.042), so SkiaSharp, already required by Svg.Skia, replaces
   ImageSharp: one MIT raster library instead of two. The gap counts as closed only once a parity run with
   `PillowResize` shows it, a validation criterion of the port's raster slice. ICO output: SkiaSharp encodes each
   entry's PNG and `IcoFile.Write` assembles the container with the 48, 32 and 16 px entries.
3. **Chromium is authoritative** for promotion and for production cuts, because it is the only renderer that keeps
   byte-identity with today's output (0 differing pixels on all 23 renders). It needs a pinned Chromium revision
   in CI.
4. **Svg.Skia is the fast, browser-free renderer** for previews, the gallery and local runs without Chromium. It is
   about 6 times faster warm, 5 times cold, and needs no browser. Its output never decides
   a promotion or writes a production cut.
5. **Cross-check.** A command (and a CI job) renders every master and every production cut with both renderers and
   reports per file: max abs, mean abs, differing-pixel %, the metric deltas, and whether any promotion verdict
   would differ between the renderers. A divergence above the thresholds below means an SVG feature one renderer
   mishandles (filters, gradients and opacity are where Svg.Skia diverges); it is reported by file, never silently
   averaged or tolerated. The report is a typed, per-file document of values and thresholds, which could later be
   Diffra evidence; nothing depends on Diffra now.
6. **The experiment folder is deleted by the port's final slice.** `experiments/image-stack-eval/` is the
   measurement record and the seed code (`Metrics.cs`, `Stacks.cs`, `IcoFile.cs`); once the port has absorbed it,
   the folder goes ([ADR 0022](0022-csharp-is-rigs-primary-language.md) deletes replaced code). The slice first
   moves `results/results.md` beside the evaluation page, so the evidence outlives the folder.
7. **vtracer stays a pinned process**, release 0.6.4 ([checksums](../image-stack-evaluation.md#vtracer)).

This supersedes item 7 of [ADR 0022](0022-csharp-is-rigs-primary-language.md): `image_drift` moves to C#.

### Divergence thresholds (Svg.Skia against Chromium, both through the same raster code)

Set from the measured worst cases (stack 3, 23 renders, 2 projects) with headroom. Exceeding one is a reported
divergence; a verdict flip is a hard failure.

**Split by size (amended).** Anti-aliased edges are a larger share of a smaller image, so the gates narrow as cuts
shrink. Every value is reported at every size.

| Cut size | Gated on |
|---|---|
| 500 px and up | every threshold below |
| 33 to 499 px (the 180 px avatar and apple-touch icon) | mean abs, RMSE, SSIM, composite and the promotion verdict; differing pixels reported, not gated |
| 16 and 32 px (favicon entries) | the promotion verdict only |

At 16 and 32 px the cross-check fails only when the two renderers reach a different promote or reject decision for
the master and candidate the cut comes from; every pixel metric there is reported, not gated.

| Quantity | Measured worst | Threshold |
|---|---:|---:|
| Mean abs difference (0..255) | 0.60 | 1.0 |
| Differing pixels | 14.2% | 20% |
| Max abs difference | 76 (parquet at 180 px) | reported, not gated: single anti-aliased edge pixels reach it |
| RMSE | 0.021 pp | 0.1 pp |
| SSIM | 0.00032 | 0.001 |
| Composite | 0.042 pp | 0.1 pp |
| Promotion verdict | 0 of 5 flipped | any flip fails |

These are proposals from a two-project sample on macOS arm64. They are recorded here, and revised by amending this
ADR, when Windows and Linux Svg.Skia runs exist. The mipmap and cubic SkiaSharp resize variants are not used and
their larger errors do not apply.

## Consequences

- Port `image_drift` in stages, metrics first (the C# metrics in the harness already match Python to the figures
  in the evaluation), then the renderer port and both implementations, then the cross-check command and its CI job, with
  `Metrics.cs`, `Stacks.cs` and `IcoFile.cs` as the starting point. The final slice deletes
  `experiments/image-stack-eval/`.
- Needs a pinned Chromium revision in CI so that cuts are reproducible across machines.
- The cross-check job is the standing detector for SVG features Svg.Skia mishandles; the stale committed cuts and
  the ICO resize rounding (in the evaluation) are fixed as part of the port, not hidden by the thresholds.
- Windows and Linux Svg.Skia runs are still owed; thresholds are amended once they exist.
