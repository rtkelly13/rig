---
name: evidence-review
description: >-
  Build a before/after evidence review and decision page styled with @rtkelly-labs/design-system
  (midnight dark default + sketch warm-paper light) that persists choices and sends a structured
  JSON/Markdown decision payload back to the agent session.
---

# Evidence review

Make one self-contained interactive review page (`index.html`) for comparing **Before** and **After** evidence, recording explicit per-item decisions and notes, and returning a structured decision payload straight to the active agent session (or copying it when opened standalone).

Read `reference/design-system.md` before styling or adding components, and `reference/decision-payload.md` before changing the output payload shape.

## Flow

1. **Gather real evidence first.** Read the before/after metrics, diffs, screenshots, test results, or Diffra baselines from the source material. Never invent numbers or placeholder comparisons; if a metric is missing, show `N/A` and state what was not measured.
2. **Replace all starter placeholders in `index.html`.** Keep the CSS tokens, layout structure, persistence wiring (`db` + `hot` + `localStorage` fallback), and send/copy controls from `starter/index.html`. Populate `REVIEW_DATA` with the real title, context metadata, summary metrics, and decision items.
3. **Structure each item for fast judgment.** Every decision card must show:
   - Stable `id` (e.g. `item-1`), short title, risk/status tag (`pass`, `warn`, `fail`, `info`), and concrete **Before** vs **After** panes (diffs, numbers, screenshots, or behaviour).
   - Four explicit decision buttons: `ACCEPT`, `REVISE`, `REJECT`, `DEFER`, plus a per-item note input for conditions or rationale.
   - Optional raw evidence payload collapsed behind a `<details>` disclosure in a `surface.sunken` well.
4. **Verify visually before handing over.** Take a `snapshot` in both `midnight` and `sketch` if available, check there is no horizontal overflow, and confirm all interactive decision buttons update the summary counts and payload preview.

## Style

Follow `@rtkelly-labs/design-system` (`reference/design-system.md`) strictly:

- **Two independent themes:** `midnight` (Brutalist Neon Terminal, `#0a0a1a` ground) is the default; `sketch` (Warm Architectural Paper, `#f5f3ec` ground) is available via the top-bar theme toggle.
- **Sharp brutalist geometry:** `0px` border-radius on every element; `2px` solid load-bearing borders; hard-offset `0px`-blur shadows (`2px 2px 0 0` / `4px 4px 0 0`). No blurry drop shadows or gradients.
- **Type budget:** `Inter` for body text, labels, table headers/cells, and buttons; `Space Grotesk` for display and section headings; `IBM Plex Mono` only for large stat figures and real code, paths, commands, or hashes — never small captions.
- **Bracket & glyph budget:** Keep brackets to the single page title (`[ EVIDENCE REVIEW ]`) and at most one primary action. Use ASCII glyphs (`>`, `✓`, `!`, `✕`, `•`), never emoji.
- **Density:** Keep the status strip, stat cards, and before/after panes compact and full-width so the reviewer scans evidence without excessive scrolling.

## Starter

`starter/index.html` provides the complete shell:

- Full literal `--ds-*` token blocks for both `midnight` and `sketch` (from `@rtkelly-labs/design-system/src/theme.css`).
- Top context bar, stat summary strip, filter bar, before/after item cards with `--ds-delta-*` diff highlighting, global constraints input, collapsible payload preview, and `SEND TO AGENT` (`room.sendToAgentSession`) + `COPY NOTES` buttons.
- Replace the `REVIEW_DATA` object inside `<script>` (and `<title>` / `<meta name="description">`) with real evidence; keep the decision schema in `reference/decision-payload.md` intact.

## Choices

- **Many items (>10):** Group items by domain or severity and keep the filter bar (`ALL`, `UNDECIDED`, `NEEDS REVISION`, `ACCEPTED`) visible so the reviewer can focus on undecided items first.
- **Visual/image evidence:** Embed real before/after images side-by-side inside the `.pane` wells (copied beside `index.html` or uploaded via `assets`), never mocked boxes.
- **Standalone browser (no active agent session):** `room.canSendToAgentSession()` will be false; disable or relabel the send button cleanly and keep `COPY NOTES` prominent so the reviewer can paste the structured payload back manually.
- **No external network calls:** Keep all tokens and logic self-contained in `index.html` (system font fallbacks work cleanly offline).

## Before you finish

- [ ] `<title>` and `<meta name="description">` describe this specific review accurately.
- [ ] Every Before/After pane contains verified evidence (no leftover starter placeholders).
- [ ] Zero border-radius, zero soft shadows, zero emojis, and both `midnight` and `sketch` themes render cleanly.
- [ ] Clicking `ACCEPT` / `REVISE` / `REJECT` / `DEFER` persists state and updates the live structured payload preview.
- [ ] `SEND TO AGENT` (when available) and `COPY NOTES` emit valid `rtkelly-labs.evidence-review/1` output.
