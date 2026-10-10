# Restoring the workspace

## Restore modes

```bash
uv run desktop-manager workspace restore                  # reuse matching windows, launch missing ones
uv run desktop-manager workspace restore --dry-run        # show what would happen
uv run desktop-manager workspace restore --close          # ask visible windows to close first
uv run desktop-manager workspace restore --strict         # refuse a plan that leaves screen space uncovered
uv run desktop-manager workspace restore --relaunch       # no reuse; relaunch everything
uv run desktop-manager workspace restore --desktop Work   # restore one desktop in place
```

- By default, restore reuses matching open windows. It moves them to the planned
  desktop and screen, then launches whatever is missing.
- `--desktop <name>` keeps that desktop's real virtual-desktop position and reuses
  the windows already on it instead of relaunching them.
- Restore creates missing desktops and launches each desktop's entries in order.
- Terminal entries launch through `wt.exe` with an explicit starting directory and
  an encoded PowerShell command, which avoids extra tabs and quoting problems at sign-in.
- `--defer-logon-commands` is for the sign-in run only. It opens terminals marked
  `"command_at_logon": "deferred"` as bare shells, and `claude-sessions startup` must
  run next to fill them (see [Claude sessions at sign-in](startup-and-display-guard.md#claude-sessions-at-sign-in)).
  Without the flag, those terminals run their command as usual.
- While a restore runs it holds `workspace-restore.lock` in
  `%LOCALAPPDATA%\shared-utilities\workspace-restore\`. A second restore exits
  instead of fighting it, and the [display guard](startup-and-display-guard.md)
  pauses until the lock is released.

## One app or one window

```bash
uv run desktop-manager workspace restart-app --name Fork
uv run desktop-manager workspace test-item --name "Chrome - Default Profile"
```

- `restart-app` force-closes every window of an app type, across all desktops, and
  re-opens each matching plan entry in its planned placement. `--graceful` asks for
  a polite close before force-killing survivors. `--desktop <name>` limits it to one
  desktop, and `--dry-run` previews it.
- `test-item` launches and places a single entry, for tuning one placement.

## Inspecting live state

```bash
uv run desktop-manager workspace status
uv run desktop-manager workspace status --verbose
```

`status` reports what is visible on each virtual desktop without writing a plan.

## Desktop names

Restore renames each desktop to its plan name on every run, because Windows
sometimes drops the names. To re-apply names, and retire desktops switched off by a
[feature flag](feature-flags.md#desktop-features), without a full restore:

```bash
uv run desktop-manager workspace name-desktops --dry-run
uv run desktop-manager workspace name-desktops
```
