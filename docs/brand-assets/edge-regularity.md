# Edge regularity

Part of the [brand assets](README.md) guide.

## 3a. Edge regularity — a renderer-free target metric

Drift answers "does this look like the reference?". It cannot answer "are the
edges geometrically correct?", because the reference raster's own edges are not
exact. Those are separate axes of quality, and optimising the first can preserve
defects in the second.

An isometric mark is built on a small set of canonical axes — 30°/90°/150° for
the rtkelly-labs loops — so every facet edge should lie on one of them. A raster
trace does not know that: it follows anti-aliased pixel boundaries and emits
edges a degree or two off-axis, plus short jogs where it stepped around a pixel
corner. Measured on the committed master:

| Measure | Value |
|---|---|
| Axis conformance | **36.4%** of edge length exactly on-axis (±0.5°) |
| Within 3° of an axis | 81.2% of edge length |
| Micro segments (<5px) | 160 |
| Off-axis edges (≤6°) | 149 |
| Staircase runs | 35 |

The 81.2% figure independently corroborates the **81.6%** edge correlation that
the retired Python `diagnose` command reported against the reference — two different methods measuring the
same defect.

```bash
rig image edges -p rtkelly-labs                        # report
rig image edges -p rtkelly-labs --min-conformance 36   # CI ratchet
rig image edges -p rtkelly-labs --fix out.svg          # repair + score
```

### Why it works as a gate

Unlike SSIM, this needs no renderer — it is arithmetic over parsed path data, so
it runs everywhere the test suite runs. (The drift tests need Chromium and live in
`Rig.Image.BrowserTests`; the conformance tests never do.) The deleted Python suite (`test_edge_regularity.py`,
in git history) pinned it to be the following, and `tests/Rig.Image.Tests/PathwaysOracleTests.cs`
holds the C# port to that Python's output exactly:

- **deterministic** — bit-identical across runs and processes;
- **invariant** to path order, whitespace, and translation. Float summation is
  order-dependent, so the published score is rounded at the boundary
  (`EdgeReport.ConformancePrecision`) to make that invariance exact rather than
  approximate;
- **sensitive** — regularization moves it from 36.4% to ~68%.

**Conformance alone is not sufficient.** A staircase built from exactly-on-axis
segments scores 100% while still reading as jagged, which is why the report
carries micro-segment and staircase counts alongside the percentage and the
ratchet gates on both.

### The trade it exposes

`--fix` snaps near-axis edges onto their axes and rebuilds corners as the
intersections of consecutive snapped lines, so corners stay sharp rather than
being rounded off the way a distance-threshold simplifier leaves them. On the
current master that roughly doubles conformance and removes the visible
stair-stepping — **and costs about 0.004 SSIM against the reference**, because
the reference's own edges are not exactly on-axis.

That is a design decision, not a regression, so `--fix` writes and scores but
never promotes. The promotion gate is deliberately not wired to conformance:
it exists to stop accidental drift regressions, not to arbitrate a deliberate
geometric correction.
