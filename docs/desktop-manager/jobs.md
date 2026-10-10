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
| `restore` | logon | every run | `workspace restore` against the plan |
| `chrome-organise` | tick | every run | `chrome-tabs organise --unattended`, waiting up to 10 minutes for an idle machine |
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
