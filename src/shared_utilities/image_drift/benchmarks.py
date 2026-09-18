"""Deterministic benchmark archetype generators for image vectorization and verification.

Defines 5 canonical geometric archetypes covering the core vectorization challenges:
1. Crisp Monochrome Geometry (sharp acute angles, RDP line simplification, corner fidelity)
2. Multi-Color Flat Vector (adjacent flush polygons, color clustering, zero seam gaps)
3. Smooth Continuous Curves (cubic Bézier spline fitting, curvature continuity)
4. Continuous Gradients (planar gradient regression, color banding loss)
5. Topology & Counters (concentric rings, hole punch, fill-rule: evenodd, thin gaps)
"""

from __future__ import annotations

import math
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path

from shared_utilities.image_drift.imaging import chromium_available, render_svg

BENCHMARK_DIR = Path("assets/testing")


@dataclass(frozen=True)
class BenchmarkArchetype:
    """Specification and evaluation targets for a benchmark archetype."""

    id: str
    name: str
    description: str
    svg_filename: str
    png_filename: str
    target_ssim: float
    target_rmse_pct: float
    target_psnr_db: float
    svg_generator: Callable[[], str]


def build_monochrome_star_svg() -> str:
    """Archetype 1: Crisp 8-pointed multifaceted star with sharp acute vertices and interior hole."""
    cx, cy = 500.0, 500.0
    r_outer = 420.0
    r_inner = 180.0
    r_hole_outer = 110.0
    r_hole_inner = 55.0

    # Outer 8-pointed star
    outer_pts: list[tuple[float, float]] = []
    for i in range(16):
        angle = -math.pi / 2 + i * (math.pi / 8)
        r = r_outer if i % 2 == 0 else r_inner
        outer_pts.append((cx + r * math.cos(angle), cy + r * math.sin(angle)))

    outer_d = "M " + " L ".join(f"{x:.1f},{y:.1f}" for x, y in outer_pts) + " Z"

    # Inner 8-pointed hole (reversed winding for clean evenodd or subpath punch)
    inner_pts: list[tuple[float, float]] = []
    for i in range(16):
        angle = -math.pi / 2 + i * (math.pi / 8)
        r = r_hole_outer if i % 2 == 0 else r_hole_inner
        inner_pts.append((cx + r * math.cos(angle), cy + r * math.sin(angle)))

    inner_d = "M " + " L ".join(f"{x:.1f},{y:.1f}" for x, y in reversed(inner_pts)) + " Z"

    # Secondary decorative diamond accents at outer cardinals
    cardinals = [
        (cx, cy - 450, cx + 15, cy - 435, cx, cy - 420, cx - 15, cy - 435),
        (cx + 450, cy, cx + 435, cy + 15, cx + 420, cy, cx + 435, cy - 15),
        (cx, cy + 450, cx + 15, cy + 435, cx, cy + 420, cx - 15, cy + 435),
        (cx - 450, cy, cx - 435, cy + 15, cx - 420, cy, cx - 435, cy - 15),
    ]
    cardinal_paths = " ".join(
        f'<polygon points="{x1},{y1} {x2},{y2} {x3},{y3} {x4},{y4}" fill="#38BDF8" />'
        for x1, y1, x2, y2, x3, y3, x4, y4 in cardinals
    )

    return f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1000 1000" width="100%" height="100%">
  <!-- Background -->
  <rect width="1000" height="1000" fill="#0B0F19" />
  
  <!-- Archetype 1: Crisp Monochrome Geometry -->
  <g id="monochrome-star">
    <path d="{outer_d} {inner_d}" fill="#38BDF8" fill-rule="evenodd" />
    {cardinal_paths}
  </g>
</svg>
"""


def build_multicolor_tangram_svg() -> str:
    """Archetype 2: Multi-color hexagonal rosette badge with 12 flush interlocking polygons."""
    cx, cy = 500.0, 500.0
    r_inner = 240.0
    r_outer = 430.0

    # 6 inner triangles meeting at center
    inner_colors = [
        "#EF4444",  # Crimson
        "#F59E0B",  # Amber
        "#10B981",  # Emerald
        "#06B6D4",  # Cyan
        "#6366F1",  # Indigo
        "#EC4899",  # Fuchsia
    ]

    outer_colors = [
        "#DC2626",  # Darker Crimson
        "#D97706",  # Darker Amber
        "#059669",  # Darker Emerald
        "#0891B2",  # Darker Cyan
        "#4F46E5",  # Darker Indigo
        "#DB2777",  # Darker Fuchsia
    ]

    inner_polygons: list[str] = []
    outer_polygons: list[str] = []

    for i in range(6):
        a1 = -math.pi / 2 + i * (math.pi / 3)
        a2 = -math.pi / 2 + (i + 1) * (math.pi / 3)

        p1x, p1y = cx + r_inner * math.cos(a1), cy + r_inner * math.sin(a1)
        p2x, p2y = cx + r_inner * math.cos(a2), cy + r_inner * math.sin(a2)

        p3x, p3y = cx + r_outer * math.cos(a1), cy + r_outer * math.sin(a1)
        p4x, p4y = cx + r_outer * math.cos(a2), cy + r_outer * math.sin(a2)

        # Center triangle
        inner_polygons.append(
            f'<polygon points="{cx:.1f},{cy:.1f} {p1x:.1f},{p1y:.1f} {p2x:.1f},{p2y:.1f}" '
            f'fill="{inner_colors[i]}" stroke="#0B0F19" stroke-width="4" stroke-linejoin="round" />'
        )

        # Outer trapezoid
        outer_polygons.append(
            f'<polygon points="{p1x:.1f},{p1y:.1f} {p3x:.1f},{p3y:.1f} {p4x:.1f},{p4y:.1f} {p2x:.1f},{p2y:.1f}" '
            f'fill="{outer_colors[i]}" stroke="#0B0F19" stroke-width="4" stroke-linejoin="round" />'
        )

    inner_markup = "\n    ".join(inner_polygons)
    outer_markup = "\n    ".join(outer_polygons)

    return f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1000 1000" width="100%" height="100%">
  <!-- Background -->
  <rect width="1000" height="1000" fill="#0B0F19" />
  
  <!-- Archetype 2: Multi-Color Flat Vector -->
  <g id="multicolor-tangram">
    <!-- Outer Ring Trapezoids -->
    {outer_markup}
    <!-- Inner Ring Triangles -->
    {inner_markup}
    <!-- Center Accent Disc -->
    <circle cx="{cx}" cy="{cy}" r="35" fill="#0B0F19" />
    <circle cx="{cx}" cy="{cy}" r="22" fill="#F8FAFC" />
  </g>
</svg>
"""


def build_smooth_curves_svg() -> str:
    """Archetype 3: Organic continuous cubic Bézier flow with yin-yang tear spirals."""
    return """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1000 1000" width="100%" height="100%">
  <!-- Background -->
  <rect width="1000" height="1000" fill="#0B0F19" />
  
  <!-- Archetype 3: Smooth Continuous Curves -->
  <g id="smooth-curves">
    <!-- Cyan Swirl Petal -->
    <path d="M 500,80
             C 730,80 920,270 920,500
             C 920,730 730,920 500,920
             C 615,920 710,825 710,710
             C 710,595 615,500 500,500
             C 385,500 290,405 290,290
             C 290,175 385,80 500,80 Z"
          fill="#06B6D4" />
          
    <!-- Violet Counter-Swirl Petal -->
    <path d="M 500,920
             C 270,920 80,730 80,500
             C 80,270 270,80 500,80
             C 385,80 290,175 290,290
             C 290,405 385,500 500,500
             C 615,500 710,595 710,710
             C 710,825 615,920 500,920 Z"
          fill="#8B5CF6" />
          
    <!-- Cyan Eye / Accent Circle -->
    <circle cx="500" cy="290" r="70" fill="#0B0F19" />
    <circle cx="500" cy="290" r="38" fill="#8B5CF6" />
    
    <!-- Violet Eye / Accent Circle -->
    <circle cx="500" cy="710" r="70" fill="#0B0F19" />
    <circle cx="500" cy="710" r="38" fill="#06B6D4" />
  </g>
</svg>
"""


def build_gradient_prism_svg() -> str:
    """Archetype 4: 3D Isometric Prism with smooth multi-stop linear gradients."""
    return """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1000 1000" width="100%" height="100%">
  <defs>
    <!-- Top Face Gradient: Cyan to Azure -->
    <linearGradient id="prism-top" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#00F5FF" />
      <stop offset="50%" stop-color="#0284C7" />
      <stop offset="100%" stop-color="#0369A1" />
    </linearGradient>

    <!-- Left Face Gradient: Radiant Violet to Cobalt -->
    <linearGradient id="prism-left" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#C084FC" />
      <stop offset="60%" stop-color="#6366F1" />
      <stop offset="100%" stop-color="#312E81" />
    </linearGradient>

    <!-- Right Face Gradient: Solar Amber to Crimson Flame -->
    <linearGradient id="prism-right" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#FDE047" />
      <stop offset="40%" stop-color="#F59E0B" />
      <stop offset="100%" stop-color="#B91C1C" />
    </linearGradient>

    <!-- Inset Cavity Gradient -->
    <linearGradient id="prism-core" x1="0%" y1="100%" x2="100%" y2="0%">
      <stop offset="0%" stop-color="#0F172A" />
      <stop offset="100%" stop-color="#38BDF8" />
    </linearGradient>
  </defs>

  <!-- Background -->
  <rect width="1000" height="1000" fill="#0B0F19" />

  <!-- Archetype 4: Continuous Gradients -->
  <g id="gradient-prism">
    <!-- Top Rhombus Face -->
    <polygon points="500,120 846,320 500,520 154,320"
             fill="url(#prism-top)" stroke="#0B0F19" stroke-width="4" stroke-linejoin="round" />

    <!-- Left Rhombus Face -->
    <polygon points="154,320 500,520 500,900 154,700"
             fill="url(#prism-left)" stroke="#0B0F19" stroke-width="4" stroke-linejoin="round" />

    <!-- Right Rhombus Face -->
    <polygon points="500,520 846,320 846,700 500,900"
             fill="url(#prism-right)" stroke="#0B0F19" stroke-width="4" stroke-linejoin="round" />

    <!-- Inner Floating Inset Hexagon -->
    <polygon points="500,320 673,420 673,620 500,720 327,620 327,420"
             fill="url(#prism-core)" stroke="#0B0F19" stroke-width="6" stroke-linejoin="round" />
  </g>
</svg>
"""


def build_topology_counters_svg() -> str:
    """Archetype 5: Nested annular rings, crosshair slot cuts, and fine stroke counters."""
    return """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1000 1000" width="100%" height="100%">
  <!-- Background -->
  <rect width="1000" height="1000" fill="#0B0F19" />

  <!-- Archetype 5: Topology, Holes & Counters -->
  <g id="topology-counters">
    <!-- Outer Annular Ring (R_out: 430, R_in: 340) via compound subpaths -->
    <path d="M 500,70 A 430,430 0 1,0 500,930 A 430,430 0 1,0 500,70 Z
             M 500,160 A 340,340 0 1,1 500,840 A 340,340 0 1,1 500,160 Z"
          fill="#38BDF8" fill-rule="evenodd" />

    <!-- Middle Annular Ring (R_out: 280, R_in: 190) -->
    <path d="M 500,220 A 280,280 0 1,0 500,780 A 280,280 0 1,0 500,220 Z
             M 500,310 A 190,190 0 1,1 500,690 A 190,190 0 1,1 500,310 Z"
          fill="#F43F5E" fill-rule="evenodd" />

    <!-- Central Solid Disc -->
    <circle cx="500" cy="500" r="100" fill="#38BDF8" />

    <!-- Central Counter Hole -->
    <circle cx="500" cy="500" r="45" fill="#0B0F19" />

    <!-- Precision Crosshair Gaps (Vertical & Horizontal Slots) -->
    <rect x="488" y="50" width="24" height="900" fill="#0B0F19" />
    <rect x="50" y="488" width="900" height="24" fill="#0B0F19" />

    <!-- Thin Concentric Trace Rings (Stroke-based counters) -->
    <circle cx="500" cy="500" r="455" fill="none" stroke="#38BDF8"
            stroke-width="4" opacity="0.6" stroke-dasharray="16 12" />
    <circle cx="500" cy="500" r="145" fill="none" stroke="#F43F5E"
            stroke-width="4" opacity="0.8" stroke-dasharray="10 8" />
  </g>
</svg>
"""


ARCHETYPES: list[BenchmarkArchetype] = [
    BenchmarkArchetype(
        id="01-monochrome-geometry",
        name="Crisp Monochrome Geometry",
        description="Sharp acute vertices, collinear segments, and corner fidelity under Douglas-Peucker reduction.",
        svg_filename="01-monochrome-geometry.svg",
        png_filename="01-monochrome-geometry.png",
        target_ssim=99.5,
        target_rmse_pct=1.0,
        target_psnr_db=38.0,
        svg_generator=build_monochrome_star_svg,
    ),
    BenchmarkArchetype(
        id="02-multicolor-flat",
        name="Multi-Color Flat Vector",
        description="12 flush interlocking polygons across 6 distinct hues testing color clustering and zero seams.",
        svg_filename="02-multicolor-flat.svg",
        png_filename="02-multicolor-flat.png",
        target_ssim=98.5,
        target_rmse_pct=2.0,
        target_psnr_db=32.0,
        svg_generator=build_multicolor_tangram_svg,
    ),
    BenchmarkArchetype(
        id="03-smooth-curves",
        name="Smooth Continuous Curves",
        description="Organic continuous cubic Bézier curves testing spline fitting vs piecewise polygonization.",
        svg_filename="03-smooth-curves.svg",
        png_filename="03-smooth-curves.png",
        target_ssim=98.0,
        target_rmse_pct=2.5,
        target_psnr_db=30.0,
        svg_generator=build_smooth_curves_svg,
    ),
    BenchmarkArchetype(
        id="04-gradient-prism",
        name="Continuous Gradients",
        description="Multi-face isometric 3D prism testing linear gradient regression and color quantization banding.",
        svg_filename="04-gradient-prism.svg",
        png_filename="04-gradient-prism.png",
        target_ssim=96.0,
        target_rmse_pct=3.5,
        target_psnr_db=28.0,
        svg_generator=build_gradient_prism_svg,
    ),
    BenchmarkArchetype(
        id="05-topology-counters",
        name="Topology, Holes & Counters",
        description="Nested concentric rings with evenodd hole punch, crosshair slots, and fine line traces.",
        svg_filename="05-topology-counters.svg",
        png_filename="05-topology-counters.png",
        target_ssim=98.0,
        target_rmse_pct=2.0,
        target_psnr_db=32.0,
        svg_generator=build_topology_counters_svg,
    ),
]


def generate_benchmark_assets(output_dir: Path = BENCHMARK_DIR, render: bool = True) -> list[BenchmarkArchetype]:
    """Generate all archetype SVGs and render high-resolution reference PNGs.

    Args:
        output_dir: Target directory (defaults to assets/testing/).
        render: If True, renders SVGs to reference PNGs via Chromium.

    Returns:
        The list of generated BenchmarkArchetype instances.
    """
    output_dir.mkdir(parents=True, exist_ok=True)

    can_render = chromium_available() if render else False

    for archetype in ARCHETYPES:
        svg_path = output_dir / archetype.svg_filename
        png_path = output_dir / archetype.png_filename

        # Write canonical vector SVG
        svg_content = archetype.svg_generator()
        svg_path.write_text(svg_content, encoding="utf-8")

        # Render ground-truth reference PNG at 1000x1000
        if can_render:
            render_svg(svg_path, png_path, width=1000, height=1000)

    return ARCHETYPES
