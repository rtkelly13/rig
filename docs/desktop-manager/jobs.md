# Machine jobs (`rig jobs`)

Everything that keeps this machine aligned runs from one registry
(`src/Rig.Core/Jobs/JobRegistry.cs`). Scheduled tasks drive it on Windows, and a tick agent on macOS
and Linux ([below](#macos-and-linux)), so there
is one place to see what runs at logon, what runs every 15 minutes, and what runs
daily.

```bash
rig jobs status                        # each job: when it runs, last outcome, whether the next tick takes it
rig jobs status --trigger logon
rig jobs last                          # the latest sign-in run: every job, why it ran or not, how it went
rig jobs last --trigger tick
rig jobs log chrome-organise
rig jobs run --dry-run                 # what a tick would run now
rig jobs run --only estate-risk        # one job, due or not
rig jobs install                       # register the tasks (Windows) or the tick agent (macOS, Linux)
rig jobs install --dry-run             # macOS and Linux: print the agent files, change nothing
```

All `rig jobs` subcommands run in C# (`src/Rig.Cli/Jobs`, over `src/Rig.Core/Jobs`).
The `desktop-manager jobs` spelling is gone. Task registrations from before the C# port still name the old
`desktop_manager.jobs.scheduled` module; `rig jobs install` replaces them.
The C# runner preserves `state.json`, `last-<trigger>.json`, `runs.ndjson` and the `run.lock` byte.
Each job runs in a `job <name>` span written to the `desktop-manager-jobs` trace files, whose ids its
`runs.ndjson` line keeps.

The tasks run `<runtime>\current\rig\rig.exe jobs run --trigger <t> --scheduled` without a console window, started
by one of two launchers (see [Launchers](#launchers)). `--scheduled`, hidden from `--help`, wraps the run in scheduled logging and maintenance: the narrative goes to `coordinator.log` (moved to `.log.1` past
512 KB), every line naming the run, and a crash is logged and exits 1. A logon run first waits up to two minutes for
Explorer's shell window and deletes trace files older than 14 days. A plain `rig jobs run` does none of this.
Both sides read and write the same `state.json` and `last-<trigger>.json`, held byte for byte to
`tests/Rig.Cli.Tests/Jobs/jobs-oracle.json`, which Python records.

## Scheduled tasks

`jobs install` registers three tasks in the Task Scheduler folder
`\Rig\`, and removes the tasks they replace: the separate `Workspace Restore`, `Chrome Tabs Organise`, `Chrome Tabs Prune` and `Workspace Display Guard`, and the same three tasks under `\Shared Utilities\`, the folder used before the repo was renamed:

| Task | When | Runs |
|:-----|:-----|:-----|
| `Logon` | at sign-in | waits for the Explorer shell, then `jobs` on the `logon` trigger |
| `Tick` | every 15 minutes | `jobs` on the `tick` trigger |
| `Display Guard` | at sign-in, for the whole session | `workspace guard` (see [startup-and-display-guard.md](startup-and-display-guard.md)) |

Install from the [runtime copy](runtime.md), so the tasks follow `current`
through later `runtime install` and `runtime rollback`:

```bash
"%LOCALAPPDATA%\rig\runtime\current\rig\rig.exe" jobs install
```

Run from a checkout, `jobs install` refuses a linked worktree because the tasks are machine-wide.
Publish `src/Rig.Cli` into `temp/jobs-runtime` in the main checkout first. All three tasks use
that `rig.exe`; Display Guard runs `rig desktop workspace guard` with the user plan.
The installer validates rig, the plan and `pythonw` before registering any tasks, then
registers all three before retiring the old tasks. `--no-start` skips starting the guard immediately.
Runtime installations always register paths through `current` and use its bundled plan.
`jobs install` also refuses, changing no tasks, when the published `rig` the tasks run (`<checkout>/rig/rig`) is
missing, as it is under `dotnet run` or a dev `RIG_HOME`; run `rig runtime install`. `jobs status` reports the same
as a finding without failing.

## macOS and Linux

There is one scheduler entry, for the tick. The sign-in run and the display guard are Windows tasks.
`jobs install` writes the entry and loads it, replacing an earlier one, whichever `rig` runs it. The
entry starts the runtime's `rig` at its fixed path, not the copy that ran install:

| Platform | Entry | Starts |
|:---------|:------|:-------|
| macOS | LaunchAgent `~/Library/LaunchAgents/dev.rtkelly.rig.jobs.plist` (`RunAtLoad`, `StartInterval` 900, `Nice` 10, background) | `runtime/launch/rig/rig`, so an Accessibility grant survives installs ([runtime.md](runtime.md)) |
| Linux | `rig-jobs.timer` in `$XDG_CONFIG_HOME/systemd/user` (default `~/.config/systemd/user`) (a minute after the user manager starts, then 15 minutes after each run finishes) and the oneshot `rig-jobs.service` | `runtime/current/rig/rig` |

Both run `jobs run --trigger tick --scheduled` with `CODE_ROOT`, `HOME`, `SHARED_UTILITIES_TRACE_HOME`
and the installing shell's `PATH`, `LOCALAPPDATA` and `XDG_DATA_HOME` (when set), because the scheduler's own environment is nearly empty. Reinstall
after any of them changes. The scheduler's own stdout and stderr go to `launchd.log` and `launchd-error.log`
(macOS) or `systemd.log` and `systemd-error.log` (Linux) in the jobs folder; the run's narrative is
in `coordinator.log` as on Windows.

`install` refuses, changing nothing, when that `rig` is missing; run `rig runtime install` first.
`--dry-run` prints the files instead; on Windows it refuses. `jobs status` reports a missing entry, or one that starts a
different command, as a finding. `jobs uninstall` stops and deletes it, and on Linux stops a tick that is running. The Windows options
(`--launcher`, `--pythonw`, `--start`, `--no-start`) do nothing here.

### Launchers

A console program started by Task Scheduler gets a console window. `--launcher` picks how the tasks avoid it:

| `--launcher` | Action | On screen | Needs |
|:-------------|:-------|:----------|:------|
| `pythonw` (default) | `pythonw.exe -I -c "<wrapper>" rig.exe <command>` | nothing | a Python install |
| `direct` | `rig.exe --detach-console <command>` | a console flashes for a moment | nothing |

The `pythonw` wrapper is a one-line program in the task's arguments (`JobsInstallTarget.Wrapper`), so no script
ships with rig. It starts rig with `CREATE_NO_WINDOW`, passes rig's exit code back, and sets `RIG_PARENT_PID` so
rig exits when the wrapper does: Task Scheduler stops only the process it started, so without it, stopping or
reinstalling the Display Guard would leave the old guard running. Rig removes the variable from its own environment once
it has read it, so the terminals and agents a logon run opens do not hand a dead PID to every rig they start later. `--pythonw <path>` picks the interpreter;
otherwise `uv python find --managed-python --no-project` names it, whose minor-version folder outlives patch
upgrades. `--detach-console` must come first; rig frees its console before anything else runs. `rig tools install`
takes the same two options for the dashboard's and the collector's logon tasks.

There is no separate windowless executable. The earlier `rigw.exe` (rig built as a Windows app) was quarantined
by CrowdStrike Falcon on every Release build, so it was removed.

`JobsInstallTests` pins what each task does: the rig command it runs, its trigger, time limit and
least-privilege identity, the tick's interval and the guard's restarts. The other settings are not tested. Native
`WIN-JOBS` acceptance and estate rollout remain pending separate Windows evidence; these source
changes do not modify the machine's installed tasks.

## Jobs

A run takes its jobs in registry order, one at a time:

| Job | Triggers | Cadence | What it does |
|:----|:---------|:--------|:-------------|
| `restore` | logon | every run | `workspace restore --defer-logon-commands` against the plan |
| `claude-sessions` | logon | every run, flag `claude-session-restore` | `claude-sessions startup`: resume sessions the shutdown cut off, start `claude` in the deferred terminals |
| `chrome-relieve` | tick | every run | `chrome-tabs relieve --unattended`: close the lowest-tier tabs when free memory is at or below 20% (back to 30%), or up to 4 a tick while the machine swaps out 1500 MB a minute or more; at most 36 a day (macOS; a no-op elsewhere) |
| `chrome-organise` | tick | every run | `chrome-tabs organise --unattended --wait-minutes 0`: prune, and group only if the machine is idle already; it never waits |
| `align` | tick | every run, idle 3 min | `workspace align`: put open plan windows back on their desktop and slot, launching nothing |
| `estate-sync` | logon, tick | daily | `estate sync`: fetch and prune every clone under the code root (`C:\code`: personal, the org and work folders, external) |
| `estate-risk` | logon, tick | daily | `estate risk`: report uncommitted or unpushed work across the code root |
| `estate-trim` | logon, tick | daily | `estate trim --apply`: delete `node_modules`, venvs and build output in worktrees idle 7+ days, across the code root |
| `estate-orca` | logon, tick | daily, retried while Orca is down | `estate orca --apply`: register every cloned managed project in Orca, in its group |
| `orca-sync` | logon, tick | daily, retried while Orca is down | `workspace orca sync --apply`: apply `config/orca.json` (agent default args, repo colours, scripts, base refs) |
| `workspace-maintain` | logon, tick | every run | the workspace repo's `maintain run --due`, which tracks its own due tasks |

- **Cadence.** `every run` runs whenever its trigger fires. `daily` runs once its
  last start is 20 hours old. `once per boot` runs on the first matching trigger
  after a boot.
- **Flagged jobs.** A job with a `feature` runs only while that
  [rig flag](../feature-flags.md) is on, and `rig jobs status` shows `flag <name> off`
  otherwise. Naming the job with `--only` runs it anyway.
- **C# jobs.** The `estate`, `workspace orca` and `otel-stack` jobs run `rig <group> …` from the
  runtime copy, which starts the C# CLI with `dotnet run`. The task's pythonw inherits the logged-on
  user's environment, so `dotnet` must be on the user or system `PATH` (the .NET installer puts
  `C:\Program Files\dotnet` on the system one). Without it those jobs fail and say so in their log.
- **Optional jobs.** A job whose required paths are missing is skipped, not failed.
  `worktree-reclaim` and `workspace-maintain` run the work workspace repo's own
  CLI, and are registered only when `tools.estate.workspace_repo` in
  `~/.workspace/config.json` names that checkout (a folder under the code root, or
  a path). Without it, those two jobs are not listed at all. `restore` and `align`
  place windows through the Windows desktop API, so they are registered only on
  Windows; on macOS and Linux they are not listed.
- **Isolation.** Each job is a subprocess with no console window and its own
  timeout. A failing or hung job does not stop the jobs after it.
- **Idle-gated jobs.** A job with `idle_minutes` is skipped, with no outcome
  recorded, unless the keyboard and mouse have been untouched that long when its
  turn comes. `align` runs only on a tick that finds the machine idle that long, so
  on a busy day it may skip several ticks. `jobs run --only align` runs it regardless.
- **Exit codes.** Any non-zero exit is recorded as a failure. `claude-sessions`
  exits 3 when sessions were left over (run `claude-sessions recover`). `align`
  exits 3 when it could not move a window, such as one running as administrator,
  and does so on every tick until that window moves or closes.
- **Retries.** A job's `retry_exit_codes` mean "could not run yet". When its last
  run this boot exited with one, each tick runs it again, even if it is a logon-only
  job, until it exits otherwise. `claude-sessions` exits 4 when the workstation was
  locked at logon, so its sessions come up on the first tick after unlocking.
  `restore` and `claude-sessions` both exit 4 when fewer screens are live than the
  plan needs, so they run once the screens are back.
  `estate-orca` and `orca-sync` exit 3 when Orca is not running, so they run on
  the first tick after it starts. Both target the default Orca profile, which
  holds the work repos and the estate alike.
- **One run at a time.** A run holds `run.lock`. A logon run waits up to 30 minutes
  for a tick that started first. A tick that finds another run in progress skips.

To add a job, append it to `default_jobs` with its triggers, cadence, timeout and
any `requires` paths.

## Tracing a run

Every run has an id, `<trigger>-<YYYYmmdd-HHMMSS>`, such as `logon-20261011-080201`.
Every `coordinator.log` line names it, it heads that run's section of each job log
(`--- <time> [<id>] <command>`), and the job sees it as `SHARED_UTILITIES_JOB_RUN`.

- **Summary.** Each outcome keeps the last line the job printed, such as
  `align: 0 moved, 11 in place`. `coordinator.log`, `rig jobs status` and `rig jobs last`
  show it beside the exit code.
- **Why it failed.** A failed job also keeps the last 12 lines of its output.
  `coordinator.log` prints them under the failure, and `rig jobs status` and `rig jobs last`
  print them below the table.
- **The latest run.** `last-logon.json` and `last-tick.json` record each trigger's
  latest run: every job it ran or skipped, with the reason, and each outcome. The
  record is saved after every job, so a run killed part-way shows as not finished.
  `rig jobs last` reads it.
- **Run history.** Every job run also appends one line to `runs.ndjson`: job, run
  id, start, duration, exit code, trigger, error, its output file, and the trace
  and span ids it ran under. On macOS and Linux it also keeps `cpu_seconds`: the
  user plus system CPU of the job's process and the children it waited for
  (`getrusage(RUSAGE_CHILDREN)` across the job, which works because jobs run one
  at a time), also set on the span as `job.cpu_seconds`. Windows lines and lines
  from before it have none. That run's slice of the job log is saved as
  `runs\<job>\<run_id>.log`, capped at its last 256 KB. The history keeps the
  newest 2,000 runs (trimmed once it passes 2,500) and each job its newest 50
  outputs. `state.json` stays the scheduler's source of truth; the history is for
  people, and a write failure there never fails a run.
- **Spans.** Each job runs inside a `job <name>` span (scope
  `desktop_manager.jobs`, attributes `job.trigger`, `job.run_id`,
  `job.returncode`), written by the scheduled coordinator as the
  `desktop-manager-jobs` tool. A failed job's span has error status.
- **Traces.** Jobs run from a runtime copy write their spans to
  `%LOCALAPPDATA%\rig\traces\<tool>\`, outside every copy, so they
  outlive a `runtime install`. Each logon run deletes trace files there older than
  14 days. Chrome organise keeps its own traces directory.

## Where things live

Everything is under `%LOCALAPPDATA%\rig\jobs\`:

- `coordinator.log`: each scheduled run's decisions, which jobs ran or were skipped and why, and why a job failed.

- `logs\<job>.log`: each job's own output, one section per run. One previous generation is kept as `.log.1`.

- `state.json`: each job's last start, duration, exit code, error, summary and failure detail.

- `last-logon.json`, `last-tick.json`: each trigger's latest run.

- `runs.ndjson`: one line per job run, newest last (see **Run history**).

- `runs\<job>\<run_id>.log`: each recorded run's own output.

Restore still logs to `workspace-restore\logs`. Chrome organise writes its traces to
`chrome-tabs\traces`.

## In `rig web`

`Rig.Web.JobsRoutes` serves four endpoints from the rig web host: three reads and one write.

| Endpoint | Answers |
|:---------|:--------|
| `GET /api/ops/jobs` | every registered job (name, description, cadence as text, triggers, timeout) with its last outcome from `state.json`, or `null` |
| `GET /api/ops/runs?job=<name>&limit=1..1000` | job runs, newest first (default 200), optionally of one job |
| `GET /api/ops/runs/<job>/<run_id>/output` | what that run printed; `output` is `null` when nothing was saved or it has been pruned |
| `POST /api/ops/jobs/run` with `{"job": <name> \| null}` | starts `rig jobs run --trigger tick` detached, for one job (due or not) or every due job, and answers `{"job", "pid"}` at once; 404 for a job the registry lacks |

Runs made before the history existed still appear: a job's last outcome in
`state.json` that the history does not hold is listed with an empty `trace_id`,
and its output is read from its section of the job log. The output endpoint
answers 404 unless the job is in the registry, the run id has the
`<trigger>-<YYYYmmdd-HHMMSS>` shape, and the history or `state.json` records that
run; files are only read from paths the history wrote.
