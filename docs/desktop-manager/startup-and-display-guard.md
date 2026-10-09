# Startup and the display guard

Two scheduled tasks keep the workspace in shape without manual restores. Install
both from the installed [runtime copy](../runtime.md), so they follow
`runtime install` and `runtime rollback` rather than whatever the checkout holds:

```bash
"%LOCALAPPDATA%\shared-utilities\runtime\current\.venv\Scripts\desktop-manager.exe" workspace install-startup
"%LOCALAPPDATA%\shared-utilities\runtime\current\.venv\Scripts\desktop-manager.exe" workspace install-guard
```

Run from a checkout instead, both installers use the main checkout's own `.venv`,
and refuse a linked worktree because the tasks are machine-wide.

## Restore at sign-in

```bash
desktop-manager workspace install-startup
desktop-manager workspace install-startup --close --strict
```

- This registers the "Workspace Restore" scheduled task, which runs
  `workspace-startup-runner.cmd` (written beside the runtime copies) at each sign-in.
- The runner waits for the Explorer shell before it restores. It logs to
  `startup-bootstrap.log` in `%LOCALAPPDATA%\shared-utilities\workspace-restore\logs`
  (from a checkout: the `logs/` directory beside the plan file).
- `--close` makes the sign-in restore clear existing windows first. `--strict`
  makes it abort rather than launch an incomplete layout.
- A scheduled task is used because Windows skips Startup-folder items on
  fast-startup boots, lock/unlock and RDP reconnects. Installing removes any old
  Startup-folder launcher.
- To change the logon delay, use `desktop-manager/register-workspace-restore-task.ps1`
  (`-LogonDelay`).

## Monitor drop-outs and sleep (display guard)

Windows moves every window off a monitor that disappears. When the monitor comes
back, it often leaves the windows where it moved them. So a monitor that drops out
on each sleep/wake cycle scrambles the workspace, even after a good restore.

```bash
desktop-manager workspace install-guard
```

This registers the "Workspace Display Guard" scheduled task and starts it. The task
runs `workspace guard` under `pythonw.exe` for the whole session, with no console
window. While it runs, the guard:

- Snapshots every managed window's placement every few seconds while the monitor
  set is stable. It keeps one snapshot for each monitor topology it has seen.
- Treats each of these as a display change: a change in the monitor set, a
  `WM_DISPLAYCHANGE` broadcast, a resume from sleep, or a session unlock.
- Waits for the topology to hold for `--settle-seconds` (default 6s) after a
  change. Then it puts back any window that moved away from that topology's
  snapshot, including maximized windows that Windows parked on another monitor. It
  checks twice more a few seconds later, in case Windows shuffles them again.
- Pauses while `workspace restore` holds `workspace-restore.lock`, so it neither
  snapshots a half-built layout nor undoes a restore.
- Exits straight away if another guard is already running (`display-guard.lock`).

Both locks live in `%LOCALAPPDATA%\shared-utilities\workspace-restore\`, whichever
copy or checkout runs the restore, so the guard always sees a restore in progress.
It logs every topology change and every window it moves to `display-guard.log` in
the restore logs directory. To watch it without moving anything:

```bash
uv run desktop-manager workspace guard --dry-run
```

The guard only puts windows back where they were. It does not relaunch anything
that closed. If a monitor was missing when the sign-in restore ran, that restore is
not repeated when the monitor returns. Run `workspace restore` by hand.
