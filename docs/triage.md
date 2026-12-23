# PR and issue triage

`rig triage` maintains an estate-wide queue in rig's existing SQLite database and a transient local Markdown projection. `rig web` serves one SPA: triage, the reference catalogue, estate, the operations pages ([web-ops.md](web-ops.md)) and the existing studios share the same document and navigation. The server uses its configured SQLite database, including explicit `StudioServer(db_path=...)` overrides.

```bash
rig triage refresh
rig triage verify
rig web
```

The triage CLI and its web inbox run in C# (`Rig.Cli/ReviewQueue` and `Rig.Web/TriageRoutes.cs`, over
`Rig.Core/ReviewQueue`), including the agent wrap-up verdicts. The Python CLI, forwarding entry and web routes are
deleted, along with the remaining `src/rig/triage` models, store, service, GitHub and Markdown modules. The browser
tests seed the shared database through `QueueStore` in `tests/Rig.Web.BrowserTests`. CLI and inbox changes belong in the C# implementation and tests.

The default Markdown projection is `temp/triage/queue.md` under the rig root resolved from its managed-project registry. It is regenerable, gitignored runtime output. The vault contains the durable `Areas/Development/PR and Issue Triage.md` process and `Resources/Engineering/Frontend/PR Triage and Inbox UI References.md` source index; queue contents and interaction history stay in rig.

```bash
rig triage refresh --db temp/triage.db --output temp/queue.md
rig triage verify temp/queue.md
```

`--config` selects another managed-project registry. Disabled and explicitly archived entries are excluded. Fetches use `gh` authentication, cursor pagination, typed decoding and timeouts. All repository fetches must succeed before any snapshot is updated, with one exception: a repository GitHub answers as not found (deleted, renamed or not visible to the login) is skipped and named on stderr and in the web notice, and its items leave scope with their notes and decisions kept, returning if it resolves again. Network, auth and rate-limit failures still abort the whole refresh, and so does every repository being missing, since that points at the wrong `gh` login rather than deletions. Items missing from the open list are looked up explicitly to distinguish merged/closed from a fetch omission.

## Inbox workflow

- **Inbox** contains PRs needing attention; **Issues** is the corresponding issue view.
- **Waiting** contains a local review decision for the current head. A new head or a new human GitHub discussion returns that item to attention.
- **Snoozed** contains explicitly deferred work, until manual resumption. It does not schedule a timed return.
- **Done** contains locally archived, merged, closed or out-of-scope work. Local archive never closes or merges a GitHub item. A new head or human GitHub discussion returns archived work to attention.

Opening an item records it as read. Mark unread explicitly when it needs another pass. Read state is independent of review state. Decisions, notes, archive, unread and snooze interactions append to the event ledger; refreshing a snapshot never clears it. Each local decision stores a `source_key` of `local/<machine>/<sequence>`, and the same key is the same decision. Snooze against resume, and archive against unarchive, follow the later timestamp; the source key breaks a tie, so a row that arrives second does not undo an earlier decision. A decision rechecks the live head before saving. Resuming or moving back to inbox starts a fresh attention pass while retaining earlier decisions.

The selected PR remains visible when it moves out of its current list, so recording a decision does not silently advance to another review. The visible triage page polls its selected open item every 30 seconds, importing paginated comments and submitted/inline reviews with source deduplication, timestamps, actors and commit attribution. Human and bot activity can be shown separately. Draft notes survive navigation and reload in session storage. Full refresh discovers new work; there is no unattended scheduler. The tool never updates branches, posts reviews or merges PRs.

## URL navigation

| Route | View |
| --- | --- |
| `/` or `/triage/inbox` | PR attention inbox |
| `/triage/issues` | Issue attention inbox |
| `/triage/waiting` | Reviewed work awaiting changes or merge |
| `/triage/snoozed` | Deferred work |
| `/triage/done` | Archived and completed work |
| `/triage/tabs` | Chrome tab triage (idle/recoverable cleanup and Obsidian vault candidates) |
| `/triage/references` | Searchable UI reference catalogue |
| `/estate`, `/studio`, `/optical` | Existing rig tools in the same shell |

Append `/owner/repository/number` to a queue route to address an item, for example `/triage/inbox/rtkelly13/rig/397`. Query parameters `q`, `repo`, `status` (readiness index 0–3), `read=unread`, `activity=all` and `layout=focus` preserve filters and the reading layout. Reload and browser Back/Forward restore the route. `j`/`k` select the next/previous visible row; `/` focuses search. Shortcuts ignore typing fields. `/triage/pulls` and `/triage/history` remain compatible views; `/static/triage.html` redirects into the SPA.

## Deterministic ordering

PRs sort by case-insensitive priority labels (`P0` through `P3`, optionally prefixed `priority: `; unlabelled last), GitHub merge-state readiness (clean, behind, blocked, draft/unknown), additions plus deletions, creation time, lowercase repository and number. Issues sort separately by priority, creation time, repository and number. Inbox filters preserve this order. Read/unread and local workflow state determine attention, not an undocumented second ranking. Clean is not authorization to merge.

## UI and reference catalogue

`web/` contains the React/TypeScript SPA. It uses published `@rtkelly-labs/design-system` 0.17.0 components (`Button`, `Badge`, `Input`, `TextArea`), semantic tokens, the Midnight/Sketch theme levels and self-hosted fonts. Existing studio JavaScript loads only when a studio or estate operations route is opened. This keeps the existing tools available without a second application or an iframe.

The header’s **Tools** launcher opens an accessible modal for estate, studios and the reference library. Navigation defaults to a 64px icon rail with design-system hover/focus tooltips; a saved expanded preference is respected. The bounded queue defaults to 300–360px. Search stays visible beside a **Filters** button; repository, readiness and unread choices open in a design-system popover. Repository and readiness use the design-system Select listboxes, with themed options and nested Escape/focus handling. A single summary line shows the item count and applied filters, with a clear action. The closed header uses about 84px of height; ordering and refresh details are available inside the popover. At 1440px, the PR workspace is 1048px wide and begins at y=104px. Drag the divider to resize it, use Left/Right (20px steps), Home/End (260px/560px), or double-click to restore the responsive default. Pixel widths are saved separately from the older percentage preference.

**Focus view** hides the queue without unmounting it or the current reading pane. **Split view** restores it; URL parameter `layout=focus` makes focused links reloadable. Back to inbox, previous/next and item position stay available. On screens at or below 900px the selected item occupies the workspace; Back to inbox restores the queue and its filters. Drafts and scroll position survive Split/Focus changes. The selected title and primary **Open PR on GitHub** action open GitHub in a new tab. Both themes use the design system’s page surface for navigation and raised surface for the reading pane; the saved theme choice is retained.

GitHub refresh and selected-item polls now persist the PR/issue description. Old snapshots decode without a database migration and show an explicit unavailable message until fetched. The pane shows the description and conversation before the decision composer, with local observation history collapsed separately. Markdown is rendered through `react-markdown`, GFM and design-system `Prose`, with raw HTML disabled and default URL sanitization retained. Remote images are links rather than inline content.

The catalogue records nine interface references across Gmail, GitHub, Graphite, GitKraken, GitLab, Octobox and Gitify, with official evidence links, pattern rationale and limits. Diagrams are original schematic studies rather than copied product screenshots. The durable source index lives in the vault, linked from the triage process; `web/referenceCatalog.ts` is the implementation's curated set.

```bash
pnpm install --frozen-lockfile
pnpm web:typecheck
pnpm css:build
pnpm css:check
```

The compiled JS/CSS/fonts and their licenses are committed under `src/Rig.Web/templates/app_assets/`, so the Python server does not need Node at runtime. `css:build` also compiles the gallery and C4 viewer stylesheets; `css:check` rebuilds every output into `temp/` and compares bytes. CI checks both TypeScript and committed assets.

## Repository scope and estate connectivity

The scope picker separates a repository queue from the all-repositories inbox. Repository routes are `/repos/<owner>/<repo>/triage/<view>` and `/repos/<owner>/<repo>/triage/<view>/<number>`. The existing `/triage/<view>` routes remain the all-repository version. Scope is independent of filters and grouping; repository navigation, selected-item links, next/previous and reload retain it. The estate inspector links into each repository's PR, issue and waiting queues.

The existing estate jobs, backup controls and catalogue remain available at `/estate/operations`, linked from the graph and Tools launcher. `/estate` is a React dependency DAG with package search, connection-type filters, zoom, a repository inspector and action-count overlays from the saved triage snapshot. Provider → consumer arrows use declared package relationships, with package name, requirement, scope and manifest evidence available in the inspector. Repositories without matching connections remain listed; missing local scans are explicitly labelled. **Refresh triage** updates the GitHub snapshot; **Rescan connections** updates the local dependency inventory.

Connectivity joins existing publisher bindings in `config/managed-projects.json` to tracked local `package.json`, PEP 621 `pyproject.toml`, `.csproj` and central package manifests. Current local package names supplement older registry aliases, so a renamed scope can still connect to its provider. npm runtime/development/peer/optional references, literal NuGet references and cross-repository project references are indexed. XML comments are ignored; central NuGet requirements use the nearest declaration scope. This is manifest evidence, not lockfile resolution or a complete MSBuild condition evaluation.

For a relationship without a package manifest, a project can declare `"depends_on": ["provider-project-name"]` (or an owner/repository identity) in the same registry. Unknown, self and ambiguous publisher relationships are reported instead of guessed. Current-checkout manifests are used for Rig itself, including worktree changes; other repositories use Rig's existing estate path resolution. Graph requests do not fetch remote manifests or mutate source repositories.

The C# web host builds the graph in memory (`Rig.Core.Connectivity.EstateGraph`) and keeps the last one in `temp/estate/connectivity.json`. Reads reuse it for one minute; explicit rescans rebuild it. `/api/estate/graph` and `/api/estate/graph/refresh` expose the graph. The existing `/api/estate` catalogue remains available. Strongly connected repositories are condensed into cycle nodes to produce a true DAG; original edges remain available in the inspector. The layout uses the design system's deterministic graph geometry and semantic role tokens, with no fabricated runtime metrics.

## Action signals and groups

Moved to [Action signals and groups](triage-signals.md#action-signals-and-groups).

## Markdown contract

The generated block is delimited by `<!-- rig-triage:begin v1 -->` and `<!-- rig-triage:end -->`. Refresh preserves surrounding prose. Identical snapshots generate identical bytes, and unchanged exports do not touch the mtime. Closed, snoozed and archived items remain in SQLite history rather than the active Markdown queue. Waiting items remain in this all-open projection, while the UI separates attention and waiting views.

`verify` is offline and read-only. It checks markers, headers, column count, identities, matching URLs, priorities, readiness, timestamps, head SHAs, duplicates, ranks and deterministic order. It never opens the database or repairs a file. It does not assert live freshness or business correctness. If exporting fails after a committed interaction, the event remains saved and the UI reports the error; fix the path or markers and refresh to regenerate.

Database schema migration 2 is additive. Existing backup tooling backs up the triage ledger with the rest of rig's SQLite database.

## Chrome tab triage

`rig triage tabs` extends the triage queue to open Chrome tabs, backed by migration 8 (`tab_triage_items` and `tab_triage_events`) in the same SQLite database and served in the SPA at `/triage/tabs`:

```bash
rig triage tabs refresh                                   # snapshot open tabs and track open/idle time
rig triage tabs plan --output temp/triage/tab-plan.json   # emit versioned JSON plan (read-only)
rig triage tabs apply temp/triage/tab-plan.json --dry-run # validate & preview edited/agent plan
rig triage tabs apply temp/triage/tab-plan.json --json    # execute plan from file
rig triage tabs plan --json | jq '.actions[] | select(.idle_minutes > 1440) | .action = "close"' | rig triage tabs apply
rig triage tabs vault --write                             # rank Obsidian vault candidates and export vault-triage TSV
rig triage tabs list --bucket vault --idle-only
```

`plan` and `apply` are distinct commands with no `--apply` flag. `plan` emits a read-only `schema_version: 1` JSON document containing every open tab with its identity (`tab_key`, `url`, `window_handle`, `runtime_id`), timing (`idle_minutes`, `open_minutes`, `idle_source`), classification, and editable `action` (`close`, `vault_queue`, `vault_queue_and_close`, `keep`, `snooze`, `drop`, `resume`, or `review` no-op), plus `suggested_folder` and `note`. `apply` reads from a file path or stdin (default `-`) and accepts a full plan document, a bare JSON array (`jq '[.actions[] | ...]'`), a single action object, or an NDJSON/concatenated JSON stream (`jq '.actions[] | select(...) | .action = "close"'`). It refuses protected tabs unless `--force-protected` is passed, treats already-closed tabs idempotently, and emits structured per-item outcomes (`--json`). The same plan contract is exposed at `POST /api/triage/tabs/apply`.

Open length and idleness combine rig's persisted snapshot observations (`first_seen_at`, `last_active_at`), Chrome Memory Saver's discarded state (`Loaded == false`), and Chrome's per-profile `History` `last_visit_time` (read read-only/immutable). Easy closes combine `PrPrune` (merged/closed/stacked/duplicate PRs), `Dedupe` (duplicate pages), blank/auth/404 pages, and idle recoverable tabs (searches, generic app home/dashboards, Chrome bookmarks, URLs already in the Obsidian vault, and PRs/issues already tracked in `rig triage`). Protected tabs (video calls, audible/recording media, pinned tabs, active visible tabs) and user-kept tabs are never auto-closed. Valuable links not yet in the vault are scored, mapped to suggested `vault-triage` taxonomy folders, and published without blindly writing vault notes.

### Decoupled publish feed (`~/.rig/feeds/tab-triage/`)

Whenever tabs are queued (`vault_queue` / `vault_queue_and_close`) or published (`rig triage tabs vault --write`, `POST /api/triage/tabs/export`), `rig` writes to a standard cross-platform directory under `~/.rig/feeds/tab-triage/` (overridable via `RIG_FEEDS_DIR`) so any external tool or consumer can ingest queued links without `rig` knowing who reads them:

| File | Format / Schema | Semantics |
| --- | --- | --- |
| `~/.rig/feeds/tab-triage/outbox.ndjson` | Append-only NDJSON (`rig.tab-triage.event/1`) | One self-contained event per queued/updated item (`event_id`, `idempotency_key`, `event_type`, `occurred_at`, `url`, `canonical_url`, `title`, `suggested_folder`, `category`, `reason`, `note`, `profile`, `starred`, `disposition`, `closed_in_browser`). Consumers track their own cursor and deduplicate by `idempotency_key`. |
| `~/.rig/feeds/tab-triage/queued.json` | Atomic JSON (`rig.tab-triage.feed/1`) | Point-in-time snapshot of all currently published items, replaced atomically via temp file + rename. |
| `~/.rig/feeds/tab-triage/vault-candidates.tsv` | Atomic TSV | `vault-triage`-compatible tab-separated ledger, replaced atomically (or written to `--export <path>` when explicitly overridden). |
