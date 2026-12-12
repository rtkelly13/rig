# ADR 0029: Remote Server Mode, Read-Only Offline Replica, and Snapshot Backups

- **Status:** Proposed
- **Applies to:** `Rig.Core.Storage`, `Rig.Web`, `Rig.Cli.Tools` (and the shared mode pattern for `hearth`)
- **Related:** [ADR 0022](0022-csharp-is-rigs-primary-language.md), [ADR 0030](0030-isolated-oss-and-vault-bot-fleet.md), [target-architecture.md](../target-architecture.md), [web-ops.md](../web-ops.md)

## Context

`rig` stores state in SQLite (`rig.db`) opened in WAL mode (`PRAGMA journal_mode=WAL`). Today that single file holds two fundamentally different classes of data:

1. **Machine-local state** — `memory_samples`, `memory_families`, `job_runs` (all keyed by machine-local `AUTOINCREMENT` IDs), and local `feature_flags`.
2. **Cross-machine shared state** — `triage_items`, `triage_events`, and upcoming bot findings and daily briefings ([ADR 0030](0030-isolated-oss-and-vault-bot-fleet.md)).

The personal estate spans two machines over Tailscale:

- **MacBook Air (personal workstation):** owns strictly personal data (`hearth` primary DB, Personal Google Drive) and local macOS workspace tooling (`rig desktop`, `rig memory`, `rig estate`, `rig vault`).
- **Paired remote dev host (`100.66.13.122`):** always-on host for development tooling, `rtkelly-labs` / `Resultful` automation, and scheduled bots.

Syncing a live WAL-mode SQLite database with cloud drives or file syncers (iCloud, Google Drive, Dropbox, Syncthing, raw `rsync`) tears `-wal`/`-shm` sidecars and corrupts the database, while also colliding machine-local `memory_samples` and `job_runs` across hosts. At the same time, laptop usage requires graceful offline reads when disconnected from Tailscale, plus periodic off-machine backups to Personal Google Drive without placing Google Drive credentials on the remote dev server.

## Decision

1. **Separate machine-local and shared SQLite databases.**
   - `rig.db` remains strictly machine-local (`job_runs`, `memory_samples`, `memory_families`, `feature_flags`) and is never replicated across machines.
   - Cross-machine state (`triage_items`, `triage_events`, and upcoming `bot_findings`, `daily_briefs`) moves into `rig-shared.db` (opened with the same WAL and migration machinery in `RigDatabase`).
   - Machine ownership follows a three-tier boundary:
     - **Personal tier** (`hearth` primary DB, Personal Google Drive): **MacBook Air only**; never stored on or accessible from the remote dev host.
     - **Private professional tier** (`obsidian-vault`): private Git repository, never leaked to public repos.
     - **Dev tooling / OSS tier** (`rig-shared.db`, `rtkelly-labs`, `Resultful`): primary on the always-on remote dev host (`100.66.13.122`).

2. **Adopt three explicit runtime modes (`solo`, `server`, `client`) as a shared pattern for `rig` and `hearth`.**
   - **`solo`** *(default)*: single-machine mode against local SQLite (`127.0.0.1`), zero network dependency.
   - **`server`**: always-on primary host over Tailscale. Owns the canonical shared DB, scheduled refreshes/bots, web SPA, HTTP MCP endpoint, and snapshot export. `rig` runs in `server` mode on `100.66.13.122`; `hearth` remains primary (`solo` or `server`) on the MacBook Air.
   - **`client`**: laptop or secondary host pointing shared reads and writes (`rig triage`, `rig bots`, `rig web` shared routes) at the configured `server` URL over Tailscale (via SSH local forward or `tailscale serve`, preserving `Rig.Web`'s write guard). Local-only features (`rig desktop`, `rig memory`, `rig estate`, `rig vault`) continue running directly against local `rig.db`.

3. **Serve one verified online snapshot endpoint (`GET /api/db/snapshot`) for both replica sync and backups.**
   - Built on `RigDatabase.Backup` (SQLite's online `BackupDatabase` API), producing a single closed, non-WAL database file with no `-wal`/`-shm` sidecars.
   - Responses are gzip-compressed and carry an `ETag` tied to the database write version (`PRAGMA data_version` / latest ledger watermark), returning `304 Not Modified` when idle.

4. **Maintain a local read-only offline replica in `client` mode.**
   - `rig tools db pull` (and a periodic LaunchAgent on macOS every 15–30 minutes) downloads the snapshot into `temp/`, verifies `PRAGMA integrity_check;`, and atomically moves it to `<appData>/replica/rig-shared.db` with a small companion metadata file (`synced_at`, `etag`, `source`).
   - When `client` mode cannot reach `server` within a short connect timeout (`1.5s`), shared reads transparently fall back to `<appData>/replica/rig-shared.db` opened with `SqliteOpenMode.ReadOnly`.
   - Both CLI and `rig web` surface the fallback explicitly (`Offline · read-only replica (synced <age>)`) and refuse shared writes cleanly (HTTP `503` / explicit CLI refusal). No silent write drops and no split-brain merge state.

5. **Pull Personal Google Drive backups from the Mac only.**
   - A scheduled Mac job copies the already-verified remote snapshot into `My Drive/Dev/rig-backups/remote/rig-shared_<timestamp>.db` (matching the existing `My Drive/Dev/` backup layout in [mail.md](../mail.md)) and prunes beyond the configured retention count, alongside local Mac snapshots of `rig.db` and `hearth`.
   - Because `RigDatabase.Backup` emits a closed non-WAL file and the copy is integrity-checked before moving into Google Drive, Drive sync is safe. The remote dev host never mounts or authenticates to Personal Google Drive.

## Alternatives Considered

- **File-syncing live `rig.db` (Google Drive / iCloud / Syncthing / `rsync`):** rejected; unsafe under WAL mode and collides machine-local tables.
- **Litestream continuous WAL replication:** rejected for now; adds a second daemon and object-storage/SFTP dependency that is unnecessary while `rig-shared.db` is a few megabytes. Because `client` mode reads through a snapshot port, Litestream can replace the pull transport later if the database grows into hundreds of megabytes.
- **Multi-writer offline sync (NDJSON event replay / CRDTs / libSQL):** rejected for the initial rollout; offline reads with explicit write refusal satisfy travel/offline needs without conflict-resolution complexity. If offline triage writes are ever required, an append-only local outbox can be added later without changing the server primary model.

## Consequences

- `rig.db` stays small, fast, and host-specific; `rig-shared.db` has a clean, portable schema with no host-local `AUTOINCREMENT` collisions.
- `rig` and `hearth` share one understandable mental model (`solo` / `server` / `client` + read-only replica) while keeping `hearth` and Personal Google Drive strictly on the MacBook Air.
- Going offline on the Mac never breaks `rig web`, `rig triage`, or `/ops/brief` reads; only mutating shared actions wait until Tailscale reconnects.
- Adding `GET /api/db/snapshot` and `rig tools db pull` requires a small migration step to split `triage_items` and `triage_events` out of `rig.db` into `rig-shared.db` (preserving existing history via online copy).
