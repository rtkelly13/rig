---
name: "Chrome Tab Triage"
enabled: true
role: personal
os: [macos]
provider: antigravity
schedule: "0 9,21 * * *"
timezone: Europe/London
repo: personal/rig
workspace_mode: existing
precheck: 'pgrep -xq "Google Chrome"'
precheck_timeout: 15
missed_run_grace_minutes: 180
reuse_session: false
---
Triage open Google Chrome tabs on this machine using `rig triage tabs` (staleness + URL rules) and LLM judgment to classify stale tabs into **Keep / Recover / Discard**, close them cleanly, and self-improve the URL rules over time:

1. Run `rig chrome-tabs prune --unattended`. If it reports `Skipped:` because a live call is active, stop immediately and report that the run was skipped.
2. Refresh staleness and generate a structured triage plan:
   - Run `rig triage tabs refresh --no-github` to update open/idle ages in `rig.db` (including reopen detection).
   - Run `rig triage tabs plan --json --include-stale-review --propose-vault --idle-minutes 1440` (24h staleness threshold) and `rig chrome-tabs list --json` to inspect every open tab, its idle duration, URL rule match, and suggested action.
3. Contextually stack related open PRs (for active/non-stale PRs being kept) and keep only the lowest open PR tab per stack:
   - Whenever a repository has 2+ open PR tabs that are NOT already stale, inspect their branches, titles, descriptions, and changed files with `gh pr list` / `gh pr view`.
   - If the upper PR branch already builds cleanly on the lower PR without needing a rebase and they are not yet in a GitHub stack, link them bottom-to-top with `gh stack link <bottom-url> <top-url>`.
   - If overlapping PRs both target the default branch (e.g. `main`) and need a rebase before `gh stack link`, do NOT rebase or force-push unattended; report them under "Stackable PRs (needs rebase)".
   - For any detected stack, mark upper PR tabs as `recover` so only the lowest open PR tab stays open.
4. Classify every remaining tab into **Keep**, **Recover**, or **Discard** (respecting staleness and `config/chrome-tab-triage.json`):
   - **Hard keep (never close)**: active/selected tab, pinned tabs, audible tabs, any video/voice call (Meet, Zoom, Teams, Slack huddle), and configured single-per-profile keeps (single Gmail, Google Calendar).
   - **Keep**: recently active work (<24h idle), active local dev apps (<24h idle), and tabs explicitly marked `keep` by URL rules or prior user decision.
   - **Recover (`action: "recover"` — or `"vault_queue_and_close"` for strong Obsidian vault candidates)**: stale (>=24h idle) tabs you might want later — stale open PRs/issues, repos, docs/reference, stale local dev apps, or anything matching a `recover` URL rule. Closing with `recover` ingests the tab into `rig.db` (`rig triage tabs list --bucket recovered`) so it is searchable later without cluttering Chrome.
   - **Discard (`action: "discard"`)**: dead/one-shot pages (completed OAuth/login/SSO/callback, blank/new-tab, 404/error), finished searches, parked/marketing pages, one-off admin/domain/trademark consoles once stale, and anything matching a `discard` URL rule.
   - When a recent (<24h) tab is ambiguous, keep it and list it under "Borderline (kept)".
5. Apply the final JSON plan via `rig triage tabs apply <plan-file> --json` (put the temporary plan file under `temp/triage/`). Never pass `--force-protected`.
6. Self-improve URL rules:
   - Run `rig triage tabs rules --suggest --json` to inspect rule suggestions learned from repeated Keep/Recover/Discard outcomes and reopened tabs.
   - If high-confidence suggestions exist (e.g. a discarded host was reopened, or a host has consistent repeated decisions) and a machine config overlay is configured (`RIG_CONFIG_DIR`), apply them with `rig triage tabs rules --apply --json` and report every rule added/promoted. Otherwise list suggestions in the summary for review.
7. Run `rig chrome-tabs organise --unattended --no-github --no-sites --idle-minutes 1 --wait-minutes 5` to group remaining tabs when idle. Wait for it to finish completely before continuing. If it stops with a macOS Accessibility error, do not retry in a loop; record the exact message and continue.
8. Clean up old Orca tabs for this automation (older than 48 hours): use the resolved Orca CLI (`ORCA_CLI_COMMAND` or `orca`) to run `automations runs --id 86f3e0ad-e2cc-4885-9611-812070b84e83 --json` and `terminal list --json`. For any completed run older than 48 hours (by `createdAt`/`startedAt`) whose `terminalSessionId` matches a tab in `terminal list`, or any exited Chrome Tab Triage run tab not belonging to a run from the last 48 hours (never close the current running tab), close it with `terminal close --terminal <handle> --tab --json`.
9. Run `rig chrome-tabs list --json` once more and output a concise summary: before/after tab counts, tabs pruned by `rig`, PR stacks linked or flagged for rebase, tabs categorized as **Keep / Recover / Discard** (with brief reasons), URL rule suggestions/updates applied, grouping outcome, old Orca run tabs cleaned up, and any borderline tabs left open.
