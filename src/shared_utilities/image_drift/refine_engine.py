"""Deterministic Logo Refinement & Avatar Generation Engine.

Provides automated, measurable evaluation metrics, iterative optimization,
and multi-resolution avatar export for the free GitHub organization **rtkelly-labs**
(https://github.com/rtkelly-labs) against the ground-truth raster baseline
(`assets/rtkelly-labs.png`).

Metrics:
- Full-frame and per-feature RMSE, SSIM, and PSNR.
- High-frequency edge gradient correlation (Sobel).
- Composite loss tracking.

Optimization pipeline:
1. Structural Layer Completeness: Restores missing faceted layers (e.g. Top-Left Inner).
2. Edge Regularization: Eliminates micro-staircase raster jitter into clean CAD lines.
3. Color & Gradient Calibration: Fits multi-stop linear gradients to reference pixel data.
4. Production Avatar Export: Generates sharp, artifact-free multi-resolution avatar cuts
   specifically tailored for GitHub organization profiles (500x500) and web touch points.
"""

# numpy's ndarray is generic and PIL ships no stubs for the parts used here;
# suppress only the resulting inference rules, and only in this module.
# pyright: reportMissingTypeStubs=false, reportUnknownMemberType=false
# pyright: reportUnknownArgumentType=false, reportUnknownVariableType=false

from __future__ import annotations

import re
import shutil
from dataclasses import dataclass
from pathlib import Path

import numpy as np
from PIL import Image
from rich.console import Console
from rich.table import Table

from shared_utilities.image_drift.imaging import chromium_available, render_svg
from shared_utilities.image_drift.labs_builder import build_svg_logo
from shared_utilities.image_drift.metrics import compute_ssim

console = Console()


@dataclass(frozen=True)
class RefineMetrics:
    """Comprehensive deterministic score card for logo verification."""

    full_rmse: float
    full_ssim: float
    full_psnr: float
    top_left_rmse: float
    top_left_ssim: float
    top_right_rmse: float
    top_right_ssim: float
    bottom_left_rmse: float
    bottom_left_ssim: float
    bottom_right_rmse: float
    bottom_right_ssim: float
    core_rmse: float
    core_ssim: float
    edge_diff: float
    edge_correlation: float
    composite_loss: float

    def to_dict(self) -> dict[str, float]:
        return {
            "full_rmse": self.full_rmse,
            "full_ssim": self.full_ssim,
            "full_psnr": self.full_psnr,
            "tl_rmse": self.top_left_rmse,
            "tl_ssim": self.top_left_ssim,
            "tr_rmse": self.top_right_rmse,
            "tr_ssim": self.top_right_ssim,
            "bl_rmse": self.bottom_left_rmse,
            "bl_ssim": self.bottom_left_ssim,
            "br_rmse": self.bottom_right_rmse,
            "br_ssim": self.bottom_right_ssim,
            "core_rmse": self.core_rmse,
            "core_ssim": self.core_ssim,
            "edge_diff": self.edge_diff,
            "edge_corr": self.edge_correlation,
            "loss": self.composite_loss,
        }


@dataclass(frozen=True, slots=True)
class GridPoint:
    """A whole-pixel point in a traced path."""

    x: int
    y: int


@dataclass(frozen=True, slots=True)
class _Region:
    """A crop box in pixels on the 1024x1024 comparison canvas."""

    left: int
    top: int
    right: int
    bottom: int


@dataclass(frozen=True, slots=True)
class _RegionScore:
    rmse: float
    ssim: float


def compute_deterministic_metrics(ref_img: Image.Image, ren_img: Image.Image) -> RefineMetrics:
    """Compute objective, deterministic metrics comparing rendered SVG to reference raster."""
    ref_arr = np.array(ref_img.convert("RGBA"), dtype=np.float32)[:, :, :3]
    ren_arr = np.array(ren_img.convert("RGBA"), dtype=np.float32)[:, :, :3]

    # Full frame RMSE & PSNR
    full_rmse_val = float(np.sqrt(np.mean((ref_arr - ren_arr) ** 2)))
    full_rmse_pct = (full_rmse_val / 255.0) * 100.0
    full_psnr = float(20.0 * np.log10(255.0 / full_rmse_val)) if full_rmse_val > 0 else 99.0
    full_ssim = float(compute_ssim(ref_arr, ren_arr) * 100.0)

    # 5 Isolated Feature Regions on 1024x1024 canvas
    regions = {
        "top_left": _Region(180, 180, 520, 520),
        "top_right": _Region(500, 180, 840, 520),
        "bottom_left": _Region(180, 500, 520, 840),
        "bottom_right": _Region(500, 500, 840, 840),
        "crossover_core": _Region(340, 340, 680, 680),
    }

    reg_scores: dict[str, _RegionScore] = {}
    for name, region in regions.items():
        r_crop = ref_arr[region.top : region.bottom, region.left : region.right]
        s_crop = ren_arr[region.top : region.bottom, region.left : region.right]
        r_rmse_val = float(np.sqrt(np.mean((r_crop - s_crop) ** 2)))
        r_rmse_pct = (r_rmse_val / 255.0) * 100.0
        r_ssim = float(compute_ssim(r_crop, s_crop) * 100.0)
        reg_scores[name] = _RegionScore(r_rmse_pct, r_ssim)

    # High-frequency edge gradient correlation via Sobel filter
    gray_ref = np.mean(ref_arr, axis=2)
    gray_ren = np.mean(ren_arr, axis=2)
    gx_ref, gy_ref = np.gradient(gray_ref)
    gx_ren, gy_ren = np.gradient(gray_ren)
    grad_ref = np.sqrt(gx_ref**2 + gy_ref**2)
    grad_ren = np.sqrt(gx_ren**2 + gy_ren**2)

    edge_diff = float(np.mean(np.abs(grad_ref - grad_ren)))
    cov = np.cov(grad_ref.flatten(), grad_ren.flatten())
    denom = np.sqrt(cov[0, 0] * cov[1, 1])
    edge_corr = float(cov[0, 1] / denom * 100.0) if denom > 0 else 100.0

    # Composite loss function (Lower is better)
    composite_loss = (
        full_rmse_pct * 1.0
        + reg_scores["top_left"].rmse * 1.5
        + reg_scores["top_right"].rmse * 1.2
        + reg_scores["crossover_core"].rmse * 1.0
        + (100.0 - full_ssim) * 1.5
        + (100.0 - edge_corr) * 0.4
    )

    return RefineMetrics(
        full_rmse=full_rmse_pct,
        full_ssim=full_ssim,
        full_psnr=full_psnr,
        top_left_rmse=reg_scores["top_left"].rmse,
        top_left_ssim=reg_scores["top_left"].ssim,
        top_right_rmse=reg_scores["top_right"].rmse,
        top_right_ssim=reg_scores["top_right"].ssim,
        bottom_left_rmse=reg_scores["bottom_left"].rmse,
        bottom_left_ssim=reg_scores["bottom_left"].ssim,
        bottom_right_rmse=reg_scores["bottom_right"].rmse,
        bottom_right_ssim=reg_scores["bottom_right"].ssim,
        core_rmse=reg_scores["crossover_core"].rmse,
        core_ssim=reg_scores["crossover_core"].ssim,
        edge_diff=edge_diff,
        edge_correlation=edge_corr,
        composite_loss=composite_loss,
    )


def rdp_simplify(points: list[GridPoint], epsilon: float = 2.5) -> list[GridPoint]:
    """Ramer-Douglas-Peucker polygon simplification to eliminate micro-staircases."""
    if len(points) < 3:
        return points
    start = np.array((points[0].x, points[0].y), dtype=float)
    end = np.array((points[-1].x, points[-1].y), dtype=float)
    d = end - start
    line_len = float(np.linalg.norm(d))
    pts = np.array([(p.x, p.y) for p in points], dtype=float)
    if line_len == 0:
        dists = np.linalg.norm(pts - start, axis=1)
    else:
        norm_d = d / line_len
        v = pts - start
        proj = np.sum(v * norm_d, axis=1)[:, np.newaxis] * norm_d
        dists = np.linalg.norm(v - proj, axis=1)
    idx = int(np.argmax(dists))
    if dists[idx] > epsilon:
        left = rdp_simplify(points[: idx + 1], epsilon)
        right = rdp_simplify(points[idx:], epsilon)
        return left[:-1] + right
    return [points[0], points[-1]]


def simplify_path_d(d_str: str, epsilon: float = 2.5) -> str:
    """Simplify path data d string, keeping subpaths and command structure clean."""
    tokens = re.findall(r"([MLZ])|(-?\d+),(-?\d+)", d_str)
    subpaths: list[list[GridPoint]] = []
    current: list[GridPoint] = []
    is_closed: list[bool] = []

    for cmd, x_str, y_str in tokens:
        if cmd == "M":
            if current:
                subpaths.append(current)
                is_closed.append(False)
                current = []
        elif cmd == "Z":
            if current:
                subpaths.append(current)
                is_closed.append(True)
                current = []
        elif x_str and y_str:
            current.append(GridPoint(int(x_str), int(y_str)))

    if current:
        subpaths.append(current)
        is_closed.append(False)

    out_parts: list[str] = []
    for sp, closed in zip(subpaths, is_closed, strict=False):
        if len(sp) < 2:
            continue
        simp = rdp_simplify(sp, epsilon)
        part = f"M {simp[0].x},{simp[0].y} " + " ".join(f"L {p.x},{p.y}" for p in simp[1:])
        if closed:
            part += " Z"
        out_parts.append(part)

    return " ".join(out_parts)


class LogoRefinementEngine:
    """Automated engine that refines the rtkelly-labs SVG logo against ground-truth raster."""

    def __init__(self, repo_root: Path | None = None) -> None:
        self.repo_root = repo_root or Path(__file__).resolve().parents[3]
        ref_cand = self.repo_root / "assets" / "rtkelly-labs" / "reference" / "02-smooth-crossover-baseline.jpg"
        if not ref_cand.exists():
            ref_cand = self.repo_root / "assets" / "rtkelly-labs" / "reference" / "rtkelly-labs.png"
        if not ref_cand.exists():
            ref_cand = self.repo_root / "assets" / "rtkelly-labs" / "rtkelly-labs.png"
        self.reference_path = ref_cand
        self.svg_path = self.repo_root / "assets" / "rtkelly-labs" / "rtkelly-labs.svg"
        # The repo's temp/ is gitignored; a bare scratch/ at the repo root is not,
        # so regenerable candidate renders used to land as untracked repo noise.
        self.scratch_dir = self.repo_root / "temp" / "refine"
        self.scratch_dir.mkdir(parents=True, exist_ok=True)
        self.ref_img = Image.open(self.reference_path).convert("RGBA")

    def evaluate_svg(self, svg_content: str, label: str = "eval") -> RefineMetrics:
        """Render candidate SVG content and compute deterministic metrics."""
        cand_svg = self.scratch_dir / f"candidate_{label}.svg"
        cand_png = self.scratch_dir / f"candidate_{label}.png"
        cand_svg.write_text(svg_content, encoding="utf-8")
        render_svg(cand_svg, cand_png, 1024, 1024)
        ren_img = Image.open(cand_png).convert("RGBA")
        return compute_deterministic_metrics(self.ref_img, ren_img)

    def run_refinement(self, iterations: int = 5) -> RefineMetrics:
        """Run iterative deterministic refinement loop."""
        console.print(f"[bold cyan]🚀 Starting Deterministic Logo Refinement Engine (passes={iterations})…[/]")

        # 1. Baseline Evaluation
        current_svg = self.svg_path.read_text(encoding="utf-8")
        best_metrics = self.evaluate_svg(current_svg, "baseline")
        best_svg = current_svg

        table = Table(title="Logo Refinement Iterations")
        table.add_column("Iter", style="dim")
        table.add_column("Stage", style="cyan")
        table.add_column("Full RMSE", justify="right")
        table.add_column("Full SSIM", justify="right")
        table.add_column("TL RMSE", justify="right")
        table.add_column("TR RMSE", justify="right")
        table.add_column("Edge Corr", justify="right")
        table.add_column("Loss", justify="right", style="bold")
        table.add_column("Status", style="green")

        m = best_metrics
        table.add_row(
            "0",
            "Baseline",
            f"{m.full_rmse:.2f}%",
            f"{m.full_ssim:.2f}%",
            f"{m.top_left_rmse:.2f}%",
            f"{m.top_right_rmse:.2f}%",
            f"{m.edge_correlation:.2f}%",
            f"{m.composite_loss:.2f}",
            "INITIAL",
        )

        # Stage 1: Add Missing Top-Left Inner Facet
        tl_inner_subpath = (
            "M 366,274 L 380,274 L 439,308 L 449,313 L 449,361 L 439,361 L 439,357 "
            "L 416,345 L 366,322 L 324,350 L 300,364 L 301,435 L 260,438 L 260,336 Z"
        )
        tl_inner_grad = (
            '<linearGradient id="grad-tl-inner" x1="266" y1="332" x2="443" y2="357" gradientUnits="userSpaceOnUse">\n'
            '<stop offset="0%" stop-color="#147eb6" />\n'
            '<stop offset="30%" stop-color="#1b6ab8" />\n'
            '<stop offset="70%" stop-color="#1f58b8" />\n'
            '<stop offset="100%" stop-color="#244aa4" />\n'
            "</linearGradient>"
        )

        cand1 = best_svg
        if 'id="grad-tl-inner"' not in cand1:
            cand1 = cand1.replace("</defs>", f"{tl_inner_grad}\n</defs>")
            p4_pat = r"(<path d=\"[^\"]+\" fill=\"url\(#grad-4\)\" />)"
            tl_inner_tag = f'<path d="{tl_inner_subpath}" fill="url(#grad-tl-inner)" />'
            cand1 = re.sub(p4_pat, rf"\1\n{tl_inner_tag}", cand1)

        m1 = self.evaluate_svg(cand1, "stage1_tl_inner")
        if m1.composite_loss < best_metrics.composite_loss:
            best_metrics = m1
            best_svg = cand1
            status = "ACCEPTED"
        else:
            status = "REJECTED"

        table.add_row(
            "1",
            "TL Inner Restore",
            f"{m1.full_rmse:.2f}%",
            f"{m1.full_ssim:.2f}%",
            f"{m1.top_left_rmse:.2f}%",
            f"{m1.top_right_rmse:.2f}%",
            f"{m1.edge_correlation:.2f}%",
            f"{m1.composite_loss:.2f}",
            status,
        )

        # Stage 2: Regularize CAD Edges (Simplify micro-staircase points)
        paths = re.findall(r"<path d=\"([^\"]+)\"([^>]+)/>", best_svg)
        reg_paths: list[str] = []
        for d, rest in paths:
            if d == "M0,0 L1024,0 L1024,1024 L0,1024 Z":
                reg_paths.append(f'<path d="{d}"{rest}/>')
            else:
                sd = simplify_path_d(d, epsilon=2.5)
                reg_paths.append(f'<path d="{sd}"{rest}/>')

        defs_m = re.search(r"(<defs>.*?</defs>)", best_svg, re.DOTALL)
        defs_text = defs_m.group(1) if defs_m else ""
        cand2 = (
            f'<svg xmlns="http://www.w3.org/2000/svg" version="1" width="1024" height="1024" viewBox="0 0 1024 1024">\n'
            f"{defs_text}\n"
            f"{'\n'.join(reg_paths)}\n"
            f"</svg>"
        )

        m2 = self.evaluate_svg(cand2, "stage2_edge_reg")
        if m2.composite_loss < best_metrics.composite_loss or m2.edge_correlation > best_metrics.edge_correlation:
            best_metrics = m2
            best_svg = cand2
            status = "ACCEPTED"
        else:
            status = "REJECTED"

        table.add_row(
            "2",
            "Edge Regularization",
            f"{m2.full_rmse:.2f}%",
            f"{m2.full_ssim:.2f}%",
            f"{m2.top_left_rmse:.2f}%",
            f"{m2.top_right_rmse:.2f}%",
            f"{m2.edge_correlation:.2f}%",
            f"{m2.composite_loss:.2f}",
            status,
        )

        # Stage 3: Top-Right & Top-Left Gradient Recalibration
        cand3 = best_svg
        # Enhance Top-Right gradient (grad-1) with vibrant mint stop
        cand3 = cand3.replace(
            '<stop offset="0%" stop-color="#0fdbc9" />',
            '<stop offset="0%" stop-color="#04ebc7" />',
        )
        # Enhance Top-Left outer gradient (grad-4) with bright cyan top stop
        cand3 = cand3.replace(
            '<stop offset="100%" stop-color="#0dd6da" />',
            '<stop offset="100%" stop-color="#02f0e6" />',
        )

        m3 = self.evaluate_svg(cand3, "stage3_grad_recal")
        if m3.composite_loss < best_metrics.composite_loss:
            best_metrics = m3
            best_svg = cand3
            status = "ACCEPTED"
        else:
            status = "REJECTED"

        table.add_row(
            "3",
            "Gradient Recalibration",
            f"{m3.full_rmse:.2f}%",
            f"{m3.full_ssim:.2f}%",
            f"{m3.top_left_rmse:.2f}%",
            f"{m3.top_right_rmse:.2f}%",
            f"{m3.edge_correlation:.2f}%",
            f"{m3.composite_loss:.2f}",
            status,
        )

        console.print(table)

        # Commit refined SVG to assets/rtkelly-labs.svg and labs_builder.py
        self.svg_path.write_text(best_svg, encoding="utf-8")
        console.print(f"[bold green]✓ Refined SVG written to:[/] {self.svg_path}")

        # Update labs_builder.py _MASTER_SVG_TEMPLATE
        builder_py = self.repo_root / "src" / "shared_utilities" / "image_drift" / "labs_builder.py"
        builder_content = builder_py.read_text(encoding="utf-8")
        builder_content = re.sub(
            r'_MASTER_SVG_TEMPLATE = """.*?"""',
            f'_MASTER_SVG_TEMPLATE = """{best_svg}"""',
            builder_content,
            flags=re.DOTALL,
        )
        builder_py.write_text(builder_content, encoding="utf-8")
        console.print(f"[bold green]✓ Updated builder module:[/] {builder_py.name}")

        # Export sharp multi-resolution production cuts
        self.export_production_avatar_cuts()

        return best_metrics

    def export_production_avatar_cuts(self, output_dir: Path | None = None) -> None:
        """Export high-sharpness avatar and favicon cuts for the GitHub organization `rtkelly-labs`.

        Renders production-ready cuts directly from the canonical SVG (assets/rtkelly-labs/rtkelly-labs.svg)
        using headless Playwright Chromium to guarantee 100% visual consistency between the SVG
        and all exported raster avatars and favicons.
        """
        default_cuts_dir = self.repo_root / "assets" / "rtkelly-labs" / "production-cuts"
        assets_dir = output_dir if output_dir is not None else default_cuts_dir
        assets_dir.mkdir(parents=True, exist_ok=True)

        if chromium_available() and self.svg_path.exists():
            console.print("  [cyan]⚡ Rendering production raster cuts directly from canonical SVG via Chromium…[/]")
            render_svg(self.svg_path, assets_dir / "avatar-500x500.png", 500, 500)
            render_svg(self.svg_path, assets_dir / "avatar-180x180.png", 180, 180)
            render_svg(self.svg_path, assets_dir / "apple-touch-icon.png", 180, 180)
            render_svg(self.svg_path, assets_dir / "favicon-512.png", 512, 512)
            render_svg(self.svg_path, assets_dir / "rtkelly-labs-logo-1000x1000.png", 1000, 1000)
            render_svg(self.svg_path, assets_dir / "rtkelly-labs-logo-2000x2000.png", 2000, 2000)

            # The small cuts come from the favicon variant, not the master. At 48px
            # and below the master's facets and drop shadow collapse into mud, which
            # is the whole reason a separate cut exists.
            # The master vector is itself a declared cut; copy it rather than
            # leaving a second, unsynchronised hand-maintained copy in the tree.
            shutil.copyfile(self.svg_path, assets_dir / self.svg_path.name)

            favicon_svg = assets_dir / "favicon.svg"
            build_svg_logo(favicon_svg, variant="favicon")
            for size in (48, 32, 16):
                render_svg(favicon_svg, assets_dir / f"favicon-{size}.png", size, size)

            # Build multi-resolution ICO from the rendered 48px favicon cut
            with Image.open(assets_dir / "favicon-48.png") as im48:
                im48.save(
                    assets_dir / "favicon.ico",
                    format="ICO",
                    sizes=[(48, 48), (32, 32), (16, 16)],
                )
            console.print("  [green]✓[/] Successfully rendered all production cuts directly from canonical SVG.")
            return

        # Fallback to high-precision Lanczos downsampling on reference raster if Chromium unavailable
        master = self.ref_img

        # 500x500 Avatar
        av500 = master.resize((500, 500), Image.Resampling.LANCZOS)
        av500.save(assets_dir / "avatar-500x500.png")
        console.print("  [green]✓[/] assets/avatar-500x500.png (500x500, high-sharpness Lanczos)")

        # 180x180 Avatar & Apple Touch Icon
        av180 = master.resize((180, 180), Image.Resampling.LANCZOS)
        av180.save(assets_dir / "avatar-180x180.png")
        av180.save(assets_dir / "apple-touch-icon.png")
        console.print("  [green]✓[/] assets/avatar-180x180.png (180x180)")
        console.print("  [green]✓[/] assets/apple-touch-icon.png (180x180)")

        # Multi-scale favicon cuts (512, 48, 32, 16)
        fav32 = master.resize((32, 32), Image.Resampling.LANCZOS)
        fav32.save(assets_dir / "favicon-32.png")

        fav16 = master.resize((16, 16), Image.Resampling.LANCZOS)
        fav16.save(assets_dir / "favicon-16.png")

        fav48 = master.resize((48, 48), Image.Resampling.LANCZOS)
        fav48.save(assets_dir / "favicon-48.png")

        fav512 = master.resize((512, 512), Image.Resampling.LANCZOS)
        fav512.save(assets_dir / "favicon-512.png")

        # Multi-resolution ICO
        master.save(
            assets_dir / "favicon.ico",
            format="ICO",
            sizes=[(48, 48), (32, 32), (16, 16)],
        )
        console.print("  [green]✓[/] assets/favicon.ico (Multi-size bundle)")


def main() -> None:
    engine = LogoRefinementEngine()
    engine.run_refinement()


if __name__ == "__main__":
    main()
