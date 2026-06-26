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
- Writes OTEL-style NDJSON logs and spans locally for restore diagnostics.
- Supports explicit post-launch window placement rules for applications and terminals.
- Substitutes `{workspace}` and `{personal-workspace}` placeholders when launching apps and terminals.
- `{workspace}` resolves to the primary working directory (e.g. `C:\code\workspace`).
- `{personal-workspace}` resolves to the personal project directory (e.g. `C:\code\personal\shared-utilities`).
- The bespoke layout currently names desktops `Work`, `Admin`, and `Personal`.
- Includes `uv run desktop-manager workspace test-item` for one-window launch and placement testing.
- `uv run desktop-manager workspace restart-app --name Fork` force-closes every window of an app type (across all desktops) and re-opens each matching plan entry in its defined placement. Add `--graceful` to request a polite close before force-killing survivors, `--desktop <name>` to scope to one desktop, or `--dry-run` to preview.
- Includes `uv run desktop-manager workspace validate-plan` to catch malformed plans before restore.
- `uv run desktop-manager workspace restore --close` requests that visible windows on each desktop be closed before relaunching the planned workspace.
- `uv run desktop-manager workspace restore --strict` fails fast if the plan leaves any targeted screen space uncovered.
- `uv run desktop-manager workspace restore` now reuses matching open windows by default, moving them to the intended desktop and screen before launching missing ones.
- `uv run desktop-manager workspace restore --relaunch` disables diff-based reuse and relaunches everything.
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

## Startup automation

`uv run desktop-manager workspace install-startup` writes a `.cmd` file into the Windows Startup folder so the workspace is restored automatically at sign-in.

Add `--close` when installing startup if you want login restore to clear the existing desktop windows first.

Add `--strict` when installing startup if you want login restore to abort instead of launching an incomplete layout.

If you prefer Task Scheduler instead, point it at:

```bash
uv run desktop-manager workspace restore --config "%APPDATA%\workspace-manager\windows-workspace.json"
```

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
