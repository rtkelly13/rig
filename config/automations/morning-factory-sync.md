---
name: "Morning Factory Sync & Summary"
enabled: true
role: personal
os: [macos]
provider: antigravity
schedule: "30 7 * * *"
timezone: Europe/London
repo: personal/rig
workspace_mode: existing
missed_run_grace_minutes: 720
reuse_session: false
---
Sync shared factory state from dev-linux to this Mac and produce one crisp, scannable Morning Factory Digest. Stay strictly READ-ONLY across all git repositories, GitHub PRs/issues, Google Drive, and Beads writes (only `rig explore sync` and `bd dolt pull` sync reads are permitted).

1. SYNC SHARED STATE TO MAC
- Run `rig explore sync --if-configured --json` to perform two-way Tailscale sync of `exploration_sources` (including `url` and `machine_url`) and `explored_urls` with `dev-linux` (`http://100.66.13.122:8090`). Record exact `local_stats` and `remote_stats` (or any error if `dev-linux` is unreachable).
- Run `cd /Users/ryankelly/code/rtkelly-labs/estate-memory && bd dolt pull` to pull latest Beads state.
- Check `rig tools status web` so the digest confirms whether local `http://127.0.0.1:8090/ops/explore` is live.

2. INSPECT OVERNIGHT FACTORY & VAULT RUNS
- Run `orca automations runs --environment 100.66.13.122 --id 2ab62d49-bcf5-4bd0-9cba-e07353716c7d --json` to read the latest run of `Overnight Read-Only Factory Fact-Finding & Exploration` (run number, status, timing, error, and `outputSnapshot`).
- Run `orca automations runs --id c55da3c4-db37-4b1d-8dfe-e00cad6d3b29 --json` and `gh pr list --repo rtkelly13/obsidian-vault --state open --search "[vault-auto] in:title" --json number,title,url,isDraft,createdAt` to summarize Mac vault automation activity and any open Draft PRs waiting for review.

3. INTERROGATE LOCAL SYNCED DB & BEADS
- Run `rig explore sources --json` to count total / active / paused sources and list newly proposed or paused (`enabled == false`) sources with their homepage `url`, optional `machine_url`, and `notes`.
- Run `rig explore urls --verdict watchlist --limit 30 --json` to surface watchlist items recorded in the last 24 hours.
- Run `cd /Users/ryankelly/code/rtkelly-labs/estate-memory && bd list --status open --json` to list open `explore`-labeled spike Beads and ready factory Beads.

4. CLEAN UP OLD ORCA RUN TABS (>48 HOURS)
- Look up this automation id via `orca automations list --json` (matching name "Morning Factory Sync & Summary"), then inspect `orca automations runs --id <id> --json` and `orca terminal list --json`. Close completed run tabs older than 48 hours with `orca terminal close --terminal <handle> --tab --json` (never close the current running tab).

5. DELIVER CRISP MORNING FACTORY DIGEST (6 SHORT SECTIONS)
- **Sync Status:** `rig explore sync` delta, `bd dolt pull` status, and link to `http://127.0.0.1:8090/ops/explore`.
- **Overnight Factory Run (`dev-linux`):** Run #, status, duration, sources checked / URLs recorded, top watchlist signals (clickable URLs), and any urgent host/security alerts.
- **Feature Exploration Spikes (`explore` Beads):** Findings & A/B calls from last night for any open `explore` Beads (e.g. `em-gyj`).
- **Paused / Proposed Sources to Review:** Concise table (`id`, `url`, `machine_url`, rationale) to Enable or Delete (tombstone) in `/ops/explore`.
- **Vault Automation:** Any open `[vault-auto]` Draft PRs or last 24h status.
- **2-Minute Morning Decision Menu:** The top A/B or Yes/No calls from the overnight run.
