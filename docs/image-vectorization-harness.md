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
