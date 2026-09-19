"""Hexagon-and-circuit logo builder: the rhombille approach.

Preserved as a distinct builder rather than deleted. The adopted mark is the
interlocking-columns design in `svg_builder.py`; this one is the earlier
direction -- a rhombille (or herringbone) tiling inside a glowing hexagon frame,
with a seam-locked circuit network, a notched socket dot and etched emblems.

Drive it through the CLI's builder-module hook, which is the supported way to run
a structurally different mark:

    uv run image-reconcile build -B src/shared_utilities/image_drift/rhombille_builder.py \\
        --variant rhombille_reference --svg /tmp/hex.svg
    uv run image-reconcile build-preview -B src/shared_utilities/image_drift/rhombille_builder.py

Every geometry helper, gradient and glow definition is imported from
`svg_builder`, so fixes to the shared parts -- the arc-sweep convention, the
global gradient units, off-clip culling -- apply here too rather than drifting.
"""
# svgwrite ships no type stubs, so every element it constructs is Unknown to
# pyright. Suppress only the resulting inference rules, and only in this module.
# pyright: reportMissingTypeStubs=false, reportUnknownMemberType=false
# pyright: reportUnknownArgumentType=false, reportUnknownVariableType=false

from __future__ import annotations

import math
from pathlib import Path

import svgwrite
from svgwrite.container import Group

from shared_utilities.image_drift.svg_builder import (
    BEVEL_COLOUR,
    CANVAS,
    CARD_FILL,
    DOT_NOTCH_WIDTH,
    FRAME_NODE,
    FRAME_NODE_RADIUS,
    FRAME_RADIUS,
    HEX_BASE_FILL,
    HEX_CENTER,
    NODE_RADIUS_SCALE,
    SEAM_COLOUR,
    SOCKET_HALO_WIDTH,
    TONES,
    WOOD_RADIUS,
    FeatureRegion,
    frame_outline_path,
    herringbone_planks,
    hexagon_vertices,
    prepare_document,
    rhombille_faces,
    scaled_circuit_point,
    socket_dome_path,
    strip_unused_root_attributes,
    variant_style,
)
from shared_utilities.image_drift.variants import resolve_variant

DEFAULT_VARIANT = "rhombille_reference"

LOGO_DESC = (
    "A hexagonal parquet tile overlaid with a glowing circuit network, carrying "
    "the braces and angle-bracket emblems of generated source code."
)

__all__ = [
    "DEFAULT_VARIANT",
    "FEATURE_REGIONS",
    "VARIANTS",
    "build_svg_logo",
]


# ---------------------------------------------------------------------------
# Feature regions, measured off icon.jpg normalised to 500x500
# ---------------------------------------------------------------------------

FEATURE_REGIONS: list[FeatureRegion] = [
    FeatureRegion(
        key="top_right_socket",
        label="Notched Socket Ring & Frame Node",
        x0=292,
        y0=76,
        x1=372,
        y1=152,
    ),
    FeatureRegion(
        key="brace_badge",
        label="{ } Braces & Upper-Left Tiling",
        x0=136,
        y0=156,
        x1=212,
        y1=228,
    ),
    FeatureRegion(
        key="angle_badge",
        label="</> Angle Tag & Lower Tiling",
        x0=214,
        y0=340,
        x1=290,
        y1=408,
    ),
    FeatureRegion(
        key="center_hub",
        label="Central Circuit Hub & Seam Junction",
        x0=200,
        y0=200,
        x1=300,
        y1=300,
    ),
]


VARIANTS: dict[str, dict[str, object]] = {
    "rhombille_reference": {
        "name": "A: Reference Weights",
        "description": "House look at the measured reference weights: 3.0 frame, 5.0 traces, warm oak.",
        "tiling": "rhombille",
        "cell": 52.3,
        "tone": "warm",
        "style": {},
    },
    "rhombille_hairline": {
        "name": "B: Hairline",
        "description": "Lighter throughout - 2.5 frame, 4.0 traces, smaller dots. Reads finer and more intricate.",
        "tiling": "rhombille",
        "cell": 52.3,
        "tone": "warm",
        "style": {"frame_width": 2.5, "trace_width": 4.0, "node_scale": 0.72, "ring_ratio": 2.2},
    },
    "rhombille_bold_trace": {
        "name": "C: Bold Trace, Thin Frame",
        "description": "Thin 3.0 frame against heavier 6.5 traces, maximising the contrast between them.",
        "tiling": "rhombille",
        "cell": 52.3,
        "tone": "warm",
        "style": {"frame_width": 3.0, "trace_width": 6.5, "node_scale": 0.95},
    },
    "rhombille_soft_glow": {
        "name": "D: Wide Bloom",
        "description": "Reference weights with a broader, softer neon bloom around every stroke.",
        "tiling": "rhombille",
        "cell": 52.3,
        "tone": "warm",
        "style": {"glow_wide": 9.0, "glow_tight": 2.5},
    },
    "rhombille_amber": {
        "name": "E: Deep Amber",
        "description": "Reference weights on a deeper, higher-contrast amber wood palette.",
        "tiling": "rhombille",
        "cell": 52.3,
        "tone": "amber",
        "style": {},
    },
    "rhombille_fine": {
        "name": "F: Fine Cells",
        "description": "Denser 41px rhombille cells; more seams, finer read at small sizes.",
        "tiling": "rhombille",
        "cell": 41.0,
        "tone": "warm",
        "style": {"trace_width": 4.5},
    },
    "direction_b_weave": {
        "name": "Direction B: Minimal Herringbone",
        "description": (
            "The actual parquet weave as a few large flat planks. No grain, no "
            "circuit, no emblems: the weave is the mark."
        ),
        "mark": "herringbone",
        "tiling": "herringbone",
        "cell": 62.0,
        "tone": "warm",
        "style": {"frame_width": 4.0, "flat_faces": 1.0, "show_circuit": 0.0, "show_emblems": 0.0},
    },
    "favicon": {
        "name": "Favicon",
        "description": "Small-size cut: coarse cells, trunk-only circuit, no emblems, heavier lines.",
        "tiling": "rhombille",
        "cell": 105.0,
        "tone": "warm",
        "style": {
            "frame_width": 7.0,
            "trace_width": 9.0,
            "ring_ratio": 2.1,
            "node_scale": 1.15,
            "glow_wide": 5.0,
            "glow_tight": 1.5,
            "show_emblems": 0.0,
            "trunk_only": 1.0,
        },
    },
    "herringbone_warm": {
        "name": "G: 45 deg Herringbone",
        "description": "Literal parquet weave: 23px herringbone planks, the pattern icon.jpg uses.",
        "tiling": "herringbone",
        "cell": 23.0,
        "tone": "warm",
        "style": {},
    },
}


# ---------------------------------------------------------------------------
# Circuit network -- segments run parallel to the tiling seam directions
# ---------------------------------------------------------------------------

# Seam directions each tiling admits, in degrees mod 180.
SEAM_ANGLES: dict[str, tuple[float, ...]] = {
    "rhombille": (30.0, 90.0, 150.0),
    "herringbone": (45.0, 135.0),
}

# Rhombille seams run at 30/90/150 degrees, so these segments do too.
_RHOMBILLE_PATHS: list[list[tuple[float, float]]] = [
    [(92, 159), (171, 204), (250, 250), (329, 295), (408, 341)],
    [(171, 204), (250, 159), (329, 204), (329, 295)],
    [(171, 204), (171, 295), (250, 340), (329, 295)],
    [(250, 68), (250, 159)],
    # Bottom spur detours left of the `</>` emblem, staying on 30/150-degree
    # seam directions, then rejoins the frame's bottom vertex.
    [(250, 340), (211, 363), (211, 409), (250, 432)],
]

_RHOMBILLE_NODES: list[tuple[float, float, float]] = [
    (92, 159, 7.5),
    (171, 204, 8.0),
    (250, 159, 7.0),
    (329, 204, 7.0),
    (171, 295, 7.0),
    (250, 250, 9.0),
    (250, 340, 7.5),
    (329, 295, 8.0),
    (408, 341, 7.5),
    (250, 68, 7.5),
    (250, 432, 7.5),
]

# A 45-degree weave has seams in only two directions, so neither horizontal nor
# vertical runs are on-seam. Every segment here is a diamond diagonal.
_HERRINGBONE_PATHS: list[list[tuple[float, float]]] = [
    [(92, 250), (171, 171), (250, 92)],
    [(92, 250), (171, 329), (250, 408)],
    [(408, 250), (329, 171), (250, 92)],
    [(408, 250), (329, 329), (250, 408)],
    [(171, 171), (250, 250), (329, 329)],
    [(329, 171), (250, 250), (171, 329)],
]

_HERRINGBONE_NODES: list[tuple[float, float, float]] = [
    (92, 250, 8.0),
    (408, 250, 8.0),
    (250, 92, 7.5),
    (250, 408, 7.5),
    (250, 250, 9.0),
    (171, 171, 7.0),
    (329, 171, 7.0),
    (171, 329, 7.0),
    (329, 329, 7.0),
]


def circuit_geometry(
    tiling: str, node_scale: float = NODE_RADIUS_SCALE, trunk_only: bool = False
) -> tuple[list[list[tuple[float, float]]], list[tuple[float, float, float]]]:
    """Seam-locked circuit paths and nodes, scaled to the measured wood radius.

    A feeder connects the socket node to the nearest node below it using only
    directions the tiling actually admits: a run along the steepest available
    seam, then a diagonal along the shallowest. A naive vertical-then-horizontal
    elbow would cross the grain on both tilings.
    """
    raw_paths = _RHOMBILLE_PATHS if tiling == "rhombille" else _HERRINGBONE_PATHS
    raw_nodes = _RHOMBILLE_NODES if tiling == "rhombille" else _HERRINGBONE_NODES

    if trunk_only:
        # Keep the main spine only, and the dots that terminate it.
        raw_paths = raw_paths[:1]
        spine = {point for path in raw_paths for point in path}
        raw_nodes = [node for node in raw_nodes if (node[0], node[1]) in spine]

    paths = [[scaled_circuit_point(p) for p in path] for path in raw_paths]
    nodes = [(*scaled_circuit_point((nx, ny)), r * node_scale) for nx, ny, r in raw_nodes]

    feeder = _feeder_path(tiling, nodes)
    if feeder is not None:
        paths.append(feeder)
    nodes.append((*FRAME_NODE, FRAME_NODE_RADIUS))
    return paths, nodes


def _feeder_path(tiling: str, nodes: list[tuple[float, float, float]]) -> list[tuple[float, float]] | None:
    """Route the socket node into the network along seam directions only."""
    angles = SEAM_ANGLES[tiling]
    # "Steep" means vertical when the tiling has a vertical seam -- not the
    # largest angle, since 150 degrees is shallower than 90, just mirrored.
    steep = 90.0 if 90.0 in angles else max(angles)
    shallow = min(angles)
    fx, fy = FRAME_NODE

    below = [n for n in nodes if n[1] > fy]
    if not below:
        return None
    target = min(below, key=lambda n: (abs(n[0] - fx), n[1]))
    tx, ty = target[0], target[1]

    run = abs(tx - fx)
    # The shallow diagonal consumes this much vertical distance.
    drop = run * math.tan(math.radians(shallow))
    if math.isclose(run, 0.0, abs_tol=1e-9):
        return [(fx, fy), (tx, ty)]

    if steep == 90.0 and ty - drop >= fy:
        # Vertical drop, then a diagonal into the node.
        return [(fx, fy), (round(fx, 3), round(ty - drop, 3)), (tx, ty)]

    # No steep vertical available (herringbone): a single diagonal only works
    # when the node already sits on one, so fall back to a two-diagonal dogleg.
    sign = 1.0 if tx > fx else -1.0
    half = (ty - fy + sign * (tx - fx) * math.tan(math.radians(shallow))) / 2.0
    bend = (round(fx + sign * half / math.tan(math.radians(shallow)), 3), round(fy + half, 3))
    return [(fx, fy), bend, (tx, ty)]


# ---------------------------------------------------------------------------
# Emblem glyph geometry (font-independent)
# ---------------------------------------------------------------------------
#
# Each glyph is a list of SVG path commands on a 10 wide x 14 tall em box with
# the origin at the box's top-left. Stroking these keeps output identical on
# any machine, which `<text font-family="Courier New">` cannot promise.

GLYPH_ADVANCE = 10.0
GLYPH_EM = 14.0

_GLYPHS: dict[str, tuple[str, ...]] = {
    # Braces carry an explicit mid-cusp at x=3.2 / x=6.8; a single smooth curve
    # from top to bottom reads as a parenthesis at logo sizes.
    "{": (
        "M 7.4 0.8 C 5.8 0.8 6.1 4.6 5.7 6.0 "
        "C 5.5 6.8 4.5 7.0 3.2 7.0 "
        "C 4.5 7.0 5.5 7.2 5.7 8.0 "
        "C 6.1 9.4 5.8 13.2 7.4 13.2",
    ),
    "}": (
        "M 2.6 0.8 C 4.2 0.8 3.9 4.6 4.3 6.0 "
        "C 4.5 6.8 5.5 7.0 6.8 7.0 "
        "C 5.5 7.0 4.5 7.2 4.3 8.0 "
        "C 3.9 9.4 4.2 13.2 2.6 13.2",
    ),
    "<": ("M 8 2.5 L 2.5 7 L 8 11.5",),
    ">": ("M 2 2.5 L 7.5 7 L 2 11.5",),
    "/": ("M 8 1.5 L 2 12.5",),
    "i": ("M 5 5.5 L 5 13", "M 5 2.4 L 5 2.9"),
    "n": ("M 3 13 L 3 5.5", "M 3 7.4 Q 5.5 5 8 7.4 L 8 13"),
    "t": ("M 5 2.5 L 5 11 Q 5 13 7 13", "M 2.5 5.8 L 7.6 5.8"),
    " ": (),
}

# Emblems: (centre_x, centre_y, text, colour, em_size). Positions measured off
# the reference at 500x500. The reference carries exactly these three.
EMBLEMS: list[tuple[float, float, str, str, float]] = [
    (174.0, 192.0, "{}", "#7ef9ff", 26.0),
    (252.0, 375.0, "</>", "#c9a4ff", 22.0),
]


def _translate_path(d: str, dx: float) -> str:
    """Shift an absolute-coordinate path command string along x by `dx`.

    Only the absolute commands used in `_GLYPHS` (M, L, C, Q) appear, and each
    takes plain x y pairs, so shifting every x is sufficient.
    """
    parts = d.split()
    out: list[str] = []
    index = 0
    while index < len(parts):
        token = parts[index]
        if token.isalpha():
            out.append(token)
            index += 1
            continue
        out.append(f"{float(token) + dx:g} {float(parts[index + 1]):g}")
        index += 2
    return " ".join(out)


# ---------------------------------------------------------------------------
# SVG Builder Engine
# ---------------------------------------------------------------------------


def emblem_box(
    cx: float, cy: float, text: str, em_size: float, margin: float = 3.0
) -> tuple[float, float, float, float]:
    """The rectangle an emblem occupies, as (x0, y0, x1, y1)."""
    _, ink_width = glyph_paths(text)
    half_w = (ink_width * em_size / GLYPH_EM) / 2.0 + margin
    half_h = em_size / 2.0 + margin
    return (cx - half_w, cy - half_h, cx + half_w, cy + half_h)


def _segment_hits_box(
    start: tuple[float, float],
    end: tuple[float, float],
    box: tuple[float, float, float, float],
    pad: float,
) -> bool:
    """Liang-Barsky test for a segment overlapping a padded axis-aligned box."""
    x0, y0, x1, y1 = box
    x0, y0, x1, y1 = x0 - pad, y0 - pad, x1 + pad, y1 + pad
    dx, dy = end[0] - start[0], end[1] - start[1]
    t_enter, t_exit = 0.0, 1.0

    for delta, origin, lo, hi in ((dx, start[0], x0, x1), (dy, start[1], y0, y1)):
        if abs(delta) < 1e-12:
            if origin < lo or origin > hi:
                return False
            continue
        t_a = (lo - origin) / delta
        t_b = (hi - origin) / delta
        t_enter = max(t_enter, min(t_a, t_b))
        t_exit = min(t_exit, max(t_a, t_b))
        if t_enter > t_exit:
            return False
    return True


def _circle_hits_box(center: tuple[float, float], radius: float, box: tuple[float, float, float, float]) -> bool:
    """True when a circle overlaps an axis-aligned box."""
    x0, y0, x1, y1 = box
    nearest_x = max(x0, min(center[0], x1))
    nearest_y = max(y0, min(center[1], y1))
    return math.hypot(center[0] - nearest_x, center[1] - nearest_y) <= radius


def resolve_emblem_center(
    cx: float,
    cy: float,
    text: str,
    em_size: float,
    paths: list[list[tuple[float, float]]],
    nodes: list[tuple[float, float, float]],
    circuit_width: float,
) -> tuple[float, float]:
    """Nudge an emblem off the circuit while keeping it near its measured spot.

    The measured reference positions are the intent, but the house circuit
    topology occupies some of those cells -- a junction node lands inside the
    `{}` and a spur runs through the `</>`. Rather than hand-tuning either
    dataset, search a deterministic spiral for the nearest clear position. The
    search order is fixed, so output stays byte-identical run to run, and it
    self-corrects if the circuit or emblem data changes later.

    Returns:
        The first clear centre found, or the original centre if none is.
    """
    pad = circuit_width / 2.0 + 2.0

    def is_clear(px: float, py: float) -> bool:
        box = emblem_box(px, py, text, em_size)
        for path in paths:
            for start, end in zip(path, path[1:], strict=False):
                if _segment_hits_box(start, end, box, pad):
                    return False
        return all(not _circle_hits_box((nx, ny), nr + 2.0, box) for nx, ny, nr in nodes)

    if is_clear(cx, cy):
        return (cx, cy)

    for step in range(1, 17):
        radius = step * 3.0
        for index in range(24):
            angle = math.radians(index * 15)
            px = round(cx + radius * math.cos(angle), 3)
            py = round(cy + radius * math.sin(angle), 3)
            if is_clear(px, py):
                return (px, py)
    return (cx, cy)


def glyph_paths(text: str) -> tuple[list[str], float]:
    """Translate `text` into stroke path commands plus total advance width.

    Unknown characters advance without drawing, so an unsupported glyph
    degrades to a gap rather than a missing-font box.
    """
    commands: list[str] = []
    for index, char in enumerate(text):
        offset = index * GLYPH_ADVANCE
        commands.extend(_translate_path(d, offset) for d in _GLYPHS.get(char, ()))
    return commands, len(text) * GLYPH_ADVANCE


def build_svg_logo(
    output_path: Path,
    width: int = CANVAS,
    height: int = CANVAS,
    variant: str = DEFAULT_VARIANT,
) -> None:
    """Build the hexagon-and-circuit logo for `variant` at `output_path`."""
    config = VARIANTS[resolve_variant(variant, VARIANTS, DEFAULT_VARIANT)]
    tiling = str(config["tiling"])
    cell = float(config["cell"])  # pyright: ignore[reportArgumentType]
    style = variant_style(config)
    circuit_width = style["trace_width"]
    frame_width = style["frame_width"]
    ring_radius = FRAME_NODE_RADIUS * style["ring_ratio"]
    node_scale = style["node_scale"]
    show_frame = bool(style["show_frame"])
    show_circuit = bool(style["show_circuit"])
    flat_faces = bool(style["flat_faces"])
    faces = TONES[str(config["tone"])]

    dwg = prepare_document(output_path, width, height, style, faces, desc=LOGO_DESC)
    defs = dwg.defs

    wood_verts = hexagon_vertices(WOOD_RADIUS)
    clip_hex = dwg.clipPath(id="wood-hex-clip")
    clip_hex.add(dwg.polygon(points=wood_verts))
    defs.add(clip_hex)

    # Circuit geometry is resolved first: the socket ring's neck has to open the
    # way the feeder trace actually leaves the dot.
    paths, nodes = circuit_geometry(tiling, node_scale=node_scale, trunk_only=bool(style["trunk_only"]))
    frame_outline_d = frame_outline_path(FRAME_RADIUS, FRAME_NODE, ring_radius)
    socket_dome_d = socket_dome_path(FRAME_RADIUS, FRAME_NODE, ring_radius)
    if not show_circuit:
        paths, nodes = [], []

    # The base is a plain closed hexagon; only the stroked outline carries the
    # socket gap, so the fill has no notch artefact.
    dwg.add(dwg.polygon(points=hexagon_vertices(FRAME_RADIUS), fill=HEX_BASE_FILL, stroke="none"))

    # The base is a plain closed hexagon; only the stroked outline carries the
    # socket gap, so the fill has no notch artefact.
    dwg.add(dwg.polygon(points=hexagon_vertices(FRAME_RADIUS), fill=HEX_BASE_FILL, stroke="none"))

    # --- Layer 1: tiling ---------------------------------------------------
    cx, cy = HEX_CENTER
    if tiling == "rhombille":
        wood_group = Group(clip_path="url(#wood-hex-clip)")
        for points, face_index in rhombille_faces(cell, WOOD_RADIUS):
            wood_group.add(
                dwg.polygon(
                    points=points,
                    fill=_face_fill(face_index, flat_faces, faces),
                    stroke=SEAM_COLOUR,
                    stroke_width=1.5,
                )
            )
    else:
        wood_group = Group(clip_path="url(#wood-hex-clip)", transform=f"rotate(45 {cx:g} {cy:g})")
        inset = 0.7
        for px, py, pw, ph, face_index in herringbone_planks(cell, WOOD_RADIUS):
            wood_group.add(
                dwg.rect(
                    insert=(px + inset, py + inset),
                    size=(pw - 2 * inset, ph - 2 * inset),
                    fill=_face_fill(face_index, flat_faces, faces),
                    stroke=SEAM_COLOUR,
                    stroke_width=1.4,
                )
            )
    dwg.add(wood_group)

    # Edging, drawn unrotated over the tiling. Two crisp concentric rims rather
    # than one thick stroke: the outer rim hides the ragged ends of clipped
    # faces, the inner highlight gives the wood a defined lip. Mitred joins keep
    # the six corners sharp instead of rounding them off.
    dwg.add(
        dwg.polygon(
            points=wood_verts,
            fill="none",
            stroke=BEVEL_COLOUR,
            stroke_width=4.5,
            stroke_linejoin="miter",
        )
    )
    dwg.add(
        dwg.polygon(
            points=hexagon_vertices(WOOD_RADIUS - 4.0),
            fill="none",
            stroke="#3a2717",
            stroke_width=1.2,
            stroke_linejoin="miter",
            stroke_opacity=0.55,
        )
    )

    # --- Layer 2: frame outline + socket ring ------------------------------
    frame_group = Group(filter="url(#glow-circuit)")
    for outline in (frame_outline_d, socket_dome_d) if show_frame else []:
        frame_group.add(
            dwg.path(
                d=outline,
                fill="none",
                stroke="url(#circuit-global-grad)",
                stroke_width=frame_width,
                stroke_linejoin="miter",
                stroke_linecap="round",
            )
        )
    dwg.add(frame_group)

    # --- Layer 3: circuit network -----------------------------------------
    # Dark backing clipped to the tiling so it cannot spill onto the card,
    # then the gradient trace stroked straight on top. No <mask> anywhere.
    # The dark cut is a single uniform width everywhere -- around every dot and
    # along every trace -- so the notching reads as one deliberate treatment.
    backing = Group(
        clip_path="url(#wood-hex-clip)",
        stroke=CARD_FILL,
        stroke_width=circuit_width + 2 * DOT_NOTCH_WIDTH,
        stroke_linecap="round",
        stroke_linejoin="round",
        fill="none",
    )
    for path in paths:
        backing.add(dwg.polyline(points=path))
    for node_x, node_y, node_r in nodes:
        is_socket = math.dist((node_x, node_y), FRAME_NODE) < 0.5
        halo = SOCKET_HALO_WIDTH if is_socket else DOT_NOTCH_WIDTH
        backing.add(
            dwg.circle(
                center=(node_x, node_y),
                r=node_r + halo,
                fill=CARD_FILL,
                stroke="none",
            )
        )
    dwg.add(backing)

    traces = Group(filter="url(#glow-circuit)")
    for path in paths:
        traces.add(
            dwg.polyline(
                points=path,
                fill="none",
                stroke="url(#circuit-global-grad)",
                stroke_width=circuit_width,
                stroke_linecap="round",
                stroke_linejoin="round",
            )
        )
    for node_x, node_y, node_r in nodes:
        traces.add(
            dwg.circle(
                center=(node_x, node_y),
                r=node_r,
                fill="url(#circuit-global-grad)",
                stroke="none",
            )
        )
    dwg.add(traces)

    # --- Layer 4: developer emblems ---------------------------------------
    for ex, ey, text, colour, em_size in EMBLEMS if style["show_emblems"] else []:
        px, py = resolve_emblem_center(ex, ey, text, em_size, paths, nodes, circuit_width)
        _add_emblem(dwg, px, py, text, colour, em_size)

    dwg.save(pretty=True)
    strip_unused_root_attributes(output_path)


def _face_fill(
    face_index: int,
    flat: bool,
    faces: tuple[tuple[str, str], tuple[str, str], tuple[str, str]],
) -> str:
    """Gradient fill per face, or a flat tone when the variant asks for it.

    Flat tones drop the pseudo-material shading, which is what makes the tiling
    read as a graphic mark rather than as a photograph of a floor.
    """
    if flat:
        return faces[face_index][0]
    return f"url(#wood-face-{face_index})"


def _add_emblem(
    dwg: svgwrite.Drawing,
    cx: float,
    cy: float,
    text: str,
    colour: str,
    em_size: float,
) -> None:
    """Draw a glyph string as stroked geometry, etched into the tiling.

    A faint dark wash sits behind the strokes for legibility. The reference
    etches its emblems into the surface; the previous 90%-opaque black card
    read as a pasted sticker.
    """
    commands, ink_width = glyph_paths(text)
    scale = em_size / GLYPH_EM
    origin_x = cx - (ink_width * scale) / 2.0
    origin_y = cy - em_size / 2.0

    group = Group(filter="url(#glow-circuit)")
    # 0.55 occludes the tiling enough to hold contrast -- the reference does
    # darken the surface behind each emblem -- without the hard-edged
    # 90%-opaque black card that read as a pasted sticker.
    group.add(
        dwg.rect(
            insert=(origin_x - 5, origin_y - 3),
            size=(ink_width * scale + 10, em_size + 6),
            rx=5,
            ry=5,
            fill="#0a0705",
            fill_opacity=0.42,
        )
    )
    stroked = Group(
        transform=f"translate({origin_x:g} {origin_y:g}) scale({scale:g})",
        stroke=colour,
        stroke_width=1.7,
        stroke_linecap="round",
        stroke_linejoin="round",
        fill="none",
        stroke_opacity=0.97,
    )
    for d in commands:
        stroked.add(dwg.path(d=d))
    group.add(stroked)
    dwg.add(group)
