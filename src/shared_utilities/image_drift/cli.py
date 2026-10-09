"""SVG Image Drift Reconciler & Visual Feature Isolation Engine.

Generic pipeline engine — decoupled from any specific SVG builder.
Any Python module that exports:

    FEATURE_REGIONS: list[FeatureRegion]
    build_svg_logo(output_path: Path, variant: str = ...) -> None
    VARIANTS: dict[str, dict] (optional candidate variants for wave generation)
    DEFAULT_VARIANT: str (optional tie-break variant)

can be passed via ``--builder-module`` and this engine will drive
rendering, feature-crop extraction, drift analysis, multi-candidate wave generation,
and preview generation without any code changes here.
"""

from __future__ import annotations

import contextlib
import hashlib
import importlib.util
import inspect
import json
import shutil
import sys
from collections.abc import Callable
from dataclasses import dataclass, field, replace
from datetime import UTC, datetime
from pathlib import Path
from typing import TYPE_CHECKING, Annotated, Protocol, runtime_checkable

import typer
from jinja2 import Environment, FileSystemLoader, select_autoescape
from PIL.Image import Image as ImageType
from pydantic import ValidationError
from rich.console import Console
from rich.panel import Panel
from rich.table import Table

from shared_utilities.image_drift.geometry import CropBox
from shared_utilities.image_drift.imaging import (
    Panel as SheetPanel,
)
from shared_utilities.image_drift.imaging import (
    chromium_available,
    comparison_sheet,
    contact_sheet,
    crop,
    data_uri,
    image_data_uri,
    load_normalised,
    mime_for,
    render_svg,
    screenshot_page,
    thumbnail,
)
from shared_utilities.image_drift.labs_builder import (
    DEFAULT_VARIANT as _DEFAULT_VARIANT_KEY,
)
from shared_utilities.image_drift.labs_builder import (
    FEATURE_REGIONS as _DEFAULT_FEATURE_REGIONS,
)
from shared_utilities.image_drift.labs_builder import (
    VARIANTS as _DEFAULT_VARIANTS,
)
from shared_utilities.image_drift.labs_builder import (
    build_svg_logo as _default_build_svg_logo,
)
from shared_utilities.image_drift.metrics import (
    FRAME_WEIGHT,
    TIE_THRESHOLD_PCT,
    CandidateScore,
    DriftResult,
    compute_drift,
    score_candidate,
)

# FeatureRegion is the shared contract type — always imported from svg_builder.
from shared_utilities.image_drift.svg_builder import (
    FeatureRegion,
    variant_style,
)
from shared_utilities.typed_json import decode

if TYPE_CHECKING:
    from shared_utilities.image_drift.diagnostics import DecomposedDriftReport

app = typer.Typer(help="Deterministic SVG Image Drift Reconciler & Visual Feature Extraction Engine")
console = Console()

_THIS_MODULE = Path(__file__).resolve()


def _repo_root() -> Path:
    for candidate in _THIS_MODULE.parents:
        if (candidate / "pyproject.toml").exists():
            return candidate
    return Path.cwd()


REPO_ROOT = _repo_root()
ASSETS_DIR = REPO_ROOT / "assets"


@dataclass(frozen=True)
class ProjectConfig:
    """Configuration mapping for a managed brand asset project."""

    name: str
    asset_dir: Path
    reference_path: Path
    svg_path: Path
    builder_module: Path
    default_variant: str = "master"


def _resolve_canonical_reference(asset_dir: Path, candidates: list[str]) -> Path:
    ref_dir = asset_dir / "reference"
    manifest_file = ref_dir / "manifest.json"
    if manifest_file.exists():
        try:
            with manifest_file.open("r", encoding="utf-8") as f:
                data = json.load(f)
            prim = data.get("primary", "").strip()
            if prim:
                if (ref_dir / prim).exists():
                    return ref_dir / prim
                if (asset_dir / prim).exists():
                    return asset_dir / prim
        except (OSError, ValueError) as exc:
            console.print(f"[yellow]Warning:[/] Ignoring unreadable reference manifest {manifest_file}: {exc}")

    for cand_name in candidates:
        if (ref_dir / cand_name).exists():
            return ref_dir / cand_name
        if (asset_dir / cand_name).exists():
            return asset_dir / cand_name
    return ref_dir / candidates[0]


PROJECTS: dict[str, ProjectConfig] = {
    "rtkelly-labs": ProjectConfig(
        name="rtkelly-labs",
        asset_dir=ASSETS_DIR / "rtkelly-labs",
        reference_path=_resolve_canonical_reference(
            ASSETS_DIR / "rtkelly-labs",
            ["02-smooth-crossover-baseline.jpg", "rtkelly-labs.png"],
        ),
        svg_path=ASSETS_DIR / "rtkelly-labs" / "rtkelly-labs.svg",
        builder_module=_THIS_MODULE.parent / "labs_builder.py",
    ),
    "parquet-source-generator": ProjectConfig(
        name="parquet-source-generator",
        asset_dir=ASSETS_DIR / "parquet-source-generator",
        reference_path=_resolve_canonical_reference(
            ASSETS_DIR / "parquet-source-generator",
            ["02-simplified-cad-baseline.jpg", "parquet-diamond.png"],
        ),
        svg_path=ASSETS_DIR / "parquet-source-generator" / "parquet-diamond.svg",
        builder_module=_THIS_MODULE.parent / "diamond_parquet_builder.py",
    ),
}

DEFAULT_PROJECT = "rtkelly-labs"

PROJECT_ALIASES: dict[str, str] = {
    "rtkelly-labs": "rtkelly-labs",
    "labs": "rtkelly-labs",
    "parquet-source-generator": "parquet-source-generator",
    "parquet": "parquet-source-generator",
    "diamond": "parquet-source-generator",
}


def resolve_project(name: str | None = None) -> ProjectConfig:
    """Resolve a project key or alias to its canonical ProjectConfig."""
    raw = (name or DEFAULT_PROJECT).strip().lower()
    canonical = PROJECT_ALIASES.get(raw, raw)
    if canonical not in PROJECTS:
        known = ", ".join(sorted(PROJECTS.keys()))
        console.print(f"[bold red]Error:[/] Unknown project '{name}'. Available projects: {known}")
        raise typer.Exit(code=1)
    return PROJECTS[canonical]


DEFAULT_BUILDER_MODULE = PROJECTS["rtkelly-labs"].builder_module
DEFAULT_REFERENCE = PROJECTS["rtkelly-labs"].reference_path
DEFAULT_LOGO = PROJECTS["rtkelly-labs"].svg_path


def _scratch_root() -> Path:
    """This repo's gitignored `temp/` directory, for regenerable output.

    Preview output must not land in the target project: `preview.html` inlines
    every image as a data URI and runs to megabytes, so it would be re-committed
    on every run. Falls back to the working directory when the package is
    installed rather than run from a checkout.
    """
    for candidate in _THIS_MODULE.parents:
        if (candidate / "pyproject.toml").exists():
            return candidate / "temp"
    return Path.cwd() / "temp"


SCRATCH_DIR = _scratch_root()
DEFAULT_OUTPUT_DIR = SCRATCH_DIR / "logo-preview"
TEMPLATE_DIR = _THIS_MODULE.parent / "templates"

PROJECT_NAME = "rtkelly-labs"

# Sizes shown in choose mode. A logo's small-size legibility is the decisive
# question and cannot be judged from one large render.
CHOICE_SIZES = (128, 64, 32)

# Committed page assets live under assets/rtkelly-labs/
DEFAULT_FAVICON_DIR = ASSETS_DIR / "rtkelly-labs"
FAVICON_MASTER_SIZE = 512
FAVICON_PNG_SIZES = (512, 180, 48, 32, 16)
FAVICON_ICO_SIZES = (48, 32, 16)
APPLE_TOUCH_SIZE = 180


@runtime_checkable
class BuilderModule(Protocol):
    """Protocol that any SVG builder module must satisfy to be usable with this engine."""

    FEATURE_REGIONS: list[FeatureRegion]

    def build_svg_logo(self, output_path: Path, variant: str = ...) -> None: ...


def _accepts_variant(build: Callable[..., object]) -> bool:
    """Whether a builder's `build_svg_logo` takes a `variant` keyword."""
    try:
        return "variant" in inspect.signature(build).parameters
    except (TypeError, ValueError):
        return False


@dataclass(frozen=True)
class Builder:
    """A loaded builder module's public surface."""

    feature_regions: list[FeatureRegion]
    build: Callable[..., object]
    variants: dict[str, dict[str, object]]
    default_variant: str | None
    accepts_variant: bool = True

    def render(self, output_path: Path, variant: str | None) -> None:
        """Build an SVG, tolerating builders that take no `variant` argument.

        Support is decided by inspecting the signature rather than by catching
        TypeError, so a TypeError raised *inside* a builder propagates instead
        of being retried as a default-variant render.
        """
        if variant is None or not self.accepts_variant:
            self.build(output_path)
            return
        self.build(output_path, variant=variant)


@dataclass(frozen=True, slots=True)
class _BuilderExports:
    """The names a builder module exports, validated as they are read off the module."""

    FEATURE_REGIONS: list[FeatureRegion] | None = None
    build_svg_logo: Callable[..., object] | None = None
    VARIANTS: dict[str, dict[str, object]] = field(default_factory=dict[str, dict[str, object]])
    DEFAULT_VARIANT: str | None = None


def _default_builder() -> Builder:
    return Builder(
        feature_regions=_DEFAULT_FEATURE_REGIONS,
        build=_default_build_svg_logo,
        variants=_DEFAULT_VARIANTS,
        default_variant=_DEFAULT_VARIANT_KEY,
        accepts_variant=_accepts_variant(_default_build_svg_logo),
    )


def _load_builder_module(module_path: Path) -> Builder:
    """Dynamically import a builder module from a filesystem path."""
    if module_path.resolve() == DEFAULT_BUILDER_MODULE.resolve():
        builder = _default_builder()
        console.print(
            f"[green]✓ Loaded builder module:[/] [bold]{module_path.name}[/] "
            f"({len(builder.feature_regions)} feature regions, {len(builder.variants)} wave variants)"
        )
        return builder

    if not module_path.exists():
        console.print(f"[bold red]Error:[/] Builder module '{module_path}' does not exist.")
        raise typer.Exit(code=1)

    spec = importlib.util.spec_from_file_location(module_path.stem, module_path)
    if spec is None or spec.loader is None:
        console.print(f"[bold red]Error:[/] Cannot load module spec from '{module_path}'.")
        raise typer.Exit(code=1)

    mod = importlib.util.module_from_spec(spec)
    sys.modules[module_path.stem] = mod
    spec.loader.exec_module(mod)

    try:
        exports = decode(_BuilderExports, vars(mod))
    except ValidationError as exc:
        console.print(f"[bold red]Error:[/] Builder module '{module_path.name}' has a mistyped export: {exc}")
        raise typer.Exit(code=1) from exc
    feature_regions, build_fn = exports.FEATURE_REGIONS, exports.build_svg_logo

    if feature_regions is None:
        console.print(
            f"[bold red]Error:[/] Builder module '{module_path.name}' must export FEATURE_REGIONS: list[FeatureRegion]."
        )
        raise typer.Exit(code=1)
    if build_fn is None:
        console.print(
            f"[bold red]Error:[/] Builder module '{module_path.name}' must export build_svg_logo(output_path: Path)."
        )
        raise typer.Exit(code=1)

    builder = Builder(
        feature_regions=feature_regions,
        build=build_fn,
        variants=exports.VARIANTS,
        default_variant=exports.DEFAULT_VARIANT,
        accepts_variant=_accepts_variant(build_fn),
    )
    console.print(
        f"[green]✓ Loaded builder module:[/] [bold]{module_path.name}[/] "
        f"({len(builder.feature_regions)} feature regions, {len(builder.variants)} wave variants)"
    )
    return builder


def _feature_map(regions: list[FeatureRegion]) -> dict[str, FeatureRegion]:
    return {fr.key: fr for fr in regions}


def _feature_boxes(regions: list[FeatureRegion]) -> dict[str, CropBox]:
    return {region.key: region.bbox for region in regions}


@app.command()
def build(
    project: Annotated[
        str,
        typer.Option(
            "--project",
            "-p",
            help="Target project brand ('rtkelly-labs' or 'parquet-source-generator').",
        ),
    ] = DEFAULT_PROJECT,
    variant: Annotated[
        str | None,
        typer.Option("--variant", "-v", help="Builder variant key. Defaults to the builder's own default."),
    ] = None,
    svg: Annotated[Path | None, typer.Option("--svg", "-s", help="Path where the SVG will be written.")] = None,
    builder_module: Annotated[
        Path | None, typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module.")
    ] = None,
    list_variants: Annotated[
        bool, typer.Option("--list-variants", help="List the builder's variants and exit.")
    ] = False,
) -> None:
    """Generate the SVG deterministically — no rendering, diffing, or preview.

    Running this twice with the same arguments produces byte-identical output.
    """
    cfg = resolve_project(project)
    target_svg = svg or cfg.svg_path
    b_mod = builder_module or cfg.builder_module
    builder = _load_builder_module(b_mod)

    if list_variants:
        table = Table(title="Builder Variants")
        table.add_column("Key", style="bold cyan")
        table.add_column("Name")
        table.add_column("Description")
        for key, info in builder.variants.items():
            marker = " [green](default)[/]" if key == builder.default_variant else ""
            table.add_row(key + marker, str(info.get("name", "")), str(info.get("description", "")))
        console.print(table)
        return

    if variant is not None and builder.variants and variant not in builder.variants:
        console.print(f"[bold red]Error:[/] Unknown variant '{variant}'. Available: {list(builder.variants.keys())}")
        raise typer.Exit(code=1)

    chosen = variant or builder.default_variant
    builder.render(target_svg, chosen)
    label = chosen or "builder default"
    console.print(f"[green]✓ Built[/] [bold cyan]{label}[/] [green]→[/] {target_svg.resolve()}")


@app.command(name="extract-feature")
def extract_feature(
    image: Annotated[Path, typer.Option("--image", "-i", help="Path to reference or rendered image")],
    feature: Annotated[str, typer.Option("--feature", "-f", help="Pre-defined feature region")],
    output: Annotated[Path, typer.Option("--output", "-o", help="Output PNG path for extracted feature crop")],
    project: Annotated[
        str,
        typer.Option(
            "--project",
            "-p",
            help="Target project brand ('rtkelly-labs' or 'parquet-source-generator').",
        ),
    ] = DEFAULT_PROJECT,
    reference_box: Annotated[
        bool,
        typer.Option(
            "--reference-box/--target-box",
            help="Crop using the region's reference box rather than its target box.",
        ),
    ] = False,
    builder_module: Annotated[
        Path | None, typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module.")
    ] = None,
) -> None:
    """Extract an isolated sub-region element crop from an image for fast independent analysis."""
    if not image.exists():
        console.print(f"[bold red]Error:[/] Image file '{image}' does not exist.")
        raise typer.Exit(code=1)

    cfg = resolve_project(project)
    b_mod = builder_module or cfg.builder_module
    regions = _feature_map(_load_builder_module(b_mod).feature_regions)
    if feature not in regions:
        console.print(f"[bold red]Error:[/] Unknown feature region '{feature}'. Available: {list(regions)}")
        raise typer.Exit(code=1)

    region = regions[feature]
    bbox = region.ref_bbox if reference_box else region.bbox

    if image.suffix.lower() == ".svg":
        temp_png = image.parent / f"_temp_extract_{image.stem}.png"
        render_svg(image, temp_png)
        try:
            crop(load_normalised(temp_png), bbox).save(output)
        finally:
            if temp_png.exists():
                temp_png.unlink()
    else:
        crop(load_normalised(image), bbox).save(output)

    console.print(f"[green]✨ Extracted feature region '[bold cyan]{feature}[/]' to:[/] {output.resolve()}")


def _render_diagnostics_report(report: DecomposedDriftReport) -> None:
    """Render a Rich formatted report for decomposed drift diagnostics."""
    diag_table = Table(title="[ DECOMPOSED_DRIFT_DIAGNOSTICS ]", border_style="cyan")
    diag_table.add_column("Channel / Axis", style="bold cyan")
    diag_table.add_column("Measurement", justify="right")
    diag_table.add_column("Interpretation & Architectural Guidance", style="dim")

    diag_table.add_row(
        "Total Pixel Drift",
        f"{report.total_rmse_pct:.2f}% RMSE",
        f"PSNR: {report.psnr_db:.1f} dB, SSIM: {report.ssim * 100.0:.2f}%",
    )
    diag_table.add_row(
        "Luminance / Geometry Error (Y)",
        f"{report.luminance_rmse_pct:.2f}%",
        "Measures edge contour and vertex shape displacement",
    )
    diag_table.add_row(
        "Chrominance / Color Error (CbCr)",
        f"{report.chrominance_rmse_pct:.2f}%",
        f"Color/Geometry ratio: {report.color_to_geometry_ratio:.2f}x",
    )
    diag_table.add_row(
        "Edge Field Correlation",
        f"{report.edge_correlation:.1f}%",
        "Sobel gradient tangent alignment along contours",
    )
    bias_label = "DILATION (+)" if report.boundary_dilation_bias > 0 else "EROSION (-)"
    diag_table.add_row(
        "Boundary Contour Bias",
        f"{report.boundary_dilation_bias:+.2f} ({bias_label})",
        "Feature thickness relative to raster ground-truth",
    )
    console.print(diag_table)

    if report.hotspots:
        hot_table = Table(title="[ LOCALIZED_ERROR_HOTSPOTS ]", border_style="yellow")
        hot_table.add_column("Rank", justify="center")
        hot_table.add_column("Coordinate Box (X, Y)", justify="left")
        hot_table.add_column("Error", justify="right")
        hot_table.add_column("Dominant Cause", style="bold")
        hot_table.add_column("Localized Guidance", style="dim")
        for h in report.hotspots:
            hot_table.add_row(
                f"#{h.rank}",
                f"X:[{h.x0}..{h.x1}], Y:[{h.y0}..{h.y1}]",
                f"{h.error_pct:.2f}%",
                h.dominant_mode,
                h.summary,
            )
        console.print(hot_table)

    rec_lines = "\n".join(f"• {rec}" for rec in report.recommendations)
    console.print(Panel(rec_lines, title="[ ACTIONABLE_BUILDER_REFINEMENTS ]", border_style="green"))


@app.command()
def compare(
    project: Annotated[
        str,
        typer.Option(
            "--project",
            "-p",
            help="Target project brand ('rtkelly-labs' or 'parquet-source-generator').",
        ),
    ] = DEFAULT_PROJECT,
    reference: Annotated[
        Path | None,
        typer.Option("--reference", "-r", help="Path to reference image (JPG/PNG). Defaults to project reference."),
    ] = None,
    svg: Annotated[
        Path | None,
        typer.Option("--svg", "-s", help="Path to target SVG file. Defaults to project SVG."),
    ] = None,
    render: Annotated[
        Path | None,
        typer.Option("--render", help="Path to pre-rendered image (alternative to --svg)"),
    ] = None,
    feature: Annotated[str | None, typer.Option("--feature", "-f", help="Optional feature region name")] = None,
    output_diff: Annotated[
        Path | None,
        typer.Option("--output-diff", "-d", help="Write a diff heatmap PNG here (off by default)."),
    ] = None,
    output_sheet: Annotated[
        Path | None,
        typer.Option(
            "--output-sheet",
            help="Write a 3-panel comparative diagnostic sheet [Reference | Render | Diff].",
        ),
    ] = None,
    builder_module: Annotated[
        Path | None, typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module.")
    ] = None,
    decompose: Annotated[
        bool,
        typer.Option(
            "--decompose",
            "-D",
            help="Decompose drift into structural/geometric vs chromatic/color channels with reasoning guidance.",
        ),
    ] = False,
) -> None:
    """Run pixel-by-pixel drift, SSIM, and PSNR comparison."""
    cfg = resolve_project(project)
    ref_path = reference or cfg.reference_path
    target_svg = svg or (cfg.svg_path if render is None else None)
    b_mod = builder_module or cfg.builder_module

    if not ref_path.exists():
        console.print(f"[bold red]Error:[/] Reference image '{ref_path}' does not exist.")
        raise typer.Exit(code=1)

    if render is None and target_svg is not None and not target_svg.exists():
        console.print(f"[bold red]Error:[/] SVG file '{target_svg}' does not exist.")
        raise typer.Exit(code=1)
    if render is not None and not render.exists():
        console.print(f"[bold red]Error:[/] Render image '{render}' does not exist.")
        raise typer.Exit(code=1)

    builder = _load_builder_module(b_mod)
    regions = _feature_map(builder.feature_regions)

    crop_bbox = None
    if feature:
        if feature not in regions:
            console.print(f"[bold red]Error:[/] Unknown feature region '{feature}'. Available: {list(regions)}")
            raise typer.Exit(code=1)
        crop_bbox = regions[feature].bbox

    temp_rendered_png: Path | None = None
    if render is not None:
        rendered_png = render
    elif target_svg is not None:
        rendered_png = target_svg.parent / f"_rendered_{target_svg.stem}.png"
        temp_rendered_png = rendered_png
        render_svg(target_svg, rendered_png)
    else:
        console.print("[bold red]Error:[/] Either --svg or --render must be specified.")
        raise typer.Exit(code=1)

    temp_diff_png: Path | None = None
    diff_path = output_diff
    if diff_path is None and output_sheet is not None:
        diff_path = rendered_png.parent / f"_diff_{rendered_png.stem}.png"
        temp_diff_png = diff_path

    try:
        result = compute_drift(ref_path, rendered_png, diff_path, crop_bbox)

        title_suffix = f" (Isolated Feature: {feature})" if feature else ""
        table = Table(title=f"Top Spatial Drift Regions{title_suffix}")
        table.add_column("Rank", justify="center")
        table.add_column("Grid Bounds (Y, X)", justify="left")
        table.add_column("Region Mean Error", justify="right")

        for rank, cell in enumerate(result.worst_cells[:5], start=1):
            bounds = cell.bounds
            table.add_row(
                f"#{rank}",
                f"Row {cell.row + 1}, Col {cell.column + 1} "
                f"(Y:[{bounds.row_start}:{bounds.row_end}], X:[{bounds.col_start}:{bounds.col_end}])",
                f"{cell.error:.2f}",
            )

        psnr_str = f"{result.psnr_db:.1f} dB" if result.psnr_db != float("inf") else "∞"
        console.print(
            Panel(
                f"[bold cyan]Pixel Drift Result:[/] [yellow]{result.rmse_pct:.2f}%[/] RMSE | "
                f"[green]{result.ssim * 100.0:.2f}%[/] SSIM ({result.ssim:.3f}) | "
                f"[magenta]{psnr_str}[/] PSNR{title_suffix}",
                title=f"Drift Summary — {cfg.name}",
            )
        )
        console.print(table)

        if not feature:
            feature_table = Table(title="Per-Feature Drift")
            feature_table.add_column("Feature", style="bold cyan")
            feature_table.add_column("RMSE", justify="right")
            for fr in builder.feature_regions:
                pct = compute_drift(ref_path, rendered_png, crop_bbox=fr.bbox).rmse_pct
                feature_table.add_row(fr.key, f"{pct:.2f}%")
            console.print(feature_table)

        if decompose:
            from shared_utilities.image_drift.diagnostics import analyze_decomposed_drift

            diag_report = analyze_decomposed_drift(ref_path, rendered_png)
            _render_diagnostics_report(diag_report)

        if output_diff and diff_path:
            console.print(f"\n[green]✓ Diff heatmap saved to:[/] {diff_path.resolve()}")

        if output_sheet and diff_path and diff_path.exists():
            ref_img = load_normalised(ref_path)
            rnd_img = load_normalised(rendered_png)
            d_img = load_normalised(diff_path)
            sheet = comparison_sheet(ref_img, rnd_img, d_img, rmse_pct=result.rmse_pct, ssim=result.ssim)
            output_sheet.parent.mkdir(parents=True, exist_ok=True)
            sheet.save(output_sheet)
            console.print(f"[green]✓ Comparison sheet saved to:[/] {output_sheet.resolve()}")

    finally:
        if temp_rendered_png and temp_rendered_png.exists():
            temp_rendered_png.unlink()
        if temp_diff_png and temp_diff_png.exists():
            temp_diff_png.unlink()


@app.command(name="diagnose")
def diagnose(
    project: Annotated[
        str,
        typer.Option(
            "--project",
            "-p",
            help="Target project brand ('rtkelly-labs' or 'parquet-source-generator').",
        ),
    ] = DEFAULT_PROJECT,
    reference: Annotated[
        Path | None,
        typer.Option("--reference", "-r", help="Path to reference image (JPG/PNG). Defaults to project reference."),
    ] = None,
    svg: Annotated[
        Path | None,
        typer.Option("--svg", "-s", help="Path to target SVG file. Defaults to project SVG."),
    ] = None,
    render: Annotated[
        Path | None,
        typer.Option("--render", help="Path to pre-rendered image (alternative to --svg)"),
    ] = None,
    size: Annotated[
        int,
        typer.Option("--size", help="Canvas size for rendering and evaluation (default 1000)."),
    ] = 1000,
) -> None:
    """Decompose visual drift into structural/geometric vs chromatic/color channels with actionable guidance."""
    from shared_utilities.image_drift.diagnostics import analyze_decomposed_drift

    cfg = resolve_project(project)
    ref_path = reference or cfg.reference_path
    target_svg = svg or (cfg.svg_path if render is None else None)

    if not ref_path.exists():
        console.print(f"[bold red]Error:[/] Reference image '{ref_path}' does not exist.")
        raise typer.Exit(code=1)

    if render is None and target_svg is not None and not target_svg.exists():
        console.print(f"[bold red]Error:[/] SVG file '{target_svg}' does not exist.")
        raise typer.Exit(code=1)
    if render is not None and not render.exists():
        console.print(f"[bold red]Error:[/] Render image '{render}' does not exist.")
        raise typer.Exit(code=1)

    temp_rendered_png: Path | None = None
    if render is not None:
        rendered_png = render
    elif target_svg is not None:
        rendered_png = target_svg.parent / f"_rendered_{target_svg.stem}_{size}px.png"
        temp_rendered_png = rendered_png
        render_svg(target_svg, rendered_png, width=size, height=size)
    else:
        console.print("[bold red]Error:[/] Either --svg or --render must be specified.")
        raise typer.Exit(code=1)

    try:
        report = analyze_decomposed_drift(ref_path, rendered_png, canvas_size=size)
        _render_diagnostics_report(report)
    finally:
        if temp_rendered_png and temp_rendered_png.exists():
            temp_rendered_png.unlink()


@app.command()
def refine(
    iterations: Annotated[
        int, typer.Option("--iterations", "-i", help="Number of refinement optimization passes.")
    ] = 3,
) -> None:
    """Run the deterministic refinement engine to iteratively optimize vector geometry and gradients."""
    from shared_utilities.image_drift.refine_engine import LogoRefinementEngine

    engine = LogoRefinementEngine(repo_root=REPO_ROOT)
    engine.run_refinement(iterations=iterations)


@app.command(name="export-avatar")
def export_avatar(
    project: Annotated[
        str,
        typer.Option(
            "--project",
            "-p",
            help="Target project brand ('rtkelly-labs' or 'parquet-source-generator').",
        ),
    ] = DEFAULT_PROJECT,
    output_dir: Annotated[
        Path | None,
        typer.Option(
            "--output-dir",
            "-o",
            help="Directory where avatar and icon cuts are saved (defaults to assets/<project>/production-cuts/).",
        ),
    ] = None,
) -> None:
    """Export production avatar cuts (500x500, 180x180, favicons) for a project identity.

    Routes cuts to assets/<project>/production-cuts/ (or --output-dir if specified).
    """
    cfg = resolve_project(project)
    target_dir = output_dir or (cfg.asset_dir / "production-cuts")
    target_dir.mkdir(parents=True, exist_ok=True)

    if cfg.name == "parquet-source-generator":
        from shared_utilities.image_drift.diamond_parquet_builder import export_diamond_cuts

        export_diamond_cuts(output_dir=target_dir)
        console.print(f"[bold green]✓ Exported Parquet.SourceGenerator cuts to:[/] {target_dir.resolve()}")
    else:
        from shared_utilities.image_drift.refine_engine import LogoRefinementEngine

        engine = LogoRefinementEngine(repo_root=REPO_ROOT)
        engine.export_production_avatar_cuts(output_dir=target_dir)
        console.print(f"[bold green]✓ Exported rtkelly-labs cuts to:[/] {target_dir.resolve()}")


@app.command(name="verify-bidirectional")
def verify_bidirectional_cmd(
    project: Annotated[
        str,
        typer.Option(
            "--project",
            "-p",
            help="Target project brand ('rtkelly-labs' or 'parquet-source-generator').",
        ),
    ] = DEFAULT_PROJECT,
    reference: Annotated[
        Path | None,
        typer.Option("--reference", "-r", help="Path to ground-truth reference raster PNG."),
    ] = None,
    svg: Annotated[
        Path | None,
        typer.Option("--svg", "-s", help="Path to candidate vector SVG file."),
    ] = None,
    output_sheet: Annotated[
        Path | None,
        typer.Option(
            "--output-sheet",
            help="Optional path to write a 5-panel comparative bidirectional contact sheet.",
        ),
    ] = None,
    scales: Annotated[
        str,
        typer.Option(
            "--scales",
            help="Comma-separated pixel dimensions for multi-resolution scale invariance checks (e.g. 1000,500,180).",
        ),
    ] = "1000,500,180",
) -> None:
    """Run bidirectional verification quantifying forward extraction fidelity and reverse cycle consistency."""
    from shared_utilities.image_drift.bidirectional import run_bidirectional_verification

    cfg = resolve_project(project)
    ref_path = reference or cfg.reference_path
    svg_path = svg or cfg.svg_path
    sheet_path = output_sheet or (SCRATCH_DIR / f"{cfg.name}_bidirectional_sheet.png")

    parsed_scales = tuple(int(s.strip()) for s in scales.split(",") if s.strip())
    report = run_bidirectional_verification(
        reference_path=ref_path,
        svg_path=svg_path,
        output_sheet_path=sheet_path,
        scales=parsed_scales,
    )
    console.print(report.build_summary_table())
    if sheet_path and sheet_path.exists():
        console.print(f"[bold green]✓ Bidirectional contact sheet saved to:[/] {sheet_path.resolve()}")

    if not report.passed:
        console.print("[bold red]❌ Bidirectional verification failed quality gates.[/]")
        raise typer.Exit(code=1)
    console.print("[bold green]✓ Bidirectional verification passed all quality gates.[/]")


@app.command()
def vectorize(
    image: Annotated[Path, typer.Option("--image", "-i", help="Path to input raster image (PNG/JPG)")],
    output: Annotated[Path, typer.Option("--output", "-o", help="Path to output SVG file")] = Path("vectorized.svg"),
    mode: Annotated[
        str,
        typer.Option(
            "--mode",
            "-m",
            help="Vectorization geometry mode: 'polygon' (isometric/sharp edges) or 'spline' (curves)",
        ),
    ] = "polygon",
    color_precision: Annotated[
        int,
        typer.Option(
            "--color-precision",
            "-c",
            help="Color precision bits (1-8). Default 5 for clean, low-drift SVGs.",
        ),
    ] = 5,
    layer_difference: Annotated[
        int,
        typer.Option("--layer-difference", "-l", help="Color difference threshold between layers. Default 20."),
    ] = 20,
    filter_speckle: Annotated[
        int,
        typer.Option("--filter-speckle", help="Discard noise speckles below this pixel area"),
    ] = 4,
    corner_threshold: Annotated[
        int,
        typer.Option("--corner-threshold", help="Corner smoothness threshold in degrees"),
    ] = 60,
    length_threshold: Annotated[
        float,
        typer.Option("--length-threshold", help="Minimum segment length threshold"),
    ] = 4.0,
    max_iterations: Annotated[
        int,
        typer.Option("--max-iterations", help="Curve fitting iteration limit"),
    ] = 10,
    path_precision: Annotated[
        int,
        typer.Option("--path-precision", help="Coordinate decimal precision (1-3)"),
    ] = 2,
    hierarchical: Annotated[
        str,
        typer.Option("--hierarchical", help="'stacked' (layered) or 'cutout' (non-overlapping)"),
    ] = "stacked",
    compare_result: Annotated[
        bool,
        typer.Option("--compare/--no-compare", help="Immediately render and score output SVG against input image"),
    ] = True,
    output_sheet: Annotated[
        Path | None,
        typer.Option("--output-sheet", help="Optional path to write a 3-panel comparative diagnostic sheet"),
    ] = None,
) -> None:
    """Deterministically vectorize a raster PNG/JPG to SVG using the VisionCortex VTracer engine."""
    if not image.exists():
        console.print(f"[bold red]Error:[/] Image file '{image}' does not exist.")
        raise typer.Exit(code=1)

    import vtracer

    output.parent.mkdir(parents=True, exist_ok=True)
    msg = (
        f"[cyan]⚡ Vectorizing[/] [bold]{image.name}[/] "
        f"[cyan]in mode='{mode}', CP={color_precision}, LD={layer_difference}...[/]"
    )
    console.print(msg)

    vtracer.convert_image_to_svg_py(
        str(image.resolve()),
        str(output.resolve()),
        colormode="color",
        hierarchical=hierarchical,
        mode=mode,
        filter_speckle=filter_speckle,
        color_precision=color_precision,
        layer_difference=layer_difference,
        corner_threshold=corner_threshold,
        length_threshold=length_threshold,
        max_iterations=max_iterations,
        path_precision=path_precision,
    )
    svg_size_kb = output.stat().st_size / 1024.0
    console.print(f"[bold green]✓ Vectorized SVG written to:[/] {output.resolve()} ({svg_size_kb:.1f} KB)")

    if compare_result:
        temp_png = output.parent / f"_temp_rendered_{output.stem}.png"
        render_svg(output, temp_png)
        temp_diff: Path | None = None
        diff_path = None
        if output_sheet:
            temp_diff = output.parent / f"_temp_diff_{output.stem}.png"
            diff_path = temp_diff

        try:
            res = compute_drift(image, temp_png, diff_output_path=diff_path)
            psnr_str = f"{res.psnr_db:.1f} dB" if res.psnr_db != float("inf") else "∞"
            console.print(
                Panel(
                    f"[bold cyan]Extraction Quality:[/] [yellow]{res.rmse_pct:.2f}%[/] RMSE | "
                    f"[green]{res.ssim * 100.0:.2f}%[/] SSIM ({res.ssim:.3f}) | "
                    f"[magenta]{psnr_str}[/] PSNR\n"
                    f"[bold cyan]Deterministic SVG Size:[/] [green]{svg_size_kb:.1f} KB[/]",
                    title="Vectorization Scoring",
                )
            )
            if output_sheet and diff_path and diff_path.exists():
                ref_img = load_normalised(image)
                rnd_img = load_normalised(temp_png)
                d_img = load_normalised(diff_path)
                sheet = comparison_sheet(ref_img, rnd_img, d_img, rmse_pct=res.rmse_pct, ssim=res.ssim)
                output_sheet.parent.mkdir(parents=True, exist_ok=True)
                sheet.save(output_sheet)
                console.print(f"[green]✓ Comparison sheet saved to:[/] {output_sheet.resolve()}")
        finally:
            if temp_png.exists():
                temp_png.unlink()
            if temp_diff and temp_diff.exists():
                temp_diff.unlink()


@dataclass
class _Candidate:
    key: str
    name: str
    description: str
    composite_pct: float
    full_pct: float
    per_feature: dict[str, float]
    hero_b64: str
    feature_crops: dict[str, str]
    svg_path: Path


@app.command()
def favicon(
    project: Annotated[
        str,
        typer.Option(
            "--project",
            "-p",
            help="Target project brand ('rtkelly-labs' or 'parquet-source-generator').",
        ),
    ] = DEFAULT_PROJECT,
    output_dir: Annotated[
        Path | None,
        typer.Option(
            "--output-dir",
            "-o",
            help="Directory for the favicon SVG and raster set (defaults to assets/<project>/production-cuts/).",
        ),
    ] = None,
    variant: Annotated[str, typer.Option("--variant", "-v", help="Builder variant to rasterise.")] = "favicon",
    builder_module: Annotated[
        Path | None, typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module.")
    ] = None,
) -> None:
    """Emit the small-size logo cut plus the raster set a docs site needs.

    Below roughly 48px the full logo's emblems become smudges and its circuit
    turns to mud, so the favicon is a distinct variant -- fewer, heavier marks --
    rather than the same drawing scaled down.

    Routes cuts to assets/<project>/production-cuts/ (or --output-dir if given),
    so exported cuts never pollute the project root.
    """
    cfg = resolve_project(project)
    target_dir = output_dir or (cfg.asset_dir / "production-cuts")
    b_mod = builder_module or cfg.builder_module
    builder = _load_builder_module(b_mod)
    if builder.variants and variant not in builder.variants:
        console.print(f"[bold red]Error:[/] Unknown variant '{variant}'. Available: {list(builder.variants)}")
        raise typer.Exit(code=1)

    target_dir.mkdir(parents=True, exist_ok=True)
    svg_path = target_dir / "favicon.svg"
    builder.render(svg_path, variant)
    console.print(f"[green]✓ SVG[/] {svg_path.name}")

    # Rasterise once at high resolution, then downsample with a good filter.
    # Rendering tiny sizes directly makes the browser scale the glow badly.
    master = target_dir / "_favicon_master.png"
    render_svg(svg_path, master, FAVICON_MASTER_SIZE, FAVICON_MASTER_SIZE)
    try:
        source = load_normalised(master, FAVICON_MASTER_SIZE)
        for size in FAVICON_PNG_SIZES:
            name = "apple-touch-icon.png" if size == APPLE_TOUCH_SIZE else f"favicon-{size}.png"
            thumbnail(source, size).save(target_dir / name)
            console.print(f"[green]✓ PNG[/] {name}")
        ico_path = target_dir / "favicon.ico"
        thumbnail(source, max(FAVICON_ICO_SIZES)).save(ico_path, sizes=[(size, size) for size in FAVICON_ICO_SIZES])
        console.print(f"[green]✓ ICO[/] {ico_path.name} ({', '.join(str(s) for s in FAVICON_ICO_SIZES)})")
    finally:
        if master.exists():
            master.unlink()

    console.print(f"\n[bold green]✅ Favicon set written to:[/] {target_dir.resolve()}")


@app.command(name="contact-sheet")
def contact_sheet_command(
    project: Annotated[
        str,
        typer.Option(
            "--project",
            "-p",
            help="Target project brand ('rtkelly-labs' or 'parquet-source-generator').",
        ),
    ] = DEFAULT_PROJECT,
    feature: Annotated[
        str | None,
        typer.Option("--feature", "-f", help="Feature region to crop. Omitted, uses the whole logo."),
    ] = None,
    output: Annotated[Path, typer.Option("--output", "-o", help="Where to write the sheet PNG.")] = Path(
        "contact_sheet.png"
    ),
    reference: Annotated[Path | None, typer.Option("--reference", "-r", help="Canonical reference image.")] = None,
    variants: Annotated[
        str | None,
        typer.Option("--variants", help="Comma-separated variant keys. Omitted, uses all of them."),
    ] = None,
    cell: Annotated[int, typer.Option("--cell", help="Pixel size of each panel.")] = 200,
    builder_module: Annotated[
        Path | None, typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module.")
    ] = None,
) -> None:
    """Compose a reference-vs-candidates comparison sheet as a single PNG.

    The same composition the preview gallery uses, available standalone so
    inspecting a detail does not mean writing another throwaway script.
    """
    cfg = resolve_project(project)
    ref_path = reference or cfg.reference_path
    b_mod = builder_module or cfg.builder_module
    builder = _load_builder_module(b_mod)

    if not ref_path.exists():
        console.print(f"[bold red]Error:[/] Reference image '{ref_path}' does not exist.")
        raise typer.Exit(code=1)

    regions = _feature_map(builder.feature_regions)
    if feature is not None and feature not in regions:
        console.print(f"[bold red]Error:[/] Unknown feature '{feature}'. Available: {list(regions)}")
        raise typer.Exit(code=1)

    keys = [key.strip() for key in variants.split(",")] if variants else list(builder.variants)
    unknown = [key for key in keys if key not in builder.variants]
    if unknown:
        console.print(f"[bold red]Error:[/] Unknown variant(s): {unknown}")
        raise typer.Exit(code=1)

    region = regions.get(feature) if feature else None
    scratch = output.parent / "_sheet_tmp"
    scratch.mkdir(parents=True, exist_ok=True)
    try:
        ref_img = load_normalised(ref_path)
        panels = [
            SheetPanel(
                crop(ref_img, region.ref_bbox) if region else ref_img,
                "reference",
                highlight=True,
            )
        ]
        for key in keys:
            cand_svg = scratch / f"sheet_{key}.svg"
            cand_png = scratch / f"sheet_{key}.png"

            builder.render(cand_svg, key)
            render_svg(cand_svg, cand_png)
            image = load_normalised(cand_png)
            panels.append(SheetPanel(crop(image, region.bbox) if region else image, key))
            console.print(f"  [cyan]▸ {key}[/]")

        sheet = contact_sheet(panels, cell=cell, columns=len(panels))
        output.parent.mkdir(parents=True, exist_ok=True)
        sheet.save(output)
    finally:
        shutil.rmtree(scratch, ignore_errors=True)

    label = feature or "full logo"
    console.print(f"\n[green]✨ Contact sheet ({label}, {len(panels)} panels) written to:[/] {output.resolve()}")


@app.command(name="build-preview")
def build_preview(
    project: Annotated[
        str,
        typer.Option(
            "--project",
            "-p",
            help="Target project brand ('rtkelly-labs' or 'parquet-source-generator').",
        ),
    ] = DEFAULT_PROJECT,
    builder_module: Annotated[
        Path | None,
        typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module."),
    ] = None,
    svg: Annotated[
        Path | None,
        typer.Option("--svg", "-s", help="Path where the target SVG file will be written."),
    ] = None,
    reference: Annotated[
        Path | None,
        typer.Option("--reference", "-r", help="Path to the canonical reference image to diff against."),
    ] = None,
    output_dir: Annotated[
        Path,
        typer.Option("--output-dir", "-o", help="Directory where preview.html and screenshot.png are written."),
    ] = DEFAULT_OUTPUT_DIR,
    waves: Annotated[
        bool,
        typer.Option("--waves/--single", help="Generate the multi-candidate Wave Preview Gallery."),
    ] = True,
    take_screenshot: Annotated[
        bool,
        typer.Option("--screenshot/--no-screenshot", help="Capture screenshot.png of the rendered preview page."),
    ] = True,
    variants: Annotated[
        str | None,
        typer.Option(
            "--variants",
            help="Comma-separated variant keys to include. Omitted, uses all of them.",
        ),
    ] = None,
    mode: Annotated[
        str,
        typer.Option(
            "--mode",
            "-m",
            help="'choose' for a selection gallery (no scores), 'drift' for the scored wave gallery.",
        ),
    ] = "drift",
    lock_winner: Annotated[
        bool,
        typer.Option(
            "--lock-winner/--no-lock-winner",
            help="Overwrite the target SVG with the lowest-drift candidate. Off by "
            "default: drift is a diagnostic, not the design target.",
        ),
    ] = False,
) -> None:
    """Render every candidate, score it against the reference, and build the gallery."""
    cfg = resolve_project(project)
    b_mod = builder_module or cfg.builder_module
    target_svg = svg or cfg.svg_path
    ref_path = reference or cfg.reference_path

    if not ref_path.exists():
        console.print(f"[bold red]Error:[/] Reference image '{ref_path}' does not exist.")
        raise typer.Exit(code=1)

    builder = _load_builder_module(b_mod)
    output_dir.mkdir(parents=True, exist_ok=True)
    tmp = output_dir / "_preview_tmp"
    tmp.mkdir(exist_ok=True)

    ref_img = load_normalised(ref_path)
    ref_hero_b64 = data_uri(ref_path, mime_for(ref_path))

    if variants:
        keys = [key.strip() for key in variants.split(",")]
        unknown = [key for key in keys if key not in builder.variants]
        if unknown:
            console.print(f"[bold red]Error:[/] Unknown variant(s): {unknown}")
            raise typer.Exit(code=1)
        builder = replace(builder, variants={key: builder.variants[key] for key in keys})

    if mode not in ("choose", "drift"):
        console.print(f"[bold red]Error:[/] Unknown mode '{mode}'. Use 'choose' or 'drift'.")
        raise typer.Exit(code=1)

    try:
        if mode == "choose":
            html = _build_choose_gallery(builder, ref_path, ref_img, ref_hero_b64, builder.default_variant, tmp)
        elif waves and builder.variants:
            html = _build_wave_gallery(
                builder, ref_path, ref_img, ref_hero_b64, target_svg, tmp, lock_winner=lock_winner
            )
        else:
            html = _build_single_gallery(builder, ref_path, ref_hero_b64, target_svg, tmp)

        preview_html = output_dir / "preview.html"
        preview_html.write_text(html, encoding="utf-8")
        console.print(f"[green]✨ preview.html written to:[/] {preview_html.resolve()}")

        if take_screenshot:
            console.print("[bold blue]📸 Capturing screenshot.png …[/]")
            screenshot_path = output_dir / "screenshot.png"

            screenshot_page(preview_html, screenshot_path)
            console.print(f"[green]✨ screenshot.png written to:[/] {screenshot_path.resolve()}")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    console.print("\n[bold green]✅ Preview complete — all outputs are deterministic.[/]")


def _template_env() -> Environment:
    """Jinja environment over the packaged template directory.

    Autoescaping is on: candidate names, descriptions and region labels are
    plain text, so escaping is the template's job rather than the data's.
    """
    return Environment(
        loader=FileSystemLoader(TEMPLATE_DIR),
        autoescape=select_autoescape(default_for_string=True, default=True),
        trim_blocks=True,
        lstrip_blocks=True,
        keep_trailing_newline=True,
    )


def _badge_class(composite_pct: float) -> str:
    """Tailwind component class for a score badge (see styles/gallery.src.css)."""
    if composite_pct < 20.0:
        return "badge-good"
    return "badge-warn" if composite_pct < 28.0 else "badge-bad"


def _render_gallery(template_name: str, context: dict[str, object]) -> str:
    """Render a preview page to a self-contained HTML string."""
    return _template_env().get_template(template_name).render(**context)


def _size_chips(image: ImageType, tmp: Path, prefix: str) -> list[dict[str, object]]:
    """Small-size renders, the decisive test for a logo."""
    return [
        {
            "size": size,
            "uri": image_data_uri(thumbnail(image, size), tmp, f"{prefix}_{size}"),
        }
        for size in CHOICE_SIZES
    ]


@dataclass(frozen=True, slots=True)
class _SpecRow:
    """One labelled setting in a variant's summary."""

    label: str
    value: str


def _variant_spec(builder: Builder, key: str) -> list[_SpecRow]:
    """Human-readable summary of what makes this variant different."""
    info = builder.variants.get(key, {})
    style = variant_style(info)
    spec: list[_SpecRow] = []
    for label, setting in (("tiling", "tiling"), ("cell", "cell"), ("tone", "tone")):
        if setting in info:
            value = info[setting]
            spec.append(_SpecRow(label, f"{value:g}" if isinstance(value, (int, float)) else str(value)))
    for label, setting in (
        ("frame", "frame_width"),
        ("trace", "trace_width"),
        ("ring", "ring_ratio"),
        ("dots", "node_scale"),
        ("bloom", "glow_wide"),
    ):
        if setting in style:
            spec.append(_SpecRow(label, f"{style[setting]:g}"))
    return spec


def _build_choose_gallery(
    builder: Builder,
    reference: Path,
    ref_img: ImageType,
    ref_hero_b64: str,
    current_variant: str | None,
    tmp: Path,
) -> str:
    """Selection-focused gallery: no scores, no ranking, one adopt command each.

    Deliberately omits drift. Drift measures similarity to a raster the tiling
    departs from by design, so surfacing it here would rank the options by the
    one thing that must not decide them.
    """
    console.print(f"\n[bold magenta]🎨 Building choice gallery ({len(builder.variants)} candidates)…[/]")

    socket_region = next(
        (fr for fr in builder.feature_regions if fr.key == "top_right_socket"),
        builder.feature_regions[0] if builder.feature_regions else None,
    )
    candidates: list[dict[str, object]] = []
    detail_panels: list[SheetPanel] = []
    if socket_region is not None:
        detail_panels.append(SheetPanel(crop(ref_img, socket_region.ref_bbox), "reference", highlight=True))

    for key, info in builder.variants.items():
        cand_svg = tmp / f"choice_{key}.svg"
        cand_png = tmp / f"choice_{key}.png"
        builder.render(cand_svg, key)
        render_svg(cand_svg, cand_png)
        image = load_normalised(cand_png)

        candidates.append(
            {
                "key": key,
                "name": str(info.get("name", key)),
                "description": str(info.get("description", "")),
                "hero": data_uri(cand_png),
                "sizes": _size_chips(image, tmp, f"chip_{key}"),
                "spec": _variant_spec(builder, key),
                "is_current": key == current_variant,
            }
        )
        if socket_region is not None:
            label = str(info.get("name", key)).split(":", maxsplit=1)[0]
            detail_panels.append(SheetPanel(crop(image, socket_region.bbox), label))
        console.print(f"  [cyan]▸ {info.get('name', key)}[/]")

    socket_sheet = ""
    if detail_panels:
        sheet = contact_sheet(detail_panels, cell=170, columns=len(detail_panels))
        socket_sheet = image_data_uri(sheet, tmp, "socket_sheet")

    return _render_gallery(
        "choose_gallery.html.jinja",
        {
            "project_name": PROJECT_NAME,
            "reference_name": reference.name,
            "reference_hero": ref_hero_b64,
            "reference_sizes": _size_chips(ref_img, tmp, "chip_reference"),
            "candidates": candidates,
            "socket_sheet": socket_sheet,
        },
    )


def _build_wave_gallery(
    builder: Builder,
    reference: Path,
    ref_img: ImageType,
    ref_hero_b64: str,
    svg: Path,
    tmp: Path,
    *,
    lock_winner: bool = False,
) -> str:
    """Render all candidates, score them honestly, and return gallery HTML."""
    console.print(f"\n[bold magenta]🌊 Candidate Wave Generation ({len(builder.variants)} candidates)…[/]")

    candidates: list[_Candidate] = []
    for idx, (v_key, v_info) in enumerate(builder.variants.items(), start=1):
        cand_svg = tmp / f"candidate_{v_key}.svg"
        cand_png = tmp / f"candidate_{v_key}.png"

        builder.render(cand_svg, v_key)
        render_svg(cand_svg, cand_png)
        score = score_candidate(reference, cand_png, _feature_boxes(builder.feature_regions))
        composite, full_pct, per_feature = score.composite_pct, score.full_frame_pct, score.per_feature_pct

        cand_img = load_normalised(cand_png)
        feature_crops: dict[str, str] = {}
        for fr in builder.feature_regions:
            crop_p = tmp / f"crop_{v_key}_{fr.key}.png"
            fr.bbox.crop(cand_img).save(crop_p)
            feature_crops[fr.key] = data_uri(crop_p)

        candidates.append(
            _Candidate(
                key=v_key,
                name=str(v_info.get("name", f"Candidate {idx}")),
                description=str(v_info.get("description", "")),
                composite_pct=composite,
                full_pct=full_pct,
                per_feature=per_feature,
                hero_b64=data_uri(cand_png),
                feature_crops=feature_crops,
                svg_path=cand_svg,
            )
        )
        console.print(
            f"  [cyan]▸ {v_info.get('name')}:[/] composite [yellow]{composite:.2f}%[/] (frame {full_pct:.2f}%)"
        )

    candidates.sort(key=lambda c: (c.composite_pct, c.key))
    spread = candidates[-1].composite_pct - candidates[0].composite_pct
    tied = spread < TIE_THRESHOLD_PCT

    if tied:
        # Do not present noise as a ranking. Fall back to the builder's own
        # default so the choice is deterministic and explicit.
        chosen = next((c for c in candidates if c.key == builder.default_variant), candidates[0])
        console.print(
            f"\n[bold yellow]⚖️  Candidates are statistically indistinguishable[/] "
            f"(composite spread {spread:.2f}pp < {TIE_THRESHOLD_PCT}pp threshold)."
        )
        console.print(
            f"[bold green]→ Using builder default:[/] [bold cyan]{chosen.name}[/] "
            f"([yellow]{chosen.composite_pct:.2f}%[/] composite)"
        )
    else:
        chosen = candidates[0]
        console.print(
            f"\n[bold green]🏆 Lowest drift:[/] [bold cyan]{chosen.name}[/] "
            f"([yellow]{chosen.composite_pct:.2f}%[/] composite, {spread:.2f}pp ahead of last)"
        )

    if lock_winner:
        svg.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy(chosen.svg_path, svg)
        console.print(f"[green]→ Copied into[/] {svg.name}")
    else:
        # Drift is a diagnostic, not the design target: the lowest-RMSE
        # candidate is not necessarily the best-looking one. Use
        # `build --variant <key>` to choose deliberately, or pass --lock-winner.
        console.print(
            f"[dim]{svg.name} left untouched. Use[/] [cyan]build --variant {chosen.key}[/] [dim]to adopt this one.[/]"
        )

    ref_crops: dict[str, str] = {}
    for fr in builder.feature_regions:
        ref_crop_p = tmp / f"ref_crop_{fr.key}.png"
        fr.ref_bbox.crop(ref_img).save(ref_crop_p)
        ref_crops[fr.key] = data_uri(ref_crop_p)

    return _render_gallery(
        "wave_gallery.html.jinja",
        {
            "project_name": PROJECT_NAME,
            "reference_name": reference.name,
            "reference_hero": ref_hero_b64,
            "reference_crops": ref_crops,
            "regions": builder.feature_regions,
            "candidates": [_candidate_context(c, is_chosen=c.key == chosen.key) for c in candidates],
            "tied": tied,
            "spread": spread,
            "tie_threshold": TIE_THRESHOLD_PCT,
            "frame_weight": int(FRAME_WEIGHT * 100),
            "feature_weight": int((1.0 - FRAME_WEIGHT) * 100),
        },
    )


def _candidate_context(candidate: _Candidate, *, is_chosen: bool) -> dict[str, object]:
    """Flatten a candidate into the plain values the template consumes."""
    return {
        "key": candidate.key,
        "name": candidate.name,
        "short_name": candidate.name.split(":")[0],
        "description": candidate.description,
        "composite_pct": candidate.composite_pct,
        "full_pct": candidate.full_pct,
        "per_feature": candidate.per_feature,
        "hero": candidate.hero_b64,
        "feature_crops": candidate.feature_crops,
        "badge_class": _badge_class(candidate.composite_pct),
        "is_chosen": is_chosen,
    }


def _build_single_gallery(builder: Builder, reference: Path, ref_hero_b64: str, svg: Path, tmp: Path) -> str:
    """Single-candidate reference-vs-target comparison page."""
    console.print("[bold blue]Building single target SVG …[/]")
    variant = builder.default_variant
    builder.render(svg, variant)
    rendered_png = tmp / "rendered_svg.png"
    render_svg(svg, rendered_png)

    score = score_candidate(reference, rendered_png, _feature_boxes(builder.feature_regions))
    composite, full_pct, per_feature = score.composite_pct, score.full_frame_pct, score.per_feature_pct
    console.print(f"  [cyan]▸ composite[/] [yellow]{composite:.2f}%[/] (frame {full_pct:.2f}%)")

    ref_img = load_normalised(reference)
    svg_img = load_normalised(rendered_png)

    ref_crops: dict[str, str] = {}
    feature_crops: dict[str, str] = {}
    for fr in builder.feature_regions:
        ref_crop_path = tmp / f"ref_{fr.key}.png"
        svg_crop_path = tmp / f"svg_{fr.key}.png"
        fr.ref_bbox.crop(ref_img).save(ref_crop_path)
        fr.bbox.crop(svg_img).save(svg_crop_path)
        ref_crops[fr.key] = data_uri(ref_crop_path)
        feature_crops[fr.key] = data_uri(svg_crop_path)

    info = builder.variants.get(variant or "", {})
    candidate = _Candidate(
        key=variant or "target",
        name=str(info.get("name", svg.name)),
        description=str(info.get("description", "")),
        composite_pct=composite,
        full_pct=full_pct,
        per_feature=per_feature,
        hero_b64=data_uri(rendered_png),
        feature_crops=feature_crops,
        svg_path=svg,
    )

    return _render_gallery(
        "single_gallery.html.jinja",
        {
            "project_name": PROJECT_NAME,
            "reference_name": reference.name,
            "reference_hero": ref_hero_b64,
            "reference_crops": ref_crops,
            "regions": builder.feature_regions,
            "candidates": [_candidate_context(candidate, is_chosen=True)],
        },
    )


@app.command(name="build-benchmarks")
def build_benchmarks_cmd(
    output_dir: Annotated[
        Path,
        typer.Option(
            "--output-dir",
            "-o",
            help="Directory where benchmark archetype SVGs and reference PNGs are written.",
        ),
    ] = Path("assets/testing"),
    render: Annotated[
        bool,
        typer.Option(
            "--render/--no-render",
            help="Whether to render 1000x1000 reference PNGs via Chromium.",
        ),
    ] = True,
) -> None:
    """Build standardized geometric benchmark archetypes inside assets/testing/."""
    from shared_utilities.image_drift.benchmarks import generate_benchmark_assets

    archetypes = generate_benchmark_assets(output_dir=output_dir, render=render)
    console.print(
        f"[bold green]✓ Successfully generated {len(archetypes)} benchmark archetypes in:[/] {output_dir.resolve()}"
    )


@app.command(name="verify-benchmarks")
def verify_benchmarks_cmd(
    directory: Annotated[
        Path,
        typer.Option(
            "--dir",
            "-d",
            help="Directory containing benchmark archetype files.",
        ),
    ] = Path("assets/testing"),
) -> None:
    """Run bidirectional verification across all benchmark archetypes and print scorecard."""
    from shared_utilities.image_drift.benchmarks import ARCHETYPES
    from shared_utilities.image_drift.bidirectional import run_bidirectional_verification

    table = Table(
        title="Vectorization Benchmark Archetype Scorecard",
        title_style="bold magenta",
        header_style="bold cyan",
    )
    table.add_column("Archetype", style="bold")
    table.add_column("Category")
    table.add_column("SSIM", justify="right")
    table.add_column("RMSE", justify="right")
    table.add_column("PSNR", justify="right")
    table.add_column("Status", justify="center")

    all_passed = True
    for arch in ARCHETYPES:
        svg_path = directory / arch.svg_filename
        png_path = directory / arch.png_filename
        if not svg_path.exists() or not png_path.exists():
            table.add_row(arch.id, arch.name, "-", "-", "-", "[yellow]MISSING[/]")
            all_passed = False
            continue

        report = run_bidirectional_verification(
            reference_path=png_path,
            svg_path=svg_path,
            scales=(500,),
        )
        passed = (
            report.forward.ssim >= (arch.target_ssim / 100.0) - 0.02
            and report.forward.rmse_pct <= arch.target_rmse_pct + 1.0
        )
        status_str = "[bold green]PASS[/]" if passed else "[bold red]FAIL[/]"
        if not passed:
            all_passed = False

        table.add_row(
            arch.id,
            arch.name,
            f"{report.forward.ssim * 100:.2f}% (tgt {arch.target_ssim:.1f}%)",
            f"{report.forward.rmse_pct:.2f}% (tgt {arch.target_rmse_pct:.1f}%)",
            f"{report.forward.psnr_db:.1f} dB",
            status_str,
        )

    console.print(table)
    if not all_passed:
        raise typer.Exit(code=1)


@app.command(name="serve")
def serve_command(
    port: Annotated[
        int,
        typer.Option(
            "--port",
            "-p",
            help="Port to bind the Asset Studio HTTP server to.",
        ),
    ] = 8080,
    host: Annotated[
        str,
        typer.Option(
            "--host",
            "-h",
            help="Host address to bind the Asset Studio HTTP server to.",
        ),
    ] = "127.0.0.1",
    open_browser: Annotated[
        bool,
        typer.Option(
            "--open/--no-open",
            help="Automatically open Asset Studio in the default web browser.",
        ),
    ] = True,
    assets_dir: Annotated[
        Path,
        typer.Option(
            "--assets-dir",
            help="Directory containing project assets.",
        ),
    ] = Path("assets"),
    variations_dir: Annotated[
        Path,
        typer.Option(
            "--variations-dir",
            help="Directory for ephemeral snapshots and variations (git-ignored).",
        ),
    ] = Path("temp/variations"),
) -> None:
    """Launch the local Asset Studio interactive web workbench and agent feedback dashboard."""
    import webbrowser

    from shared_utilities.image_drift.server import StudioServer

    server_url = f"http://{host}:{port}"
    console.print(
        Panel(
            f"[bold cyan]Asset Studio // Estate Visual Workbench[/]\n\n"
            f"Server running at: [bold green]{server_url}[/]\n"
            f"Assets Root: [dim]{assets_dir.resolve()}[/]\n"
            f"Variations Root (Git-Ignored): [dim]{variations_dir.resolve()}[/]\n\n"
            f"[dim]Press Ctrl+C to terminate the server.[/]",
            border_style="cyan",
            title="[ ASSET_STUDIO.exe ]",
        )
    )

    server = StudioServer(
        host=host,
        port=port,
        assets_root=assets_dir.resolve(),
        variations_root=variations_dir.resolve(),
    )

    if open_browser:
        with contextlib.suppress(Exception):
            webbrowser.open(server_url)

    try:
        server.serve_forever()
    except KeyboardInterrupt:
        console.print("\n[yellow]Shutting down Asset Studio server...[/]")
        server.shutdown()
        server.server_close()


@app.command(name="snapshot")
def snapshot_command(
    project: Annotated[
        str,
        typer.Option(
            "--project",
            "-p",
            help="Project brand name to snapshot (e.g. rtkelly-labs, parquet-source-generator).",
        ),
    ],
    name: Annotated[
        str,
        typer.Option(
            "--name",
            "-n",
            help="Name of the snapshot step (e.g. initial-geometry, shadow-refinement).",
        ),
    ],
    run_id: Annotated[
        str,
        typer.Option(
            "--run-id",
            "-r",
            help="Variation run identifier grouping this sequence.",
        ),
    ] = "run-1",
    step_idx: Annotated[
        int,
        typer.Option(
            "--step-idx",
            "-s",
            help="Integer index of the step within the variation run.",
        ),
    ] = 1,
    svg_path: Annotated[
        Path | None,
        typer.Option(
            "--svg",
            help="Path to an SVG file to snapshot. Defaults to project master SVG.",
        ),
    ] = None,
    notes: Annotated[
        str,
        typer.Option(
            "--notes",
            help="Descriptive notes or design rationale for this step.",
        ),
    ] = "",
    variations_dir: Annotated[
        Path,
        typer.Option(
            "--variations-dir",
            help="Directory for ephemeral snapshots and variations (git-ignored).",
        ),
    ] = Path("temp/variations"),
) -> None:
    """Capture an ephemeral vector pipeline snapshot into git-ignored temp/variations/."""
    from shared_utilities.image_drift.snapshots import SnapshotManager

    # Resolve svg source
    svg_content: str | None = None
    if svg_path and svg_path.exists():
        svg_content = svg_path.read_text(encoding="utf-8")
    else:
        # Check assets/<project>/<project>.svg
        default_svg = Path("assets") / project / f"{project}.svg"
        if default_svg.exists():
            svg_content = default_svg.read_text(encoding="utf-8")
        else:
            # Check diamond / other names
            candidates = list((Path("assets") / project).glob("*.svg"))
            if candidates:
                svg_content = candidates[0].read_text(encoding="utf-8")

    if svg_content is None:
        console.print(f"[bold red]Error:[/] Could not find an SVG to snapshot for project '{project}'.")
        raise typer.Exit(code=1)

    manager = SnapshotManager(variations_root=variations_dir.resolve())
    step = manager.capture_step(
        project=project,
        run_id=run_id,
        step_idx=step_idx,
        step_name=name,
        svg_content=svg_content,
        notes=notes,
    )

    console.print(
        Panel(
            f"[bold green]Snapshot Captured Successfully![/]\n\n"
            f"Project: [cyan]{step.project}[/]\n"
            f"Run ID: [cyan]{step.run_id}[/]\n"
            f"Step {step.step_idx}: [cyan]{step.step_name}[/]\n"
            f"Timestamp: [dim]{step.timestamp}[/]\n"
            f"SVG File: [dim]{step.svg_path}[/]\n"
            f"Metadata: [dim]{step.metadata_path}[/]",
            title="[ SNAPSHOT_MANAGER ]",
            border_style="green",
        )
    )


@app.command(name="simplify")
def simplify_command(
    svg_path: Annotated[
        Path,
        typer.Argument(
            help="Path to canonical SVG file to simplify and optimize.",
            exists=True,
            file_okay=True,
            dir_okay=False,
            readable=True,
        ),
    ],
    output: Annotated[
        Path | None,
        typer.Option(
            "--output",
            "-o",
            help="Destination output path for simplified SVG (defaults to sidecar or in-place).",
        ),
    ] = None,
    tolerance: Annotated[
        float,
        typer.Option(
            "--tolerance",
            "-t",
            help="Geometric error tolerance in pixels for RDP and Bézier knot decimation.",
        ),
    ] = 0.5,
    min_ssim: Annotated[
        float,
        typer.Option(
            "--min-ssim",
            help="Minimum allowed visual SSIM threshold against unsimplified render.",
        ),
    ] = 0.995,
    max_rmse: Annotated[
        float,
        typer.Option(
            "--max-rmse",
            help="Maximum allowed visual RMSE % drift against unsimplified render.",
        ),
    ] = 1.0,
    in_place: Annotated[
        bool,
        typer.Option(
            "--in-place",
            "-i",
            help="Overwrite input SVG directly with optimized output.",
        ),
    ] = False,
    snapshot: Annotated[
        bool,
        typer.Option(
            "--snapshot",
            "-s",
            help="Publish optimization candidate into Asset Studio variations tree.",
        ),
    ] = False,
    project: Annotated[
        str | None,
        typer.Option(
            "--project",
            "-p",
            help="Project name for Asset Studio snapshot (defaults to parent dir name).",
        ),
    ] = None,
    variations_dir: Annotated[
        Path,
        typer.Option(
            "--variations-dir",
            help="Directory for ephemeral snapshots and variations (git-ignored).",
        ),
    ] = Path("temp/variations"),
) -> None:
    """Multi-pass SVG simplification: geometric decimation, Scour scrubbing,
    SVGO minification, and visual drift gating.
    """
    from shared_utilities.image_drift.simplifier.pipeline import (
        DriftGateNotMetError,
        optimize_svg_with_drift_gate,
    )
    from shared_utilities.image_drift.snapshots import SnapshotManager

    if in_place:
        target_output = svg_path
    elif output:
        target_output = output
    else:
        target_output = svg_path.with_name(f"{svg_path.stem}.optimized.svg")

    console.print(f"[cyan]⚡ Running multi-pass SVG simplification on:[/] [bold]{svg_path}[/]")
    console.print(f"  Tolerance Budget: [yellow]±{tolerance}px[/] | Target SSIM: [green]≥{min_ssim}[/]")

    try:
        out_file, report = optimize_svg_with_drift_gate(
            svg_path=svg_path,
            output_path=target_output,
            tolerance=tolerance,
            min_ssim=min_ssim,
            max_rmse=max_rmse,
        )
    except DriftGateNotMetError as exc:
        console.print(f"[bold red]✗ Drift gate not met:[/] {exc}")
        raise typer.Exit(code=1) from exc

    table = Table(title="[ SVG_SIMPLIFICATION_REPORT ]", border_style="cyan")
    table.add_column("Metric", style="dim")
    table.add_column("Original", justify="right")
    table.add_column("Optimized", justify="right")
    table.add_column("Change", justify="right", style="bold green")

    table.add_row(
        "File Size",
        f"{report.original_size_bytes:,} B",
        f"{report.final_size_bytes:,} B",
        f"-{report.size_reduction_pct:.1f}%",
    )
    table.add_row(
        "Path Node Count",
        f"{report.original_node_count:,}",
        f"{report.final_node_count:,}",
        f"-{report.node_reduction_pct:.1f}%",
    )
    ssim_val = f"{report.ssim:.4f}" if report.ssim is not None else "N/A"
    psnr_val = f"{report.psnr_db:.2f} dB" if report.psnr_db is not None else "N/A"
    rmse_val = f"{report.rmse_pct:.3f}%" if report.rmse_pct is not None else "N/A"
    table.add_row("Visual SSIM", "-", ssim_val, "PASS" if (report.ssim or 0) >= min_ssim else "WARN")
    table.add_row("Visual PSNR", "-", psnr_val, "-")
    table.add_row("Visual RMSE", "-", rmse_val, "PASS" if (report.rmse_pct or 0) <= max_rmse else "WARN")
    table.add_row("Active Tolerance", f"±{tolerance}px", f"±{report.tolerance:.4f}px", "-")

    console.print(table)

    if not report.gate_passed:
        # Previously this printed a WARN row and exited 0, so a caller could not
        # tell a met budget from a missed one.
        console.print(
            f"[bold red]✗ Drift gate not met[/] after backoff: "
            f"SSIM {report.ssim} (need ≥{min_ssim}), RMSE {report.rmse_pct}% (need ≤{max_rmse}%). "
            f"Candidate written to [bold]{out_file}[/] for inspection, but it is not fit to promote."
        )
        raise typer.Exit(code=1)

    console.print(f"[bold green]✓[/] Wrote optimized SVG to: [bold]{out_file}[/]")

    if snapshot:
        proj_name = project or svg_path.parent.name
        manager = SnapshotManager(variations_root=variations_dir.resolve())
        step = manager.capture_step(
            project=proj_name,
            run_id="simplification-run",
            step_idx=1,
            step_name="svg-optimized",
            svg_content=report.output_svg,
            notes=(
                f"Automated multi-pass simplification (tolerance={report.tolerance:.2f}px, "
                f"SSIM={ssim_val}, -{report.size_reduction_pct}% bytes)"
            ),
            metrics={
                "ssim": report.ssim,
                "psnr": report.psnr_db,
                "rmse": report.rmse_pct,
                "cand_size": report.final_size_bytes,
            },
        )
        svg_filename: str = step.svg_path.name if step.svg_path is not None else step.step_name
        msg = f"[cyan]✓ Snapshot published to Asset Studio for project [[bold]{proj_name}[/]]:[/] {svg_filename}"
        console.print(msg)


def main() -> None:
    app()


if __name__ == "__main__":
    main()


@dataclass(frozen=True, slots=True)
class SvgScore:
    """A rendered SVG's composite score and its full-frame drift."""

    score: CandidateScore
    drift: DriftResult


def _score_svg(
    svg_text: str,
    reference: Path,
    regions: list[FeatureRegion],
    scratch: Path,
    label: str,
) -> SvgScore:
    """Render `svg_text` and score it against `reference` in one pass.

    Every candidate and the incumbent go through this same function so their
    figures are comparable: `score_candidate` normalises onto a fixed canvas, so
    scores from different passes or sizes are not.
    """
    scratch.mkdir(parents=True, exist_ok=True)
    svg_path = scratch / f"{label}.svg"
    png_path = scratch / f"{label}.png"
    svg_path.write_text(svg_text, encoding="utf-8")
    render_svg(svg_path, png_path)
    score = score_candidate(reference, png_path, _feature_boxes(regions))
    drift = compute_drift(reference, png_path)
    return SvgScore(score=score, drift=drift)


@app.command()
def explore(
    project: Annotated[str, typer.Option("--project", "-p", help="Target project brand.")] = DEFAULT_PROJECT,
    preset: Annotated[str, typer.Option("--preset", help="Explorer preset to start from.")] = "baseline",
    param: Annotated[
        list[str] | None,
        typer.Option("--param", help="Override one parameter as KEY=VALUE. Repeatable."),
    ] = None,
    sweep: Annotated[
        list[str] | None,
        typer.Option("--sweep", help="Sweep a parameter as KEY=A,B,C. Repeatable; combinations are crossed."),
    ] = None,
    max_candidates: Annotated[int, typer.Option("--max-candidates", help="Cap on the sweep product.")] = 24,
    run_id: Annotated[str | None, typer.Option("--run-id", help="Snapshot run id. Defaults to a timestamp.")] = None,
    variations_dir: Annotated[Path, typer.Option("--variations-dir", help="Git-ignored snapshot root.")] = Path(
        "temp/variations"
    ),
) -> None:
    """Propose parametric candidates and score them against the incumbent master.

    Read-only with respect to `assets/` and the packaged builder assets: every
    candidate lands in the git-ignored variations tree. Promotion is a separate,
    explicit step.

    Exit codes: 0 a candidate beat the incumbent, 2 none did, 1 an error.
    """
    from itertools import product

    from shared_utilities.image_drift import labs_parametric
    from shared_utilities.image_drift.promotion import evaluate_promotion
    from shared_utilities.image_drift.snapshots import SnapshotManager

    cfg = resolve_project(project)
    if not chromium_available():
        console.print("[bold red]Error:[/] Chromium is required to score candidates. Install it, then re-run.")
        raise typer.Exit(code=1)
    if preset not in labs_parametric.PRESETS:
        known = ", ".join(sorted(labs_parametric.PRESETS))
        console.print(f"[bold red]Error:[/] Unknown preset '{preset}'. Available: {known}")
        raise typer.Exit(code=1)

    base = labs_parametric.PRESETS[preset]
    try:
        if param:
            base = base.with_overrides(dict(item.split("=", 1) for item in param))
        axes: dict[str, list[str]] = {}
        for item in sweep or []:
            key, values = item.split("=", 1)
            axes[key] = [v.strip() for v in values.split(",") if v.strip()]
    except (KeyError, ValueError) as exc:
        console.print(f"[bold red]Error:[/] Bad parameter: {exc}")
        raise typer.Exit(code=1) from exc

    combos: list[dict[str, str]] = [{}]
    if axes:
        keys = list(axes)
        combos = [dict(zip(keys, values, strict=True)) for values in product(*(axes[k] for k in keys))]
    if len(combos) > max_candidates:
        console.print(f"[bold red]Error:[/] Sweep yields {len(combos)} candidates, over --max-candidates.")
        raise typer.Exit(code=1)

    rid = run_id or f"explore-{datetime.now(UTC).strftime('%Y%m%d-%H%M%S')}"
    manager = SnapshotManager(variations_root=variations_dir.resolve())
    scratch = SCRATCH_DIR / "explore" / rid
    regions = labs_parametric.FEATURE_REGIONS

    incumbent_svg = cfg.svg_path.read_text(encoding="utf-8")
    inc_scored = _score_svg(incumbent_svg, cfg.reference_path, regions, scratch, "incumbent")
    inc_score, inc_drift = inc_scored.score, inc_scored.drift
    manager.capture_step(
        project=cfg.name,
        run_id=rid,
        step_idx=0,
        step_name="incumbent",
        svg_content=incumbent_svg,
        metrics={"composite_pct": inc_score.composite_pct, "ssim": inc_drift.ssim},
        notes="current governed master",
    )
    console.print(
        f"[cyan]Incumbent:[/] composite [bold]{inc_score.composite_pct:.3f}%[/] · SSIM [bold]{inc_drift.ssim:.4f}[/]"
    )

    table = Table(title=f"[ PARAMETRIC_EXPLORATION — {rid} ]", border_style="cyan")
    table.add_column("#", justify="right")
    table.add_column("Overrides")
    table.add_column("Composite", justify="right")
    table.add_column("SSIM", justify="right")
    table.add_column("Verdict", justify="center")

    winners: list[int] = []
    for idx, overrides in enumerate(combos, start=1):
        try:
            params = base.with_overrides(overrides) if overrides else base
        except (KeyError, ValueError) as exc:
            console.print(f"[bold red]Error:[/] Bad sweep value: {exc}")
            raise typer.Exit(code=1) from exc

        svg_text = labs_parametric.generate_svg(params=params)
        scored = _score_svg(svg_text, cfg.reference_path, regions, scratch, f"candidate-{idx}")
        score, drift = scored.score, scored.drift
        verdict = evaluate_promotion(inc_score, inc_drift, score, drift)
        manager.capture_step(
            project=cfg.name,
            run_id=rid,
            step_idx=idx,
            step_name=f"candidate-{idx}",
            svg_content=svg_text,
            metrics={
                "composite_pct": score.composite_pct,
                "ssim": drift.ssim,
                "promotable": verdict.promotable,
            },
            notes=f"preset={preset} overrides={overrides or '{}'}",
        )
        if verdict.promotable:
            winners.append(idx)
        table.add_row(
            str(idx),
            ", ".join(f"{k}={v}" for k, v in overrides.items()) or f"preset:{preset}",
            f"{score.composite_pct:.3f}%",
            f"{drift.ssim:.4f}",
            "[green]PROMOTABLE[/]" if verdict.promotable else "[dim]rejected[/]",
        )

    console.print(table)
    console.print(f"Snapshots: [bold]{(variations_dir / cfg.name / rid).resolve()}[/]")

    if not winners:
        console.print("[yellow]No candidate beat the incumbent. The master stands.[/]")
        raise typer.Exit(code=2)
    console.print(
        f"[bold green]✓[/] Promotable candidates: {winners}. "
        f"Review, then: [bold]image-reconcile promote -p {cfg.name} --run-id {rid} --candidate <N> --confirm[/]"
    )


@app.command()
def promote(
    project: Annotated[str, typer.Option("--project", "-p", help="Target project brand.")] = DEFAULT_PROJECT,
    run_id: Annotated[str, typer.Option("--run-id", help="Exploration run holding the candidate.")] = "",
    candidate: Annotated[int, typer.Option("--candidate", help="Candidate step index within the run.")] = 0,
    confirm: Annotated[bool, typer.Option("--confirm", help="Actually write the new master.")] = False,
    variations_dir: Annotated[Path, typer.Option("--variations-dir", help="Git-ignored snapshot root.")] = Path(
        "temp/variations"
    ),
) -> None:
    """Replace the governed master with an explored candidate that beats it.

    The gate is re-run live against the current master rather than trusted from
    the run's stored report: scores are only comparable within a single scoring
    pass, and the master may have moved since the exploration.

    Exit codes: 0 promoted, 2 the candidate does not (or no longer) win, 1 an error.
    """
    from shared_utilities.image_drift.labs_builder import (
        BUILDER_ASSETS,
        Promotion,
        build_svg_logo,
        manifest,
        reload_builder_assets,
    )
    from shared_utilities.image_drift.promotion import evaluate_promotion
    from shared_utilities.image_drift.snapshots import SnapshotManager

    cfg = resolve_project(project)
    if not run_id:
        console.print("[bold red]Error:[/] --run-id is required.")
        raise typer.Exit(code=1)
    if not chromium_available():
        console.print("[bold red]Error:[/] Chromium is required to re-run the gate. Install it, then re-run.")
        raise typer.Exit(code=1)

    manager = SnapshotManager(variations_root=variations_dir.resolve())
    run = manager.get_run(cfg.name, run_id)
    if run is None:
        console.print(f"[bold red]Error:[/] No run '{run_id}' for project '{cfg.name}'.")
        raise typer.Exit(code=1)
    step = next((s for s in run.steps if s.step_idx == candidate and s.svg_path), None)
    if step is None or step.svg_path is None:
        console.print(f"[bold red]Error:[/] Run '{run_id}' has no candidate {candidate} with an SVG.")
        raise typer.Exit(code=1)

    candidate_svg = step.svg_path.read_text(encoding="utf-8")
    incumbent_svg = cfg.svg_path.read_text(encoding="utf-8")
    scratch = SCRATCH_DIR / "promote" / run_id
    regions = _DEFAULT_FEATURE_REGIONS

    inc_scored = _score_svg(incumbent_svg, cfg.reference_path, regions, scratch, "incumbent")
    inc_score, inc_drift = inc_scored.score, inc_scored.drift
    cand_scored = _score_svg(candidate_svg, cfg.reference_path, regions, scratch, "candidate")
    cand_score, cand_drift = cand_scored.score, cand_scored.drift
    verdict = evaluate_promotion(inc_score, inc_drift, cand_score, cand_drift)

    console.print(
        f"[cyan]Incumbent:[/] composite {inc_score.composite_pct:.3f}% · SSIM {inc_drift.ssim:.4f}\n"
        f"[cyan]Candidate:[/] composite {cand_score.composite_pct:.3f}% · SSIM {cand_drift.ssim:.4f}"
    )
    if not verdict.promotable:
        console.print("[bold red]✗ Candidate does not beat the incumbent:[/]")
        for reason in verdict.reasons:
            console.print(f"  · {reason}")
        raise typer.Exit(code=2)

    master_file = BUILDER_ASSETS / manifest().variants["master"].file
    if not confirm:
        console.print(
            "[yellow]Dry run.[/] Would replace:\n"
            f"  {master_file}\n  {cfg.svg_path}\n"
            "Re-run with [bold]--confirm[/] to write."
        )
        raise typer.Exit(code=1)

    backup = (variations_dir / cfg.name / run_id / "incumbent-backup.svg").resolve()
    backup.parent.mkdir(parents=True, exist_ok=True)
    backup.write_text(incumbent_svg, encoding="utf-8")

    master_file.write_text(candidate_svg, encoding="utf-8")
    data = manifest()
    promoted = replace(
        data.variants["master"],
        sha256=hashlib.sha256(master_file.read_bytes()).hexdigest(),
        promoted_from=Promotion(run_id=run_id, candidate=candidate, notes=step.notes),
    )
    updated = replace(data, variants=data.variants | {"master": promoted})
    (BUILDER_ASSETS / "manifest.json").write_text(updated.to_json(), encoding="utf-8")

    # Keep the committed asset in lockstep with the packaged master.
    reload_builder_assets()
    build_svg_logo(cfg.svg_path, variant="master")

    console.print(
        f"[bold green]✓ Promoted.[/] Incumbent backed up to {backup}\n"
        f"Review before committing:\n  git diff -- {master_file} {cfg.svg_path}\n"
        f"Then regenerate cuts: [bold]image-reconcile export-avatar -p {cfg.name}[/]"
    )


@app.command()
def edges(
    project: Annotated[str, typer.Option("--project", "-p", help="Target project brand.")] = DEFAULT_PROJECT,
    svg: Annotated[
        Path | None, typer.Option("--svg", "-s", help="SVG to analyse. Defaults to the project master.")
    ] = None,
    axes: Annotated[
        str,
        typer.Option(
            "--axes", help="Comma-separated canonical edge angles. Default is the pointy-top hexagonal lattice."
        ),
    ] = "0,30,60,90,120,150",
    angle_tol: Annotated[
        float, typer.Option("--angle-tol", help="Max degrees off-axis still treated as jitter to snap.")
    ] = 6.0,
    min_segment: Annotated[
        float, typer.Option("--min-segment", help="Segments shorter than this are stepping artefacts.")
    ] = 5.0,
    limit: Annotated[int, typer.Option("--limit", help="How many individual defects to list.")] = 10,
    min_conformance: Annotated[
        float | None,
        typer.Option(
            "--min-conformance",
            help="Exit non-zero if axis conformance falls below this percentage. For use as a CI ratchet.",
        ),
    ] = None,
    fix: Annotated[
        Path | None, typer.Option("--fix", help="Write a regularized copy to this path and score it.")
    ] = None,
) -> None:
    """Report how well a mark's edges conform to its canonical axes.

    A traced mark inherits the tracer's stepping: edges land a degree or two
    off the true isometric axis and short jogs appear where it stepped around a
    pixel corner. Both read as jagged edges at high zoom. This measures that
    directly, rather than inferring it from drift against the reference.

    Note that conformance and drift are *different* axes of quality. The
    reference raster has imperfect edges of its own, so snapping to exact axes
    usually costs a little SSIM while making the mark geometrically correct.
    That trade is a design decision, which is why --fix scores but never
    promotes.
    """
    from shared_utilities.image_drift.edge_regularity import analyze_edges, regularize_svg

    cfg = resolve_project(project)
    target = svg or cfg.svg_path
    if not target.exists():
        console.print(f"[bold red]Error:[/] SVG '{target}' does not exist.")
        raise typer.Exit(code=1)

    try:
        axis_tuple = tuple(float(a.strip()) for a in axes.split(",") if a.strip())
    except ValueError as exc:
        console.print(f"[bold red]Error:[/] Bad --axes value: {exc}")
        raise typer.Exit(code=1) from exc
    if not axis_tuple:
        console.print("[bold red]Error:[/] --axes must name at least one angle.")
        raise typer.Exit(code=1)

    source = target.read_text(encoding="utf-8")
    report = analyze_edges(source, axes=axis_tuple, angle_tol=angle_tol, min_segment=min_segment)

    table = Table(title=f"[ EDGE_REGULARITY — {target.name} ]", border_style="cyan")
    table.add_column("Measure", style="dim")
    table.add_column("Value", justify="right")
    table.add_column("Meaning")
    table.add_row(
        "Axis conformance",
        f"{report.axis_conformance_pct:.1f}%",
        f"edge length lying on {'/'.join(f'{a:g}°' for a in axis_tuple)}",
    )
    table.add_row("Total edges", str(report.total_edges), "polygon segments examined")
    table.add_row(
        "Micro segments", str(report.count("micro_segment")), f"shorter than {min_segment:g}px — tracer stepping"
    )
    table.add_row("Off-axis edges", str(report.count("off_axis")), f"within {angle_tol:g}° of an axis but not on it")
    table.add_row("Staircase runs", str(report.count("staircase")), "short alternating jogs along one line")
    console.print(table)

    if report.defects and limit > 0:
        console.print("\n[bold]Worst offenders[/] (by deviation, then length):")
        ranked = sorted(report.defects, key=lambda d: (-abs(d.deviation), -d.length))
        for defect in ranked[:limit]:
            console.print(f"  · {defect.describe()}")

    if min_conformance is not None and report.axis_conformance_pct < min_conformance:
        console.print(
            f"\n[bold red]✗ Axis conformance {report.axis_conformance_pct:.2f}% "
            f"is below the required {min_conformance:.2f}%.[/]"
        )
        raise typer.Exit(code=1)

    if fix is None:
        return

    fixed_text = regularize_svg(source, axes=axis_tuple, angle_tol=angle_tol, min_segment=min_segment)
    fix.parent.mkdir(parents=True, exist_ok=True)
    fix.write_text(fixed_text, encoding="utf-8")
    after = analyze_edges(fixed_text, axes=axis_tuple, angle_tol=angle_tol, min_segment=min_segment)

    console.print(
        f"\n[bold green]✓[/] Wrote regularized SVG to [bold]{fix}[/]\n"
        f"  Axis conformance: {report.axis_conformance_pct:.1f}% → "
        f"[bold]{after.axis_conformance_pct:.1f}%[/]\n"
        f"  Micro segments:   {report.count('micro_segment')} → {after.count('micro_segment')}\n"
        f"  Off-axis edges:   {report.count('off_axis')} → {after.count('off_axis')}"
    )

    if chromium_available():
        scratch = SCRATCH_DIR / "edges"
        regions = _load_builder_module(cfg.builder_module).feature_regions
        before_scored = _score_svg(source, cfg.reference_path, regions, scratch, "before")
        before_score, before_drift = before_scored.score, before_scored.drift
        after_scored = _score_svg(fixed_text, cfg.reference_path, regions, scratch, "after")
        after_score, after_drift = after_scored.score, after_scored.drift
        console.print(
            f"  Drift vs reference: SSIM {before_drift.ssim:.4f} → {after_drift.ssim:.4f}, "
            f"composite {before_score.composite_pct:.3f}% → {after_score.composite_pct:.3f}%"
        )
        if after_drift.ssim < before_drift.ssim:
            console.print(
                "  [yellow]Fidelity fell.[/] The reference raster's own edges are not exactly on-axis, "
                "so geometric correctness and reference fidelity pull apart here. Judge by eye, not by SSIM."
            )
    console.print("\n[dim]Nothing was promoted. Review, then use `promote` if you want this to become the master.[/]")


@app.command()
def pathways(
    project: Annotated[str, typer.Option("--project", "-p", help="Target project brand.")] = DEFAULT_PROJECT,
    only: Annotated[str | None, typer.Option("--only", help="Comma-separated pathway keys. Defaults to all.")] = None,
    axes: Annotated[str, typer.Option("--axes", help="Canonical edge angles, comma-separated.")] = "0,30,60,90,120,150",
    out_dir: Annotated[
        Path | None, typer.Option("--out-dir", help="Write each pathway's SVG here for inspection.")
    ] = None,
) -> None:
    """Build the mark by every available pathway and compare them on both axes.

    Fidelity and geometric correctness pull against each other: the trace wins
    on drift because it followed the reference's pixels, and loses on edge
    quality for exactly the same reason. Rather than pick one, this builds each
    candidate and puts the trade in one table.

    Nothing is promoted. Use `promote` for that.
    """
    from shared_utilities.image_drift.edge_regularity import analyze_edges
    from shared_utilities.image_drift.pathways import PATHWAYS, PathwayContext

    cfg = resolve_project(project)
    try:
        axis_tuple = tuple(float(a.strip()) for a in axes.split(",") if a.strip())
    except ValueError as exc:
        console.print(f"[bold red]Error:[/] Bad --axes value: {exc}")
        raise typer.Exit(code=1) from exc

    keys = [k.strip() for k in only.split(",")] if only else list(PATHWAYS)
    unknown = [k for k in keys if k not in PATHWAYS]
    if unknown:
        console.print(f"[bold red]Error:[/] Unknown pathway(s) {unknown}. Available: {list(PATHWAYS)}")
        raise typer.Exit(code=1)

    scoring = chromium_available()
    if not scoring:
        console.print("[yellow]Chromium unavailable:[/] reporting edge quality only; drift columns omitted.")

    scratch = SCRATCH_DIR / "pathways"
    regions = _load_builder_module(cfg.builder_module).feature_regions
    master_svg = cfg.svg_path.read_text(encoding="utf-8")

    def objective(svg_text: str) -> float:
        return _score_svg(svg_text, cfg.reference_path, regions, scratch, "fit").score.composite_pct

    ctx = PathwayContext(
        master_svg=master_svg,
        reference_path=cfg.reference_path,
        axes=axis_tuple,
        score=objective if scoring else None,
    )

    table = Table(title=f"[ PATHWAYS — {cfg.name} ]", border_style="cyan")
    table.add_column("Pathway", style="bold cyan")
    table.add_column("Conformance", justify="right")
    table.add_column("Edges", justify="right")
    table.add_column("Defects", justify="right")
    if scoring:
        table.add_column("SSIM", justify="right")
        table.add_column("Composite", justify="right")

    for key in keys:
        pathway = PATHWAYS[key]
        if pathway.needs_scoring and not scoring:
            console.print(f"[dim]Skipping '{key}': needs a renderer.[/]")
            continue
        console.print(f"[dim]Building {key}…[/]")
        svg_text = pathway.generate(ctx)
        report = analyze_edges(svg_text, axes=axis_tuple)
        defects = report.count("micro_segment") + report.count("off_axis") + report.count("staircase")
        row = [
            pathway.name,
            f"{report.axis_conformance_pct:.1f}%",
            str(report.total_edges),
            str(defects),
        ]
        if scoring:
            scored = _score_svg(svg_text, cfg.reference_path, regions, scratch, f"pathway-{key}")
            score, drift = scored.score, scored.drift
            row += [f"{drift.ssim:.4f}", f"{score.composite_pct:.3f}%"]
        table.add_row(*row)

        if out_dir is not None:
            out_dir.mkdir(parents=True, exist_ok=True)
            (out_dir / f"{cfg.name}-{key}.svg").write_text(svg_text, encoding="utf-8")

    console.print(table)
    if out_dir is not None:
        console.print(f"Candidates written to [bold]{out_dir.resolve()}[/]")
    console.print(
        "\n[dim]Nothing promoted. Higher conformance is cleaner geometry; higher SSIM is closer to the reference.[/]"
    )
