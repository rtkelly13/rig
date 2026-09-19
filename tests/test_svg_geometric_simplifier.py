"""Tests for Geometric SVG Decimation (Shapely + Bézier Decimation)."""

from __future__ import annotations

import pytest

from shared_utilities.image_drift.simplifier.geometric import (
    simplify_path_geometry,
)

pytestmark = pytest.mark.ci


def test_polyline_closed_polygon_decimation() -> None:
    # A rectangle with redundant intermediate collinear points
    # (0,0) -> (50,0) [redundant] -> (100,0) -> (100,100) -> (0,100) -> Z
    d = "M 0 0 L 50 0 L 100 0 L 100 100 L 0 100 Z"
    simplified = simplify_path_geometry(d, tolerance=1.0)
    # The redundant (50, 0) should be pruned by Douglas-Peucker
    assert "50" not in simplified
    assert simplified.startswith("M")
    assert simplified.endswith("Z")


def test_open_stroke_never_forces_z() -> None:
    # Open zigzag line with a redundant point
    # (0,0) -> (25, 25) [redundant] -> (50, 50) -> (100, 0)
    d = "M 0 0 L 25 25 L 50 50 L 100 0"
    simplified = simplify_path_geometry(d, tolerance=0.5)
    # Open stroke must NOT terminate with Z
    assert not simplified.endswith("Z")
    assert not simplified.endswith("z")
    # Redundant collinear midpoint (25, 25) should be removed
    assert "25" not in simplified


def test_bezier_curve_preservation() -> None:
    # A true smooth cubic curve must retain 'C' command and control points
    d = "M 0 0 C 10 50, 40 50, 50 0 Z"
    simplified = simplify_path_geometry(d, tolerance=0.5)
    assert "C" in simplified
    assert simplified.endswith("Z")


def test_near_linear_bezier_collapsed_to_line() -> None:
    # A flat cubic bezier whose control points lie directly on the baseline (0,0) -> (100,0)
    d = "M 0 0 C 33 0, 66 0, 100 0 Z"
    simplified = simplify_path_geometry(d, tolerance=0.5)
    # Near-linear cubic should collapse to L
    assert "C" not in simplified
    assert "L" in simplified or "Z" in simplified
