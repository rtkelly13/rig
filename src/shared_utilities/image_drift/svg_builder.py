"""Modular SVG Builder Engine powered by `svgwrite`.

Reconstructs `icon.jpg` as a fully deterministic vector logo. Geometry is
derived from measurements taken off the reference normalised to 500x500:

* stroke centreline fitted per edge (cool-hued pixels only, rms < 0.5px) gives a
  perpendicular of ~161 and so `FRAME_RADIUS` ~186.2. Measuring the *glow* instead
  reads ~188, because the bloom extends outward past the stroke.
* wood mask spanning x 100..399, y 80..423 -> `WOOD_RADIUS` ~173
* frame node measured at (330, 114), projected onto the frame edge so it sits
  exactly on the line rather than floating beside it

Layer order:

1. Dark slate card, then a solid dark hexagon base under the tiling.
2. Rhombille 60/120-degree tiling (the chosen house look), clipped to the
   hexagon, with circuit traces running parallel to the seam directions.
3. Glowing hexagon frame line with an outward socket notch centred on the
   frame node.
4. Circuit network stroked directly with the global gradient -- no SVG
   `<mask>`, so Cairo/librsvg-based rasterisers match browsers.
5. Developer emblems drawn as explicit stroke geometry rather than `<text>`,
   so output never depends on a font being installed.

A `herringbone` tiling is also available for candidate comparison.
"""
# svgwrite ships no type stubs, so every element it constructs is Unknown to
# pyright. Suppress only the resulting inference rules, and only in this module.
# pyright: reportMissingTypeStubs=false, reportUnknownMemberType=false
# pyright: reportUnknownArgumentType=false, reportUnknownVariableType=false

from __future__ import annotations

import math
from collections.abc import Sequence
from dataclasses import dataclass
from pathlib import Path

import svgwrite
from svgwrite.container import Group

# ---------------------------------------------------------------------------
# Measured canvas constants
# ---------------------------------------------------------------------------

CANVAS = 500
HEX_CENTER = (250.0, 250.0)
FRAME_RADIUS = 186.2
WOOD_RADIUS = 173.0

# Radius the original circuit coordinates below were authored against. Paths
# are scaled by WOOD_RADIUS / LEGACY_WOOD_RADIUS so they stay locked to the
# tiling when the measured radius changes.
LEGACY_WOOD_RADIUS = 182.0

# Where the reference's upper-right frame node reads on the 500x500 grid. The
# drawn node is this point projected onto the frame edge.
MEASURED_FRAME_NODE = (330.0, 114.0)

# Ring radius as a multiple of the dot radius it encircles.
NOTCH_RING_RATIO = 2.0

# Radius of the commit dot the socket ring encircles.
FRAME_NODE_RADIUS = 6.5

# Stroke weights measured off the reference at 500x500 by isolating cool-hued
# stroke cores (blue-dominant, so the warm tiling is excluded) and taking the
# median run length across scanlines. The outer frame really is much lighter
# than the interior traces -- that contrast is most of the neon look.
FRAME_LINE_WIDTH = 3.0
TRACE_WIDTH = 5.0

# Commit dots scale with the thinner traces so they stay proportional.
NODE_RADIUS_SCALE = 0.85

# Width of the dark cut separating every commit dot and trace from the tiling.
# One constant so the edging reads as uniform rather than incidental.
DOT_NOTCH_WIDTH = 3.0

# The socket dot sits inside its ring, so it gets a tighter cut -- at the shared
# width its halo would touch the ring and the two would read as one blob.
SOCKET_HALO_WIDTH = 2.0

# Card inset. Equal on all four sides so the card is square and its centre
# coincides with the hexagon's; it was 436x430 at (32, 33), putting the artwork
# 2px above centre and breaking any square crop.
CARD_INSET = 32.0

SEAM_COLOUR = "#160d07"
CARD_FILL = "#1d222d"
HEX_BASE_FILL = "#121620"
BEVEL_COLOUR = "#1e140c"

DEFAULT_VARIANT = "columns"

LOGO_TITLE = "Parquet.SourceGenerator"
LOGO_DESC = (
    "Five interlocking columns in a cyan-to-violet gradient, their joints "
    "staggered like a parquet bond, with an emitter dot above the centre column."
)

# svgwrite hard-codes these on the root element; none is used by this document.
_UNUSED_ROOT_ATTRIBUTES = (
    ' xmlns:ev="http://www.w3.org/2001/xml-events"',
    ' xmlns:xlink="http://www.w3.org/1999/xlink"',
    ' baseProfile="full"',
)


def strip_unused_root_attributes(path: Path) -> None:
    """Remove namespace declarations svgwrite emits but this document never uses.

    Applied to the root tag only, as an exact-string removal, so it cannot touch
    document content.
    """
    text = path.read_text(encoding="utf-8")
    # Locate the <svg ...> tag itself; partitioning on the first ">" would land
    # on the XML declaration instead.
    start = text.find("<svg")
    end = text.find(">", start)
    if start < 0 or end < 0:
        return
    root = text[start:end]
    for attribute in _UNUSED_ROOT_ATTRIBUTES:
        root = root.replace(attribute, "")
    path.write_text(text[:start] + root + text[end:], encoding="utf-8")


# ---------------------------------------------------------------------------
# Geometry helpers
# ---------------------------------------------------------------------------


def hexagon_vertices(radius: float, center: tuple[float, float] = HEX_CENTER) -> list[tuple[float, float]]:
    """Pointy-top hexagon vertices, starting at the top and running clockwise."""
    cx, cy = center
    return [
        (
            round(cx + radius * math.cos(math.radians(60 * i - 90)), 3),
            round(cy + radius * math.sin(math.radians(60 * i - 90)), 3),
        )
        for i in range(6)
    ]


def _project_onto_segment(
    point: tuple[float, float],
    start: tuple[float, float],
    end: tuple[float, float],
) -> tuple[tuple[float, float], float]:
    """Project `point` onto the segment `start`->`end`.

    Returns:
        (projected_point, distance_along_segment).
    """
    dx, dy = end[0] - start[0], end[1] - start[1]
    length = math.hypot(dx, dy)
    ux, uy = dx / length, dy / length
    t = (point[0] - start[0]) * ux + (point[1] - start[1]) * uy
    t = max(0.0, min(length, t))
    return (start[0] + ux * t, start[1] + uy * t), t


def frame_node_position(
    radius: float = FRAME_RADIUS, measured: tuple[float, float] = MEASURED_FRAME_NODE
) -> tuple[float, float]:
    """The socket node, guaranteed to lie on the frame's upper-right edge.

    The previous constant (329, 103) sat off the edge line, which is why the
    notch rendered as a lump rather than a socket seated on the frame.
    """
    verts = hexagon_vertices(radius)
    projected, _ = _project_onto_segment(measured, verts[0], verts[1])
    return (round(projected[0], 3), round(projected[1], 3))


FRAME_NODE = frame_node_position()


def scaled_circuit_point(point: tuple[float, float]) -> tuple[float, float]:
    """Rescale a legacy circuit coordinate to the measured wood radius."""
    factor = WOOD_RADIUS / LEGACY_WOOD_RADIUS
    cx, cy = HEX_CENTER
    return (
        round(cx + (point[0] - cx) * factor, 3),
        round(cy + (point[1] - cy) * factor, 3),
    )


def arc_center(
    start: tuple[float, float],
    end: tuple[float, float],
    radius: float,
    large_arc: int,
    sweep: int,
) -> tuple[float, float]:
    """Centre of the circle an SVG elliptical-arc command actually draws.

    Used to pick the sweep flag by construction instead of by trial: the ring
    is only correct when its centre lands on the commit dot.
    """
    mid = ((start[0] + end[0]) / 2.0, (start[1] + end[1]) / 2.0)
    dx, dy = end[0] - start[0], end[1] - start[1]
    chord = math.hypot(dx, dy)
    height = math.sqrt(max(0.0, radius * radius - (chord / 2.0) ** 2))
    # Perpendicular to the chord, matching the sign convention in SVG spec
    # F.6.5: the centre offset is s * h * (-dy, dx) / chord.
    perp = (-dy / chord, dx / chord)
    sign = 1.0 if large_arc != sweep else -1.0
    return (mid[0] + sign * height * perp[0], mid[1] + sign * height * perp[1])


def line_circle_intersections(
    origin: tuple[float, float],
    direction: tuple[float, float],
    centre: tuple[float, float],
    radius: float,
) -> list[float]:
    """Parameters along `origin + t * direction` where the line meets the circle.

    Returned in ascending order; empty when the line misses. `direction` need not
    be normalised, but the returned parameters are in its units.
    """
    fx, fy = origin[0] - centre[0], origin[1] - centre[1]
    dx, dy = direction
    a = dx * dx + dy * dy
    b = 2.0 * (fx * dx + fy * dy)
    c = fx * fx + fy * fy - radius * radius
    discriminant = b * b - 4.0 * a * c
    if discriminant < 0.0:
        return []
    root = math.sqrt(discriminant)
    return sorted(((-b - root) / (2.0 * a), (-b + root) / (2.0 * a)))


def frame_outline_path(radius: float, node: tuple[float, float], ring_radius: float) -> str:
    """Hexagon outline that stops exactly where it meets the socket ring.

    Built in the order the geometry actually depends on: the dot is placed first,
    the ring is a circle of `ring_radius` about it, and each straight run is then
    terminated at its true intersection with that circle -- solved, not assumed.

    Doing it by intersection rather than by stepping `ring_radius` along the edge
    matters whenever the dot is not perfectly on the line: the shortcut would put
    the two ends at different distances from the ring and the join would sit
    visibly off-centre. Every point still lies on a hexagon edge, so the outline
    cannot bow.
    """
    verts = hexagon_vertices(radius)
    top, upper_right = verts[0], verts[1]

    length = math.dist(top, upper_right)
    direction = (
        (upper_right[0] - top[0]) / length,
        (upper_right[1] - top[1]) / length,
    )

    hits = line_circle_intersections(top, direction, node, ring_radius)
    if len(hits) < 2:
        # Ring does not reach the edge: draw the hexagon unbroken.
        return "M " + " L ".join(f"{vx:g} {vy:g}" for vx, vy in [*verts, top])

    enter, leave = hits[0], hits[-1]
    before = (top[0] + direction[0] * enter, top[1] + direction[1] * enter)
    after = (top[0] + direction[0] * leave, top[1] + direction[1] * leave)

    # One open subpath: resume after the gap, run the whole way round, stop
    # just before it.
    points = [after, *verts[1:], top, before]
    return "M " + " L ".join(f"{px:g} {py:g}" for px, py in points)


def dome_path(
    node: tuple[float, float],
    ring_radius: float,
    line_origin: tuple[float, float],
    line_direction: tuple[float, float],
    outward: tuple[float, float],
) -> str:
    """Arch over a dot, stopping exactly where it meets a straight line.

    The dot sits on the line, so the line crosses the circle at two
    diametrically opposite points. The notch is the half on the `outward` side,
    terminating at both crossings -- it must not continue round the other side,
    which would close the shape off and leave any feeder trace crossing its own
    ring.

    Emitted as two quarter arcs via the apex rather than one semicircle: a
    180-degree arc has radius exactly equal to half its chord, the degenerate
    case renderers disagree about. Two quarters have chord `r * sqrt(2)`, safely
    inside the diameter, and describe the identical curve.
    """
    hits = line_circle_intersections(line_origin, line_direction, node, ring_radius)
    if len(hits) < 2:
        return ""
    entry = (
        line_origin[0] + line_direction[0] * hits[0],
        line_origin[1] + line_direction[1] * hits[0],
    )
    leave = (
        line_origin[0] + line_direction[0] * hits[-1],
        line_origin[1] + line_direction[1] * hits[-1],
    )
    apex = (node[0] + outward[0] * ring_radius, node[1] + outward[1] * ring_radius)

    def quarter(start: tuple[float, float], end: tuple[float, float]) -> str:
        sweep = next(
            candidate
            for candidate in (1, 0)
            if math.dist(arc_center(start, end, ring_radius, 0, candidate), node) < 0.01
        )
        return f"A {ring_radius:g} {ring_radius:g} 0 0 {sweep} {end[0]:g} {end[1]:g}"

    return f"M {entry[0]:g} {entry[1]:g} {quarter(entry, apex)} {quarter(apex, leave)}"


def socket_dome_path(radius: float, node: tuple[float, float], ring_radius: float) -> str:
    """The hexagon frame's socket dome: `dome_path` along the upper-right edge."""
    verts = hexagon_vertices(radius)
    top, upper_right = verts[0], verts[1]
    length = math.dist(top, upper_right)
    direction = ((upper_right[0] - top[0]) / length, (upper_right[1] - top[1]) / length)

    # Normal pointing away from the hexagon centre.
    outward = (-direction[1], direction[0])
    if outward[0] * (node[0] - HEX_CENTER[0]) + outward[1] * (node[1] - HEX_CENTER[1]) < 0:
        outward = (direction[1], -direction[0])
    return dome_path(node, ring_radius, top, direction, outward)


# ---------------------------------------------------------------------------
# Feature Region Definition
# ---------------------------------------------------------------------------


@dataclass(frozen=True)
class FeatureRegion:
    """An axis-aligned crop region on the 500x500 normalised canvas.

    Both images are normalised to 500x500 before cropping, and the builder
    places every feature at its measured reference location, so one shared box
    is correct for both. The reference-only override exists for the rare case
    where the vector interpretation is deliberately offset.

    Attributes:
        key: Machine-readable identifier used as a dict key.
        label: Human-readable plain-text label shown in the preview HTML.
            Not pre-escaped -- the template escapes it.
        x0, y0, x1, y1: Crop box applied to both reference and target.
        ref_x0, ref_y0, ref_x1, ref_y1: Optional reference-only override; left
            at zero, `ref_bbox` falls back to the shared box.
    """

    key: str
    label: str
    x0: int
    y0: int
    x1: int
    y1: int
    ref_x0: int = 0
    ref_y0: int = 0
    ref_x1: int = 0
    ref_y1: int = 0

    @property
    def bbox(self) -> tuple[int, int, int, int]:
        """PIL-compatible target SVG crop box."""
        return (self.x0, self.y0, self.x1, self.y1)

    @property
    def ref_bbox(self) -> tuple[int, int, int, int]:
        """PIL-compatible reference image crop box."""
        if self.ref_x1 > self.ref_x0:
            return (self.ref_x0, self.ref_y0, self.ref_x1, self.ref_y1)
        return self.bbox

    @property
    def has_ref_override(self) -> bool:
        """True when this region crops the reference at a different location."""
        return self.ref_x1 > self.ref_x0


# Boxes measured off icon.jpg normalised to 500x500, shared between reference
# and target so the preview matrix compares like with like.
FEATURE_REGIONS: list[FeatureRegion] = [
    FeatureRegion(key="socket_void", label="Socket Void & Island Dot", x0=208, y0=110, x1=292, y1=210),
    FeatureRegion(key="bond_seam", label="Staggered Bond Slots", x0=128, y0=200, x1=372, y1=300),
    FeatureRegion(key="left_column", label="Left Column", x0=120, y0=112, x1=222, y1=362),
    FeatureRegion(key="footer_bar", label="Footer Bar", x0=118, y0=352, x1=382, y1=394),
]


# ---------------------------------------------------------------------------
# Wood palettes: (light face, mid face, dark face), each a gradient stop pair
# ---------------------------------------------------------------------------

TONES: dict[str, tuple[tuple[str, str], tuple[str, str], tuple[str, str]]] = {
    "warm": (("#f2ddc0", "#e3c39a"), ("#dfb98c", "#c99f6c"), ("#c49a68", "#a87f4c")),
    "amber": (("#e2af7b", "#ce9b66"), ("#c9955f", "#b4763f"), ("#a97741", "#8b5a28")),
}


# ---------------------------------------------------------------------------
# Candidate Variant Definitions for Wave Generation
# ---------------------------------------------------------------------------
#
# Variants vary *structural* parameters -- tiling family, cell size, wood tone
# -- because those move enough pixels for the drift metric to discriminate.
# The earlier set differed only in node radius and feeder routing, a few
# hundred pixels out of 250,000, so ranking them was reading noise.

# Style knobs every variant may override. Kept as data rather than as separate
# copies of the builder: a fix like the gradientUnits bug or the arc-sweep sign
# then lands once, for every experiment, instead of N times with drift between
# them. Structurally different experiments belong in their own module via the
# CLI's --builder-module instead.
STYLE_DEFAULTS: dict[str, float] = {
    "frame_width": FRAME_LINE_WIDTH,
    "trace_width": TRACE_WIDTH,
    "ring_ratio": NOTCH_RING_RATIO,
    "node_scale": NODE_RADIUS_SCALE,
    "glow_wide": 6.0,
    "glow_tight": 2.0,
    # 0 drops the emblems and thins the network to its trunk. Below about 48px
    # the emblems are smudges and the full circuit is mud, so a favicon needs
    # fewer, heavier marks rather than the same drawing shrunk.
    "show_emblems": 1.0,
    "trunk_only": 0.0,
    # Structural toggles, so a proposal is a parameter set rather than a fork.
    "show_circuit": 1.0,
    "show_frame": 1.0,
    "flat_faces": 0.0,
    # Column mark: fewer, fatter columns survive small sizes; five merge into a
    # single block below about 24px.
    "column_count": 3.0,
    "column_segment": 56.0,
    "column_gap": 26.0,
    "show_footer": 1.0,
}


def variant_style(config: dict[str, object]) -> dict[str, float]:
    """Merge a variant's style overrides over the defaults."""
    style = dict(STYLE_DEFAULTS)
    overrides = config.get("style")
    if isinstance(overrides, dict):
        style.update({key: float(value) for key, value in overrides.items()})
    return style


VARIANTS: dict[str, dict[str, object]] = {
    "favicon": {
        "name": "Favicon",
        "description": (
            "Small-size cut: three fat columns and a heavier emitter, so the mark "
            "still separates at 16-32px where five columns merge."
        ),
        "mark": "columns",
        "tiling": "rhombille",
        "cell": 52.3,
        "tone": "warm",
        "style": {
            "column_gap": 30.0,
            "column_segment": 86.0,
            "trace_width": 9.0,
            "glow_wide": 4.0,
            "glow_tight": 1.5,
        },
    },
    "columns": {
        "name": "Direction A: Interlocking Columns",
        "description": (
            "Columnar - the Parquet property - with a progressive parquet bond "
            "and an emitter dot above the centre column."
        ),
        "mark": "columns",
        "tiling": "rhombille",
        "cell": 52.3,
        "tone": "warm",
        "style": {"glow_wide": 7.0, "glow_tight": 2.0},
    },
}


# ---------------------------------------------------------------------------
# Tiling generators
# ---------------------------------------------------------------------------


def hexagon_half_planes(radius: float) -> list[tuple[float, float, tuple[float, float]]]:
    """Outward half-plane normals for the clip hexagon, one per edge."""
    verts = hexagon_vertices(radius)
    cx, cy = HEX_CENTER
    planes: list[tuple[float, float, tuple[float, float]]] = []
    for index in range(6):
        a, b = verts[index], verts[(index + 1) % 6]
        nx, ny = -(b[1] - a[1]), b[0] - a[0]
        # Orient outward: the centre must land on the negative side.
        if nx * (cx - a[0]) + ny * (cy - a[1]) > 0:
            nx, ny = -nx, -ny
        planes.append((nx, ny, a))
    return planes


def touches_hexagon(
    points: Sequence[tuple[float, float]],
    planes: list[tuple[float, float, tuple[float, float]]],
    slack: float = 2.0,
) -> bool:
    """Whether a convex face might overlap the clip hexagon.

    Uses the hexagon's edge normals as separating axes. A face is discarded only
    when every one of its vertices sits outside a single edge, which can never
    be true of a face that overlaps -- so this errs toward keeping faces and can
    never change the rendered result. `slack` retains faces whose seam stroke
    reaches inside even though their fill does not.

    Culling matters: without it four fifths of the emitted geometry is invisible
    but still parsed by every consumer.
    """
    for nx, ny, (ax, ay) in planes:
        scale = math.hypot(nx, ny)
        if all((nx * (px - ax) + ny * (py - ay)) / scale > slack for px, py in points):
            return False
    return True


def rhombille_faces(cell: float, radius: float) -> list[tuple[list[tuple[float, float]], int]]:
    """Rhombille 60/120 tiling: three rhombus faces per hexagonal cell.

    Returns:
        Tuples of (polygon_points, face_index) where face_index 0/1/2 selects
        the light/mid/dark wood gradient.
    """
    cx, cy = HEX_CENTER
    rings = int(math.ceil(radius / cell)) + 1

    def cell_vertices(hx: float, hy: float) -> list[tuple[float, float]]:
        return [
            (
                hx + cell * math.cos(math.radians(60 * i - 30)),
                hy + cell * math.sin(math.radians(60 * i - 30)),
            )
            for i in range(6)
        ]

    planes = hexagon_half_planes(radius)
    faces: list[tuple[list[tuple[float, float]], int]] = []
    for q in range(-rings, rings + 1):
        lo = max(-rings, -q - rings)
        hi = min(rings, -q + rings)
        for r in range(lo, hi + 1):
            hx = cx + cell * math.sqrt(3) * (q + r / 2.0)
            hy = cy + cell * 1.5 * r
            verts = cell_vertices(hx, hy)
            center = (hx, hy)
            for face_index, (first, second, third) in enumerate(
                ((verts[0], verts[1], verts[2]), (verts[2], verts[3], verts[4]), (verts[4], verts[5], verts[0]))
            ):
                points = [center, first, second, third]
                if touches_hexagon(points, planes):
                    faces.append((points, face_index))
    return faces


def herringbone_planks(cell: float, radius: float) -> list[tuple[float, float, float, float, int]]:
    """45-degree herringbone plank layout, as 2:1 planks on a `cell` lattice.

    Uses the classic domino colouring: cell (i, j) with (i - j) mod 4 == 0
    starts a horizontal plank and == 3 starts a vertical one. Each lattice
    cell is then covered exactly once, so planks tile with no gaps or overlap.
    Callers rotate the result 45 degrees to get the diagonal weave.

    Returns:
        Tuples of (x, y, w, h, face_index) in unrotated pattern space.
    """
    cx, cy = HEX_CENTER
    # Cover the circumscribed circle, enlarged so the 45-degree rotation
    # cannot expose a bare corner.
    reach = radius * math.sqrt(2) + 2 * cell
    steps = int(math.ceil(reach / cell))

    planes = hexagon_half_planes(radius)
    planks: list[tuple[float, float, float, float, int]] = []
    for i in range(-steps, steps + 1):
        for j in range(-steps, steps + 1):
            phase = (i - j) % 4
            if phase not in (0, 3):
                continue
            x = cx + i * cell
            y = cy + j * cell
            width, height, face = (2 * cell, cell, 0) if phase == 0 else (cell, 2 * cell, 2)
            corners = [
                (x, y),
                (x + width, y),
                (x + width, y + height),
                (x, y + height),
            ]
            # Planks are laid out then rotated 45 degrees, so test the rotated
            # corners against the clip.
            rotated = [_rotate_about_centre(corner, 45.0) for corner in corners]
            if touches_hexagon(rotated, planes):
                planks.append((x, y, width, height, face))
    return planks


def _rotate_about_centre(point: tuple[float, float], degrees: float) -> tuple[float, float]:
    """Rotate a point about the hexagon centre, matching the wood group transform."""
    angle = math.radians(degrees)
    cx, cy = HEX_CENTER
    dx, dy = point[0] - cx, point[1] - cy
    return (
        cx + dx * math.cos(angle) - dy * math.sin(angle),
        cy + dx * math.sin(angle) + dy * math.cos(angle),
    )


# ---------------------------------------------------------------------------
# Column mark (Direction A): interlocking columns
# ---------------------------------------------------------------------------
#
# Parquet's one unambiguous property is that it is *columnar*. Equal-height
# columns whose segment joints alternate read as columns and as an interlocking
# floor at the same time -- the format and the pun -- without the bar-chart
# connotation that varying heights would add.

COLUMN_BOX = (128.0, 120.0, 372.0, 352.0)
COLUMN_COUNT = 3
COLUMN_GAP = 26.0
COLUMN_SEGMENT = 46.0
COLUMN_SEGMENT_GAP = 14.0

# Slot cutouts: the bond joints are voids inside each column rather than gaps
# between stacked blocks. Negative space survives downscaling better than added
# elements do, and it keeps the columns reading as single solid objects.
COLUMN_CORNER = 7.0

# Commit-graph geometry. Tips sit this far below the top of the columns, so each
# node reads as terminating inside its own section rather than escaping it.
COLUMN_TIP_INSET = 26.0
COLUMN_TIP_RADIUS = 9.0
COLUMN_NODE_RADIUS = 7.5

# How far above the footer the first fork sits, so the trunk has a visible run
# before it branches.
COLUMN_ROOT_RUN = 34.0

# The graph is cased in the card colour before the bright trace is drawn, so it
# reads as carved through the parquet field rather than laid on top of it.
COLUMN_CHANNEL_PAD = 5.0

# A footer bar ties the columns together. Parquet files end in a footer holding
# the schema and row-group metadata, so the bar is structural, not decorative.
COLUMN_FOOTER_GAP = 12.0
COLUMN_FOOTER_HEIGHT = 14.0


def column_lanes(
    box: tuple[float, float, float, float] = COLUMN_BOX,
    count: int = COLUMN_COUNT,
    gap: float = COLUMN_GAP,
) -> list[float]:
    """Centre x of each column: the lanes the commit graph runs along."""
    x0, _, x1, _ = box
    width = (x1 - x0 - (count - 1) * gap) / count
    return [x0 + index * (width + gap) + width / 2.0 for index in range(count)]


def parquet_blocks(
    box: tuple[float, float, float, float] = COLUMN_BOX,
    count: int = COLUMN_COUNT,
    gap: float = COLUMN_GAP,
    segment: float = COLUMN_SEGMENT,
    segment_gap: float = COLUMN_SEGMENT_GAP,
) -> list[tuple[float, float, float, float, int]]:
    """Parquet sections whose negative space inverts between neighbours.

    Adjacent columns are offset by half a pitch, so where one column has a block
    its neighbour has a void and vice versa. That complementary alternation is
    what makes the field read as a laid floor rather than as a set of bars.

    Returns:
        (x, y, width, height, column_index) blocks, clipped to the box.
    """
    x0, y0, x1, y1 = box
    width = (x1 - x0 - (count - 1) * gap) / count
    pitch = segment + segment_gap

    blocks: list[tuple[float, float, float, float, int]] = []
    for index in range(count):
        x = x0 + index * (width + gap)
        edge = y0 - (pitch / 2.0 if index % 2 else 0.0)
        while edge < y1:
            top = max(edge, y0)
            bottom = min(edge + segment, y1)
            if bottom - top > 4.0:
                blocks.append((x, top, width, bottom - top, index))
            edge += pitch
    return blocks


def column_footer(
    box: tuple[float, float, float, float] = COLUMN_BOX,
) -> tuple[float, float, float, float]:
    """The footer bar beneath the columns: (x, y, width, height).

    Parquet files end in a footer holding the schema and row-group metadata, so
    the bar is structural. The commit trunk rises out of it.
    """
    x0, _, x1, y1 = box
    return (x0, y1 + COLUMN_FOOTER_GAP, x1 - x0, COLUMN_FOOTER_HEIGHT)


def fork_graph(
    box: tuple[float, float, float, float] = COLUMN_BOX,
    count: int = COLUMN_COUNT,
    gap: float = COLUMN_GAP,
) -> tuple[list[list[tuple[float, float]]], list[tuple[float, float, float]]]:
    """A commit graph forking out of the bottom-left, one tip per lane.

    The trunk rises from the footer in the leftmost lane. Branches *cascade*:
    each one leaves the previous branch at the point where that branch turned
    vertical, climbs one lane to the right at 45 degrees, then runs up to its own
    tip. Every lane therefore ends in its own node, and the whole structure
    descends from a single root at bottom left.

    Cascading matters. Forking every branch off a fixed height in its
    left-hand neighbour puts the later forks at a point where that neighbour has
    no line yet, and the branch appears to start in mid-air.

    Returns:
        (polyline paths, (x, y, radius) nodes).
    """
    lanes = column_lanes(box, count, gap)
    _, y0, _, y1 = box
    footer_top = y1 + COLUMN_FOOTER_GAP
    top = y0 + COLUMN_TIP_INSET

    # Every diagonal rises by one lane spacing, so the first fork has to sit high
    # enough above the tips for the whole cascade to fit.
    run = lanes[1] - lanes[0] if len(lanes) > 1 else 0.0
    first_fork_y = min(footer_top - COLUMN_ROOT_RUN, top + run * (len(lanes) - 1))

    root = (lanes[0], footer_top)
    paths: list[list[tuple[float, float]]] = [[root, (lanes[0], top)]]
    nodes: list[tuple[float, float, float]] = [
        (root[0], root[1], COLUMN_NODE_RADIUS),
        (lanes[0], top, COLUMN_TIP_RADIUS),
    ]

    fork = (lanes[0], first_fork_y)
    for index in range(1, len(lanes)):
        turn = (lanes[index], fork[1] - run)
        branch = [fork, turn]
        if turn[1] - top > 1.0:
            branch.append((lanes[index], top))
        paths.append(branch)
        nodes.append((fork[0], fork[1], COLUMN_NODE_RADIUS))
        nodes.append((lanes[index], top, COLUMN_TIP_RADIUS))
        # The next branch leaves from this one's turn, where it is already drawn.
        fork = turn
    return paths, nodes


def prepare_document(
    output_path: Path,
    width: int,
    height: int,
    style: dict[str, float],
    faces: tuple[tuple[str, str], tuple[str, str], tuple[str, str]],
    desc: str = LOGO_DESC,
) -> svgwrite.Drawing:
    """Create the document, its gradients, glow filter and card.

    Shared by every mark so the accessible root element, the global
    gradients and the glow filter are defined once rather than per builder.
    """
    output_path.parent.mkdir(parents=True, exist_ok=True)
    # debug=False disables svgwrite's SVG 1.1 attribute whitelist, which rejects
    # the ARIA attributes a logo needs.
    dwg = svgwrite.Drawing(
        filename=str(output_path),
        size=(f"{width}px", f"{height}px"),
        viewBox=f"0 0 {width} {height}",
        debug=False,
    )
    dwg.set_desc(title=LOGO_TITLE, desc=desc)
    dwg.attribs["role"] = "img"
    dwg.attribs["aria-label"] = LOGO_TITLE
    # No fixed pixel size: the viewBox carries the aspect ratio, and callers size
    # it with CSS or an img width. Hard-coded width/height fights both.
    dwg.attribs.pop("width", None)
    dwg.attribs.pop("height", None)
    defs = dwg.defs

    for index, (stop_a, stop_b) in enumerate(faces):
        grad = dwg.linearGradient(id=f"wood-face-{index}", x1="0%", y1="0%", x2="100%", y2="100%")
        grad.add_stop_color(offset="0%", color=stop_a)
        grad.add_stop_color(offset="100%", color=stop_b)
        defs.add(grad)

    # userSpaceOnUse makes this one gradient spanning the whole canvas, as in the
    # reference. With the default objectBoundingBox units every trace would get
    # its own private cyan-to-magenta ramp, and a vertical trace -- zero
    # bounding-box width -- degenerates to a flat dark stroke.
    circuit_grad = dwg.linearGradient(id="circuit-global-grad", start=(0, 0), end=(CANVAS, CANVAS))
    # Set directly: svgwrite drops `gradientUnits` when passed as a constructor
    # keyword.
    circuit_grad["gradientUnits"] = "userSpaceOnUse"
    # The reference holds pure cyan flat to roughly 45% of the diagonal, swings
    # ~72 degrees of hue within the next 13%, then plateaus in violet. Evenly
    # spaced stops produce a long muddy blue blend instead of that snap.
    for offset, colour in (
        ("0%", "#00f2fe"),
        ("45%", "#00c4e8"),
        ("56%", "#6d28d9"),
        ("78%", "#7209b7"),
        ("100%", "#b5179e"),
    ):
        circuit_grad.add_stop_color(offset=offset, color=colour)
    defs.add(circuit_grad)

    # Same sweep, lighter dark end. The circuit gradient's violet and magenta are
    # dark enough that large filled shapes vanish under a 1-bit threshold, which
    # is exactly what a one-colour reproduction does.
    mark_grad = dwg.linearGradient(id="mark-grad", start=(0, 0), end=(CANVAS, CANVAS))
    mark_grad["gradientUnits"] = "userSpaceOnUse"
    for offset, colour in (
        ("0%", "#22e6f7"),
        ("45%", "#3ec8ec"),
        ("60%", "#8b6cf0"),
        ("100%", "#c46ce0"),
    ):
        mark_grad.add_stop_color(offset=offset, color=colour)
    defs.add(mark_grad)

    # Glow degrades gracefully: a rasteriser that drops the filter still draws
    # the underlying stroked geometry.
    glow = dwg.filter(id="glow-circuit", x="-30%", y="-30%", width="160%", height="160%")
    # Two passes: a wide soft bloom plus a tight one, then the crisp source on
    # top. A single mid blur washes a 3px line out instead of making it glow.
    glow.feGaussianBlur(stdDeviation=f"{style['glow_wide']:g}", result="wide")
    glow.feGaussianBlur("SourceGraphic", stdDeviation=f"{style['glow_tight']:g}", result="tight")
    glow.feMerge(layernames=["wide", "tight", "SourceGraphic"])
    defs.add(glow)

    # --- Layer 0: card + hexagon base -------------------------------------
    dwg.add(
        dwg.rect(
            insert=(CARD_INSET, CARD_INSET),
            size=(CANVAS - 2 * CARD_INSET, CANVAS - 2 * CARD_INSET),
            rx=62,
            fill=CARD_FILL,
            stroke="#2b3140",
            stroke_width=3,
        )
    )
    return dwg


def build_svg_logo(
    output_path: Path,
    width: int = CANVAS,
    height: int = CANVAS,
    variant: str = DEFAULT_VARIANT,
) -> None:
    """Build the interlocking-columns logo for `variant` at `output_path`.

    The hexagon-and-circuit mark this project started from lives in
    `rhombille_builder.py`; drive it with the CLI's --builder-module. Both share
    the geometry helpers and `prepare_document` in this module, so a fix lands
    once for both.
    """
    config = VARIANTS.get(variant, VARIANTS[DEFAULT_VARIANT])
    style = variant_style(config)
    faces = TONES[str(config.get("tone", "warm"))]

    dwg = prepare_document(output_path, width, height, style, faces)
    _add_column_mark(dwg, style)
    dwg.save(pretty=True)
    strip_unused_root_attributes(output_path)


def _add_column_mark(dwg: svgwrite.Drawing, style: dict[str, float]) -> None:
    """Parquet sections with inverted voids, forked by a commit graph.

    Two ideas from earlier rounds, combined: the field is columns whose negative
    space alternates between neighbours, and the figure is the forking commit
    history from the original hexagon mark -- a trunk rising out of the footer at
    bottom left, branching once per lane, every lane ending in its own node.

    The graph is cased in the card colour before the bright trace is drawn, so it
    reads as carved through the field. That is the same backing trick the hexagon
    mark used for its circuit.
    """
    count = int(style["column_count"])
    box = COLUMN_BOX
    gap = style["column_gap"]
    trace = style["trace_width"]

    group = Group(filter="url(#glow-circuit)")

    field = Group()
    for x, y, width, height, _ in parquet_blocks(box, count, gap, style["column_segment"], COLUMN_SEGMENT_GAP):
        field.add(
            dwg.rect(
                insert=(round(x, 2), round(y, 2)),
                size=(round(width, 2), round(height, 2)),
                rx=COLUMN_CORNER,
                ry=COLUMN_CORNER,
                fill="url(#mark-grad)",
                fill_opacity=0.9,
            )
        )
    if style["show_footer"]:
        fx, fy, fw, fh = column_footer(box)
        field.add(
            dwg.rect(
                insert=(round(fx, 2), round(fy, 2)),
                size=(round(fw, 2), round(fh, 2)),
                rx=COLUMN_FOOTER_HEIGHT / 2.0,
                ry=COLUMN_FOOTER_HEIGHT / 2.0,
                fill="url(#mark-grad)",
            )
        )
    group.add(field)

    paths, nodes = fork_graph(box, count, gap)
    for colour, extra in ((CARD_FILL, COLUMN_CHANNEL_PAD), ("url(#mark-grad)", 0.0)):
        layer = Group(
            stroke=colour,
            stroke_width=trace + 2 * extra,
            stroke_linecap="round",
            stroke_linejoin="round",
            fill="none",
        )
        for path in paths:
            layer.add(dwg.polyline(points=[(round(x, 2), round(y, 2)) for x, y in path]))
        for nx, ny, radius in nodes:
            layer.add(
                dwg.circle(
                    center=(round(nx, 2), round(ny, 2)),
                    r=radius + extra,
                    fill=colour,
                    stroke="none",
                )
            )
        group.add(layer)

    dwg.add(group)
