# Brand Assets

The authoritative description of how managed brand marks are stored, exported, scored and changed. Where another
document states a threshold or a path that disagrees with this one, this one is correct.

Decision records: [ADR 0029](../adr/0029-brand-masters-are-committed-files.md) (current), which amends
[ADR 0018](../adr/0018-brand-asset-governance.md) and [ADR 0024](../adr/0024-image-pipeline-in-csharp.md).

Deeper guides:

- [image-vectorization-harness.md](image-vectorization-harness.md): raster-to-vector approaches and the drift comparison harness.
- [svg-simplification-and-reverse-engineering.md](svg-simplification-and-reverse-engineering.md): the multi-pass simplifier.
- [edge-regularity.md](edge-regularity.md) and [csharp-image-stack.md](csharp-image-stack.md).

The Python `image_drift` pipeline (`image-reconcile`, its builders, `explore`/`promote` and the Asset Studio) was
deleted by ADR 0029. Only its cut export was ported, as `rig image cuts`; git history keeps the rest.

---

## 1. Layout

```
assets/<project>/
    <project>.svg       THE MASTER: the committed vector mark (parquet-source-generator: parquet-diamond.svg)
    favicon.svg         the small-size mark that favicon* cuts come from
    reference/          ground truth, ordered; manifest.json names the primary
    production-cuts/    every exported cut + the governing production-cuts.csv

src/Rig.Image/builder_assets/<project>/
    master.svg, favicon.svg, manifest.json
                        frozen copies from the retired builders; inputs to `rig image pathways`
                        and its oracle tests, not the source of truth
```

A master changes through an ordinary reviewed PR, however it was produced (by hand, by a trace, or by an image
model), followed by `rig image cuts`. A favicon is a **separate drawing**, not the master scaled down: below about
48 px the full mark turns to mud, so `favicon.svg` draws fewer, heavier marks.

---

## 2. Invariants

1. **Strict CSV derivation.** Production cuts derive strictly from
   `assets/<project>/production-cuts/production-cuts.csv`, through `rig image cuts`.
2. **Folder isolation.** Every exported cut and its CSV live in `production-cuts/`. Loose cuts must not pollute the
   project root.
3. **Rogue file exclusion.** A file in `production-cuts/` that the CSV does not declare fails the tests.
4. **Intermediates are ephemeral.** Simplifier output, candidate renders and previews go to the gitignored `temp/`.
   Nothing regenerable is committed.

`tests/Rig.Image.Tests/ProductionCutsTests.cs` enforces 1 and 3: each row names a committed cut of its declared
size, nothing undeclared sits beside them, and `favicon.svg` equals its committed cut.

### `production-cuts.csv` schema

`filename,cut_type,width,height,format,purpose,description`

| `cut_type` | Meaning |
|---|---|
| `master_svg` | Canonical vector cut (a copy of the master) |
| `master_png` | 1000px master raster |
| `cut_2000` | 2000px ultra high-resolution raster |
| `avatar` | Profile avatar raster (500 or 180) |
| `apple_touch` | iOS Safari home-screen icon (180) |
| `favicon_svg` | High-contrast small-size vector cut |
| `favicon` | Favicon raster or `.ico` bundle |

```bash
rig image cuts -p rtkelly-labs                 # writes into assets/rtkelly-labs/production-cuts/
rig image cuts -p parquet -o temp/cuts         # anywhere else, to compare before committing
```

It writes one file per row and nothing else (`src/Rig.Image/ProductionCuts.cs`). `svg` rows are copies, `png` rows
are Chromium renders at the row's size (rasters must be square), and `ico` rows bundle 48/32/16 px up to the row's
width. `favicon*` cut types come from `favicon.svg`; every other cut comes from the master. A row with another
format, a non-square raster or a missing source is refused with the file, line and value named.

> The committed cuts predate the C# export and are not all what it writes today: rtkelly-labs `favicon-512.png`,
> and parquet-source-generator's avatars, apple-touch icon, 16/32/48 favicons and `.ico`, came from the retired
> `favicon` command or an older master. Regenerating them changes brand output, so do it in its own reviewed PR.

---

## 3. Scores

Figures for `rtkelly-labs` against `reference/02-smooth-crossover-baseline.jpg`, measured at 1000×1000 via
Chromium. The master figures are reported, not gated: review decides whether a new master is acceptable.

| Measure | Target | Current | Enforced by |
|---|---|---|---|
| Master SSIM | ≥ 0.968 | **0.9699** | review |
| Master PSNR | ≥ 28.0 dB | **28.69 dB** | review |
| Master RMSE | ≤ 4.0% | **3.68%** | review |
| Simplifier SSIM | ≥ 0.995 | varies | `rig image simplify` drift gate |
| Simplifier RMSE | ≤ 1.0% | varies | same |

**Scores are only comparable within one scoring pass.** Scoring normalises onto a fixed canvas, so a figure from one
run cannot be compared to a figure from another.

---

## 3a. Edge regularity — a renderer-free target metric

Moved to [3a. Edge regularity — a renderer-free target metric](edge-regularity.md#3a-edge-regularity--a-renderer-free-target-metric).

## 3b. Multiple pathways to a master

Tracing maximises fidelity to the approved raster and inherits its jitter; constructing from named parameters
maximises geometric correctness and need not resemble anything. `rig image pathways` keeps several deterministic
pathways side by side and measures each on both axes. Measured on `rtkelly-labs`:

| Pathway | Conformance | Edges | Defects | SSIM | Composite |
|---|---|---|---|---|---|
| **Traced** — the governed trace, unchanged | 50.1% | 558 | 361 | 0.9699 | 4.974% |
| **Autotraced** — a fresh VTracer trace of the reference | 36.2% | 24577 | 22339 | **0.9934** | **2.190%** |
| **Regularized** — trace with edges snapped to axes | 82.7% | 380 | 86 | 0.9660 | 5.634% |
| **Parametric** — constructed from named geometry | **100.0%** | **148** | **0** | 0.6338 | 27.778% |
| **Fitted** — constructed, dimensions fitted to the reference | **100.0%** | **148** | **0** | 0.6365 | 25.866% |

```bash
rig image pathways -p rtkelly-labs
```

- **Construction gives exact coordinates by definition**, but geometry is not resemblance: the parametric mark scores
  0.634 SSIM because its facet layout draws a different arrangement, and fitting six dimensions moves the composite
  only from 27.8% to 25.9%. The gap is structural, not dimensional.
- **Raw fidelity is cheap; clean geometry is not.** `autotraced` scores closest to the reference in 44× the edges of
  the governed trace, nine in ten of them defective.
- **The practical win is the hybrid.** `regularized` keeps the trace's shapes and snaps only its edges: conformance
  50.1% → 82.7%, defects 361 → 86, for 0.004 SSIM.

Every pathway is deterministic (same inputs, byte-identical output); `PathwaysOracleTests` pins them against the
frozen Python oracle. None of them writes a master.

---

## 4. Commands

| Command | Purpose |
|---|---|
| `rig image cuts` | Write every cut declared in `production-cuts.csv`, and nothing else. |
| `rig image simplify` | Multi-pass simplification behind a drift gate. Exits non-zero if the budget is missed. |
| `rig image pathways` | Build the mark by every pathway (including a fresh VTracer trace) and score each against the reference. |
| `rig image edges` | Report edge conformance to the mark's axes; `--fix` writes a regularized copy and scores it. |
| `rig image cross-check` | Render the masters with Chromium and Svg.Skia and report how far they diverge (ADR 0024). |

---

## 5. Known anti-patterns

Learned while establishing the rtkelly-labs mark; both still apply to any new master.

1. **Naive raster auto-tracing.** Running VTracer or Potrace over smooth gradients quantizes them into 20–90 flat
   bands whose borders form jagged micro-staircase contours. Use hierarchical *stacked* vectorization
   (`mode=polygon`, `color_precision=5`, `layer_difference=20`) with dark seam strokes to stop hairline light leaks.
   The `autotraced` pathway (§3b) keeps this measurable.
2. **Flat code-drafted CAD polygons.** Unshaded polygons with basic two-stop gradients strip out the 3D lighting,
   ambient occlusion and edge bevels. Give every facet its own `userSpaceOnUse` gradient projected from that facet's
   extent along the light direction, as the parametric pathway does.

A third, non-obvious one: **Obsidian treats a leading `/` as vault-relative**, not OS-root relative, so absolute image
paths in vault notes fail to resolve. Embed base64 data URIs or place the asset in the vault and use
`![[filename.png]]`.

---

## 6. The C# image stack

Moved to [8. The C# image stack (port in progress)](csharp-image-stack.md#8-the-c-image-stack-port-in-progress).
