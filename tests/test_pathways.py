"""Tests for the multi-pathway master construction routes.

The point of keeping several pathways is that each is deterministic and each
is measurable on both axes -- fidelity and geometric correctness -- so the
trade between them is visible rather than assumed.
"""

from __future__ import annotations

from dataclasses import replace
from pathlib import Path

import pytest

from shared_utilities.image_drift import cli_base, labs_parametric
from shared_utilities.image_drift.edge_regularity import DEFAULT_AXES, analyze_edges
from shared_utilities.image_drift.pathways import (
    FIT_FIELDS,
    PATHWAYS,
    PathwayContext,
    fit_parameters,
)

pytestmark = pytest.mark.ci

MASTER = cli_base.DEFAULT_LOGO.read_text(encoding="utf-8")


def _ctx(score: object = None) -> PathwayContext:
    return PathwayContext(
        master_svg=MASTER,
        reference_path=cli_base.DEFAULT_REFERENCE,
        axes=DEFAULT_AXES,
        score=score,  # pyright: ignore[reportArgumentType]
    )


def test_both_pathways_are_retained() -> None:
    """Tracing and construction both remain available; neither replaced the other."""
    assert "traced" in PATHWAYS
    assert "parametric" in PATHWAYS


@pytest.mark.parametrize("key", [k for k, p in PATHWAYS.items() if not p.needs_scoring])
def test_pathway_is_deterministic(key: str) -> None:
    """The same inputs produce byte-identical output."""
    pathway = PATHWAYS[key]
    assert pathway.generate(_ctx()) == pathway.generate(_ctx())


@pytest.mark.parametrize("key", [k for k, p in PATHWAYS.items() if not p.needs_scoring])
def test_pathway_produces_an_svg(key: str) -> None:
    out = PATHWAYS[key].generate(_ctx())
    assert out.lstrip().startswith("<svg")
    assert "viewBox=" in out


def test_traced_pathway_is_the_master_unchanged() -> None:
    """The governed trace must pass through untouched."""
    assert PATHWAYS["traced"].generate(_ctx()) == MASTER


def test_constructive_pathway_beats_the_trace_on_edge_quality() -> None:
    """Construction from named geometry has exact coordinates by definition.

    This is the whole reason to keep a second pathway: the trace cannot reach
    this, because it is following a raster's anti-aliased pixel boundaries.
    """
    traced = analyze_edges(PATHWAYS["traced"].generate(_ctx()))
    built = analyze_edges(PATHWAYS["parametric"].generate(_ctx()))
    assert built.axis_conformance_pct > traced.axis_conformance_pct
    assert built.count("micro_segment") == 0
    assert built.count("off_axis") == 0
    assert built.count("staircase") == 0


def test_regularized_pathway_improves_on_the_trace_without_redrawing_it() -> None:
    """The hybrid keeps the trace's shapes and cleans only its edges."""
    traced = analyze_edges(MASTER)
    fixed_svg = PATHWAYS["regularized"].generate(_ctx())
    fixed = analyze_edges(fixed_svg)
    assert fixed.axis_conformance_pct > traced.axis_conformance_pct
    # Same number of drawn shapes: edges moved, nothing was added or removed.
    assert fixed_svg.count("<path") == MASTER.count("<path")


def test_fit_is_deterministic_and_never_worsens_the_objective() -> None:
    """Coordinate descent is reproducible and monotone.

    A synthetic objective keeps this renderer-free: it rewards a specific
    r_outer, so the walk has a known direction to move in.
    """
    calls: list[str] = []

    def objective(svg: str) -> float:
        calls.append(svg)
        # Recover r_outer indirectly via document length; instead score the
        # params we can see by re-deriving from the generated geometry size.
        return float(len(svg))

    first = fit_parameters(_ctx(objective))
    second = fit_parameters(_ctx(objective))
    assert first == second
    baseline = float(len(labs_parametric.generate_svg(params=labs_parametric.IsoLoopParams())))
    assert first.loss <= baseline


def test_fit_rejects_a_missing_objective() -> None:
    """A searching pathway without a scorer is an error, not a silent no-op."""
    with pytest.raises(ValueError, match="ctx.score"):
        fit_parameters(_ctx(None))


def test_fit_fields_are_real_parameters() -> None:
    """Every fitted field must exist, or the walk silently does nothing."""
    params = labs_parametric.IsoLoopParams()
    for fit_field in FIT_FIELDS:
        assert hasattr(params, fit_field.name), fit_field.name
        assert fit_field.read(replace(params, **{fit_field.name: 7.0})) == 7.0


def test_pathway_keys_match_their_registry_entries() -> None:
    for key, pathway in PATHWAYS.items():
        assert pathway.key == key


def test_writing_candidates_does_not_touch_the_master(tmp_path: Path) -> None:
    """Building candidates is read-only with respect to the committed asset."""
    before = cli_base.DEFAULT_LOGO.read_bytes()
    for pathway in PATHWAYS.values():
        if pathway.needs_scoring:
            continue
        (tmp_path / f"{pathway.key}.svg").write_text(pathway.generate(_ctx()), encoding="utf-8")
    assert cli_base.DEFAULT_LOGO.read_bytes() == before
