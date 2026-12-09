# Brand Assets Estate Repository (`assets/`)

This directory is the centralized, segregated brand identity repository for the personal estate repositories managed by `shared-utilities`.

## 1. Segregation Policy

To prevent asset clashing and accidental overwrites between projects:
- **Zero Loose Root Files**: No raster cuts, SVGs, or favicon files exist directly in the `assets/` root directory.
- **Dedicated Project Namespaces**: Each project or organization brand mark resides in its own dedicated subdirectory under `assets/`.
- **Symmetric Conventions**: Each project namespace provides a complete, standardized set of production cuts (master SVG, master 1000px raster, avatars, apple touch icons, and multi-resolution favicons).

## 2. Managed Brand Directories

| Directory | Project / Brand | Identity Description | Master |
|---|---|---|---|
| [`parquet-source-generator/`](./parquet-source-generator/) | [Parquet.SourceGenerator](file:///Users/ryankelly/code/personal/Parquet.SourceGenerator) | Isometric oak wood parquet diamond motif with a 3-branch Git fork triad (Electric Cyan, Neon Violet, Solar Amber). | committed SVG (retired builder: `diamond_parquet_builder.py`) |
| [`rtkelly-labs/`](./rtkelly-labs/) | [rtkelly-labs GitHub Org](https://github.com/rtkelly-labs) | Interlocking isometric hexagonal prisms with continuous planar gradient transitions (Electric Cyan to Azure/Cobalt) and ambient occlusion shadows. | committed SVG (retired builder: `labs_builder.py`) |

## 3. Project Layout

Each brand namespace has the same three-part shape:

```
assets/<project>/
    <project>.svg       THE MASTER: the committed vector mark (parquet-source-generator: parquet-diamond.svg)
    favicon.svg         the small-size mark that favicon* cuts come from
    README.md
    reference/          ground truth, ordered; manifest.json names the primary
    production-cuts/    every exported cut + production-cuts.csv
```

The master is the committed SVG above, and it changes through an ordinary reviewed PR followed by
`rig image cuts` (ADR 0029). `src/Rig.Image/builder_assets/<project>/` holds frozen copies from the
retired Python builders, inputs to `rig image pathways`, not the source of truth. See [`docs/brand-assets/README.md`](../docs/brand-assets/README.md).

### `production-cuts/`

Every exported cut lives here, never in the project root, and every one is declared in
`production-cuts.csv`. **A file present in this folder that the CSV does not declare is rogue**:
excluded from distribution and failed by
`tests/Rig.Image.Tests/ProductionCutsTests.cs`.

CSV schema: `filename,cut_type,width,height,format,purpose,description`

| `cut_type` | File | Usage |
|---|---|---|
| `master_svg` | `<brand>.svg` | Canonical vector cut (copy of the master) |
| `master_png` | `<brand>-1000x1000.png` | Master high-resolution raster |
| `cut_2000` | `<brand>-2000x2000.png` | Ultra high-resolution raster |
| `avatar` | `avatar-500x500.png`, `avatar-180x180.png` | Profile avatars |
| `apple_touch` | `apple-touch-icon.png` | iOS Safari web clip icon |
| `favicon_svg` | `favicon.svg` | Simplified high-contrast small-size vector cut |
| `favicon` | `favicon-{512,48,32,16}.png`, `favicon.ico` | Browser favicons |

`favicon.svg` is a **separate drawing**, not the master scaled down: below roughly 48px the
master's facets collapse into mud. Every `favicon*` row (the favicon PNGs and the `.ico`) is cut from
the committed `assets/<project>/favicon.svg`; everything else derives from the master.

## 4. CLI Automation & Path Routing

Export and verification run through `rig image`:

```bash
# Export production cuts (routes to assets/<project>/production-cuts/)
rig image cuts --project rtkelly-labs
rig image cuts --project parquet-source-generator

# Score every pathway, including a fresh VTracer trace, against the reference
rig image pathways --project rtkelly-labs

# Render master and favicon with both renderers and report the divergence
rig image cross-check
```

## 5. Reference Material Convention (`assets/<project>/reference/`)

Each brand directory contains a dedicated `reference/` subfolder alongside the final copies to preserve the historical sequence of concept images and baseline reference assets:
- `reference/01-*.jpg`: Initial concept generations and exploratory art.
- `reference/02-*.jpg`: Refined/approved baseline photos.
- `reference/<brand>.png`: Lossless ground-truth raster baseline for automated drift calibration.
- `reference/manifest.json`: Names the **primary** baseline that drift is scored against, plus the role and sequence of every other reference.
- `reference/README.md`: Contextual documentation detailing the provenance and decisions behind each reference file.

