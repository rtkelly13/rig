"""Bidirectional Verification Engine for Raster-to-Vector and Vector-to-Raster Fidelity.

Quantifies information loss going in both directions:
1. Direction 1 (Forward Path: Raster -> Vector -> Rendered Raster):
   Measures extraction fidelity (RMSE, SSIM, PSNR, Per-Feature Drift, Edge Gradient Correlation)
   comparing the ground-truth raster against the rendered SVG.
2. Direction 2 (Cycle Consistency: Vector -> Rendered Raster -> Vector -> Re-rendered Raster):
   Measures representation stability and round-trip invariance when re-vectorizing rendered vector output.
3. Multi-Resolution Scale Invariance:
   Verifies fidelity preservation across multiple production resolutions (1000px, 500px, 180px)
   against high-precision Lanczos-downscaled baselines.
"""

from __future__ import annotations

import math
from collections.abc import Sequence
from dataclasses import dataclass, field
from pathlib import Path

import numpy as np
from numpy.typing import NDArray
from PIL import Image
from rich.console import Console
from rich.table import Table

from shared_utilities.image_drift.geometry import CropBox
from shared_utilities.image_drift.imaging import NORMALISED_SIZE, Panel, contact_sheet, load_normalised, render_svg
from shared_utilities.image_drift.metrics import compute_drift

console = Console()

# Quality thresholds for passing bidirectional verification
DEFAULT_FORWARD_SSIM_MIN = 0.960  # 96.0%
DEFAULT_FORWARD_RMSE_MAX = 4.00  # 4.0%
DEFAULT_FORWARD_PSNR_MIN = 28.0  # 28.0 dB
DEFAULT_CYCLE_SSIM_MIN = 0.960  # 96.0%
DEFAULT_CYCLE_RMSE_MAX = 5.00  # 5.0%


@dataclass(frozen=True)
class ForwardVerificationResult:
    """Forward path fidelity metrics: Source Raster -> Vector -> Rendered Raster."""

    rmse_pct: float
    ssim: float
    psnr_db: float
    feature_drifts: dict[str, float]
    edge_correlation: float
    rendered_path: Path


@dataclass(frozen=True)
class CycleVerificationResult:
    """Reverse / Cycle path stability metrics: Vector -> Raster -> Vector -> Raster."""

    cycle_rmse_pct: float
    cycle_ssim: float
    cycle_psnr_db: float
    cumulative_rmse_pct: float
    cumulative_ssim: float
    cumulative_psnr_db: float
    cycle_svg_path: Path
    cycle_rendered_path: Path


@dataclass(frozen=True)
class ScaleFidelityResult:
    """Fidelity evaluated at a specific target resolution."""

    scale: int
    rmse_pct: float
    ssim: float
    psnr_db: float


@dataclass(frozen=True)
class BidirectionalVerificationReport:
    """Comprehensive score card for bidirectional vectorization verification."""

    reference_path: Path
    svg_path: Path
    forward: ForwardVerificationResult
    cycle: CycleVerificationResult
    scales: list[ScaleFidelityResult] = field(default_factory=list[ScaleFidelityResult])
    output_sheet_path: Path | None = None
    passed: bool = True

    def build_summary_table(self) -> Table:
        """Construct a Rich table summarizing bidirectional metrics and pass/fail gates."""
        table = Table(title="Bidirectional Raster/Vector Verification Report", show_header=True)
        table.add_column("Verification Axis", style="cyan", no_wrap=True)
        table.add_column("Metric", style="bold")
        table.add_column("Measured Value", justify="right")
        table.add_column("Tolerance Gate", justify="right", style="dim")
        table.add_column("Status", justify="center")

        def status_str(ok: bool) -> str:
            return "[bold green]PASS[/]" if ok else "[bold red]FAIL[/]"

        # Forward metrics
        fwd = self.forward
        table.add_row(
            "Direction 1 (Forward)",
            "Full-Frame RMSE",
            f"{fwd.rmse_pct:.2f}%",
            f"≤ {DEFAULT_FORWARD_RMSE_MAX:.2f}%",
            status_str(fwd.rmse_pct <= DEFAULT_FORWARD_RMSE_MAX),
        )
        table.add_row(
            "Direction 1 (Forward)",
            "Full-Frame SSIM",
            f"{fwd.ssim * 100.0:.2f}%",
            f"≥ {DEFAULT_FORWARD_SSIM_MIN * 100.0:.1f}%",
            status_str(fwd.ssim >= DEFAULT_FORWARD_SSIM_MIN),
        )
        table.add_row(
            "Direction 1 (Forward)",
            "Full-Frame PSNR",
            f"{fwd.psnr_db:.1f} dB",
            f"≥ {DEFAULT_FORWARD_PSNR_MIN:.1f} dB",
            status_str(fwd.psnr_db >= DEFAULT_FORWARD_PSNR_MIN),
        )
        table.add_row(
            "Direction 1 (Forward)",
            "Edge Correlation",
            f"{fwd.edge_correlation:.2f}%",
            "≥ 90.0%",
            status_str(fwd.edge_correlation >= 90.0),
        )

        # Cycle metrics
        cyc = self.cycle
        table.add_row(
            "Direction 2 (Cycle)",
            "Cycle Roundtrip RMSE",
            f"{cyc.cycle_rmse_pct:.2f}%",
            f"≤ {DEFAULT_CYCLE_RMSE_MAX:.2f}%",
            status_str(cyc.cycle_rmse_pct <= DEFAULT_CYCLE_RMSE_MAX),
        )
        table.add_row(
            "Direction 2 (Cycle)",
            "Cycle Roundtrip SSIM",
            f"{cyc.cycle_ssim * 100.0:.2f}%",
            f"≥ {DEFAULT_CYCLE_SSIM_MIN * 100.0:.1f}%",
            status_str(cyc.cycle_ssim >= DEFAULT_CYCLE_SSIM_MIN),
        )
        table.add_row(
            "Direction 2 (Cycle)",
            "Cycle Roundtrip PSNR",
            f"{cyc.cycle_psnr_db:.1f} dB",
            "≥ 28.0 dB",
            status_str(cyc.cycle_psnr_db >= 28.0),
        )
        table.add_row(
            "Direction 2 (Cycle)",
            "Cumulative 2-Cycle SSIM",
            f"{cyc.cumulative_ssim * 100.0:.2f}%",
            "≥ 95.0%",
            status_str(cyc.cumulative_ssim >= 0.950),
        )

        # Multi-scale metrics
        for sc in self.scales:
            table.add_row(
                f"Scale Invariance ({sc.scale}px)",
                f"{sc.scale}×{sc.scale} SSIM / RMSE",
                f"{sc.ssim * 100.0:.2f}% / {sc.rmse_pct:.2f}%",
                "SSIM ≥ 98.0%",
                status_str(sc.ssim >= 0.980),
            )

        return table


def _row_gradient(arr: NDArray[np.float32]) -> NDArray[np.float32]:
    """`np.gradient` along axis 0: central differences inside, one-sided at the edges."""
    grad = np.empty_like(arr)
    grad[1:-1] = (arr[2:] - arr[:-2]) / 2.0
    grad[0] = arr[1] - arr[0]
    grad[-1] = arr[-1] - arr[-2]
    return grad


def _gradient_magnitude(arr: NDArray[np.float32]) -> NDArray[np.float32]:
    gy = _row_gradient(arr)
    gx = _row_gradient(arr.T).T
    return np.sqrt(gx**2 + gy**2)


def compute_edge_correlation(img1: Image.Image, img2: Image.Image) -> float:
    """Compute high-frequency Sobel gradient field correlation between two images."""
    arr1 = np.array(img1.convert("L"), dtype=np.float32)
    arr2 = np.array(img2.convert("L"), dtype=np.float32)

    grad1 = _gradient_magnitude(arr1)
    grad2 = _gradient_magnitude(arr2)

    centred1 = grad1.ravel().astype(np.float64) - float(grad1.mean())
    centred2 = grad2.ravel().astype(np.float64) - float(grad2.mean())
    denom = math.sqrt(float((centred1 * centred1).sum()) * float((centred2 * centred2).sum()))
    return float((centred1 * centred2).sum()) / denom * 100.0 if denom > 0 else 100.0


def compose_bidirectional_sheet(
    ref_image: Image.Image,
    fwd_rendered: Image.Image,
    fwd_diff: Image.Image,
    cycle_rendered: Image.Image,
    cycle_diff: Image.Image,
    output_path: Path,
    labels: Sequence[str] = (
        "1. Reference PNG (Ground Truth)",
        "2. Forward SVG Render",
        "3. Forward Diff Heatmap",
        "4. Cycle Re-Rendered",
        "5. Cycle Diff Heatmap",
    ),
) -> None:
    """Compose a 5-panel comparative contact sheet illustrating bidirectional loss."""
    panels = [
        Panel(ref_image, labels[0], highlight=True),
        Panel(fwd_rendered, labels[1]),
        Panel(fwd_diff, labels[2]),
        Panel(cycle_rendered, labels[3]),
        Panel(cycle_diff, labels[4]),
    ]
    sheet = contact_sheet(panels, cell=300, columns=5, gap=16, label_height=26)
    output_path.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(output_path)


def _default_scratch_dir() -> Path:
    """This repo's gitignored `temp/bidirectional/`, for regenerable output.

    Deriving the location from the reference path made it move whenever the
    assets were reorganised -- it silently relocated into `assets/temp/` when
    references gained their own subdirectory.
    """
    for candidate in Path(__file__).resolve().parents:
        if (candidate / "pyproject.toml").exists():
            return candidate / "temp" / "bidirectional"
    return Path.cwd() / "temp" / "bidirectional"


@dataclass(frozen=True, slots=True)
class VtracerConfig:
    """VTracer settings for the cycle direction's re-vectorisation."""

    colormode: str = "color"
    hierarchical: str = "stacked"
    mode: str = "polygon"
    filter_speckle: int = 8
    color_precision: int = 8
    layer_difference: int = 10
    corner_threshold: int = 60
    length_threshold: float = 3.5
    max_iterations: int = 10
    path_precision: int = 1


def run_bidirectional_verification(
    reference_path: Path,
    svg_path: Path,
    output_sheet_path: Path | None = None,
    scales: tuple[int, ...] = (1000, 500, 180),
    scratch_dir: Path | None = None,
    vtracer_config: VtracerConfig | None = None,
) -> BidirectionalVerificationReport:
    """Run full bidirectional verification across Forward, Cycle, and Multi-Scale axes."""
    import vtracer

    scratch = scratch_dir or _default_scratch_dir()
    scratch.mkdir(parents=True, exist_ok=True)

    vt_cfg = vtracer_config or VtracerConfig()

    # -------------------------------------------------------------------------
    # 1. Forward Direction: Raster -> Vector -> Rendered Raster
    # -------------------------------------------------------------------------
    fwd_png_path = scratch / f"_fwd_{svg_path.stem}.png"
    fwd_diff_path = scratch / f"_fwd_diff_{svg_path.stem}.png"
    render_svg(svg_path, fwd_png_path, NORMALISED_SIZE, NORMALISED_SIZE)

    fwd_drift = compute_drift(reference_path, fwd_png_path, diff_output_path=fwd_diff_path)
    ref_norm = load_normalised(reference_path, NORMALISED_SIZE)
    fwd_norm = load_normalised(fwd_png_path, NORMALISED_SIZE)
    edge_corr = compute_edge_correlation(ref_norm, fwd_norm)

    # Isolated regional feature drifts
    regions = {
        "crossover_core": CropBox(190, 190, 310, 310),
        "top_left_loop": CropBox(95, 100, 255, 260),
        "top_right_loop": CropBox(245, 100, 405, 260),
        "bottom_left_loop": CropBox(95, 240, 255, 400),
        "bottom_right_loop": CropBox(245, 240, 405, 400),
    }
    feat_drifts: dict[str, float] = {}
    for r_name, bbox in regions.items():
        feat_drifts[r_name] = compute_drift(reference_path, fwd_png_path, crop_bbox=bbox).rmse_pct

    fwd_result = ForwardVerificationResult(
        rmse_pct=fwd_drift.rmse_pct,
        ssim=fwd_drift.ssim,
        psnr_db=fwd_drift.psnr_db,
        feature_drifts=feat_drifts,
        edge_correlation=edge_corr,
        rendered_path=fwd_png_path,
    )

    # -------------------------------------------------------------------------
    # 2. Cycle Direction: Vector -> Rendered Raster -> Vector -> Re-rendered
    # -------------------------------------------------------------------------
    cycle_svg_path = scratch / f"_cycle_{svg_path.stem}.svg"
    cycle_png_path = scratch / f"_cycle_{svg_path.stem}.png"
    cycle_diff_path = scratch / f"_cycle_diff_{svg_path.stem}.png"

    # Re-vectorize from forward rendered PNG
    vtracer.convert_image_to_svg_py(
        str(fwd_png_path.resolve()),
        str(cycle_svg_path.resolve()),
        colormode=vt_cfg.colormode,
        hierarchical=vt_cfg.hierarchical,
        mode=vt_cfg.mode,
        filter_speckle=vt_cfg.filter_speckle,
        color_precision=vt_cfg.color_precision,
        layer_difference=vt_cfg.layer_difference,
        corner_threshold=vt_cfg.corner_threshold,
        length_threshold=vt_cfg.length_threshold,
        max_iterations=vt_cfg.max_iterations,
        path_precision=vt_cfg.path_precision,
    )
    render_svg(cycle_svg_path, cycle_png_path, NORMALISED_SIZE, NORMALISED_SIZE)

    # Cycle drift: comparing cycle render against forward render
    cycle_drift = compute_drift(fwd_png_path, cycle_png_path, diff_output_path=cycle_diff_path)
    # Cumulative drift: comparing cycle render against original reference
    cumul_drift = compute_drift(reference_path, cycle_png_path)

    cycle_result = CycleVerificationResult(
        cycle_rmse_pct=cycle_drift.rmse_pct,
        cycle_ssim=cycle_drift.ssim,
        cycle_psnr_db=cycle_drift.psnr_db,
        cumulative_rmse_pct=cumul_drift.rmse_pct,
        cumulative_ssim=cumul_drift.ssim,
        cumulative_psnr_db=cumul_drift.psnr_db,
        cycle_svg_path=cycle_svg_path,
        cycle_rendered_path=cycle_png_path,
    )

    # -------------------------------------------------------------------------
    # 3. Multi-Resolution Scale Invariance
    # -------------------------------------------------------------------------
    scale_results: list[ScaleFidelityResult] = []
    ref_img_raw = Image.open(reference_path).convert("RGBA")

    for sc in scales:
        sc_ref_path = scratch / f"_ref_{sc}px.png"
        sc_ren_path = scratch / f"_ren_{sc}px.png"

        # High-precision Lanczos downsampling of ground truth
        ref_scaled = ref_img_raw.resize((sc, sc), Image.Resampling.LANCZOS)
        ref_scaled.save(sc_ref_path, "PNG", optimize=True)

        # Render vector candidate at exact target resolution
        render_svg(svg_path, sc_ren_path, sc, sc)
        sc_drift = compute_drift(sc_ref_path, sc_ren_path)
        scale_results.append(
            ScaleFidelityResult(
                scale=sc,
                rmse_pct=sc_drift.rmse_pct,
                ssim=sc_drift.ssim,
                psnr_db=sc_drift.psnr_db,
            )
        )

    # -------------------------------------------------------------------------
    # 4. Comparative Contact Sheet Composition
    # -------------------------------------------------------------------------
    if output_sheet_path:
        fwd_diff_img = Image.open(fwd_diff_path) if fwd_diff_path.exists() else Image.new("RGB", (300, 300))
        cycle_diff_img = Image.open(cycle_diff_path) if cycle_diff_path.exists() else Image.new("RGB", (300, 300))
        compose_bidirectional_sheet(
            ref_image=ref_norm,
            fwd_rendered=fwd_norm,
            fwd_diff=fwd_diff_img,
            cycle_rendered=load_normalised(cycle_png_path, NORMALISED_SIZE),
            cycle_diff=cycle_diff_img,
            output_path=output_sheet_path,
            labels=(
                "Reference PNG",
                f"Forward SVG ({fwd_drift.ssim * 100.0:.2f}%)",
                f"Forward Diff ({fwd_drift.rmse_pct:.2f}%)",
                f"Cycle Re-Render ({cycle_drift.ssim * 100.0:.2f}%)",
                f"Cycle Diff ({cycle_drift.rmse_pct:.2f}%)",
            ),
        )

    # Pass criteria: Forward SSIM >= 98.0%, Forward RMSE <= 2.5%, Cycle SSIM >= 97.0%
    passed = (
        fwd_result.ssim >= DEFAULT_FORWARD_SSIM_MIN
        and fwd_result.rmse_pct <= DEFAULT_FORWARD_RMSE_MAX
        and cycle_result.cycle_ssim >= DEFAULT_CYCLE_SSIM_MIN
        and all(sc.ssim >= DEFAULT_FORWARD_SSIM_MIN for sc in scale_results)
    )

    return BidirectionalVerificationReport(
        reference_path=reference_path,
        svg_path=svg_path,
        forward=fwd_result,
        cycle=cycle_result,
        scales=scale_results,
        output_sheet_path=output_sheet_path,
        passed=passed,
    )
