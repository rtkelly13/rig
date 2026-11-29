# C# port: command ownership and retirement

Tracking: [#85](https://github.com/rtkelly13/rig/issues/85), ADR 0022, and
[#30 G5](../superpowers/plans/2026-10-29-rig-simplification-stack.md#pr-g5-one-cli-root).
This is the enforcement part of the port, alongside the platform acceptance proposal on #85.
Each port slice updates dispatch, removes its obsolete implementation and keeps the ownership gate aligned.
The completed trace-report retirement below records the source cutover separately from pending native acceptance.

## The inventory is inspected, then reviewed

[`config/command-ownership.json`](../../config/command-ownership.json) contains an exact registration
per surface and capability/platform. It is a review ledger, not the discovery mechanism.

```text
dotnet build rig.slnx -c Release
dotnet run --project tools/command-ownership -- --help
dotnet run --project tools/command-ownership --no-build -c Release -- . src/Rig.Cli/bin/Release/net11.0/rig.dll --inventory
dotnet run --project tools/command-ownership --no-build -c Release -- . src/Rig.Cli/bin/Release/net11.0/rig.dll --base origin/main
```

The inspector combines:

- The **production composition root**, traversing System.CommandLine objects after construction, including
  commands registered in loops, actions on groups, and aliases. The Windows Chrome registration branch is expanded
  with a driver that refuses native execution on this Mac. macOS gets its own composition export rather than
  inheriting the Linux tree; new native wiring must honor the inspection platform. Inspection invokes no actions.
  Pre-parser agent shortcuts, the bare launch, model shortcuts and actual external agent targets are exported too.
- Every C# `Main`, top-level C# file app, C# command root and project (Roslyn syntax, project XML and evaluated
  MSBuild output types); C# root discovery includes target-typed `new()` and type aliases through Roslyn's
  semantic model. Node `bin`/package scripts and standalone Node scripts, tracked executable modes, and
  checked-in command/shell/PowerShell/LaunchAgent launchers. Launcher contents are fingerprinted. No Python
  is inspected: `tools/image-drift` is the only Python project and no rig command reaches it.
- The composed C# job registry, including the optional workspace jobs, using inert fixture paths. They are
  callers, not independent implementations. No job is run. The MCP server's actual C# tool attributes are inspected
  without serving requests.

The ownership rules, source inspection and gate runner are C#. The Python probe that once inspected the legacy
Typer/Click runtime was deleted with that runtime (#285).

`Id` identifies the observed registration. `Capability` is its normalized command path; `Owner` is the canonical
implementation. Reusing one callback under several names shares one implementation. C# aliases come from the actual command object's alias collection.
New registrations need reviewed ledger rows. Metadata must match discovery, so changing a ledger owner or platform
cannot conceal an independent implementation.

### Current owners and callers

| Capability/surface | Canonical implementation and callers | Source state / remaining condition |
| --- | --- | --- |
| C# registrations (`cs:` rows) | `rig`, plus 12 Python console-script compatibility spellings | Switched in source; shared tests/CI evidence does not establish native acceptance or deployment |
| `desktop workspace` | C# `rig desktop workspace` (restore, audit, status, validation, features, export, wire, align, name-desktops, guard and the per-entry commands) | CLI and native adapters switched in #243; the Python Typer workspace group and its `cli_align`/`cli_apps`/`cli_machine`/`align`/`display_guard_windows` modules retired. `align` is C#. Windows desktop acceptance remains the `WIN-DESKTOP` procedure |
| `runtime`, `work` | Inspected Python leaves in the ledger | Not ported unless separately recorded; keep their exact caller and removal condition visible during each cutover |
| `triage refresh/verify` | C# `Rig.Cli.ReviewQueue.TriageCommand`, `Rig.Web.TriageRoutes` and `Rig.Core.ReviewQueue.AgentSignals` | CLI, web inbox and agent-signal consumers switched; Python CLI, six platform fallback routes, `rig.triage.web` and `rig.triage.agents` retired. The remaining `src/rig/triage` models, store, service, GitHub and Markdown modules and their tests are retired too; the browser tests seed the C# inbox through `tests/triage_seed.py`, and no Python triage module has a production caller |
| `c4` | C# `Rig.Cli.C4.C4Command` over `Rig.Core.C4` | CLI, checks, composition, derivation and the Roslyn call-graph reader switched; the Python CLI, derive scanner and 21 registrations retired. The web viewer is C# (`Rig.Web.C4`) and the Python `rig.c4_okf` package is deleted |
| `jobs` | C# status/last/log/run/install/uninstall | The `desktop-manager jobs` spellings are retired; #209 owns runtime progression and Windows acceptance |
| `runtime` | C# status/install/rollback; Python `runtime.py` still serves paths and state to scheduled Python callers | The `desktop-manager runtime` spellings, `runtime_cli`, `rig_shim` and the Python install path are retired. `runtime.py` stays for jobs path and state consumers; #227 owns native acceptance |
| `web`, `tools` | C# public host, C# MCP server (`/api/mcp` and stdio), and C# service/database lifecycle (`rig tools`); the legacy `rig web` service and database subcommands are aliases | Triage, estate, telemetry and database-backup routes are C# (`Rig.Web.TriageRoutes`, `EstateOpsRoutes`, `TelemetryRoutes`, `HostRoutes`); `Python service_installer` and `rig.db` retired with their tests; the jobs coordinator, C4 and the estate graph are C# too (`JobsRoutes`, `C4Routes`, `ConnectivityRoutes`); the Python child, `StudioServer` and `desktop_manager.web_upstream` are deleted and tombstoned |
| `web mcp` | C# `Rig.Web.Mcp.RigOpsTools` over `Rig.Core`, served by `rig web mcp` (stdio) and `app.MapMcp("/api/mcp")` | `desktop_manager.web_mcp` and its Python CLI command are retired; the eleven tools are inspected from their `[McpServerTool]` attributes |
| `chrome-tabs` | C# only: traces everywhere; native `list`, `rank`, `prune`, `group` and `organise` on Windows and macOS; `saved-groups`, `install` and `uninstall` on Windows | macOS `group`, `list`, `prune` and `rank` registrations retired in #226 with the native `ChromeMac` driver. `organise`, its scheduled entry and its trace writer moved to C# in #277; the Python `desktop_manager.chrome` package is deleted and tombstoned |
| `chrome-tabs traces runs/show/summary/prune` | C# only | Legacy report CLI and 462 lines of reader/report code deleted; the writer and daily retention moved to C# with `organise` (#277) |
| `work` | C# `Rig.Cli.Work.WorkCommand` over `Rig.Core.WorkItems` | `rig work list` is `legacy deleted` in the acceptance ledger (#276): the Python package, its tests and its `desktop-manager work` registration are gone and tombstoned |
| `claude-sessions` | Retired without a C# port (#224) | Eight Python leaves and fourteen modules deleted; the `work` list keeps its own transcript, live-session and ledger reader in `work/session_store.py`. Orca and direct CLI/IDE workflows replaced the window-focused orchestration |
| Core Python modules, development file apps, Node scripts and launchers | `module:`, `python-file:`, `main:`, `file-app:`, `node:`, `launcher:` rows | Development tooling is inventoried separately from product CLI behavior |
| Web/MCP and jobs | `web-child:`, `mcp:`, `python-job:`, `cs-job:` rows | The `mcp:` tool set is now C#; `desktop_manager.web_mcp`, the triage, estate and telemetry web children, and the jobs coordinator are retired. No `web-child:` rows remain, and job callers remain Python where named until their slices switch them |
| Brand pipeline | `tools/image-drift` | Intentional Python exception, its own project/gates (ADR 0022) |

There are 13 current console scripts, rather than the issue's original 15, and all of them start the C# CLI. The ledger
follows actual registrations. `desktop-manager`, and its `help`, are retired.
`rig desktop workspace` controls desktop plans; `rig workspace` manages development configuration.

## Refusal rules

One independent implementation owns each leaf capability on each supported platform. Partial ports must be
disjoint; a spelling alias delegates to the same implementation. New unregistered executables, duplicate owners,
unresolvable aliases, stale forwarding and retired source/entries fail the gate. Tombstones are permanent.

The initial baseline held exactly **ten** capability/platform overlaps: seven Windows Chrome commands
(`group`, `install`, `list`, `prune`, `rank`, `saved-groups`, `uninstall`) and the web-launch callback on Linux,
macOS and Windows. C# was the desired canonical owner for these rows. #217 retired the losing Python
registrations — the Windows-only `install`, `saved-groups` and `uninstall` commands, the Windows platform
declaration on the macOS `group`/`list`/`prune`/`rank` commands, and made the bare `desktop-manager web`
a verified thin dispatcher to `cs:web` — so the baseline is now empty. A Mac Chrome cutover must remove its
obsolete Python registrations in the same PR rather than add macOS baseline allowances.

The jobs progression (#85, #30 G5) adds `rigw`, a windowless entry point into the same production CLI.
(#358 later removed `rigw`, which CrowdStrike Falcon quarantined; the tasks now start `rig` itself, see
[jobs.md](../desktop-manager/jobs.md#launchers).)
Its discovery adapter verifies that the launcher's only member passes the original argument array directly to
`Cli.Program.Main`; extra behavior or rewritten arguments fail discovery. Its executable project and entry point
are registered separately without introducing another command owner. `jobs uninstall` now has one C# owner,
and its Python spelling is retired.
The old Python callback and its three fallback routes are tombstoned. Installer/task XML now run in C#; Logon and Tick target the published `rig` directly. The legacy scheduled
module delegates to that published launcher, while Display Guard and Python web consumers retain
their existing implementations. macOS registers the same two triggers as LaunchAgents through the same
`IJobsScheduler` port, with no display guard. `WIN-JOBS` and `MAC-JOBS` acceptance and rollout remain pending
separate evidence.

Each C# invocation records a root Activity with `cli.argv` (the original argument array) and `cli.cwd` at start,
including help, parsing errors, agents and forwarded commands. Process spans record `process.command_args` and
the effective `process.cwd` at start on both sync and async paths. The `rig` trace writer records these in the
usual environment-controlled trace directory; the command-tree inspection path does not start it.

This narrow temporary baseline was explicitly authorized for #85; it does not relax other architecture gates.
CI compares it with the PR base: entries can only disappear, never gain an owner, capability or platform. Resolved
baseline entries must be deleted, so an allowance cannot linger and permit a later resurrection. New retired entries
and deleted source paths are added as slices land. There is no refresh/accept-baseline command in CI.

`command-ownership` runs even for docs-only PRs, on GitHub's **merged result**, and feeds the required aggregate
`ci` check. It also verifies current main is an ancestor of that result. Main's inspected ruleset requires strict
up-to-date `ci` checks with no bypass actors. A concurrent merge therefore requires a fresh result; a stale branch's
green ownership check is insufficient. The workflow does not grant write permissions or change branch protection.

This proves **command registration and dispatch ownership**, not arbitrary semantic equivalence. New names can
hide equivalent business code; reviewers must assess capability naming and adapters. Source reflection cannot
prove future arbitrary plugin frameworks complete. A new framework, extra composition root or uninspectable
registration needs a discovery adapter and regression test; never suppress discovery failures. Installed machines
and external repositories are a separate rollout inventory, not inferred from CI's source tree.

## Evidence and native acceptance

Each slice records its passing commands, merge commit, coverage and skips in its own PR and on #85, and its ledger row
copies them. The named native procedures, and the known gaps they leave open, are in
[acceptance-procedures.md](acceptance-procedures.md).

## Sunset the migration gate

_State after #285:_ every core command, web and MCP surface and job caller has a C# owner, the overlap baseline is
empty and the legacy Python runtime, its inspection probe and its tests are deleted. The gate is C# only. It stays
as a small permanent check: each registration needs a reviewed ledger row, and the `Retired` and `RetiredFiles`
tombstones keep a deleted surface from coming back. Tombstones are permanent by rule (`OwnershipRules.Check`), so
the lists only grow; collapsing them would mean changing that rule, which is a separate decision.

What remains of the port is evidence, not code: the [named native acceptance procedures](acceptance-procedures.md) and the estate rollout
records stay `pending` in [acceptance.md](acceptance.md) until someone records a run. ADR 0022's isolated
`tools/image-drift` exception stays Python.
