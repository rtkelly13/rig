# Windows Workspace (desktop-manager)

`rig desktop workspace` captures and restores a Windows virtual-desktop setup:
it recreates the planned desktops, reuses or launches each planned window, and
places it on the right monitor.

## Typical flow

```bash
rig desktop workspace wire-machine --workspace C:/code/workspace --personal-workspace C:/code/personal/rig
rig desktop workspace validate-plan
rig desktop workspace restore
rig jobs install
```

`rig desktop workspace --help` lists every command and flag.

## Guides

| Guide | When to use |
|:------|:------------|
| [restore.md](restore.md) | Restore modes, restoring one desktop or app, inspecting live state, desktop names |
| [plan-files.md](plan-files.md) | Writing or exporting a plan: entries, placement, placeholders, bundles, validation |
| [feature-flags.md](feature-flags.md) | Pausing a group of entries or a whole desktop without deleting it |
| [jobs.md](jobs.md) | The logon, every-15-minute and daily jobs, and the scheduled tasks (Windows) or tick agent (macOS, Linux) that run them |
| [jobs-web-api.md](jobs-web-api.md) | The `rig web` endpoints that list jobs and runs, show run output and start a run |
| [startup-and-display-guard.md](startup-and-display-guard.md) | Restore at sign-in, and keeping windows in place across monitor drop-outs and sleep |
| [design.md](design.md) | Why the plan is curated rather than inferred, and the current machine layout |
| [runtime.md](runtime.md) | The pinned copy the scheduled tasks run from: install, status, rollback |
| [runtime-startup-cost.md](runtime-startup-cost.md) | What JIT, ReadyToRun and NativeAOT cost the background copy per tick; why it is ReadyToRun, not NativeAOT |
| [work-items.md](work-items.md) | `work list`: branches, worktrees, PRs and Claude sessions joined per repo and branch, and its JSON schema |
| [chrome-tabs-uia.md](chrome-tabs-uia.md) | `chrome-tabs list/prune`: reading and closing Chrome tabs through UI Automation |
| [chrome-tab-groups.md](chrome-tab-groups.md) | How Chrome tabs are grouped, organised and saved |
| [chrome-tab-rules.md](chrome-tab-rules.md) | The PR and site rules that classify a Chrome tab |
| [chrome-tab-memory.md](chrome-tab-memory.md) | Ranking tabs against the memory budget, and relief under memory pressure |
| [chrome-tabs-extension.md](chrome-tabs-extension.md) | `chrome-tabs` on Linux: installing and checking the extension the driver works through |

## Where things live

- Default plan: `%APPDATA%\workspace-manager\windows-workspace.json`. The machine's
  curated plan is `desktop-manager/workspace-plan.bundle.json` plus `desktop-manager/bundles/`.
- Logs: a `logs/` directory beside the plan file, for restores and the display guard.
- Traces: every run writes OTLP-JSON spans for restore phases, desktops, entries,
  virtual-desktop calls and helper subprocesses. See [observability](../observability.md).
- Code: `src/Rig.Cli/Desktop/` and `src/Rig.Core/Desktop/` for the workspace layout and
  display guard, `src/Rig.Cli/Chrome/` and `src/Rig.Core/Chrome/` for the Chrome tab
  commands that have moved to C#, and `src/desktop_manager/` for the Python remainder
  (`organise`, `jobs`, `work`).

## Testing

Tests must never touch the live virtual desktops. The integration fixtures fake
desktop renames, and `tests/conftest.py` fails any test that reaches a real pyvda
rename or remove.
