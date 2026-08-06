"""Drift scoring, independent of the CLI and the templates.

Kept separate from `imaging` so a script can compose comparison sheets without
pulling in numpy, and score without pulling in Playwright.
"""

# numpy's ndarray is generic and PIL ships no stubs for the parts used here;
# suppress only the resulting inference rules, and only in this module.
# pyright: reportMissingTypeStubs=false, reportUnknownMemberType=false
# pyright: reportUnknownArgumentType=false, reportUnknownVariableType=false

from __future__ import annotations

from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import numpy as np
from PIL import Image

from shared_utilities.image_drift.imaging import NORMALISED_SIZE, load_normalised

# How much of the composite comes from the full frame versus the mean of the
# feature regions. Full-frame RMSE alone is dominated by the large flat areas,
# so small features cannot move it — which is what made candidate ranking
# meaningless before the split.
FRAME_WEIGHT = 0.5

# Composite scores closer together than this (percentage points) are a tie, not
# a ranking.
TIE_THRESHOLD_PCT = 0.5

GRID_SIZE = 5


@dataclass(frozen=True)
class GridCell:
    """Mean absolute error over one cell of the spatial grid."""

    row: int
    column: int
    error: float
    bounds: tuple[int, int, int, int]


@dataclass(frozen=True)
class DriftResult:
    """Outcome of comparing one render against the reference."""

    rmse_pct: float
    grid: list[GridCell] = field(default_factory=list)

    @property
    def worst_cells(self) -> list[GridCell]:
        return sorted(self.grid, key=lambda cell: cell.error, reverse=True)


@dataclass(frozen=True)
class CandidateScore:
    """Composite score plus the parts it was built from."""

    composite_pct: float
    full_frame_pct: float
    per_feature_pct: dict[str, float]


def _as_array(image: Image.Image) -> np.ndarray[Any, Any]:
    return np.array(image, dtype=np.float32)


def compute_drift(
    reference_path: Path,
    render_path: Path,
    diff_output_path: Path | None = None,
    crop_bbox: tuple[int, int, int, int] | None = None,
) -> DriftResult:
    """Pixel-by-pixel RMSE plus a spatial error grid.

    A diff heatmap is written only when `diff_output_path` is given, so callers
    cannot leave stray artefacts in the working directory by accident.
    """
    reference = load_normalised(reference_path, NORMALISED_SIZE)
    render = load_normalised(render_path, NORMALISED_SIZE)
    if crop_bbox:
        reference = reference.crop(crop_bbox)
        render = render.crop(crop_bbox)

    arr_ref, arr_render = _as_array(reference), _as_array(render)
    abs_diff = np.abs(arr_ref - arr_render)
    mean_diff = np.mean(abs_diff, axis=2)
    rmse_pct = float(np.sqrt(np.mean(abs_diff**2)) / 255.0 * 100.0)

    height, width, _ = arr_ref.shape
    cell_h, cell_w = max(1, height // GRID_SIZE), max(1, width // GRID_SIZE)
    grid: list[GridCell] = []
    for row in range(GRID_SIZE):
        for column in range(GRID_SIZE):
            r0, r1 = row * cell_h, min(height, (row + 1) * cell_h)
            c0, c1 = column * cell_w, min(width, (column + 1) * cell_w)
            if r0 < r1 and c0 < c1:
                grid.append(
                    GridCell(
                        row=row,
                        column=column,
                        error=float(np.mean(mean_diff[r0:r1, c0:c1])),
                        bounds=(r0, r1, c0, c1),
                    )
                )

    if diff_output_path:
        visual = np.zeros((height, width, 3), dtype=np.uint8)
        visual[:, :, 0] = np.clip(mean_diff * 3, 0, 255).astype(np.uint8)
        visual[:, :, 1] = (arr_render[:, :, 1] * 0.3).astype(np.uint8)
        visual[:, :, 2] = (arr_render[:, :, 2] * 0.3).astype(np.uint8)
        diff_output_path.parent.mkdir(parents=True, exist_ok=True)
        Image.fromarray(visual).save(diff_output_path)

    return DriftResult(rmse_pct=rmse_pct, grid=grid)


def score_candidate(
    reference_path: Path,
    render_path: Path,
    feature_boxes: dict[str, tuple[int, int, int, int]],
) -> CandidateScore:
    """Weighted composite of full-frame drift and per-feature drift."""
    full = compute_drift(reference_path, render_path).rmse_pct
    per_feature = {
        key: compute_drift(reference_path, render_path, crop_bbox=box).rmse_pct for key, box in feature_boxes.items()
    }
    if per_feature:
        feature_mean = sum(per_feature.values()) / len(per_feature)
        composite = FRAME_WEIGHT * full + (1.0 - FRAME_WEIGHT) * feature_mean
    else:
        composite = full
    return CandidateScore(composite_pct=composite, full_frame_pct=full, per_feature_pct=per_feature)


def is_tie(scores: list[float], threshold: float = TIE_THRESHOLD_PCT) -> tuple[bool, float]:
    """Whether a set of composites is too close to rank.

    Returns:
        (tied, spread).
    """
    if not scores:
        return True, 0.0
    spread = max(scores) - min(scores)
    return spread < threshold, spread
