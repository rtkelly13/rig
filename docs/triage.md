# PR and issue triage

`rig triage refresh` reads every page of open PRs and issues across enabled, nonarchived managed repositories, updates SQLite snapshots and projects a transient queue to gitignored `temp/triage/queue.md`. Failed fetches retain previous snapshots.

`rig triage verify` checks the local Markdown structure, identities, URLs and deterministic ordering without opening the database, fetching GitHub or writing files. Use `--db`, `--output` and `--config` on refresh for explicit overrides.

PRs sort by priority P0–P3 (unlabelled last), readiness, changed lines, age, repository and number. Issues sort separately by priority and age. The tool never updates branches, posts reviews or merges PRs.

SQLite retains append-only interactions and deduplicated GitHub observations. Local decisions include the head SHA; stale-head decisions are rejected. Archive is local and returns on new commits or human discussion. Closed, deferred and archived work stays in history. The vault contains the process and research, not the transient queue.

## HTTP integration

`rig web` exposes `/api/triage`, `/api/triage/refresh`, `/api/triage/watch` and `/api/triage/interact`. JSON POST requests validate origin, body size and typed actions. The configured server database also applies to jobs, presets, status and backups. Watching is one bounded read controlled by the caller.
