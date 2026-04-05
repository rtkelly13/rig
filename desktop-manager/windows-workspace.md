# Windows Workspace Automation

Use `utils workspace` to capture and restore a Windows virtual desktop setup.

## Typical flow

```bash
uv run utils workspace init --workspace C:\code\personal\shared-utilities
uv run utils workspace status
uv run utils workspace capture --workspace C:\code\personal\shared-utilities
uv run utils workspace validate-plan
uv run utils workspace restore --close
uv run utils workspace restore --strict
uv run utils workspace restore
uv run utils workspace restore --relaunch
uv run utils workspace restore --dry-run
uv run utils workspace install-startup
```

## What it does

- Reads visible windows from each Windows virtual desktop.
- Includes `uv run utils workspace status` to report what is currently visible on each virtual desktop.
- Drafts a JSON plan you can edit.
- Recreates missing desktops and launches windows in order.
- Converts Desktop 1 terminal windows into `cmd.exe` sessions that `cd` into your workspace and run your coding command.
- Supports a curated multi-desktop machine plan, including an Obsidian vault desktop.
- Writes restore logs to `%APPDATA%\workspace-manager\logs\` for startup troubleshooting.
- Writes OTEL-style NDJSON logs and spans locally for restore diagnostics.
- Supports explicit post-launch window placement rules for applications and terminals.
- The bespoke layout currently names desktops `Work`, `Admin`, and `Personal`.
- Includes `uv run utils workspace test-item` for one-window launch and placement testing.
- Includes `uv run utils workspace validate-plan` to catch malformed plans before restore.
- `uv run utils workspace restore --close` requests that visible windows on each desktop be closed before relaunching the planned workspace.
- `uv run utils workspace restore --strict` fails fast if the plan leaves any targeted screen space uncovered.
- `uv run utils workspace restore` now reuses matching open windows by default, moving them to the intended desktop and screen before launching missing ones.
- `uv run utils workspace restore --relaunch` disables diff-based reuse and relaunches everything.
- `validate-plan` also reports structurally sparse layouts, including empty desktops, empty screens, and uncovered regions across the configured monitor set.
- Add `--strict` if you also want overlapping regions on targeted screens treated as failures.
- Placement rules are stored as JSON objects, for example `{"screen": 2, "layout": {"mode": "halves", "slot": 1, "orientation": "vertical"}}`.
- The bespoke machine plan now lives in `work-workspace.json` and is written out by `wire-machine`.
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
uv run utils workspace status
uv run utils workspace status --verbose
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

## Startup automation

`uv run utils workspace install-startup` writes a `.cmd` file into the Windows Startup folder so the workspace is restored automatically at sign-in.

Add `--close` when installing startup if you want login restore to clear the existing desktop windows first.

Add `--strict` when installing startup if you want login restore to abort instead of launching an incomplete layout.

If you prefer Task Scheduler instead, point it at:

```bash
uv run utils workspace restore --config "%APPDATA%\workspace-manager\windows-workspace.json"
```

Validate first if you change the JSON manually:

```bash
uv run utils workspace validate-plan --config "%APPDATA%\workspace-manager\windows-workspace.json"
uv run utils workspace validate-plan --config "%APPDATA%\workspace-manager\windows-workspace.json" --strict
```

Use `--screens 3` if you want the structural check to enforce an expected monitor count even when detection is unavailable.
