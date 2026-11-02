# PR and issue triage

`rig triage refresh` reads every page of open PRs and issues across enabled, nonarchived managed repositories, updates SQLite snapshots and projects a transient queue to gitignored `temp/triage/queue.md`. Failed fetches retain previous snapshots.

`rig triage verify` checks the local Markdown structure, identities, URLs and deterministic ordering without opening the database, fetching GitHub or writing files. Use `--db`, `--output` and `--config` on refresh for explicit overrides.

PRs sort by priority P0–P3 (unlabelled last), readiness, changed lines, age, repository and number. Issues sort separately by priority and age. The tool never updates branches, posts reviews or merges PRs.

SQLite retains append-only interactions and deduplicated GitHub observations. Local decisions include the head SHA; stale-head decisions are rejected. Archive is local and returns on new commits or human discussion. Closed, deferred and archived work stays in history. The vault contains the process and research, not the transient queue.

## Inbox workspace

`/triage/inbox`, `/triage/issues`, `/triage/waiting`, `/triage/snoozed` and `/triage/done` separate attention from retention. Append `/owner/repository/number` for an item; URL queries preserve search, repository, readiness, unread and activity filters. Read/unread and archive are local events; a new head or human reply can return reviewed or archived work to attention. Snooze lasts until explicit resumption. The selected PR remains visible after a decision.

The reading pane records commit-bound decisions, keeps drafts in session storage and polls the selected item every 30 seconds while visible. `j`/`k` navigate the filtered queue and `/` focuses search, except in typing fields. Human and bot activity can be shown separately. Existing estate/studios remain in the shared SPA.
