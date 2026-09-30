---
name: youtube-triage
description: Ingest YouTube Watch Later, custom playlists, and watch history using Chrome cookies and yt-dlp, run Jev System One classification, cross-reference watch status, and curate evergreen talks into the Obsidian Vault.
---

> **Where to run these.** All estate commands run from `~/code/personal/shared-utilities` (or the active worktree) via `uv run vault youtube ...`.

# YouTube Triage & Curation

Automates ingesting YouTube playlists, cross-referencing watch history, classifying technical depth and timeliness with Jev (TypeSafe System One), and promoting high-value talks to the Vault while identifying clear-down candidates.

## 1. Authentication & Prerequisites

- **Chrome Profile**: Uses the local Chrome session for `rtk.ps3.13@gmail.com` (`chrome:Profile 3`), extracting cookies locally without requiring Google OAuth tokens.
- **Jev API Key**: Resolved from 1Password (`op://Dev/Jev API Key/credential`) using `op run --env-file=.env.tpl`.
- **Storage Boundaries**:
  - Raw JSON dumps are stored in `obsidian-vault/data/youtube/` (gitignored).
  - Triage decisions are recorded in `obsidian-vault/data/youtube_triage.tsv` (flat-file TSV ledger per ADR 0004).
  - Incremental evaluations are cached in `obsidian-vault/data/youtube/triage_cache.json`.

## 2. Commands

### Fetch Metadata (Zero-download metadata dump)
```bash
# Fetch Watch Later (WL), custom playlists, and watch history
uv run vault youtube fetch --target all

# Fetch only Watch Later
uv run vault youtube fetch --target watch-later

# Fetch a limited test batch
uv run vault youtube fetch --target watch-later --limit 50
```

### Run Jev Triage
```bash
# Dry run triage over watch_later.json
op run --env-file=.env.tpl -- uv run vault youtube triage --source watch_later.json

# Apply triage decisions to data/youtube_triage.tsv (uses incremental cache)
op run --env-file=.env.tpl -- uv run vault youtube triage --source watch_later.json --apply

# Force re-evaluation of all items bypassing cache
op run --env-file=.env.tpl -- uv run vault youtube triage --source watch_later.json --apply --force
```

### Full Incremental Sync (Fetch + Triage in One Step)
```bash
op run --env-file=.env.tpl -- uv run vault youtube sync --source watch_later.json
```

### Promote Evergreen Lectures to Vault Notes
```bash
# Preview what would be created
uv run vault youtube promote --dry-run

# Create notes in Vault/Resources/<Category>/<Title>.md
uv run vault youtube promote --apply
```

### Cleanup Watch Later on YouTube (Anti-Bot Jitter)
```bash
# Preview clear-down candidates to remove from YouTube Watch Later
uv run vault youtube cleanup --dry-run

# Safely remove a batch of 50 items with randomized jitter (2.5s-5.5s delay, 45s rest every 20)
uv run vault youtube cleanup --apply --batch-size 50

# Custom rate pacing and batch size
uv run vault youtube cleanup --apply --batch-size 100 --min-delay 3.0 --max-delay 6.0 --burst-every 25 --burst-pause 60.0
```

## 3. Decision Primitives & Taxonomy

- **`time_sensitivity` (`Choice`)**:
  - `evergreen`: Foundational concepts, enduring principles, core science/mathematics, historical analysis, or deep reference material that retains long-term value.
  - `slow_moving`: Established practices, mature paradigms, educational series evolving slowly over years.
  - `versioned`: Bound to a specific software version, product cycle, or temporary specification.
  - `current_events`: News, match reports, product releases, industry commentary, drama, reaction content.
  - `ephemeral`: Clickbait, quick clips, short-lived memes, disposable entertainment, casual banter.
- **`still_current` (`Noul`)**: Probability that the material is still accurate, relevant, or worth watching today.
- **`domain` (`Choice`)**: Spans technical and non-technical interests, mapping to Vault folders:
  - `science_math` -> `Resources/University`
  - `architecture` -> `Resources/Engineering/Architecture`
  - `engineering` -> `Resources/Engineering/Engineering-Process`
  - `languages` -> `Resources/Languages`
  - `data_engineering` -> `Resources/Data/Databases`
  - `ai_ml` -> `Resources/AI`
  - `cloud_infra` -> `Resources/Cloud`
  - `tools` -> `Resources/Tools`
  - `leadership` -> `Resources/Leadership`
  - `transit_infrastructure` -> `Resources/Personal/General`
  - `hardware_homelab` -> `Resources/Personal/Tech`
  - `media_craft` -> `Resources/Design`
  - `fitness_health` -> `Resources/Personal/General`
  - `tech_commentary`, `sports`, `entertainment` -> Non-vaulted domains (curated for viewing or clearing)
- **`action` (`Choice`)**: Calibrated deterministically via `determine_action()`:
  - `index_to_vault`: Quality >= 1.80, evergreen/slow_moving, substantive domain note in Vault per ADR 0005.
  - `keep_to_watch`: Substantive unwatched video worth prioritizing for viewing.
  - `clear_down`: Already watched, deleted/private videos, ephemeral clips, or low quality (< 0.35) safe to purge from queue.

## 4. Invariants

- **Never fabricate summaries**: Notes are created with `status: unread` and empty thinking slots per ADR 0005.
- **Incremental caching**: Video IDs evaluated once are cached; re-syncs only send new, un-evaluated videos to Jev.
- **Never commit raw dumps**: Raw metadata resides in gitignored `data/youtube/`.
