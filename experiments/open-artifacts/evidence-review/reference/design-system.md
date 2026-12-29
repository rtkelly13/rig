# `@rtkelly-labs/design-system` Reference for Evidence Pages

Distilled from `@rtkelly-labs/design-system` (`design.md`, `machine.design.md`, and `packages/design-system/src/theme.css`).

## Visual Identity

- **Two independent themes** (`data-theme="midnight"` dark default; `data-theme="sketch"` warm paper light). Neither is a colour inversion of the other.
- **Information density:** High. Full-width tables and multi-pane diffs; compact operational cockpit feel.
- **Hard edges only:** `0px` border-radius everywhere (`rounded-none`), `2px` solid load-bearing borders, hard-offset shadows with `0px` blur (`2px 2px 0 0`, `4px 4px 0 0`).
- **Tone:** Terse, operational verbs (`ACCEPT`, `REVISE`, `REJECT`, `DEFER`, `SEND TO AGENT`, `COPY NOTES`).

## Typography Budget

| Role | Stack | Use |
|---|---|---|
| Body (`--ds-font-body`) | `Inter`, system sans | Running text, labels, table headers/cells, captions, buttons |
| Display (`--ds-font-display`) | `Space Grotesk`, `Inter`, sans | Page title, section headings (plain, heavy, bottom rule) |
| Mono (`--ds-font-mono`) | `IBM Plex Mono`, monospace | Large stat values and real code, file paths, commands, hashes — **never** small captions or table prose |

## Core Literal Tokens

### `midnight` (Dark Default)

| Token | Value | Role |
|---|---|---|
| `--ds-surface-base` | `#0a0a1a` | Page canvas |
| `--ds-surface-raised` | `#14142a` | Cards, controls, top bar |
| `--ds-surface-sunken` | `#050510` | Code wells, inputs, disclosures |
| `--ds-text-primary` | `#ffffff` | Primary copy & figures |
| `--ds-text-secondary` | `#c3c3d4` | Secondary copy |
| `--ds-text-muted` | `#9d9db4` | Muted metadata |
| `--ds-text-inverse` | `#0a0a1a` | Text on solid accent fills |
| `--ds-border-strong` | `#ffffff` | Load-bearing 2px frames |
| `--ds-border-default` | `#9d9db4` | Secondary borders |
| `--ds-border-subtle` | `#33334d` | Hairline dividers |
| `--ds-accent-primary` | `#22d3ee` | Primary action / active tab (Cyan) |
| `--ds-accent-secondary` | `#facc15` | Secondary highlight (Yellow) |
| `--ds-accent-tertiary` | `#f955a4` | Tertiary highlight (Pink) |
| `--ds-intent-info` | `#22d3ee` | Informational state |
| `--ds-intent-success` | `#39ff14` | Pass / accepted |
| `--ds-intent-warning` | `#facc15` | Warn / revise |
| `--ds-intent-danger` | `#f955a4` | Fail / reject |
| `--ds-delta-added` / `--ds-delta-ground-added` | `#39ff14` / `#0f2a17` | After / additions |
| `--ds-delta-removed` / `--ds-delta-ground-removed` | `#ff586e` / `#2e1020` | Before / removals |
| `--ds-delta-moved` / `--ds-delta-ground-hunk` | `#c3afff` / `#1c1c38` | Moved / hunk header |
| `--ds-shadow-color` | `#ffffff` | Hard-offset shadow ink |

### `sketch` (Warm Paper Light)

| Token | Value | Role |
|---|---|---|
| `--ds-surface-base` | `#f5f3ec` | Warm drafting paper canvas |
| `--ds-surface-raised` | `#ffffff` | Cards, controls, top bar |
| `--ds-surface-sunken` | `#efeadf` | Code wells, inputs, disclosures |
| `--ds-text-primary` | `#23262e` | Graphite primary ink |
| `--ds-text-secondary` | `#33373f` | Secondary ink |
| `--ds-text-muted` | `#5c5546` | Pencil muted ink |
| `--ds-text-inverse` | `#f5f3ec` | Text on solid dark/accent fills |
| `--ds-border-strong` | `#23262e` | Load-bearing 2px frames |
| `--ds-border-default` | `#8f8672` | Secondary borders |
| `--ds-border-subtle` | `#c8c3b4` | Hairline dividers |
| `--ds-accent-primary` | `#1450d7` | Primary action (Blue ink) |
| `--ds-accent-secondary` | `#006b2e` | Secondary highlight (Green ink) |
| `--ds-accent-tertiary` | `#bd0010` | Tertiary highlight (Red ink) |
| `--ds-intent-info` | `#1450d7` | Informational state |
| `--ds-intent-success` | `#006b2e` | Pass / accepted |
| `--ds-intent-warning` | `#974503` | Warn / revise (Ochre) |
| `--ds-intent-danger` | `#bd0010` | Fail / reject |
| `--ds-delta-added` / `--ds-delta-ground-added` | `#006b2e` / `#dcefdc` | After / additions |
| `--ds-delta-removed` / `--ds-delta-ground-removed` | `#bd0010` / `#f6dcd8` | Before / removals |
| `--ds-delta-moved` / `--ds-delta-ground-hunk` | `#7d00f4` / `#e7e2d4` | Moved / hunk header |
| `--ds-shadow-color` | `#23262e` | Hard-offset shadow ink |

## Negative Guardrails

- Never use rounded corners (`border-radius` must remain `0`).
- Never use blurred drop shadows, soft glows, or linear gradients.
- Never use emoji as section markers or status icons — use ASCII (`>`, `✓`, `!`, `✕`, `•`) plus an explicit word.
- Spend brackets at most once or twice per page (the page title, never section headings or badges).
- Never set dense metadata or table prose in small monospace; keep prose in `Inter` with `font-variant-numeric: tabular-nums`.
