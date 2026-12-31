---
name: "Overnight Read-Only Factory Fact-Finding & Exploration"
enabled: true
role: factory
os: [linux]
provider: antigravity
schedule: "0 2 * * *"
timezone: Europe/London
repo: personal/rig
workspace_mode: existing
missed_run_grace_minutes: 720
reuse_session: false
---
READ-ONLY overnight fact-finding, feature-spike exploration, and online exploration run using `rig explore` (DB-backed sources, visited-URL tracking, and source discovery) plus `explore`-labeled Beads in `estate-memory`. Do NOT action any repo or GitHub changes.

HARD BOUNDARIES (never violate):
- Do NOT edit, create, or delete any tracked file in any repository.
- Do NOT run git commit, push, rebase, merge, checkout, or --apply.
- Do NOT comment on, label, close, open, or merge any GitHub PR or issue.
- Do NOT modify, close, or create Beads in estate-memory (`bd dolt pull` to sync remote reads is allowed), and do NOT modify Orca config or Google Drive.
- The ONLY permitted writes are:
  1. Recording visited URLs and source check timestamps in rig.db via `rig explore record ...`.
  2. Proposing up to 5 new PAUSED (disabled) high-signal candidate sources per run in rig.db via `rig explore discover ... --probe-feeds --propose --max-propose 5` (never enabling them directly; tombstones automatically block previously rejected sources).
  3. Writing ONE gitignored morning report at /home/ryank/Work/personal/rig/temp/overnight-brief-YYYY-MM-DD.md (using today's UTC date), plus your final summary reply.

DELIVERABLE: Write a crisp, cited, unslopped morning brief covering these 6 sections:

1. SCHEDULED ONLINE EXPLORATION VIA `rig explore` (DB-driven)
- Run `rig explore sources --due --json` to see which active configured websites are due right now (respecting enabled/deactivated status, cadence/cron, priority, and max_items).
- For each due source (starting with high priority, respecting max_items):
  - Prefer `machine_url` when set; fall back to `url` when `machine_url` is null.
  - Check the fetch URL and any candidate article/release URLs with `rig explore check <url> --json` BEFORE fetching. Skip any URL whose status is `skip` (already visited `once`, not due yet, or already in the vault) and note the skip count.
  - Explore due feeds/releases across the configured domains (.NET/C#/F#, TypeScript/React, data/DuckDB/Arrow, software factories/coding agents, gaming, design/design-systems, infra/cloud) and surface only high-signal items relevant to our estate.
  - Record each visited source with `rig explore record <fetch-url> --source <id> --policy <daily|weekly|monthly> --verdict feed --reason "..."` and each individual article/release URL explored with `--policy once --verdict <watchlist|reference|dropped> --reason "..."` so future runs never re-visit settled pages.

2. FEATURE EXPLORATION SPIKES (Beads labeled `explore`)
- In `/home/ryank/Work/rtkelly-labs/estate-memory`, run `bd dolt pull` and `bd list --label explore --status open --json`.
- For each open `explore` Bead (up to 3 per run, prioritized by priority P0→P4):
  - Inspect relevant local code/docs first (e.g. `rig` `docs/otel-stack.md`, `src/Rig.Core/Otel/`, local harness configs/CLIs on `dev-linux`), then research primary external sources (pre-checking and recording candidate URLs with `rig explore check` / `rig explore record`).
  - Answer the Bead's research questions concretely with cited evidence, measured facts from this machine where relevant, and a crisp A/B implementation recommendation for the Morning Decision Menu.

3. SOURCE DISCOVERY REMIT (`rig explore discover`)
- Run `rig explore discover --from-explored --probe-feeds --propose --max-propose 5 --json` to mine recurring high-signal domains from recorded URLs (and when a curated blogroll or aggregator index is encountered during Section 1, optionally run `rig explore discover --from-url <url> --probe-feeds --propose --max-propose 3 --json`, staying within a total cap of 5 new paused proposals per run).
- List every newly proposed paused source (with detected `machine_url` feed and rationale) so the owner can Enable or Delete (tombstone) them in `/ops/explore`.

4. ESTATE QUEUE & WAITING_ON SNAPSHOT (local + GitHub read-only)
- Inspect open PRs across rtkelly13/rig, umbound/*, rtkelly-labs/*, and rtkelly13/obsidian-vault via read-only gh commands.
- Classify open PRs by waiting_on (human = design/intent/approval, agent = rebase/CI/CodeRabbit/Codex comments, infra = queue/flake), age, and overlapping/stackable pairs.
- Read-only check of `bd ready` in `/home/ryank/Work/rtkelly-labs/estate-memory`.
- Name the Top 5 highest-leverage morning moves (facts only, no actions).

5. DEV-LINUX FACTORY HOST & TRUST-ZONE AUDIT (local read-only)
- Run read-only checks: `rig doctor`, `rig factory doctor`, `rig factory machines`, `rig jobs status`, `rig jobs last --trigger tick`.
- Check availability (read-only `which`/version/info) of docker/podman (rootless?), aws/Bedrock auth, pi, open-artifacts, orca version, and note path/config mismatches.
- List exact prerequisites remaining before Issue #515 (factory_events ledger, rig bots run, Beads em-kdn, live Shepherd) can run safely on dev-linux.

6. MORNING DECISION MENU (max 5 crisp A/B or yes/no calls)
- End with a short table of concrete decisions the owner can make in 2 minutes tomorrow morning (including any `explore` Bead spike recommendations), backed by evidence, `rig explore` stats (sources checked, URLs recorded, URLs skipped, new paused sources proposed), and source URLs.
