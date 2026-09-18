"""Tests for rtkelly-labs vector logo builder and drift calibration."""

from __future__ import annotations

from pathlib import Path

import pytest

from shared_utilities.image_drift import cli, labs_builder
from shared_utilities.image_drift.imaging import chromium_available, render_svg
from shared_utilities.image_drift.metrics import compute_drift

pytestmark = pytest.mark.ci


def test_labs_builder_exports() -> None:
    """labs_builder must satisfy the BuilderModule protocol."""
    assert len(labs_builder.FEATURE_REGIONS) == 5
    assert labs_builder.DEFAULT_VARIANT in labs_builder.VARIANTS
    assert callable(labs_builder.build_svg_logo)


def test_feature_region_bounds() -> None:
    """All feature regions must be within the 500x500 normalised canvas."""
    for fr in labs_builder.FEATURE_REGIONS:
        assert 0 <= fr.x0 < fr.x1 <= 500
        assert 0 <= fr.y0 < fr.y1 <= 500


def test_build_svg_logo_produces_lean_vector(tmp_path: Path) -> None:
    """Built SVG must be pure vector (< 15 KB) with no base64 raster embedding."""
    out_svg = tmp_path / "test_logo.svg"
    labs_builder.build_svg_logo(out_svg)

    assert out_svg.exists()
    content = out_svg.read_text(encoding="utf-8")
    assert "<svg" in content
    assert "<defs>" in content
    assert "<linearGradient" in content
    assert "data:image" not in content  # No embedded base64 raster
    size_kb = out_svg.stat().st_size / 1024.0
    assert size_kb < 15.0, f"SVG size {size_kb:.2f} KB exceeds 15 KB limit"


def test_cli_calibrated_defaults() -> None:
    """CLI defaults must point to rtkelly-labs brand assets and builder."""
    assert cli.PROJECT_NAME == "rtkelly-labs"
    assert cli.DEFAULT_BUILDER_MODULE.name == "labs_builder.py"
    assert cli.DEFAULT_BUILDER_MODULE.exists()
    assert cli.DEFAULT_REFERENCE.name == "rtkelly-labs.png"
    assert cli.DEFAULT_REFERENCE.exists()
    assert cli.DEFAULT_LOGO.name == "rtkelly-labs.svg"
    assert cli.DEFAULT_LOGO.exists()


@pytest.mark.skipif(not chromium_available(), reason="Chromium not installed for rendering")
def test_drift_metrics_against_reference(tmp_path: Path) -> None:
    """Rendered SVG must achieve high fidelity against the baseline raster."""
    svg_path = cli.DEFAULT_LOGO
    ref_path = cli.DEFAULT_REFERENCE
    rendered_png = tmp_path / "rendered.png"

    render_svg(svg_path, rendered_png)
    result = compute_drift(ref_path, rendered_png)

    assert result.psnr_db >= 27.9, f"PSNR {result.psnr_db:.2f} dB is below 27.9 dB threshold"
    assert result.ssim >= 0.960, f"SSIM {result.ssim:.4f} is below 0.960 threshold"
    assert result.rmse_pct < 4.2, f"RMSE {result.rmse_pct:.2f}% is above 4.2% threshold"
