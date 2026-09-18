"""Unit and integration tests for the bidirectional raster/vector verification engine."""

from __future__ import annotations

from pathlib import Path

import pytest
from PIL import Image
from typer.testing import CliRunner

from shared_utilities.image_drift import cli
from shared_utilities.image_drift.bidirectional import (
    BidirectionalVerificationReport,
    CycleVerificationResult,
    ForwardVerificationResult,
    ScaleFidelityResult,
    compute_edge_correlation,
    run_bidirectional_verification,
)
from shared_utilities.image_drift.imaging import chromium_available

pytestmark = pytest.mark.ci
runner = CliRunner()


def test_compute_edge_correlation_identical() -> None:
    """Identical images should yield 100% gradient edge correlation."""
    img = Image.new("RGBA", (100, 100), (30, 60, 90, 255))
    corr = compute_edge_correlation(img, img)
    assert corr == pytest.approx(100.0, abs=1e-2)


def test_bidirectional_summary_table_generation() -> None:
    """BidirectionalVerificationReport should render a summary table."""
    fwd = ForwardVerificationResult(
        rmse_pct=1.5,
        ssim=0.99,
        psnr_db=36.0,
        feature_drifts={"core": 1.2},
        edge_correlation=95.0,
        rendered_path=Path("dummy.png"),
    )
    cyc = CycleVerificationResult(
        cycle_rmse_pct=2.0,
        cycle_ssim=0.98,
        cycle_psnr_db=32.0,
        cumulative_rmse_pct=2.5,
        cumulative_ssim=0.975,
        cumulative_psnr_db=31.0,
        cycle_svg_path=Path("dummy.svg"),
        cycle_rendered_path=Path("dummy.png"),
    )
    scales = [ScaleFidelityResult(scale=1000, rmse_pct=1.4, ssim=0.995, psnr_db=37.0)]
    report = BidirectionalVerificationReport(
        reference_path=Path("ref.png"),
        svg_path=Path("cand.svg"),
        forward=fwd,
        cycle=cyc,
        scales=scales,
        passed=True,
    )
    table = report.build_summary_table()
    assert table is not None
    assert table.title is not None
    assert "Bidirectional Raster/Vector Verification Report" in str(table.title)


def test_cli_verify_bidirectional_help() -> None:
    """CLI verify-bidirectional command should be executable via Typer."""
    result = runner.invoke(cli.app, ["verify-bidirectional", "--help"])
    assert result.exit_code == 0
    assert "bidirectional verification" in result.output.lower()


@pytest.mark.skipif(not chromium_available(), reason="Chromium required for full bidirectional cycle")
def test_full_bidirectional_verification(tmp_path: Path) -> None:
    """Run full bidirectional verification on repo brand assets."""
    ref_path = Path("assets/testing/01-monochrome-geometry.png")
    svg_path = Path("assets/testing/01-monochrome-geometry.svg")
    out_sheet = tmp_path / "test_bidirectional_sheet.png"

    report = run_bidirectional_verification(
        reference_path=ref_path,
        svg_path=svg_path,
        output_sheet_path=out_sheet,
        scales=(500,),
        scratch_dir=tmp_path / "scratch",
    )

    assert report.forward.ssim >= 0.980, f"Forward SSIM {report.forward.ssim} below threshold"
    assert report.forward.rmse_pct <= 2.50, f"Forward RMSE {report.forward.rmse_pct}% above threshold"
    assert report.cycle.cycle_ssim >= 0.970, f"Cycle SSIM {report.cycle.cycle_ssim} below threshold"
    assert out_sheet.exists()
    assert report.passed is True
