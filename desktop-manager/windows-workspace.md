# Windows Workspace Automation

Use `desktop-manager workspace` to capture and restore a Windows virtual desktop setup.

## Typical flow

```bash
uv run desktop-manager workspace wire-machine --workspace C:\code\workspace --personal-workspace C:\code\personal\shared-utilities
uv run desktop-manager workspace status
uv run desktop-manager workspace validate-plan
uv run desktop-manager workspace restore --close
uv run desktop-manager workspace restore --strict
uv run desktop-manager workspace restore
uv run desktop-manager workspace restore --relaunch
uv run desktop-manager workspace restore --dry-run
uv run desktop-manager workspace restart-app --name Fork
uv run desktop-manager workspace install-startup
```

## What it does

- Reads visible windows from each Windows virtual desktop.
- Includes `uv run desktop-manager workspace status` to report what is currently visible on each virtual desktop.
- Drafts a JSON plan you can edit.
- Recreates missing desktops and launches windows in order.
- Converts Desktop 1 terminal windows into `cmd.exe` sessions that `cd` into your workspace and run your coding command.
- Supports a curated multi-desktop machine plan, including an Obsidian vault desktop.
- Writes restore logs to `%APPDATA%\workspace-manager\logs\` for startup troubleshooting.
- Writes OTLP-JSON spans for every run to `temp/traces/sdk/desktop-manager/<date>.ndjson`: restore phases, each desktop and entry, virtual-desktop create/rename/retire/switch calls, and helper subprocesses (see `docs/observability.md`).
- Supports explicit post-launch window placement rules for applications and terminals.
- Substitutes `{workspace}` and `{personal-workspace}` placeholders when launching apps and terminals.
- `{workspace}` resolves to the primary working directory (e.g. `C:\code\workspace`).
- `{personal-workspace}` resolves to the personal project directory (e.g. `C:\code\personal\shared-utilities`).
- The bespoke layout names desktops `Review`, `Work`, `Admin`, and `Personal` (the last only while the `personal-desktop` feature is on).
- Includes `uv run desktop-manager workspace test-item` for one-window launch and placement testing.
- `uv run desktop-manager workspace restart-app --name Fork` force-closes every window of an app type (across all desktops) and re-opens each matching plan entry in its defined placement. Add `--graceful` to request a polite close before force-killing survivors, `--desktop <name>` to scope to one desktop, or `--dry-run` to preview.
- Includes `uv run desktop-manager workspace validate-plan` to catch malformed plans before restore.
- `uv run desktop-manager workspace restore --close` requests that visible windows on each desktop be closed before relaunching the planned workspace.
- `uv run desktop-manager workspace restore --strict` fails fast if the plan leaves any targeted screen space uncovered.
- `uv run desktop-manager workspace restore` now reuses matching open windows by default, moving them to the intended desktop and screen before launching missing ones.
- `uv run desktop-manager workspace restore --relaunch` disables diff-based reuse and relaunches everything.
- `uv run desktop-manager workspace restore --desktop <name>` restores one desktop in place: it keeps that desktop's real virtual-desktop position and reuses the windows already sitting there instead of relaunching them.
- `validate-plan` also reports structurally sparse layouts, including empty desktops, empty screens, and uncovered regions across the configured monitor set.
- Add `--strict` if you also want overlapping regions on targeted screens treated as failures.
- Placement rules are stored as JSON objects, for example `{"screen": 2, "layout": {"mode": "halves", "slot": 1, "orientation": "vertical"}}`.
- The bespoke machine plan now lives in `workspace-plan.bundle.json` with one file per desktop under `bundles/`, and is written out by `wire-machine`.
- Terminal launches now use `wt.exe` with an explicit starting directory and encoded PowerShell command to avoid extra tabs and quoting issues at login.

## Plan file

Default path on Windows:

`%APPDATA%\workspace-manager\windows-workspace.json`

Desktop 1 terminal entries look like this:

```json
{
  "name": "Workspace Terminal 1",
  "type": "terminal",
  "cwd": "{workspace}",
  "command": "opencode",
  "shell": "wt-pwsh",
  "placement": {
    "screen": 2,
    "layout": {
      "mode": "thirds",
      "slot": 1
    }
  }
}
```

Replace or extend captured app entries if they need URLs, browser profiles, or project arguments.

Inspect the current desktop state without writing a plan:

```bash
uv run desktop-manager workspace status
uv run desktop-manager workspace status --verbose
```

The bespoke machine plan can also launch Chrome with explicit profile flags such as:

```json
{
  "name": "Chrome - Default Profile",
  "type": "app",
  "path": "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe",
  "args": [
    "--user-data-dir=C:\\Users\\ryan.kelly\\AppData\\Local\\Google\\Chrome\\User Data",
    "--profile-directory=Default"
  ]
}
```

## Bundled plans

You can split a workspace into a bundle file plus one JSON file per desktop.

Example bundle root:

```json
{
  "version": 1,
  "aliases": {
    "chrome-path": "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe",
    "believe-profile": "Default"
  },
  "bundle": {
    "desktops": [
      { "path": "bundles/work.json" },
      { "path": "bundles/admin.json" },
      { "path": "bundles/personal.json" }
    ]
  }
}
```

- Desktop paths are resolved relative to the bundle file.
- `aliases` become placeholder substitutions just like `{workspace}` and `{personal-workspace}`.
- Aliases can reference other aliases, so you can define a shared root like `{code-root}` and derive project paths from it.
- Each referenced desktop file should contain a single desktop object with `name` and `launch`.
- See `desktop-manager/workspace-plan.bundle.json` and `desktop-manager/bundles/work.json` for the recommended layout.
- `features` belongs in the bundle root; the entries it toggles live in the per-desktop files.

## Feature flags

A feature flag groups launch entries so a whole layout variant can be paused without
deleting its configuration. Declare the flags at the plan root and tag entries with a
`feature` name:

```json
{
  "features": {
    "wt-terminals": true,
    "warp-terminals": false
  }
}
```

```json
{
  "name": "Warp Workspace 1",
  "type": "app",
  "path": "{warp-path}",
  "feature": "warp-terminals"
}
```

- A feature that is off disables its entries exactly as `disabled: true` would, so
  restore, placement, validation, and the visualizer all skip them.
- An entry with `disabled: true` stays disabled even when its feature is on — the
  per-entry switch wins.
- Entries with no `feature` are unaffected by flags.
- An entry naming a feature the plan does not declare is treated as off. `workspace
  features` exits non-zero and lists these, so a typo cannot quietly drop a window.

Override the declared defaults for a single run:

```bash
# What is on, what is paused, and which entries belong to each
uv run desktop-manager workspace features

# Swap the active terminal variant for one restore
uv run desktop-manager workspace restore --enable warp-terminals --disable wt-terminals

# Both flags are repeatable and also available on audit / validate-plan
uv run desktop-manager workspace audit --enable warp-terminals
```

Naming an undeclared feature, or the same feature in both `--enable` and `--disable`,
fails the command rather than silently restoring the wrong layout.

The Work desktop uses this to keep two terminal layouts side by side: `wt-terminals`
(on) opens four Windows Terminal sessions — two per screen on screens 1 and 3, each
auto-running `claude` — and `warp-terminals` (off) holds the previous three Warp
sessions, ready to switch back with a single flag. Screen 2 works the same way:
`work-chrome` (on) opens a believe-profile Chrome window there, and `work-fork` (off)
holds the Fork window it replaced, since Fork now lives on the Review desktop.

### Desktop features and desktop names

A desktop ref in the bundle can carry a `feature` too (`personal-desktop` gates the
Personal desktop). A desktop behind a switched-off feature is dropped from the plan,
not left empty, and restore **retires** it: any virtual desktop past the planned count
that carries a switched-off desktop's name is removed, and Windows moves its windows
onto the last kept desktop, so nothing is closed. Extra desktops with other names are
yours and are left alone. `--enable personal-desktop` creates and names it again.

Restore renames each desktop to its plan name on every run, because Windows
drops the names now and then. To re-apply names and retire switched-off desktops
without a full restore:

```bash
uv run desktop-manager workspace name-desktops --dry-run
uv run desktop-manager workspace name-desktops
```

The test suite must never touch the live desktops. It used to: integration tests
restored the sample plan (`Work`, `Admin`) with a real `rename_desktop`, which
relabelled desktops 1 and 2 on every run. The integration fixtures now fake it, and
`tests/conftest.py` fails any test that reaches a real pyvda rename or remove.

## Startup automation

`uv run desktop-manager workspace install-startup` registers the logon-triggered "Workspace Restore" scheduled task so the workspace is restored automatically at sign-in. Run it from the installed runtime copy so the task follows `runtime install` rather than the checkout (see [docs/runtime.md](../docs/runtime.md)).

Add `--close` when installing startup if you want login restore to clear the existing desktop windows first.

Add `--strict` when installing startup if you want login restore to abort instead of launching an incomplete layout.

## Monitor drop-outs and sleep (display guard)

Windows moves every window off a monitor that disappears. When the monitor comes back, it often leaves the windows where it moved them. A monitor that drops out on each display sleep/wake cycle scrambles the workspace even after a good restore.

`uv run desktop-manager workspace install-guard` registers the "Workspace Display Guard" scheduled task and starts it. The task runs `workspace guard` under `pythonw.exe` for the whole session, so there is no console window. While it runs, the guard:

- Takes a snapshot of every managed window's placement every few seconds while the monitor set is stable. It keeps one snapshot for each monitor topology it has seen.
- Treats each of these as a display change: a change in the monitor set, a `WM_DISPLAYCHANGE` broadcast, a resume from sleep, or a session unlock.
- Waits for the topology to hold for `--settle-seconds` (default 6s) after a change. It then puts back any window that has moved away from that topology's snapshot, including maximized windows that Windows parked on another monitor. It checks twice more a few seconds later, in case Windows shuffles them again.
- Pauses while `workspace restore` is running. The restore holds `workspace-restore.lock` in the logs directory, so the guard neither snapshots a half-built layout nor undoes the restore.
- Exits straight away if another guard is already running (`display-guard.lock`).

It logs every topology change and every window it moves to `display-guard.log` in the workspace logs directory. To watch it interactively without moving anything:

```bash
uv run desktop-manager workspace guard --dry-run
```

The guard only puts windows back where they already were. It does not launch anything that closed. If a monitor was missing when the logon restore ran, the restore skips, and it is not re-run when the monitor returns. Run `workspace restore` by hand in that case.

## Exporting the current layout

Use the existing capture pipeline to export the current desktops and visible apps into a draft plan:

```bash
uv run desktop-manager workspace export-plan --config "%APPDATA%\workspace-manager\windows-workspace.json"
uv run desktop-manager workspace export-plan --workspace C:\code\workspace --bundle --config desktop-manager\captured.bundle.json
```

- This walks the current virtual desktops and reuses the existing capture logic that already powers status and generated launch entries.
- If you pass `--workspace`, desktop 1 terminal windows are converted into terminal launch entries rooted at that workspace.
- `--bundle` writes a bundle root plus one desktop JSON file per desktop.
- The exported plan is a best-effort draft; browser URLs, profiles, and app-specific arguments may still need cleanup.

Validate first if you change the JSON manually:

```bash
uv run desktop-manager workspace validate-plan --config "%APPDATA%\workspace-manager\windows-workspace.json"
uv run desktop-manager workspace validate-plan --config "%APPDATA%\workspace-manager\windows-workspace.json" --strict
```

Use `--screens 3` if you want the structural check to enforce an expected monitor count even when detection is unavailable.
