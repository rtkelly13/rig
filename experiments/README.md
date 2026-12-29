# Experiments in Rig

This directory houses technical, visual, and architectural experiments directly inside **`rig`**, consolidating developer tooling and prototypes into one unified environment.

---

## Active Experiments

| Experiment | Focus & Technologies | Location / Launch |
|---|---|---|
| **[C4 as OKF](c4-okf/README.md)** | C4 diagrams kept as an Open Knowledge Format bundle: zoom-in across documents, composition (fan-in, merged model, expand), level and refinement checks; rendered by vendored Pele. | `rig c4 check` · `rig web` → sidebar **C4 architecture**, or `/c4/` |
| **Asset Drift Reconciler** | Deterministic vectorization, SSIM / PSNR / RMSE scoring, and decomposed luminance vs chrominance drift diagnostics. | `uv run --project tools/image-drift image-reconcile serve` |
| **[C# image stack evaluation](image-stack-eval/README.md)** | ImageSharp, SkiaSharp, Svg.Skia and Playwright measured against image_drift (issue #317, ADR 0024). Not in `rig.slnx` or CI. | Two steps (Python reference dump, then `run`); see [its README](image-stack-eval/README.md#run) |
| **[Open Artifacts templates](open-artifacts/README.md)** | Self-contained Open Artifacts templates styled with `@rtkelly-labs/design-system` (`evidence-review` before/after decision sheet returning structured JSON via `room.sendToAgentSession`). | `open-artifacts types install ./experiments/open-artifacts/evidence-review` |

---

## Architecture & Principles

1. **Zero Resource Waste**: Experiments run on-demand or inside `rig web`'s low-footprint server (`~25 MB RAM`, `0% CPU` idle) instead of spawning separate Node/Next.js servers.
2. **Direct Asset Pipeline**: Visual experiments can directly export production cuts to `assets/<project>/` and estate clones.
3. **Estate Visibility**: Experiments are directly accessible through the `rig web` control plane dashboard.
