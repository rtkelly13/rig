# Image Vectorization & Drift Comparison Harness

Deterministic raster-to-vector extraction and visual regression testing tooling in `shared_utilities.image_drift`.

## 1. Algorithmic Approaches for Raster-to-SVG

Vectorizing raster images (PNG/JPG) requires extracting boundaries, edge contours, and color regions into mathematical vector paths.

| Engine / Technique | Mechanism | Best Use Case |
|---|---|---|
| **VisionCortex VTracer** | Hierarchical color clustering, boundary tracing, and spline/polygon fitting. | Multi-color logos, isometric graphics, and multi-facet vector art. |
| **Potrace (`pypotrace`)** | Douglas-Peucker polygon reduction and cubic Bézier curve fitting on 1-bit binary bitmasks. | High-precision monochrome glyphs, line art, and signatures. |
| **Stacked Layering** | Rendering continuous shapes beneath foreground details (`hierarchical="stacked"`). | Prevents hairline anti-aliasing seam gaps and outline artifacts. |
| **Planar Gradient Fitting** | Fitting an Ordinary Least Squares plane ($L = Ax + By + C$) to detect linear gradients. | Identifying continuous transitions to synthesize native `<linearGradient>` vectors. |

## 2. Drift Measurement & Metrics

The `shared_utilities.image_drift` package evaluates visual fidelity across three complementary dimensions:

- **RMSE (Root Mean Square Error)**: Quantifies global pixel-level color difference as a percentage.
- **SSIM (Structural Similarity Index)**: Measures structural, luminance, and contrast consistency across spatial blocks rather than raw absolute pixel deltas. Target: **> 98.0%**.
- **PSNR (Peak Signal-to-Noise Ratio)**: Expressed in decibels (dB), surfacing minute geometric shifts. Target: **> 28 dB**.
- **Spatial Error Grid ($5 \times 5$)**: Decomposes the canvas into spatial blocks to pinpoint localized drift.

## 3. CLI Commands

The `image-reconcile` CLI provides automated vectorization and comparative verification:

### Vectorize Raster to SVG
```bash
uv run image-reconcile vectorize \
  --image assets/logo.png \
  --output assets/logo.svg \
  --mode spline \
  --color-precision 5 \
  --layer-difference 20 \
  --output-sheet temp/diagnostic-sheet.png
```

- `--mode`: `polygon` (crisp piecewise segments) or `spline` (smooth cubic Bézier curves).
- `--hierarchical`: `stacked` (layered, no seam leaks) or `cutout` (non-overlapping).
- `--output-sheet`: Generates a synchronized 3-panel comparative diagnostic contact sheet (`[Reference | Rendered Candidate | Diff Heatmap]`).

### Compare Pre-rendered Images or SVGs
```bash
uv run image-reconcile compare \
  --ref assets/logo.png \
  --svg assets/logo.svg \
  --output-sheet temp/comparison-sheet.png
```

### Deterministic Refinement Engine
```bash
uv run image-reconcile refine --iterations 3
```

### Export Avatar Cuts for GitHub Organization `rtkelly-labs`
```bash
uv run image-reconcile export-avatar [--output-dir assets/]
```

## 4. GitHub Organization Profile Avatar (`rtkelly-labs`)

The avatar script and export pipeline (`image-reconcile export-avatar` / `image-reconcile refine`) are specifically designated for the free GitHub organization **`rtkelly-labs`** ([github.com/rtkelly-labs](https://github.com/rtkelly-labs)):

- **Primary Profile Avatar**: `assets/avatar-500x500.png` (500×500 px Lanczos downsampling, optimal for GitHub organization profile display).
- **Square Web & Mobile Cuts**: `assets/avatar-180x180.png` and `assets/apple-touch-icon.png` (180×180 px).
- **Web Favicons**: `assets/favicon-{16,32,48,512}.png` and multi-resolution `assets/favicon.ico` (16/32/48 px).
- **Native Scalable Identity**: `assets/rtkelly-labs.svg` (10.5 KB clean CAD vector with zero staircase aliasing and calibrated lighting).

