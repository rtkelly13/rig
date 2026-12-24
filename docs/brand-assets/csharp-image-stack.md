# The C# image stack

Part of the [brand assets](README.md) guide.

## 8. The C# image stack (port in progress)

The image pipeline is moving from `tools/image-drift` to C# in slices, designed in ADR 0024 (#321). The first
slice lives in `src/Rig.Image` and does not replace the Python yet; slice 4 deletes the Python.

- **Two renderers behind `ISvgRenderer`.** Chromium through `Microsoft.Playwright` is authoritative (the package
  version pins the browser revision, so developers and CI run the same Chromium). `Svg.Skia` is the fast renderer.
- **`rig image cross-check`** renders each project's master and favicon at the production sizes with both, and
  reports the divergence per file against the ADR thresholds: mean absolute difference 1.0, differing pixels 20%,
  RMSE 0.1pp, SSIM 0.001, composite 0.1pp, and any promotion verdict flip fails. Mean abs difference, RMSE, SSIM and
  composite are gated from 180px up, and differing pixels from 500px up (below that it is reported, not gated); the
  16px and 32px favicons fail only on a changed promote or reject decision, where antialiasing dominates. `--candidates <folder>` adds the
  verdict comparison for candidate SVGs named `<project>.<candidate>.svg`; `--report <file>` writes JSON. CI runs it
  report-only in the `image-cross-check` job; the thresholds are enforced by the tests in `Rig.Image.BrowserTests`.
- **Raster and metrics** (`Rig.Image`) reproduce image_drift's numbers: a Pillow-exact resampler
  (`PillowResize`), `DriftMetrics` and `PromotionGate`. SkiaSharp supplies only the PNG and JPEG codecs.
  SixLabors.ImageSharp is not used: from 3.2 its builds fail without a commercial license key, and the last
  free version carries known vulnerabilities.
- **The Python score oracle is frozen**, so ordinary CI needs no Python. `tools/image-drift/oracle/dump_oracle.py`
  writes `tests/Rig.Image.Tests/Oracle/` (renders, normalised-reference hashes, metrics, verdicts, the ICO) and
  `src/Rig.Image/feature-regions.json`. Regenerate it only when image_drift's scoring changes:

  ```bash
  cd tools/image-drift && uv run --locked python -I oracle/dump_oracle.py \
      --out ../../tests/Rig.Image.Tests/Oracle --regions-out ../../src/Rig.Image/feature-regions.json \
      --chromium <path to the chrome-headless-shell of the pinned Playwright revision>
  ```

- **`rig image simplify <svg>`** (`Rig.Image.Simplifier` and `DriftGate`) ports `image_drift.simplifier`: geometric
  decimation (NetTopologySuite for the shapely geometry), a scour-style scrubbing pass, viewBox-aware quantisation,
  then a loop that renders the original and each candidate at 1000 px, scores them with `DriftMetrics` and halves the
  tolerance until `--min-ssim` and `--max-rmse` are met (exit 1 when they are not). It renders with Chromium (authoritative, ADR 0024); `--fast` renders with Svg.Skia for previews and cannot be combined with `--in-place` or `--chromium`;
  `--chromium <exe>` picks the browser executable. The output is `<name>.optimized.svg`
  unless `--output` or `--in-place` says otherwise, and a missed budget never overwrites the input. The Python's
  `--snapshot`, `--project` and `--variations-dir` options are not ported with the Asset Studio snapshot manager.
  The simplifier's expected outputs are frozen in `tests/Rig.Image.Tests/SimplifierOracle/` and regenerated with:

  ```bash
  cd tools/image-drift && uv run --locked python -I oracle/dump_oracle.py \
      --simplifier-out ../../tests/Rig.Image.Tests/SimplifierOracle
  ```

  The C# output is checked for exact text (or SHA-256) equality with the frozen Python output at every stage: scour,
  quantisation, geometric, final, and each tolerance, over the real documents and the synthetic cases. Scour is ported
  whole except `createGroupsForCommonAttributes` (unreachable with `group_create` off) and raster embedding. Python
  crashes on a few malformed inputs (for example `translate(5) translate(3)` or a path with too few numbers); the C#
  copes or leaves the document alone, and `ScourPassTests` checks that.

- **`rig image edges`** and **`rig image pathways`** (`Rig.Image/Pathways`) port `edge_regularity`, `pathways`, the
  builders (`LabsBuilder`, `DiamondParquetBuilder`, the parametric `IsoLoopBuilder`) and the variant manifest.
  `edges` reports axis conformance and lists defects (`--fix <path>` writes a regularized copy and, when Chromium is
  available, scores it; `--min-conformance` is a CI ratchet). `pathways` builds `traced`, `autotraced`, `regularized`,
  `parametric` and `fitted` and tabulates edge quality, plus SSIM and composite drift when Chromium launches; `fitted`
  needs the renderer and is skipped without it. Neither promotes anything and Chromium scores everything.
- **VTracer is the pinned 0.6.4 CLI, run as a process** (`VtracerTool`). The release archive is downloaded once into
  `temp/tools/`, checked against its SHA-256 in `Vtracer.Pins`, the binary inside is checked against its own, and the
  binary is checked again before every run. The CLI's output equals the Python binding's apart from the XML prolog and
  `Generator` comment and the missing `viewBox`, which `Vtracer.WithViewBox` handles; `VtracerRealBinaryTests` pins
  that against the frozen autotraced candidates.
- **The pathways oracle is frozen** in `tests/Rig.Image.Tests/PathwaysOracle/` and regenerated with
  `uv run --locked python -I oracle/dump_oracle.py --pathways-out ../../tests/Rig.Image.Tests/PathwaysOracle`.
  Hexagon geometry, edge reports, regularized SVGs (by SHA-256), every parametric preset and override, the builders'
  masters and the `fitted` coordinate-descent walk (including its loss ties) match exactly; the one tolerance is a
  defect's length, which can differ by an ulp (`math.hypot` against `sqrt(dx*dx+dy*dy)`).

- **`rig image synth`** and **`rig image qa-sheet`** (`Rig.Image/Synthesis`) supply deterministic parametric brand-geometry primitives and fast offline visual QA:
  - `MitredBevel`: exact parallel-offset 45-degree mitred bevels with Lambertian lighting, optional geometric wood-grain bands, and Sutherland-Hodgman horizontal waterline clipping.
  - `CubicLattice3D`: collision-checked 3D integer-lattice builder (rejects Escher self-intersections), true perspective projection, analytical 3-fold symmetric crossing shadows, and manifold `.obj` mesh export (a vertex where the surface only touches itself is split per fan; an edge-only contact is rejected).
  - `SmoothRibbon`: continuous smooth-gradient self-crossing vector ribbons with automatic crossing detection and bidirectional contact shadows (zero mid-bar colour snaps).
  - `SvgCanvas` & `SvgAudit`: single-source four-cut emitter (`master.svg`, `transparent.svg`, tight `32x32` `favicon.svg`, `currentColor` `monochrome.svg`) and static hygiene audit (flags embedded rasters, `<feGaussianBlur>`, missing `viewBox`, and opaque full-canvas backdrops in transparent cuts).
  - `QaSheet` (`rig image qa-sheet --svg ...`): composites one or more SVGs onto Midnight Dark (`#101923`), Pure White (`#ffffff`), Sketch Paper (`#f5f3ec`), macOS Squircle, GitHub Circle, and `32px`/`16px` dark/white tiles using `Svg.Skia` by default (or Chromium with `--authoritative`).
  - `rig image synth --preset <name> --out-dir <dir>` writes built-in presets (`rtkelly-labs-trefoil`, `lake-parquet-pinwheel`, `smooth-trefoil-ember`, `smooth-trefoil-jade`) to an output folder only; an `--out-dir` inside `assets/` or `builder_assets/` is refused.
- **`rig image lineage`** (`Rig.Image/Lineage`) tracks any image-generation exploration (parametric SVG, diffusion/VLM loops, vectorization, or manual iterations) as a validated directed acyclic decision graph (`lineage.json`) with generations/layers, branching mutations, numeric reward scores, promoted/kept winners, and discarded dead-end reasons (`init`, `add`, `decide`, `show`, `mermaid`, and `render` for a self-contained interactive RL-style HTML visualization).
  - **Planned extraction (`offcut`)**: `Rig.Image.Lineage` and `rig image lineage` are incubated here ahead of being exported into a standalone personal project named **`offcut`**, which will own discarded-asset storage (content-addressed raster blobs kept out of git), additional verification passes (cross-renderer parity, seam-bleed detection, 16px silhouette retention, OKLCH/APCA contrast & colorblind simulation), and automated anti-slop craft scoring (`LineageNode.Scores`).

Not yet ported: promotion and the snapshot manager, the recommendation text, and parsing `production-cuts.csv` (the cross-check's file set is the fixed set the oracle covers).
