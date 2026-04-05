# Windows Workspace Design

## Goal

Create a Windows-only workspace restore flow that brings back the machine's virtual desktops and key apps after sign-in, with a highly opinionated first version tuned for this machine.

This document is written to support the next real-world validation step: restart the machine, let the workspace restore run, and capture feedback on what worked, what launched incorrectly, and what should change.

## Current Status

The current implementation is installed and wired on this machine.

- Workspace root: `C:\code\personal\shared-utilities`
- Saved plan: `C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\windows-workspace.json`
- Startup launcher: `C:\Users\ryan.kelly\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\Workspace Restore.cmd`
- Restore logs: `C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\logs\`
- VS Code workspace file: `C:\code\personal\shared-utilities\shared-utilities.code-workspace`
- Obsidian vault target: `C:\code\personal\obsidian-vault\Vault`

At login, Windows runs:

```bat
@echo off
setlocal
cd /d "C:\code\personal\shared-utilities"
uv run utils workspace restore --config "C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\windows-workspace.json"
endlocal
```

## Design Principles

- Prefer a bespoke machine plan over live desktop inference
- Treat this as workspace management, not tool-specific automation
- Keep the plan inspectable as JSON
- Make terminal behavior explicit and deterministic
- Use practical delays for heavy apps rather than aiming for perfect window choreography
- Optimize for restart reliability first, refinement second

## Why Bespoke First

The hard problem is not launching applications; it is deciding what belongs on each desktop and recreating that layout predictably after a restart.

The earlier capture-based version showed the main weakness of generic automation on Windows virtual desktops: visible windows can be misattributed across desktops. Because of that, the current design does not try to infer the layout at bootstrapping time. Instead, it writes a curated machine-specific plan directly in code.

That makes the workflow:

- easier to reason about
- easier to edit
- easier to test
- more reliable on restart

The next iteration keeps that curated plan, but now stores the machine defaults in a JSON template file so the plan shape is externalized instead of being authored entirely in Python code.

## User Experience

Bootstrap command:

```bash
uv run utils workspace wire-machine
```

Plan validation:

```bash
uv run utils workspace validate-plan
```

The validation command now does two passes:

- schema and launch sanity checks
- structural coverage checks for each virtual desktop across all expected screens

If a desktop has no launches, any expected screen is unused, or part of a screen is uncovered, the command reports that as a poor structure signal. With `--strict`, it also reports overlapping regions.

Replay command:

```bash
uv run utils workspace restore
```

Clean-slate replay:

```bash
uv run utils workspace restore --close
```

Dry run:

```bash
uv run utils workspace restore --dry-run
```

Strict replay:

```bash
uv run utils workspace restore --strict
```

Diff replay:

```bash
uv run utils workspace restore
```

Forced relaunch replay:

```bash
uv run utils workspace restore --relaunch
```

Live status:

```bash
uv run utils workspace status
```

The bootstrap command writes the machine plan and installs the Startup-folder launcher. The status command shows what is currently visible on each virtual desktop. The validate command checks the JSON structure and placement rules. The restore command now tries to reuse matching live windows by default, moving them onto the planned desktop and monitor placement before launching anything missing. The optional `--close` mode first requests that existing visible windows on each desktop close before relaunching the plan. The optional `--strict` mode refuses to launch if the plan does not fully cover its targeted screens. The optional `--relaunch` mode disables reuse and forces a full relaunch.

## Current Curated Layout

### Work

- `Workspace Terminal 1`
- `Workspace Terminal 2`
- `Workspace Terminal 3`
- `Workspace Terminal 4`
- `Fork`
- `Docker Desktop`
- `Chrome - Default Profile`
- `Chrome - Ryan Profile`
- `File Explorer`

Terminal behavior:

```powershell
wt.exe -w new new-tab --title "Workspace Terminal N" --startingDirectory "C:\code\personal\shared-utilities" pwsh.exe -NoLogo -NoExit -EncodedCommand <base64>
```

Terminal placement behavior:

- Work is virtual desktop 1 and uses `screen: 2`
- terminal 1: `{"screen": 2, "layout": {"mode": "thirds", "slot": 1}}`
- terminal 2: `{"screen": 2, "layout": {"mode": "thirds", "slot": 2}, "subdivide": {"mode": "halves", "slot": 1, "orientation": "horizontal"}}`
- terminal 3: `{"screen": 2, "layout": {"mode": "thirds", "slot": 2}, "subdivide": {"mode": "halves", "slot": 2, "orientation": "horizontal"}}`
- terminal 4: `{"screen": 2, "layout": {"mode": "thirds", "slot": 3}}`
- Fork: `{"screen": 2, "layout": {"mode": "thirds", "slot": 1}}`
- Docker Desktop: `{"screen": 2, "layout": {"mode": "thirds", "slot": 3}}`
- Chrome profiles: `{"screen": 2, "layout": {"mode": "halves", "slot": 1|2, "orientation": "vertical"}}`
- File Explorer: `{"screen": 2, "layout": {"mode": "quarters", "slot": 1}}`

Chrome behavior:

- uses explicit local profile flags
- profile 1: `Default`
- profile 2: `Profile 1`

### Admin

- `1Password`
- `Microsoft Teams Chat`
- `Microsoft Teams Standup`
- `Slack`
- `Settings`

Placement behavior:

- Admin is virtual desktop 2 and uses `screen: 1`
- 1Password: `{"screen": 1, "layout": {"mode": "thirds", "slot": 1}, "subdivide": {"mode": "halves", "slot": 1, "orientation": "horizontal"}}`
- Teams Chat: `{"screen": 1, "layout": {"mode": "two-thirds", "slot": 2}, "subdivide": {"mode": "halves", "slot": 1, "orientation": "horizontal"}}`
- Teams Standup: `{"screen": 1, "layout": {"mode": "two-thirds", "slot": 2}, "subdivide": {"mode": "halves", "slot": 2, "orientation": "horizontal"}}`
- Slack: `{"screen": 1, "layout": {"mode": "thirds", "slot": 1}, "subdivide": {"mode": "halves", "slot": 2, "orientation": "horizontal"}}`
- Settings: `{"screen": 1, "layout": {"mode": "quarters", "slot": 2}}`

### Personal

- `Obsidian Vault`
- `Personal Terminal`
- `VS Code Workspace`

Obsidian launch target:

```text
C:\code\personal\obsidian-vault\Vault
```

VS Code launch target:

```text
C:\code\personal\shared-utilities\shared-utilities.code-workspace
```

Placement behavior:

- Personal is virtual desktop 3 and uses `screen: 3`
- Obsidian: `{"screen": 3, "layout": {"mode": "halves", "slot": 1, "orientation": "vertical"}}`
- Personal Terminal: `{"screen": 3, "layout": {"mode": "quarters", "slot": 2}}`
- VS Code: `{"screen": 3, "layout": {"mode": "quarters", "slot": 3}}`

## Current Launch Timing

The plan currently uses these delays:

- workspace terminals: `500ms`
- Fork: `1200ms`
- Docker Desktop: `1800ms`
- Chrome profiles: `1400ms`
- File Explorer: `700ms`
- 1Password: `900ms`
- Teams windows: `2200ms`
- Slack: `1600ms`
- Settings: `700ms`
- Obsidian: `1800ms`
- VS Code: `1200ms`
- desktop switch delay: `650ms`

These are not meant to be elegant; they are meant to reduce races and improve startup reliability.

## Implementation Notes

- Windows-only automation path
- Uses `pywin32` for desktop switching and window automation primitives
- Stores the restore plan in JSON so it is editable and inspectable
- Writes persistent startup and per-run restore logs under the workspace-manager config directory
- Emits local OpenTelemetry-flavored NDJSON logs and span files for workspace restore diagnostics
- Creates missing desktops before launching apps
- Substitutes `{workspace}` placeholders when launching apps and terminals
- Supports explicit window placement policies after application launch
- Uses structured JSON placement objects with `screen`, `layout`, and optional `subdivide`
- Uses screen-number-aware monitor work areas for placement calculations after the correct virtual desktop is selected
- Uses a dedicated VS Code workspace file rather than opening the folder directly

## Files That Matter

- Machine planner and restore logic: `src/desktop_manager/windows_workspace.py`
- Externalized machine plan template: `work-workspace.json`
- CLI commands: `src/vault_system/obsidian/commands/workspace.py`
- Installed plan: `C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\windows-workspace.json`
- Startup script: `C:\Users\ryan.kelly\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\Workspace Restore.cmd`
- Restore logs: `C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\logs\workspace-restore-latest.log`
- OTEL-style restore logs: `C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\logs\workspace-restore.ndjson`
- OTEL-style restore spans: `C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\logs\workspace-restore-spans.ndjson`
- VS Code workspace file: `shared-utilities.code-workspace`

## Validation Already Done

The current design has already been validated with local automated checks.

- `uv run pytest tests/test_pydantic_deepdiff.py tests/obsidian/test_staging_ingest.py tests/desktop_manager/test_windows_workspace.py tests/test_cli.py`
- `uv run ruff check src/desktop_manager/windows_workspace.py tests/assertions.py tests/test_pydantic_deepdiff.py tests/obsidian/test_staging_ingest.py tests/desktop_manager/test_windows_workspace.py tests/test_cli.py desktop-manager/windows-workspace.md desktop-manager/windows-workspace-design.md`
- `uv run pyright src/desktop_manager/windows_workspace.py tests/assertions.py tests/test_pydantic_deepdiff.py tests/obsidian/test_staging_ingest.py`

## Restart Test Plan

On the next machine restart, the goal is to verify end-to-end behavior rather than unit-level correctness.

Expected flow:

1. Sign in to Windows
1. Startup folder runs `Workspace Restore.cmd`
1. `uv run utils workspace restore` loads the saved JSON plan
1. Missing desktops are created if needed
1. Desktop 1 apps launch in order
1. Desktop 2 apps launch in order
1. Desktop 3 apps launch in order
1. Final layout is usable without manual cleanup or with only small cleanup

## Feedback Checklist For After Restart

Record feedback against these questions:

### Startup Behavior

- Did the restore run automatically after sign-in?
- Was there any permission prompt, terminal flash, or blocked execution?
- Did the command fail silently or visibly?

### Desktop Creation

- Were exactly 3 desktops present after restore?
- Did apps land on the intended desktop?
- Did desktop switching happen too quickly or too slowly?

### Desktop 1

- Did all 4 workspace terminals open?
- Did each terminal land in `C:\code\personal\shared-utilities`?
- Did `opencode` launch in each terminal?
- Did Fork and Docker Desktop open reliably?
- Did both Chrome windows use the intended profiles?
- Did File Explorer open where expected?

### Desktop 2

- Did 1Password open correctly?
- Did both Teams windows open as intended or just reuse a single process/window?
- Did Slack open reliably?
- Did Settings opening feel useful or unnecessary?

### Desktop 3

- Did Obsidian open the intended vault?
- Did VS Code open `shared-utilities.code-workspace` rather than a plain folder?
- Is Desktop 3 actually useful as a separate knowledge/editor desktop?

### Timing And Reliability

- Did any apps fail because launch timing was too aggressive?
- Were any delays obviously too slow?
- Did any app steal focus in a disruptive way?

### Overall Fit

- Is the 3-desktop layout correct?
- Are any apps missing?
- Are any apps unnecessary?
- Should any app move to a different desktop?

## Known Risks And Caveats

- Teams may not reliably create two distinct windows depending on its process model and prior session state
- Some apps may restore prior state instead of behaving like a clean fresh launch
- The Obsidian vault repository contains Windows-incompatible filenames in Git history, so the local clone was restored into a usable state but is not a clean normal checkout
- The current design focuses on launching and grouping apps, not precise window sizing or monitor placement

## Suggested Next Iteration After Restart Feedback

Likely refinements after the first real restart test:

- tune delays per app based on observed startup timing
- remove or replace apps that do not justify automatic launch
- add specific URLs for Chrome profiles if blank windows are not enough
- improve VS Code / Obsidian targeting if session restore behaves unexpectedly
- use `uv run utils workspace test-item --name "Chrome - Default Profile"` for one-item placement tuning
- consider optional window positioning only if launch reliability is already good

## Future Direction

If this bespoke version proves stable, the system can later evolve toward:

- named machine profiles
- configurable workspace roots
- richer app adapters for Chrome, Slack, Obsidian, and Teams
- optional monitor-aware window placement
- a more generic capture/edit/restore workflow for machines where the curated approach is not enough
