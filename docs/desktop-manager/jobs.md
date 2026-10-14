# Machine jobs (`desktop-manager jobs`)

Everything that keeps this machine aligned runs from one registry
(`src/desktop_manager/jobs/registry.py`). Two scheduled tasks drive it, so there
is one place to see what runs at logon, what runs every 15 minutes, and what runs
daily.

```bash
desktop-manager jobs status            # each job: when it runs, last outcome, whether the next tick takes it
desktop-manager jobs status --trigger logon
desktop-manager jobs run --dry-run     # what a tick would run now
desktop-manager jobs run --only estate-risk   # one job, due or not
desktop-manager jobs log chrome-organise
desktop-manager jobs install           # register the tasks (run from the runtime copy)
```

## Scheduled tasks

`jobs install` registers three tasks in the Task Scheduler folder
`\Shared Utilities\`, and removes the separate tasks they replace (`Workspace
Restore`, `Chrome Tabs Organise`, `Workspace Display Guard`):

| Task | When | Runs |
|:-----|:-----|:-----|
| `Logon` | at sign-in | waits for the Explorer shell, then `jobs` on the `logon` trigger |
| `Tick` | every 15 minutes | `jobs` on the `tick` trigger |
| `Display Guard` | at sign-in, for the whole session | `workspace guard` (see [startup-and-display-guard.md](startup-and-display-guard.md)) |

Install from the [runtime copy](../runtime.md), so the tasks follow `current`
through later `runtime install` and `runtime rollback`:

```bash
"%LOCALAPPDATA%\shared-utilities\runtime\current\.venv\Scripts\desktop-manager.exe" jobs install
```

Run from a checkout, `jobs install` uses the main checkout's `.venv` and refuses a
linked worktree, because the tasks are machine-wide.

## Jobs

A run takes its jobs in registry order, one at a time:

| Job | Triggers | Cadence | What it does |
|:----|:---------|:--------|:-------------|
| `restore` | logon | every run | `workspace restore --defer-logon-commands` against the plan |
| `claude-sessions` | logon | every run | `claude-sessions startup`: resume sessions the shutdown cut off, start `claude` in the deferred terminals |
| `chrome-organise` | tick | every run | `chrome-tabs organise --unattended`, waiting up to 10 minutes for an idle machine |
| `align` | tick | every run, idle 3 min | `workspace align`: put open plan windows back on their desktop and slot, launching nothing |
| `estate-sync` | logon, tick | daily | `estate sync`: fetch and prune every personal repo |
| `estate-risk` | logon, tick | daily | `estate risk`: report uncommitted or unpushed work |
| `workspace-maintain` | logon, tick | every run | the workspace repo's `maintain run --due`, which tracks its own due tasks |

- **Cadence.** `every run` runs whenever its trigger fires. `daily` runs once its
  last start is 20 hours old. `once per boot` runs on the first matching trigger
  after a boot.
- **Optional jobs.** A job whose required paths are missing is skipped, not failed.
  `workspace-maintain` needs `C:\code\workspace` with its `.venv`, so a machine
  without the workspace repo still runs everything else.
- **Isolation.** Each job is a subprocess with no console window and its own
  timeout. A failing or hung job does not stop the jobs after it.
- **Idle-gated jobs.** A job with `idle_minutes` is skipped, with no outcome
  recorded, unless the keyboard and mouse have been untouched that long when its
  turn comes. `align` follows `chrome-organise`, which waits for an idle machine, so
  it usually runs on the same tick. `jobs run --only align` runs it regardless.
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
- **One run at a time.** A run holds `run.lock`. A logon run waits up to 30 minutes
  for a tick that started first. A tick that finds another run in progress skips.

To add a job, append it to `default_jobs` with its triggers, cadence, timeout and
any `requires` paths.

## Where things live

Everything is under `%LOCALAPPDATA%\shared-utilities\jobs\`:

- `coordinator.log`: each scheduled run's decisions, which jobs ran or were skipped and why.
- `logs\<job>.log`: each job's own output. One previous generation is kept as `.log.1`.
- `state.json`: each job's last start, duration, exit code and error.

Restore still logs to `workspace-restore\logs`. Chrome organise still logs to
`chrome-tabs\organise.log` and writes its traces.
