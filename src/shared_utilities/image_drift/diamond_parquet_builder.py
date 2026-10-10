"""Native Vector SVG Generator for the Parquet.SourceGenerator Minimalist Diamond Parquet Mark.

Synthesizes the resolution-independent vector logo and avatar assets for Parquet.SourceGenerator
combining an interlocking diamond-oriented parquet tile field with a git-style commit branching
lineage and neon cyan/violet glowing nodes. Conforms to the BuilderModule protocol expected
by the image-reconcile CLI harness.
"""

# ruff: noqa: E501
from __future__ import annotations

from pathlib import Path

from PIL import Image

from shared_utilities.image_drift.imaging import render_svg
from shared_utilities.image_drift.svg_builder import FeatureRegion
from shared_utilities.image_drift.variants import Variant, VariantRegistry, resolve_variant

FEATURE_REGIONS: list[FeatureRegion] = [
    FeatureRegion(key="diamond_tile", label="Diamond Tile", x0=65, y0=65, x1=445, y1=445),
    FeatureRegion(key="root_node", label="Root Node", x0=225, y0=325, x1=285, y1=385),
    FeatureRegion(key="center_trunk", label="Center Trunk", x0=225, y0=150, x1=285, y1=325),
    FeatureRegion(key="left_branch", label="Left Branch", x0=140, y0=175, x1=225, y1=275),
    FeatureRegion(key="right_branch", label="Right Branch", x0=285, y0=175, x1=370, y1=275),
]

VARIANTS: VariantRegistry = {
    "master": Variant(
        name="Minimalist Diamond Parquet Master",
        description=(
            "Resolution-independent vector mark for Parquet.SourceGenerator featuring an "
            "interlocking 45-degree diamond parquet tile card on dark navy-charcoal with a "
            "centered 3-way git fork graph carved into wood seams with glowing nodes."
        ),
    ),
    "favicon": Variant(
        name="Favicon Cut",
        description="High-contrast diamond parquet cut optimized for 16-32px display.",
    ),
}

DEFAULT_VARIANT = "master"

BUILDER_ASSETS = Path(__file__).parent / "builder_assets" / "parquet-source-generator"
"""One hand-tuned SVG per variant, named `<variant>.svg`."""


def generate_svg(variant: str | None = DEFAULT_VARIANT) -> str:
    """Generate the SVG XML string for the specified brand mark variant.

    Raises:
        UnknownVariantError: If `variant` is not declared in `VARIANTS`.
    """
    key = resolve_variant(variant, VARIANTS, DEFAULT_VARIANT)
    return (BUILDER_ASSETS / f"{key}.svg").read_text(encoding="utf-8")


def build_svg_logo(output_path: Path, variant: str | None = DEFAULT_VARIANT) -> None:
    """Build the resolution-independent vector logo at the specified output path."""
    output_path.parent.mkdir(parents=True, exist_ok=True)
    svg_text = generate_svg(variant=variant)
    output_path.write_text(svg_text, encoding="utf-8")


def export_diamond_cuts(output_dir: Path | None = None) -> dict[str, Path]:
    """Export multi-resolution production cuts (master, 500x500 avatar, 180x180 touch, and favicon suite)."""
    out_dir = output_dir or (Path(__file__).resolve().parents[3] / "assets" / "parquet-source-generator")
    out_dir.mkdir(parents=True, exist_ok=True)

    master_svg = out_dir / "parquet-diamond.svg"
    build_svg_logo(master_svg, variant="master")

    master_png = out_dir / "parquet-diamond-1000x1000.png"
    render_svg(master_svg, master_png, 1000, 1000)

    cut_2000 = out_dir / "parquet-diamond-2000x2000.png"
    render_svg(master_svg, cut_2000, 2000, 2000)

    img = Image.open(master_png).convert("RGBA")
    results: dict[str, Path] = {
        "svg": master_svg,
        "master_png": master_png,
        "cut_2000": cut_2000,
    }

    # 500x500 Avatar Cut
    av500 = img.resize((500, 500), Image.Resampling.LANCZOS)
    p500 = out_dir / "avatar-500x500.png"
    av500.save(p500)
    results["avatar_500"] = p500

    # 180x180 Touch & Web Cut
    av180 = img.resize((180, 180), Image.Resampling.LANCZOS)
    p180 = out_dir / "avatar-180x180.png"
    av180.save(p180)
    results["avatar_180"] = p180

    # Apple Touch Icon
    touch_path = out_dir / "apple-touch-icon.png"
    av180.save(touch_path)
    results["apple_touch"] = touch_path

    # Favicon SVG (simplified high-contrast small-size variant)
    fav_svg = out_dir / "favicon.svg"
    build_svg_logo(fav_svg, variant="favicon")
    results["favicon_svg"] = fav_svg

    # Favicon 512 master rendered from simplified cut
    fav_512_path = out_dir / "favicon-512.png"
    render_svg(fav_svg, fav_512_path, 512, 512)
    fav_img = Image.open(fav_512_path).convert("RGBA")
    results["favicon_512"] = fav_512_path

    # Favicon PNG cuts (48, 32, 16) downsampled from 512
    for sz in (48, 32, 16):
        fav = fav_img.resize((sz, sz), Image.Resampling.LANCZOS)
        fav_path = out_dir / f"favicon-{sz}.png"
        fav.save(fav_path)
        results[f"favicon_{sz}"] = fav_path

    # Favicon ICO
    ico_path = out_dir / "favicon.ico"
    fav_img.save(ico_path, format="ICO", sizes=[(48, 48), (32, 32), (16, 16)])
    results["favicon_ico"] = ico_path

    return results
