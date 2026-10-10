# Runtime copies for the scheduled tasks

The background tasks (Chrome Tabs Organise every 15 minutes, Workspace Restore at
logon) run from a pinned copy of one commit, not from a checkout. Pulling,
switching branches, a half-finished edit or a merge from another machine changes
nothing until you install a new copy.

```bash
uv run desktop-manager runtime install            # fetch, build origin/main, check it, switch to it
uv run desktop-manager runtime install --ref HEAD --no-fetch   # this checkout's commit instead
uv run desktop-manager runtime status             # current, previous, commits behind origin/main
uv run desktop-manager runtime rollback           # back to the previous copy
```

## Layout

```text
%LOCALAPPDATA%\shared-utilities\
  runtime\
    <sha12>\                     the commit's files (git archive) and its own .venv
      installed.json             sha, ref, source repo, install time
    current                      junction to the copy in use
    state.json                   current and previous copy, source repo
    workspace-startup-runner.cmd what the Workspace Restore task runs
  workspace-restore\logs\        restore logs, kept across updates
  chrome-tabs\                   organise.log and traces, kept across updates
```

A copy keeps the repo's layout, so the workspace plan (`desktop-manager/`) and
anything else found relative to the code is pinned with it. Its environment is
built from that commit's `uv.lock` with `uv sync --frozen --no-dev`, copying
files out of uv's cache rather than hard-linking them.

Copies are plain directories, not git worktrees, so they never hold a branch and
`estate` and `git worktree list` don't see them.

## Install

1. Fetch `origin` (for an `origin/*` ref) and resolve the ref to a commit. Installing
   the commit already current does nothing.
2. Extract the commit to `<sha12>.partial`, rename it to `<sha12>`, and build its `.venv`.
3. Check it runs: `desktop-manager --help`, `chrome-tabs --help`, importing the
   scheduled entry points, and `workspace validate-plan` on the copy's plan.
   A failure leaves `current` where it was and removes the new copy.
4. Write `installed.json`, repoint `current`, record the old copy as previous and
   remove anything older. A copy still in use is left and removed by a later install.

Repointing `current` doesn't stop a run in progress. The repo's own code resolves
to the old copy's real path, which stays on disk as the previous copy. A library
the run first imports after the switch is found through `current`, so it comes
from the new copy.

## Pointing the tasks at `current`

Run each task's installer once from the copy itself. Each one detects that it is
running from a copy and registers paths through `current`, so later installs and
rollbacks move the task without registering it again:

```bash
"%LOCALAPPDATA%\shared-utilities\runtime\current\.venv\Scripts\desktop-manager.exe" jobs install
```

`jobs install` registers the Logon, Tick and Display Guard tasks that run every
machine job (see [desktop-manager/jobs.md](desktop-manager/jobs.md)), and removes
the standalone tasks. The standalone installers still register one task each:

```bash
"%LOCALAPPDATA%\shared-utilities\runtime\current\.venv\Scripts\desktop-manager.exe" chrome-tabs install --every 15
"%LOCALAPPDATA%\shared-utilities\runtime\current\.venv\Scripts\desktop-manager.exe" workspace install-startup
```

From a copy, `workspace install-startup` defaults `--config` to the copy's
`desktop-manager/workspace-plan.bundle.json`. It writes the runner next to the
copies and sends restore logs to `workspace-restore\logs` through
`DESKTOP_MANAGER_LOG_DIR`. `chrome-tabs install` builds no snapshot of its own.
Its shim and task use `current\.venv`.

Run from a checkout instead, both installers behave as before: a private snapshot
for Chrome Tabs, and the main checkout's own `.venv` for Workspace Restore.
