"""Unit and integration tests for the deterministic logo refinement engine."""

from __future__ import annotations

from pathlib import Path

import pytest
from PIL import Image
from typer.testing import CliRunner

from shared_utilities.image_drift import cli, cli_base
from shared_utilities.image_drift.refine_engine import (
    GridPoint,
    LogoRefinementEngine,
    compute_deterministic_metrics,
    rdp_simplify,
    simplify_path_d,
)

pytestmark = pytest.mark.ci
runner = CliRunner()


def test_rdp_simplify_reduces_collinear_points() -> None:
    """RDP algorithm should compress redundant collinear points on a line."""
    # Line from (0, 0) to (100, 100) with 10 jittery intermediate points (< 1.0 px deviation)
    points = [(0, 0)] + [(i * 10, i * 10 + (1 if i % 2 == 0 else -1) * 0.5) for i in range(1, 10)] + [(100, 100)]
    int_points = [GridPoint(round(p[0]), round(p[1])) for p in points]

    simplified = rdp_simplify(int_points, epsilon=2.0)
    assert len(simplified) < len(int_points)
    assert simplified[0] == GridPoint(0, 0)
    assert simplified[-1] == GridPoint(100, 100)


def test_simplify_path_d() -> None:
    """simplify_path_d should process valid SVG path data strings."""
    d_str = "M 0,0 L 10,10 L 20,20 L 30,30 L 100,100 Z"
    simplified = simplify_path_d(d_str, epsilon=2.0)
    assert simplified.startswith("M 0,0")
    assert simplified.endswith("Z")
    assert len(simplified.split()) < len(d_str.split())


def test_compute_deterministic_metrics_identical_images() -> None:
    """Metrics between identical images should yield zero RMSE, infinite PSNR, 100% SSIM."""
    img = Image.new("RGBA", (1024, 1024), (20, 30, 40, 255))
    metrics = compute_deterministic_metrics(img, img)

    assert metrics.full_rmse == pytest.approx(0.0, abs=1e-3)
    assert metrics.full_ssim == pytest.approx(100.0, abs=1e-3)
    assert metrics.full_psnr > 90.0
    assert metrics.edge_correlation == pytest.approx(100.0, abs=1e-3)
    assert metrics.composite_loss == pytest.approx(0.0, abs=1e-3)


def test_compute_deterministic_metrics_drift() -> None:
    """Metrics should accurately capture known pixel perturbations."""
    img1 = Image.new("RGBA", (1024, 1024), (20, 30, 40, 255))
    img2 = Image.new("RGBA", (1024, 1024), (40, 50, 60, 255))

    metrics = compute_deterministic_metrics(img1, img2)
    assert metrics.full_rmse > 0.0
    assert metrics.composite_loss > 0.0
    assert "tl_rmse" in metrics.to_dict()


def test_refine_engine_init(tmp_path: Path) -> None:
    """LogoRefinementEngine initializes with expected asset paths."""
    engine = LogoRefinementEngine(repo_root=cli_base.REPO_ROOT)
    assert engine.reference_path.exists()
    assert engine.svg_path.exists()


def test_cli_refine_command() -> None:
    """CLI refine command should be executable via Typer."""
    result = runner.invoke(cli.app, ["refine", "--help"])
    assert result.exit_code == 0
    assert "deterministic refinement engine" in result.output.lower()


def test_cli_export_avatar_command() -> None:
    """CLI export-avatar command should be executable and mention rtkelly-labs."""
    import re

    result = runner.invoke(cli.app, ["export-avatar", "--help"])
    assert result.exit_code == 0
    clean_output = re.sub(r"\x1b\[[0-9;]*[a-zA-Z]", "", result.output).lower()
    assert "rtkelly-labs" in clean_output
    assert "500x500" in clean_output


def test_export_production_avatar_cuts_custom_dir(tmp_path: Path) -> None:
    """export_production_avatar_cuts should export all cuts into specified output directory."""
    engine = LogoRefinementEngine(repo_root=cli_base.REPO_ROOT)
    engine.export_production_avatar_cuts(output_dir=tmp_path)

    assert (tmp_path / "avatar-500x500.png").exists()
    assert (tmp_path / "avatar-180x180.png").exists()
    assert (tmp_path / "apple-touch-icon.png").exists()
    assert (tmp_path / "favicon-32.png").exists()
    assert (tmp_path / "favicon-16.png").exists()
    assert (tmp_path / "favicon-48.png").exists()
    assert (tmp_path / "favicon-512.png").exists()
    assert (tmp_path / "favicon.ico").exists()

    with Image.open(tmp_path / "avatar-500x500.png") as im:
        assert im.size == (500, 500)
    with Image.open(tmp_path / "avatar-180x180.png") as im:
        assert im.size == (180, 180)
