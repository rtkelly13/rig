# Handover: `rtkelly-labs` Logo Rebaselining & Vector Engine

> **For the incoming Gemini Agent / Pair Programmer:**
> This document establishes the exact ground truth, history, failure modes, and technical specifications for the `rtkelly-labs` brand mark and its deterministic vectorization harness. Read this carefully before running commands or generating assets.

---

## 1. Ground Truth Baseline Asset

The official, approved baseline image for the `rtkelly-labs` brand mark is **Candidate 1**:
* **Repo Master PNG:** [`assets/rtkelly-labs.png`](../assets/rtkelly-labs.png) ($1024 \times 1024$)
* **Repo Master SVG:** [`assets/rtkelly-labs.svg`](../assets/rtkelly-labs.svg) (Lossless vector container)
* **Brain Master Archive:** `/Users/ryankelly/.gemini/antigravity-cli/brain/09c871e1-e7de-43eb-a251-1e845e4235f6/logo_opt3_smooth_crossover_1789728841865.jpg`

### Visual & Architectural Properties
* **Interlocking Hexagonal Prisms:** Two hollow hexagonal loops aligned to strict isometric axes ($30^\circ, 90^\circ, 150^\circ$).
* **Clean Unbroken Crossover Beams:** The center features crossing diagonal rectangular isometric beams where one beam cleanly passes over the under-beam. **Crucially, there are NO longitudinal dividing lines, seams, or cuts running down the middle of the beam faces.**
* **Rich Planar Lighting & Depth:** Luminous electric cyan (`#00F2FE`) to vibrant azure (`#0C96D6`) and deep cobalt/navy (`#153C9E`), with subtle 3D edge bevels and ambient drop shadows beneath the crossover.

---

## 2. History & Analysis of Previous Failure Modes

### What Failed (Do NOT Repeat These Pitfalls)

1. **Pitfall 1: Naive Raster Auto-Tracing (VTracer / Potrace)**
   * *What happened:* Running auto-tracers on the raster image quantized the smooth gradients into ~20–90 flat, stepped color bands.
   * *The failure:* The borders between those color bands formed jagged micro-staircase contours, creating severe aliasing, muddy shadows, and an ugly stepped elevation map look.
2. **Pitfall 2: Overly Simplistic Code-Drafted CAD Polygons**
   * *What happened:* Writing a raw Python/SVG script with flat unshaded polygons and basic 2-stop linear gradients.
   * *The failure:* Stripped away the subtle 3D lighting, ambient occlusion, depth layers, and edge bevels, making the logo look flat and lifeless compared to the baseline.
3. **Pitfall 3: Path References in Obsidian**
   * *What happened:* Referencing images via `/Users/ryankelly/...` in markdown notes viewed in Obsidian threw `"could not be found"` errors.
   * *Why:* Obsidian treats leading slashes as vault-relative, not OS-root relative. For Obsidian notes, embed self-contained base64 data URIs (`data:image/png;base64,...`) or place assets in the vault with `![[filename.png]]`.

---

## 3. High-Value Reference: Downloaded Hybrid Pipeline Research

The user downloaded an architectural guide in [`~/Downloads/Python PNG to SVG Conversion Tools.md`](file:///Users/ryankelly/Downloads/Python%20PNG%20to%20SVG%20Conversion%20Tools.md). Key concepts to implement:

1. **Semantic Separation:**
   * Separate hard geometric boundaries (silhouettes, seam channels, and outer facets) from continuous tone transitions.
2. **Linear Gradient Plane Regression ($L = Ax + By + C$):**
   * Within each identified planar facet, treat pixel coordinates $(x, y)$ and luminance/chrominance as 3D points and fit a plane via Ordinary Least Squares.
   * If $R^2 > 0.80$, extract the gradient vector angle $\theta = \arctan(B/A)$ and start/end stop colors to synthesize **native SVG `<linearGradient>` elements** across pure polygons, rather than slicing into quantized bands.
3. **Layer Stacking vs. Cutouts:**
   * Stack layers (`hierarchical="stacked"`) with dark seam strokes (`#1D2633`) to prevent anti-aliasing hairline light leaks.

---

## 4. Current Workspace State

* **Repository:** `/Users/ryankelly/code/personal/shared-utilities`
* **Active Branch:** `feat/logo-perfection-and-docs`
* **Modified Files:**
  * `assets/rtkelly-labs.png` (Overwritten with Baseline Candidate 1)
  * `assets/rtkelly-labs.svg` (Lossless responsive SVG container)
* **Untracked Docs:**
  * `docs/image-vectorization-harness.md`
  * `docs/LOGO_REBASELINE_HANDOVER.md` (this file)

---

## 5. Immediate Action Plan for the Incoming Session

### Task A: Build the Native SVG Synthesis Engine
* Build a specialized generator in `src/shared_utilities/image_drift/` (or script) that:
  1. Defines the clean CAD polygon geometry for the baseline's hexagonal loops, bevels, and clean crossover beams.
  2. Synthesizes native SVG `<linearGradient>` and `<filter>` elements for the cyan-to-azure lighting and crossover drop shadow.
  3. Outputs a pure, resolution-independent vector SVG (`< 15 KB`) that retains the visual depth of Candidate 1 with **zero staircase aliasing**.

### Task B: Calibrate the Drift & Verification Harness
* Update `src/shared_utilities/image_drift/` so that `uv run image-reconcile compare` defaults to [`assets/rtkelly-labs.png`](../assets/rtkelly-labs.png) as its ground-truth reference.
* Verify automated scoring: Target SSIM $> 98.0\%$, PSNR $> 30\text{ dB}$, RMSE $< 3.0\%$.

### Task C: Multi-Resolution Asset Exports
* Export production-ready icon cuts for GitHub organization and web use:
  * `assets/avatar-500x500.png`
  * `assets/avatar-180x180.png`
  * `assets/favicon-32x32.png`
  * `assets/favicon-16x16.png`

### Task D: PR & Estate Governance
* Run test suite: `uv run pytest`
* Run type & lint checks: `uv run ruff check` and `uv run pyright`
* Open Pull Request on `feat/logo-perfection-and-docs` and squash-merge to `main`.

---

## 6. Rules of Engagement & Invariants

1. **Python Execution:** Always use bare `uv run` or `uv`. **NEVER** run bare `python` or `python3` (it is blocked), and **NEVER** use full paths like `/Users/.../uv`.
2. **Git Workflow:** Linear history with PR squash-and-merge; never commit directly to primary branches.
3. **File Scheme Links:** All links in responses must be clickable markdown links using the `file://` scheme.
