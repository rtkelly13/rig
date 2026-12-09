# ADR 0029: Brand Masters Are Committed Files, and Only the Cut Export Is Ported

- **Status:** Proposed
- **Applies to:** managed brand assets under `assets/`, `rig image`
- **Amends:** [ADR 0018](0018-brand-asset-governance.md) (items 1–4 and governance rules 4 and 6) and
  [ADR 0024](0024-image-pipeline-in-csharp.md) (the full port of `image_drift`)

## Context

`tools/image-drift` was the last Python in rig: about 15,700 lines with its own uv project and two CI jobs. ADR 0024
planned to port all of it. Four commands had been ported (`rig image edges`, `cross-check`, `pathways`,
`simplify`); the rest had not: parametric builders, `explore`, `promote`, `vectorize`, `favicon`, `diagnose`, the
Asset Studio API (`serve`) and its `/studio` page.

Most of that machinery exists to produce a master by tracing a reference raster and nudging parameters until a
drift score beats the incumbent. Image models now produce project-style marks directly (Gemini's Nano Banana 3, GA
in the Gemini API on 2026-12-08, also emits transparent PNGs and layered SVG), so porting the explore-and-promote
loop is no longer worth its cost. What every master still needs is the cut export: the files the estate actually
ships, derived from `production-cuts.csv`.

## Decision

1. **Port the cut export only.** `rig image cuts` writes every row of `production-cuts.csv`: `png` rows render with
   Chromium, `svg` rows copy the source, `ico` rows bundle 48, 32 and 16 px. Every cut of both projects was
   pixel-identical to the Python `export-avatar` on Chromium 151 and 156 before the Python was deleted.
2. **Delete `tools/image-drift`** in the same change, with `experiments/image-stack-eval` (ADR 0024 item 6), the
   `/studio` page and both CI jobs. Nothing else is ported.
3. **The master is the committed SVG** at `assets/<project>/<project>.svg` (or its declared name), and the favicon
   source is the committed `assets/<project>/favicon.svg` beside it. A master changes through an ordinary reviewed
   PR, however it was produced, followed by `rig image cuts`.
4. **The frozen builder SVGs move to `src/Rig.Image/builder_assets/`.** They are inputs to `rig image pathways` and
   its oracle tests, not the source of truth.

### ADR 0018's rules after this change

| Rule | State |
| --- | --- |
| 1. Strict CSV derivation | Kept: `rig image cuts`; `ProductionCutsTests` checks each row names a committed cut of its size |
| 2. Folder isolation | Kept: `rig image cuts` writes only into `production-cuts/` unless `--output-dir` is given |
| 3. Rogue file exclusion | Kept: `ProductionCutsTests` fails on a file the CSV does not declare |
| 4. Build output equals master (manifest digest) | Retired: the committed SVG is the master; there is no second copy to compare |
| 5. Intermediates are ephemeral | Kept, by convention: scratch goes to `temp/` |
| 6. Dual co-refinement through `image-reconcile diagnose` | Retired with `diagnose` |
| ADR 0018 items 1–4: traced master in `builder_assets`, `promote` as the only path, the promotion gate | Retired: review replaces the gate. `Rig.Image.Promotion` remains as the cross-check's verdict comparison |

## Consequences

- No `.py` or `.pyi` file remains, and ls-lint bans them in every folder. Python left on purpose: the Windows
  `pythonw` task launcher, `uvx mdformat` (`rig md-lint`) and `uvx zizmor` in CI.
- A master can regress without a score stopping it. Review is the gate, and `rig image cross-check` and
  `rig image pathways` still report drift on request.
- The committed cuts are not all what `rig image cuts` writes today: rtkelly-labs `favicon-512.png` and several
  parquet-source-generator favicons and avatars differ (they came from the retired `favicon` command or an older
  master). Regenerating them changes brand output, so it is a separate, reviewed change.
- An image model's output still needs a vector master and a favicon variant before `rig image cuts` can run; how
  those are produced is outside rig.

## References

- [`docs/brand-assets/README.md`](../brand-assets/README.md)
- [`src/Rig.Image/ProductionCuts.cs`](../../src/Rig.Image/ProductionCuts.cs)
- [`tests/Rig.Image.Tests/ProductionCutsTests.cs`](../../tests/Rig.Image.Tests/ProductionCutsTests.cs)
