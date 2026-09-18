"""Unit and parameterized integration tests for the vectorization benchmark archetypes."""

from __future__ import annotations

from pathlib import Path

import pytest

from shared_utilities.image_drift.benchmarks import (
    ARCHETYPES,
    BenchmarkArchetype,
    generate_benchmark_assets,
)
from shared_utilities.image_drift.bidirectional import (
    run_bidirectional_verification,
)
from shared_utilities.image_drift.imaging import chromium_available

pytestmark = pytest.mark.ci


@pytest.mark.parametrize("archetype", ARCHETYPES, ids=lambda a: a.id)
def test_archetype_svg_generation(archetype: BenchmarkArchetype) -> None:
    """Each archetype generator must produce valid SVG markup with 1000x1000 viewBox."""
    svg_content = archetype.svg_generator()
    assert svg_content.startswith("<svg")
    assert 'viewBox="0 0 1000 1000"' in svg_content
    assert "</svg>" in svg_content
    assert f'id="{archetype.id[3:]}"' in svg_content or f'id="{archetype.id}"' in svg_content or "g id=" in svg_content


def test_generate_benchmark_assets_dry_run(tmp_path: Path) -> None:
    """generate_benchmark_assets without rendering should generate all 5 SVGs."""
    results = generate_benchmark_assets(output_dir=tmp_path, render=False)
    assert len(results) == len(ARCHETYPES)
    for arch in ARCHETYPES:
        svg_file = tmp_path / arch.svg_filename
        assert svg_file.is_file()
        assert svg_file.stat().st_size > 0


@pytest.mark.skipif(not chromium_available(), reason="Chromium required for archetype visual verification")
@pytest.mark.parametrize("archetype", ARCHETYPES, ids=lambda a: a.id)
def test_archetype_forward_fidelity(archetype: BenchmarkArchetype, tmp_path: Path) -> None:
    """Forward rendering of each canonical archetype SVG against reference PNG must meet fidelity targets."""
    assets_dir = Path("assets/testing")
    ref_png = assets_dir / archetype.png_filename
    svg_file = assets_dir / archetype.svg_filename

    assert ref_png.is_file(), f"Reference PNG {ref_png} does not exist"
    assert svg_file.is_file(), f"Target SVG {svg_file} does not exist"

    out_sheet = tmp_path / f"{archetype.id}_diag.png"
    report = run_bidirectional_verification(
        reference_path=ref_png,
        svg_path=svg_file,
        output_sheet_path=out_sheet,
        scales=(500,),
        scratch_dir=tmp_path / "scratch",
    )

    # Verify forward metric meets archetype target with reasonable margin
    assert report.forward.ssim >= (archetype.target_ssim / 100.0) - 0.02, (
        f"{archetype.id} SSIM {report.forward.ssim:.4f} below target {archetype.target_ssim / 100.0:.4f}"
    )
    assert report.forward.rmse_pct <= archetype.target_rmse_pct + 1.0, (
        f"{archetype.id} RMSE {report.forward.rmse_pct:.2f}% above target {archetype.target_rmse_pct:.2f}%"
    )
    assert out_sheet.exists()
