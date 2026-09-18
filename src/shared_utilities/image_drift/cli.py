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

import importlib.util
import shutil
import sys
from dataclasses import dataclass, replace
from pathlib import Path
from typing import Annotated, Any, Protocol, runtime_checkable

import typer
from jinja2 import Environment, FileSystemLoader, select_autoescape
from PIL.Image import Image as ImageType
from rich.console import Console
from rich.panel import Panel
from rich.table import Table

from shared_utilities.image_drift.imaging import (
    Panel as SheetPanel,
)
from shared_utilities.image_drift.imaging import (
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
    compute_drift,
    score_candidate,
)

# FeatureRegion is the shared contract type — always imported from svg_builder.
from shared_utilities.image_drift.svg_builder import (
    FeatureRegion,
    variant_style,
)

app = typer.Typer(help="Deterministic SVG Image Drift Reconciler & Visual Feature Extraction Engine")
console = Console()

_THIS_MODULE = Path(__file__).resolve()


def _repo_root() -> Path:
    for candidate in _THIS_MODULE.parents:
        if (candidate / "pyproject.toml").exists():
            return candidate
    return Path.cwd()


REPO_ROOT = _repo_root()
DEFAULT_BUILDER_MODULE = _THIS_MODULE.parent / "labs_builder.py"
DEFAULT_REFERENCE = REPO_ROOT / "assets" / "rtkelly-labs.png"
DEFAULT_LOGO = REPO_ROOT / "assets" / "rtkelly-labs.svg"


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

# Committed page assets live under assets/
DEFAULT_FAVICON_DIR = REPO_ROOT / "assets"
FAVICON_MASTER_SIZE = 512
FAVICON_PNG_SIZES = (512, 180, 48, 32, 16)
FAVICON_ICO_SIZES = (48, 32, 16)
APPLE_TOUCH_SIZE = 180


@runtime_checkable
class BuilderModule(Protocol):
    """Protocol that any SVG builder module must satisfy to be usable with this engine."""

    FEATURE_REGIONS: list[FeatureRegion]

    def build_svg_logo(self, output_path: Path, variant: str = ...) -> None: ...


@dataclass(frozen=True)
class Builder:
    """A loaded builder module's public surface."""

    feature_regions: list[FeatureRegion]
    build: Any
    variants: dict[str, dict[str, object]]
    default_variant: str | None

    def render(self, output_path: Path, variant: str | None) -> None:
        """Build an SVG, tolerating builders that take no `variant` argument."""
        if variant is None:
            self.build(output_path)
            return
        try:
            self.build(output_path, variant=variant)
        except TypeError:
            self.build(output_path)


def _default_builder() -> Builder:
    return Builder(
        feature_regions=_DEFAULT_FEATURE_REGIONS,
        build=_default_build_svg_logo,
        variants=_DEFAULT_VARIANTS,
        default_variant=_DEFAULT_VARIANT_KEY,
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

    feature_regions = getattr(mod, "FEATURE_REGIONS", None)
    build_fn = getattr(mod, "build_svg_logo", None)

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
        variants=getattr(mod, "VARIANTS", {}),
        default_variant=getattr(mod, "DEFAULT_VARIANT", None),
    )
    console.print(
        f"[green]✓ Loaded builder module:[/] [bold]{module_path.name}[/] "
        f"({len(builder.feature_regions)} feature regions, {len(builder.variants)} wave variants)"
    )
    return builder


def _feature_map(regions: list[FeatureRegion]) -> dict[str, FeatureRegion]:
    return {fr.key: fr for fr in regions}


def _feature_boxes(regions: list[FeatureRegion]) -> dict[str, tuple[int, int, int, int]]:
    return {region.key: region.bbox for region in regions}


@app.command()
def build(
    variant: Annotated[
        str | None,
        typer.Option("--variant", "-v", help="Builder variant key. Defaults to the builder's own default."),
    ] = None,
    svg: Annotated[Path, typer.Option("--svg", "-s", help="Path where the SVG will be written.")] = DEFAULT_LOGO,
    builder_module: Annotated[
        Path, typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module.")
    ] = DEFAULT_BUILDER_MODULE,
    list_variants: Annotated[
        bool, typer.Option("--list-variants", help="List the builder's variants and exit.")
    ] = False,
) -> None:
    """Generate the SVG deterministically — no rendering, diffing, or preview.

    Running this twice with the same arguments produces byte-identical output.
    """
    builder = _load_builder_module(builder_module)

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
    builder.render(svg, chosen)
    label = chosen or "builder default"
    console.print(f"[green]✓ Built[/] [bold cyan]{label}[/] [green]→[/] {svg.resolve()}")


@app.command(name="extract-feature")
def extract_feature(
    image: Annotated[Path, typer.Option("--image", "-i", help="Path to reference or rendered image")],
    feature: Annotated[str, typer.Option("--feature", "-f", help="Pre-defined feature region")],
    output: Annotated[Path, typer.Option("--output", "-o", help="Output PNG path for extracted feature crop")],
    reference_box: Annotated[
        bool,
        typer.Option(
            "--reference-box/--target-box",
            help="Crop using the region's reference box rather than its target box.",
        ),
    ] = False,
    builder_module: Annotated[
        Path, typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module.")
    ] = DEFAULT_BUILDER_MODULE,
) -> None:
    """Extract an isolated sub-region element crop from an image for fast independent analysis."""
    if not image.exists():
        console.print(f"[bold red]Error:[/] Image file '{image}' does not exist.")
        raise typer.Exit(code=1)

    regions = _feature_map(_load_builder_module(builder_module).feature_regions)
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


@app.command()
def compare(
    reference: Annotated[
        Path, typer.Option("--reference", "-r", help="Path to reference image (JPG/PNG)")
    ] = DEFAULT_REFERENCE,
    svg: Annotated[Path | None, typer.Option("--svg", "-s", help="Path to target SVG file")] = None,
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
        Path, typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module.")
    ] = DEFAULT_BUILDER_MODULE,
) -> None:
    """Run pixel-by-pixel drift, SSIM, and PSNR comparison."""
    if not reference.exists():
        console.print(f"[bold red]Error:[/] Reference image '{reference}' does not exist.")
        raise typer.Exit(code=1)

    target_svg = svg or (DEFAULT_LOGO if render is None else None)
    if render is None and target_svg is not None and not target_svg.exists():
        console.print(f"[bold red]Error:[/] SVG file '{target_svg}' does not exist.")
        raise typer.Exit(code=1)
    if render is not None and not render.exists():
        console.print(f"[bold red]Error:[/] Render image '{render}' does not exist.")
        raise typer.Exit(code=1)

    builder = _load_builder_module(builder_module)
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
        result = compute_drift(reference, rendered_png, diff_path, crop_bbox)

        title_suffix = f" (Isolated Feature: {feature})" if feature else ""
        table = Table(title=f"Top Spatial Drift Regions{title_suffix}")
        table.add_column("Rank", justify="center")
        table.add_column("Grid Bounds (Y, X)", justify="left")
        table.add_column("Region Mean Error", justify="right")

        for rank, cell in enumerate(result.worst_cells[:5], start=1):
            r0, r1, c0, c1 = cell.bounds
            table.add_row(
                f"#{rank}",
                f"Row {cell.row + 1}, Col {cell.column + 1} (Y:[{r0}:{r1}], X:[{c0}:{c1}])",
                f"{cell.error:.2f}",
            )

        psnr_str = f"{result.psnr_db:.1f} dB" if result.psnr_db != float("inf") else "∞"
        console.print(
            Panel(
                f"[bold cyan]Pixel Drift Result:[/] [yellow]{result.rmse_pct:.2f}%[/] RMSE | "
                f"[green]{result.ssim * 100.0:.2f}%[/] SSIM ({result.ssim:.3f}) | "
                f"[magenta]{psnr_str}[/] PSNR{title_suffix}",
                title="Drift Summary",
            )
        )
        console.print(table)

        if not feature:
            feature_table = Table(title="Per-Feature Drift")
            feature_table.add_column("Feature", style="bold cyan")
            feature_table.add_column("RMSE", justify="right")
            for fr in builder.feature_regions:
                pct = compute_drift(reference, rendered_png, crop_bbox=fr.bbox).rmse_pct
                feature_table.add_row(fr.key, f"{pct:.2f}%")
            console.print(feature_table)

        if output_diff and diff_path:
            console.print(f"\n[green]✓ Diff heatmap saved to:[/] {diff_path.resolve()}")

        if output_sheet and diff_path and diff_path.exists():
            ref_img = load_normalised(reference)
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
    output_dir: Annotated[
        Path | None,
        typer.Option(
            "--output-dir",
            "-o",
            help="Directory where avatar and icon cuts are saved (defaults to assets/).",
        ),
    ] = None,
) -> None:
    """Export production avatar cuts for the free GitHub organization rtkelly-labs.

    Generates 500x500 and 180x180 avatar PNGs and multi-resolution favicons
    for https://github.com/rtkelly-labs using high-precision Lanczos downsampling.
    """
    from shared_utilities.image_drift.refine_engine import LogoRefinementEngine

    engine = LogoRefinementEngine(repo_root=REPO_ROOT)
    engine.export_production_avatar_cuts(output_dir=output_dir)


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

    import vtracer  # pyright: ignore[reportMissingTypeStubs]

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
    output_dir: Annotated[
        Path, typer.Option("--output-dir", "-o", help="Directory for the favicon SVG and raster set.")
    ] = DEFAULT_FAVICON_DIR,
    variant: Annotated[str, typer.Option("--variant", "-v", help="Builder variant to rasterise.")] = "favicon",
    builder_module: Annotated[
        Path, typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module.")
    ] = DEFAULT_BUILDER_MODULE,
) -> None:
    """Emit the small-size logo cut plus the raster set a docs site needs.

    Below roughly 48px the full logo's emblems become smudges and its circuit
    turns to mud, so the favicon is a distinct variant -- fewer, heavier marks --
    rather than the same drawing scaled down.
    """
    builder = _load_builder_module(builder_module)
    if builder.variants and variant not in builder.variants:
        console.print(f"[bold red]Error:[/] Unknown variant '{variant}'. Available: {list(builder.variants)}")
        raise typer.Exit(code=1)

    output_dir.mkdir(parents=True, exist_ok=True)
    svg_path = output_dir / "favicon.svg"
    builder.render(svg_path, variant)
    console.print(f"[green]✓ SVG[/] {svg_path.name}")

    # Rasterise once at high resolution, then downsample with a good filter.
    # Rendering tiny sizes directly makes the browser scale the glow badly.
    master = output_dir / "_favicon_master.png"
    render_svg(svg_path, master, FAVICON_MASTER_SIZE, FAVICON_MASTER_SIZE)
    try:
        source = load_normalised(master, FAVICON_MASTER_SIZE)
        for size in FAVICON_PNG_SIZES:
            name = "apple-touch-icon.png" if size == APPLE_TOUCH_SIZE else f"favicon-{size}.png"
            thumbnail(source, size).save(output_dir / name)
            console.print(f"[green]✓ PNG[/] {name}")
        ico_path = output_dir / "favicon.ico"
        thumbnail(source, max(FAVICON_ICO_SIZES)).save(ico_path, sizes=[(size, size) for size in FAVICON_ICO_SIZES])
        console.print(f"[green]✓ ICO[/] {ico_path.name} ({', '.join(str(s) for s in FAVICON_ICO_SIZES)})")
    finally:
        if master.exists():
            master.unlink()

    console.print(f"\n[bold green]✅ Favicon set written to:[/] {output_dir.resolve()}")


@app.command(name="contact-sheet")
def contact_sheet_command(
    feature: Annotated[
        str | None,
        typer.Option("--feature", "-f", help="Feature region to crop. Omitted, uses the whole logo."),
    ] = None,
    output: Annotated[Path, typer.Option("--output", "-o", help="Where to write the sheet PNG.")] = Path(
        "contact_sheet.png"
    ),
    reference: Annotated[
        Path, typer.Option("--reference", "-r", help="Canonical reference image.")
    ] = DEFAULT_REFERENCE,
    variants: Annotated[
        str | None,
        typer.Option("--variants", help="Comma-separated variant keys. Omitted, uses all of them."),
    ] = None,
    cell: Annotated[int, typer.Option("--cell", help="Pixel size of each panel.")] = 200,
    builder_module: Annotated[
        Path, typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module.")
    ] = DEFAULT_BUILDER_MODULE,
) -> None:
    """Compose a reference-vs-candidates comparison sheet as a single PNG.

    The same composition the preview gallery uses, available standalone so
    inspecting a detail does not mean writing another throwaway script.
    """
    if not reference.exists():
        console.print(f"[bold red]Error:[/] Reference image '{reference}' does not exist.")
        raise typer.Exit(code=1)

    builder = _load_builder_module(builder_module)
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
        ref_img = load_normalised(reference)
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
    builder_module: Annotated[
        Path,
        typer.Option("--builder-module", "-B", help="Path to the SVG builder Python module."),
    ] = DEFAULT_BUILDER_MODULE,
    svg: Annotated[
        Path,
        typer.Option("--svg", "-s", help="Path where the target SVG file will be written."),
    ] = DEFAULT_LOGO,
    reference: Annotated[
        Path,
        typer.Option("--reference", "-r", help="Path to the canonical reference image to diff against."),
    ] = DEFAULT_REFERENCE,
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
    if not reference.exists():
        console.print(f"[bold red]Error:[/] Reference image '{reference}' does not exist.")
        raise typer.Exit(code=1)

    builder = _load_builder_module(builder_module)
    output_dir.mkdir(parents=True, exist_ok=True)
    tmp = output_dir / "_preview_tmp"
    tmp.mkdir(exist_ok=True)

    ref_img = load_normalised(reference)
    ref_hero_b64 = data_uri(reference, mime_for(reference))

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
            html = _build_choose_gallery(builder, reference, ref_img, ref_hero_b64, builder.default_variant, tmp)
        elif waves and builder.variants:
            html = _build_wave_gallery(builder, reference, ref_img, ref_hero_b64, svg, tmp, lock_winner=lock_winner)
        else:
            html = _build_single_gallery(builder, reference, ref_hero_b64, svg, tmp)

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


def _variant_spec(builder: Builder, key: str) -> list[tuple[str, str]]:
    """Human-readable summary of what makes this variant different."""
    info = builder.variants.get(key, {})
    style = variant_style(info)
    spec: list[tuple[str, str]] = []
    for label, field in (("tiling", "tiling"), ("cell", "cell"), ("tone", "tone")):
        if field in info:
            value = info[field]
            spec.append((label, f"{value:g}" if isinstance(value, (int, float)) else str(value)))
    for label, field in (
        ("frame", "frame_width"),
        ("trace", "trace_width"),
        ("ring", "ring_ratio"),
        ("dots", "node_scale"),
        ("bloom", "glow_wide"),
    ):
        if field in style:
            spec.append((label, f"{style[field]:g}"))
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
            cand_img.crop(fr.bbox).save(crop_p)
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
        ref_img.crop(fr.ref_bbox).save(ref_crop_p)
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
        ref_img.crop(fr.ref_bbox).save(ref_crop_path)
        svg_img.crop(fr.bbox).save(svg_crop_path)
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


@app.command(name="verify-bidirectional")
def verify_bidirectional_cmd(
    reference: Annotated[
        Path,
        typer.Option("--reference", "-r", help="Path to ground-truth reference raster PNG."),
    ] = Path("assets/testing/01-monochrome-geometry.png"),
    svg: Annotated[
        Path,
        typer.Option("--svg", "-s", help="Path to candidate vector SVG file."),
    ] = Path("assets/testing/01-monochrome-geometry.svg"),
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
    """Run bidirectional verification (Raster -> Vector -> Raster) across multiple resolutions."""
    from shared_utilities.image_drift.bidirectional import run_bidirectional_verification

    if not reference.exists():
        console.print(f"[bold red]Error:[/] Reference image '{reference}' does not exist.")
        raise typer.Exit(code=1)
    if not svg.exists():
        console.print(f"[bold red]Error:[/] SVG file '{svg}' does not exist.")
        raise typer.Exit(code=1)

    parsed_scales = tuple(int(s.strip()) for s in scales.split(",") if s.strip())
    report = run_bidirectional_verification(
        reference_path=reference,
        svg_path=svg,
        output_sheet_path=output_sheet,
        scales=parsed_scales,
    )

    console.print(report.build_summary_table())
    if not report.passed:
        console.print("[bold red]✗ Bidirectional verification failed: loss exceeds strict identity thresholds.[/]")
        raise typer.Exit(code=1)

    console.print("[bold green]✓ Bidirectional verification passed: high-fidelity reversible representation.[/]")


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


def main() -> None:
    app()


if __name__ == "__main__":
    main()
