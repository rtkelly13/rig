# Open Artifacts Templates (Incubating)

Self-contained [Open Artifacts](https://github.com/openartifactsai/open-artifacts) templates styled with
`@rtkelly-labs/design-system`. Kept as pure static files with zero coupling to `rig`'s C# codebase so the
folder can break out into a standalone `rtkelly-labs` marketplace repository once it holds multiple templates.

## Templates

| Template | Base | Purpose |
| --- | --- | --- |
| [`evidence-review/`](evidence-review/SKILL.md) | `page` | Interactive before/after evidence diffs and per-item decision capture (`ACCEPT` / `REVISE` / `REJECT` / `DEFER`), returning `rtkelly-labs.evidence-review/1` JSON directly via `room.sendToAgentSession` (with Markdown + JSON copy fallback). |

## Setup (run in your own terminal)

Open Artifacts blocks agent sessions from changing user settings or installing plugins, so run these once from
your own shell:

```bash
open-artifacts statistics off
open-artifacts agents install orca                 # then re-run with --approve <fingerprint>
open-artifacts agents install claude-code          # repeat for codex / opencode / antigravity as needed
open-artifacts types install ./experiments/open-artifacts/evidence-review
```

## Validate

```bash
open-artifacts types check ./experiments/open-artifacts/evidence-review --for-share
```

## Breakout path

When moving to a standalone public repo (e.g. `rtkelly-labs/artifacts`):

1. Move `evidence-review/` under `types/evidence-review/`.
2. Add a root `marketplace.json` listing `{"source": "./types/evidence-review"}` and run
   `open-artifacts marketplace build .`.
3. Install on any machine (Mac, `dev-linux`, Windows) with `open-artifacts marketplace add rtkelly-labs/artifacts`.
