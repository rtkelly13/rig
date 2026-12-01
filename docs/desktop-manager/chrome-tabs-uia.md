# Chrome tabs via UI Automation

`rig chrome-tabs` reads and closes tabs in the running Chrome through Windows UI
Automation (UIA). It needs no extension and no debugging port. `group` gathers
GitHub tabs into one tab group per repo, and Google, Asana, YouTrack and Claude
tabs into one group per site. `organise` prunes, then groups. `prune` does three
jobs in one pass:

- **PR pruning** closes GitHub pull-request tabs that are merged, duplicated, or
  superseded by a lower PR in a stack or merge queue.
- **Site dedupe** closes duplicate tabs of any other page, using per-site title
  rules. Claude artifacts, YouTrack, Gmail, Calendar, Google Docs and AWS
  consoles are among the sites covered.
- **Memory budget** (`--max-memory GB`) runs after the other two rules. It
  closes the lowest-ranked tabs, biggest first, until the memory Chrome reports
  for the remaining tabs fits the budget.

`rank` lists every tab with its keep score and the reasons for it. The memory
budget closes tabs in this order, from the bottom of the list up. Video calls
are always kept, even when muted with the camera off.

```powershell
rig chrome-tabs list [--profile "Profile 4"] [--prs-only] [--json]
rig chrome-tabs prune --dry-run      # print the plan, grouped by reason
rig chrome-tabs prune                # close the planned tabs
rig chrome-tabs prune --no-sites     # PR rules only
rig chrome-tabs prune --no-github    # no GitHub calls: site dedupe only
rig chrome-tabs prune --dry-run --max-memory 5   # also fit tabs into 5 GB
rig chrome-tabs rank [--limit 20] [--no-github] [--json]
rig chrome-tabs relieve --dry-run    # memory, tiers and what a run would close (macOS)
rig chrome-tabs group --dry-run      # print the grouping plan
rig chrome-tabs group [--min-size 2] # group; takes the mouse briefly
rig chrome-tabs group --this-desktop # leave windows on other desktops alone
rig chrome-tabs organise [--dry-run] # prune, then group, one window at a time
rig chrome-tabs organise --unattended [--idle-minutes 5]  # what the schedule runs
rig chrome-tabs organise --consolidate-saved  # after a new group, delete closed duplicates
rig chrome-tabs saved-groups        # list saved groups and the consolidation plan
rig chrome-tabs saved-groups --consolidate  # delete the closed duplicates
rig chrome-tabs install             # `chrome-tabs` command on PATH
rig chrome-tabs uninstall
```

Every command is C# (`src/Rig.Cli/Chrome/`), and `rig chrome-tabs …` is the
only spelling: the Python package, including `organise` and its scheduled entry
point, is deleted.

## Grouping

Moved to [Grouping](chrome-tab-groups.md#grouping).

## Organise

Moved to [Organise](chrome-tab-groups.md#organise).

## Saved groups

Moved to [Saved groups](chrome-tab-groups.md#saved-groups).

## Window order

`prune`, `group` and `organise` visit windows in screen order: windows on the current
desktop first, then monitor by monitor from left to right, then top to bottom
and left to right on each monitor. Closing selects each tab first, so working
through one window at a time means each window changes once, instead of
flickering as the closes move between windows.

## Installing

The scheduled `organise --unattended` run (see [Organise](chrome-tab-groups.md#organise)) belongs to
`rig jobs install`: its Tick task runs it, as you, only while you are
logged on, never overlapping (see [jobs.md](jobs.md)).
Its output goes to the job log like any other job's (`rig jobs log chrome-organise`);
there is no separate `organise.log` any more. An installed `chrome-tabs` shim from
before the move runs `desktop-manager chrome-tabs`, which is gone, so rerun
`rig chrome-tabs install` once.

`chrome-tabs install` writes a `chrome-tabs.cmd` shim to `~/.local/bin` that runs the
installed runtime's `current` copy, so it follows `runtime install` and `rollback`
(see [runtime.md](runtime.md)). `uninstall` removes the shim, and the snapshot
environment older installs built, and keeps the logs.

## Traces

Every `organise` run, scheduled or by hand, is traced. One root span,
`chrome_tabs.organise`, carries the trigger, the outcome and the counts. Beneath
it are child spans for each step:

- reading the windows over UIA, once per phase;
- the GitHub lookups, one `github.graphql` span per query;
- planning which tabs to close;
- closing tabs, per window;
- planning the groups;
- the wait for an idle machine, with a `check` event for every look;
- the re-plan;
- grouping, per window.

An exception leaving a span is recorded on it as an `exception` event.

The outcome is `ok`, `partial`, `failed`, `dry_run` or `skipped_live`. A tab that
would not close is still open, so the next run plans it again. That run is
`partial`: it ends with a `Warning: N tab(s) not closed` line and exits 0. Grouping
that your input stopped is not a failure: the next run carries on. Grouping or
consolidation that stopped part-way by itself is `failed` and exits 1, unattended
or not.

The root span's `group.outcome` is `grouped`, `nothing_to_group`, `deferred`,
`interrupted` (input stopped it and it never finished) or `stopped` (it failed).
`group.retries` counts the retries after input.

The spans go to `%LOCALAPPDATA%\rig\chrome-tabs\traces\<YYYY-MM-DD>.ndjson`,
one file per day. Each line is an OTLP-JSON envelope, the same format the
repo-wide `rig.tracing` writes. The process flushes them every 30
seconds and again on exit. Two minutes before the job's time limit, a scheduled
run also writes the spans still running, marked `span.incomplete`, so a killed
run still shows up.

The first scheduled run of each day deletes day files more than 30 days old.
There is no separate cleanup task.

```text
rig chrome-tabs traces runs [--days 7] [--limit 20] [--json]   # recent runs, newest first
rig chrome-tabs traces show [RUN_ID]                          # one run's span tree (default: latest)
rig chrome-tabs traces summary [--days 7] [--json]            # success rate, waits, commonest blocks
rig chrome-tabs traces prune [--keep-days 30] [--dry-run]     # retention, by hand
```

Each command takes `--dir` to read another directory.

## Modules

The commands are C#; `organise` and the scheduled entry point are still Python.

| Area | Where | Role |
|---|---|---|
| Command | `src/Rig.Cli/Chrome/ChromeTabsCommand.cs` | The `rig chrome-tabs` group: every command, its flags and its output |
| Drivers | `src/Rig.Cli/Chrome/WindowsChrome.cs`, `MacOSChrome.cs`, `LinuxChrome.cs` | Open a Chrome session for a command: the Windows UIA tree, the macOS scripting and accessibility API, or rig's extension on Linux ([chrome-tabs-extension.md](chrome-tabs-extension.md)) |
| Tabs and windows | `src/Rig.Core/Chrome/ChromeTabs.cs` | Tab identity (RuntimeId), window records and accessible-name parsing |
| Windows adapter | `src/Rig.Core/Chrome/Windows/ChromeUiaReader.cs`, `ChromeUiaActions.cs` (and `.Grouping.cs`) | Read windows and tabs, find and invoke elements, close and group tabs, read saved-group chips, foreground a window |
| Windows shell | `src/Rig.Core/Chrome/Windows/NativeChromeWindowShell.cs` | Chrome's top-level windows through Win32: handles, profile, rect, monitor |
| Virtual desktops | `src/Rig.Core/Chrome/Windows/ChromeVirtualDesktops.cs` | Move windows between desktops and report the current one |
| macOS adapter | `src/Rig.Core/Chrome/MacOS/` | JXA scripts and native accessibility reads (`AxReader`, `MacUi`, `NativeAxApi`) |
| Linux adapter | `src/Rig.Core/Chrome/Extension/`, `extensions/chrome-tabs/` | The extension, its native host relay, and the driver over Chrome's tab and group APIs |
| PR planning | `src/Rig.Core/Chrome/PrPrune.cs`, `ClosePlans.cs` | Pure PR chain and queue planning, and the close executor both planners share |
| Site rules | `src/Rig.Core/Chrome/SiteRules.cs`, `SiteHosts.cs` | Per-site title rules and the `config/chrome-site-groups.json` host map |
| Dedupe | `src/Rig.Core/Chrome/Dedupe.cs` | Pure planner for non-PR duplicate pages |
| Ranking | `src/Rig.Core/Chrome/TabRank.cs` | Keep scores, protection, and the memory-budget planner |
| Grouping | `src/Rig.Core/Chrome/TabGrouping.cs`, `GroupRunner.cs` | Pure repo and site grouping plan, and its executor |
| Saved groups | `src/Rig.Core/Chrome/SavedGroups.cs`, `SavedConsolidation.cs` | Chip parsing and consolidation planning; deleting the closed duplicates |
| History | `src/Rig.Core/Chrome/ChromeHistory.cs` | Read-only lookup of the hosts a title was visited on |
| Presence | `src/Rig.Core/Chrome/Presence.cs`, `Windows/NativePresence.cs`, `MacOS/MacPresence.cs` | Keyboard and mouse idle time, and Chrome's microphone and camera use |
| Unattended | `src/Rig.Core/Chrome/Unattended.cs`, `UnattendedGrouping.cs` | Call detection, the idle wait and the input interrupts |
| Output | `src/Rig.Core/Chrome/TabPlanText.cs` | The plans as printable lines |
| Traces | `src/Rig.Core/Chrome/ChromeTraces.cs` | Where organise traces go, retention, and the reports |
| Install | `src/Rig.Core/Chrome/ChromeInstall.cs` | The scheduled run's root and the `chrome-tabs` shim |

The Python bodies for the ported commands are gone: `list`, `rank`, `prune`
and `group` were removed in #265 and `traces_cli.py`, which held the Python
`traces` group, went when C# took that command over.

## How the adapter reads Chrome

- **Windows**: `EnumWindows` for class `Chrome_WidgetWin_1` with a non-empty
  title, owned by `chrome.exe`. This excludes Electron apps such as Slack,
  Docker Desktop and 1Password, which share the class. Minimised windows and
  windows on other virtual desktops are included, because UIA reads them too.
- **Profile**: taken from each window's shell property store. Its
  `RelaunchCommand` carries `--profile-directory`, and `RelaunchDisplayNameResource`
  carries the profile's display name.
- **Tabs**: a breadth-first search for the `TabStripView` element. The search
  never descends into web content (`Document` elements), so a 60-tab window
  takes under a second. It finds `TabView` children below that element. Tab
  names include Chrome's suffixes, such as `- Memory usage - 346 MB` (present
  only on loaded tabs) and alerts such as `- Audio playing`.
  `parse_tab_name` strips these suffixes.
- **Window age**: Chrome assigns accessibility ids monotonically across the
  process, so the root view's RuntimeId orders windows by creation. The
  "leftmost tab in the oldest window" rule relies on this ordering.
- **Closing**: the adapter first re-finds the tab by RuntimeId and checks its
  title. It then selects the tab, waits for its `TabCloseButton` (Chrome shows
  the button on the active tab), and invokes the button. The invoke happens
  only if the tab is still selected and the button is named `Close`. Finally
  the adapter polls until the tab is gone. Every close re-finds its target, so
  index shifts cannot redirect a close. `restore_selection` then puts each
  window's active tab back. If the active tab was closed, it activates the
  planned keeper, or else leaves Chrome's own choice. Closing the last tab of a
  group makes Chrome ask "Close tab and delete group?"; the adapter confirms
  "Delete group".
- **Groups**: a grouped tab's raw-view parent is a `TabGroupView`, whose
  `TabGroupHeaderView` is named `group <title> – N tabs` (or
  `unnamed group – …`). Right-clicking the header opens the group editor
  bubble, whose entries (`Ungroup`, `Move group to new window`, `Delete group`
  and so on) are `BubbleMenuItemButton`s, matched by exact name.
- **Dialogs**: Chrome's confirmations ("Ungroup tab group?") are tab-modal
  child widgets of the browser window, found in its UIA subtree rather than
  among top-level windows.

## PR rules

Moved to [PR rules](chrome-tab-rules.md#pr-rules).

## Site rules

Moved to [Site rules](chrome-tab-rules.md#site-rules).

## Ranking and the memory budget

Moved to [Ranking and the memory budget](chrome-tab-memory.md#ranking-and-the-memory-budget).

## Relief under memory pressure

Moved to [Relief under memory pressure](chrome-tab-memory.md#relief-under-memory-pressure).

## macOS smoke check

The C# macOS driver (`src/Rig.Core/Chrome/MacOS/`) reads Chrome through
scripting and native accessibility. The native interop (`NativeAxApi`) has no
CI job and no test calls it, because reading Chrome's accessibility tree turns
on Chrome's accessibility mode. So it is checked by hand, on a Mac, with Chrome
open. It only reads: nothing is selected, moved or closed.

The check used to compare this read with the Python driver's, tab for tab. The
Python `chrome-tabs list` command is no longer registered, so that comparison
cannot be run any more; what follows is the C# read and what it should show.

1. Grant Accessibility and Automation (Chrome) access to the terminal, under
   System Settings › Privacy & Security.
2. Read with the C# driver:
   `dotnet run --project src/Rig.Cli -- chrome-tabs list --json > temp/chrome-cs.json`
3. Check the read against Chrome itself: every window and its tabs, profiles,
   tab ids, titles, URLs, pinned, audible, memory and groups. Group ids split
   the window id and the header's hash into 32-bit halves, so they are opaque.

Expect every tab reported as pinned and audible with `Accessibility metadata
unavailable` when accessibility is denied. Remove the file from `temp/`
afterwards, since it holds your tab titles and URLs.

## Limits

- **Titles only.** A PR tab whose title was never loaded or is stale still
  keys correctly, because the number does not change. Other pages are only as
  reliable as their titles: two different pages that share a multi-word title
  are treated as duplicates. `NEVER` exists to exclude the sites where this
  happens. Check `--dry-run` after adding a site.
- **English UI.** The suffixes and the `Close` button name are English.
  Chrome's view class names (`TabStripView`, `TabView`, `TabCloseButton`) are
  internal and may change between Chrome releases. When that happens the
  adapter finds nothing, or refuses to close; it never clicks the wrong
  control.
- **Discarded tabs** reload when they are selected, just before they close.
- **Pinned detection** checks for a `Pinned*` ancestor view. It has not been
  exercised live against a pinned tab.
