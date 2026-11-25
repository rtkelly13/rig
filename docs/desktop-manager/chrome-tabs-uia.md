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

`group` puts each tab with a key into a tab group named after that key:

- **repos**: each GitHub tab (PRs, issues, files, lists, Actions runs, repo
  home pages) is keyed by its repo, titled `owner/repo` when two owners share a
  repo name;
- **sites**: `Google` (Gmail, Calendar, Docs, Sheets, Slides, Drive, Search),
  `Asana`, `YouTrack` (`… : PROJ-123` and YouTrack pages), `Claude`
  (artifacts and the claude.ai shells), `AI` (ChatGPT, OpenAI, Gemini,
  opencode) and `Dev` (developer tools and docs: npm, NuGet, Vercel, Renovate
  and the like, and GitHub pages that name no repo). Title shapes are rules in
  code. Hosts are listed per group in `config/chrome-site-groups.json`: add a
  domain there to put a site in a group. A host joins the group of the longest
  domain it equals or ends with, so `gemini.google.com` is AI, not Google.

UIA gives titles, not URLs, so a bare title such as a Claude artifact's name
says nothing about its site. Titles that match no rule are looked up in the
profile's Chrome history (`history.hosts_by_title`, read-only). A title whose
visits all went to one host takes that host's site; a title seen on several
hosts is left alone.

Where the driver reports each tab's URL (macOS), the URL is used instead of
history. It can also name a repo the title does not: a `github.com/owner/repo/…`
page, a local app on `localhost` or `127.0.0.1` whose port is inside a
project's claimed range, or a `*.vercel.app` deployment named after one of the
project's Vercel projects ([local ports and Vercel names](../estate/url-ownership.md)).
Such tabs join that repo's group.

Video-call tabs (`SiteRules.Calls`: Meet, Zoom, Teams, Slack huddles and so
on) have no key and never move. Nor do pinned tabs, or tabs already in a group
with another title.

Each key is consolidated into one window per profile:

- every repo group lives in the **review window**: the window holding the most
  GitHub tabs (the earlier window in screen order on a tie). Repo groups in
  other windows are dissolved and their tabs move there;
- a site's home window is the one holding its existing group, or else the one
  with the most loose tabs of that site;
- a new group is created once the profile has `--min-size` loose tabs of that
  key; a lone tab still joins an existing group;
- tabs in other windows move into the home group through "Add tab to group",
  which carries them across windows. When the home window has no tab of a new
  group yet, one tab is first moved there with "Move tab to another window",
  and the group is created on it (`new in wN` in the plan);
- duplicate groups with the same title are merged: the smaller ones are
  ungrouped first (the plan's `Ungroup first` block), then their tabs join the
  biggest;
- a key is left alone, and listed as `Left …`, when a duplicate group also
  holds other tabs.

Windows on every virtual desktop take part. For the run, windows on other
desktops are moved onto the current one, because clicking into a window on
another desktop would switch desktops under you, and they are moved back
afterwards. `--this-desktop` skips them instead, and leaves a key whose group
is on another desktop alone.

Chrome saves every tab group to the bookmarks bar (saved tab groups).
Ungrouping a saved group asks "Ungroup tab group?"; the adapter confirms
"Ungroup" and never ticks "Don't ask again". Dissolving a duplicate therefore
removes that duplicate's saved group too. Chrome ignores a dialog's buttons for
a moment after it appears, so the confirm is pressed once the dialog has been
up for 0.8 s, and retried no faster than that.

Chrome's group submenu lists every group in the profile by title only, so the
adapter refuses a join when more than one entry has the wanted title.

Chrome has no UIA pattern for grouping, so each window is brought to the
foreground and the tab is right-clicked; "Add tab to group" is picked from the
context menu, and a new group's name is typed. Your cursor and the previous
foreground window are put back afterwards. Don't use the mouse while it runs.
It stops at the first surprise, pressing Escape. Duplicates are ungrouped
first, window by window. Then windows run one at a time: windows that create
groups first, then the rest in screen order. Within a window the order is:
create groups, join the window's own groups, then move tabs to other windows.

## Organise

`organise` runs both. It closes the planned tabs window by window, putting each
window's active tab back, then reads the windows again and groups what is left.
The close plan is still made across all windows, because duplicates span
windows. Duplicates are closed before grouping, so they are never grouped.

With `--unattended`, which is what the scheduled task runs:

- nothing runs while a call is live, so a meeting never sees tabs close or
  windows jump. A call is live when a tab is recording (camera or microphone)
  or sharing a tab or the desktop, when a call site's tab is audible, or when
  Windows' privacy settings show Chrome using the microphone or camera right
  now. That last signal catches a muted call and a Meet app window, which
  has no tab strip to read. A tab whose audio and alerts are unknown (macOS
  without Accessibility evidence) never counts: a meeting page keeps its
  address after the call ends. An open meeting page of that kind holds back
  grouping only, and closing goes ahead;
- pruning holds back the selected tab of every window and every tab in the
  foreground window, as `prune --unattended` does;
- grouping starts only when the keyboard and mouse have been idle for
  `--idle-minutes` (default 5), and never while a call is live. Otherwise it
  is deferred to the next run. When no tab carries Accessibility evidence,
  grouping is skipped and the run says why (`Grouping skipped: …`);
- grouping stops at the first key press or mouse move after one of its own
  steps. It then opens a Notepad note, `chrome-tidy-paused.txt`, asking you to
  leave the machine alone. Once the keyboard and mouse have been idle for 30
  seconds it plans again and carries on. It waits up to 5 minutes for that,
  and retries at most twice. After that the rest is left for the next run. A
  run opens the note once, however often it is interrupted.

Closing, grouping and saved-group deletes each note the virtual desktop you are
on before they start. If bringing a window forward, or sending one home, took
you to another desktop, they switch back when they finish.

## Saved groups

Chrome saves every tab group, and each saved group shows as a chip on the
bookmarks bar, named `<title> group – Opened` or `<title> group – Closed`.
Closing a group keeps its saved copy. Creating a group later with the same
title saves a second copy rather than reopening the first. Grouping makes new
groups, so a profile collects closed duplicates: three "Google" chips, one of
them open.

`saved-groups` lists each profile's chips and plans one saved copy per title:

- when a title has an open copy, every closed copy is deleted;
- when it has only closed copies, every copy but the leftmost is deleted;
- an open copy is never deleted, and a title with one copy is left alone. A
  title open more than once is only reported.

`--consolidate` makes the deletes. `organise --consolidate-saved` does the same
after grouping, but only when grouping created a new group: joining an open
group never saves a duplicate, so a run that only joined skips the bar. A
consolidation that failed a delete, or deleted anything (which can bring chips
out of the overflow), lists its profile in a `saved-groups.pending` marker next to
the traces directory, and later runs consolidate again until that profile's bar
is read with nothing to delete. The profile is listed before the deletes start,
so a run that crashes part way is retried too. The
scheduled task passes it. Each delete opens the chip's context menu through UIA's
`ShowContextMenu` and picks "Delete group". This needs no focus and leaves the
mouse alone. It records the saved tabs the menu lists and prints them, because
deleting the saved group forgets them. It never invokes a closed chip, which
would reopen the group with its old tabs. It re-reads the bar before each
delete and refuses to remove the last copy of a title.

All windows of a profile show the same chips in the same order, as many as fit
their width, so the widest window's bar is read. The "Tab groups" overflow menu
only opens on a foreground window, so chips that fit nowhere are not seen until
deletes free room.

## Window order

`prune`, `group` and `organise` visit windows in screen order: windows on the current
desktop first, then monitor by monitor from left to right, then top to bottom
and left to right on each monitor. Closing selects each tab first, so working
through one window at a time means each window changes once, instead of
flickering as the closes move between windows.

## Rig links

The rig dashboard runs as a Chrome `--app` window, which has no tab strip, so a
link clicked in it would open in whichever Chrome window was used last. Instead,
links out of the dashboard and pages that `rig open URL` opens go to the
**Rig links** window, which the Work desktop's plan puts on the right half of
screen 3, beside the dashboard.

`LinkRouter` (`src/Rig.Core/Chrome/LinkRouter.cs`) does it with this adapter:

1. Read the Chrome windows and find the one whose title carries `Rig links`.
   Chrome's `--window-name=Rig links` sets that title, and it survives tab
   changes.
2. With no such window, launch `chrome --new-window --window-name="Rig links"`
   with the URL, using the plan's `chrome-profile-personal` profile, the same one
   as the dashboard.
3. Otherwise bring that window to the front (the grouping lease), and launch the
   URL with that window's own profile. Chrome opens a command-line URL in the
   profile's most recently active window, which is now the Rig links window.
4. Read the windows again until the new tab appears. A tab that landed elsewhere
   moves into the Rig links window by the same drag that grouping uses. The lease
   then puts the focus back on the dashboard.

The dashboard's half is one capture-phase click listener (`web/rigLinks.ts`). It
sends every plain click on an external `http(s)` link to `POST /api/open`, and
opens the link itself when the host answers anything but 200. Modified clicks
keep the browser's behaviour. The route accepts a body only as every dashboard
write does: on loopback, from the same origin, as `application/json`. Away from
Windows, or when the desktop plan cannot name Chrome, `rig open` and the route
both fall back to the default browser.

The Chrome path, user-data folder and profile come from the desktop plan's
aliases (`chrome-path`, `chrome-user-data`, `chrome-profile-personal`), with
`tools.desktop.aliases` in `~/.workspace/config.json` applied over them.

## Installing

The scheduled `organise --unattended` run (see [Organise](#organise)) belongs to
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

The rules run per profile, across all of that profile's windows. A tab is
identified by its title (`… · Pull Request #n · owner/repo`), keyed as
lowercase `owner/repo#n`. `gh api graphql` resolves every PR, using one aliased
query per repo, and also fetches that repo's full open-PR list for chain
building.

| Rule | Action | Reason shown |
|---|---|---|
| Merged | every tab closes | `merged` |
| Closed without merging | every tab closes | `closed without merging` |
| Stack (X.base == open Y.head) | only the lowest member that has a tab keeps it | `superseded by #N (stack bottom)` |
| Queue: native `mergeQueueEntry` by position, or `locked-merging` then `automerge` by label time | only the front member that has a tab keeps it | `queued behind #N` |
| Duplicate | one tab kept: active, else loaded, else leftmost in the oldest window | `duplicate of tab i in window w` |
| Unknown state (resolver error) | report only; never closed, even as a duplicate | |

Pinned and audible tabs are never closed. They appear under the report heading
together with the rule that would have closed them. One exception: on macOS,
when Accessibility cannot read the tab strip (no permission, or Chrome on
another Space), every tab carries placeholder pinned and audible flags. A tab
of a merged or closed PR still closes then, if its address is that PR's page
and it is not its window's active tab. A tab that really is pinned can
therefore close while the strip is unreadable. If a repo's open-PR list
fails to load, the chain rules are skipped for that repo.

## Site rules

UIA exposes a tab's title but never its URL. So two non-PR tabs count as "the
same page" only when a rule says their titles name the same resource. The rules
were derived from Chrome history (September 2026) for the sites used daily.
They are matched against the title after Chrome's suffixes have been stripped.
Keys are compared per profile, across that profile's windows. The keeper
choice matches the PR duplicate rule: the active tab, else a loaded one, else
the leftmost in the oldest window.

Safety layers, applied in order:

1. **`NEVER`**: titles that name no specific resource are never keyed, and so
   are never closed. These include the claude.ai shells (`Claude`,
   `Claude Code`, `New chat - Claude`); sign-in, redirect and 404 pages; Google
   Meet (a tab may be a live call, and meeting names repeat daily); Gmail and
   Drive home pages; Google searches; app shells such as Vercel, Slack, Kibana,
   Asana and Miro; AWS list pages (the account is never in the title); Rights
   App pages (LIVE, clone-N and localhost share titles); locally generated
   `Datalake schema` reports; and tabs showing a URL or nothing.
2. **`exact_only`**: claude.ai titles an artifact either `X` or `X - Claude`.
   Both forms are keyed as `title:X`, but a tab closes only when its title
   exactly matches that of another tab. A cross-variant match appears under
   *title variant of a kept tab* instead. The reason is that a cowork session,
   and a login redirect partway through, can both borrow an artifact's name.
3. **Report-only rules** (`auto=False`): never closed, only listed.
4. **Different URLs**: where the platform reports each tab's URL (macOS does;
   UI Automation does not), a title match whose scheme, host or path differ is
   listed under *same title, different URL* and never closed. The query and
   fragment do not split a duplicate. If either URL is unknown, the title
   decides, as before.

| Rule | Title shape | Key |
|---|---|---|
| github-issue | `… · Issue #n · owner/repo` | `gh-issue:owner/repo#n` |
| github-file | `path at ref · owner/repo` | `gh-blob:owner/repo@ref:path` |
| github-list | `Pull requests · owner/repo` (Issues, Actions, Commits, Releases, Branches) | `gh-list:owner/repo:kind` |
| github-run | `… · owner/repo@sha`: report only, because re-runs share a title | `gh-run:…` |
| youtrack | `… : PROJ-123` | `youtrack:PROJ-123` |
| jira | `[RA-123] … - JIRA` | `jira:RA-123` |
| gmail | `Inbox (13) - me@x - … Mail`, unread count dropped | `gmail:me@x:Inbox` |
| google-calendar | `acct – Calendar - view` | `gcal:acct:view` |
| google-docs | `T - Google Docs` (Sheets, Slides, Forms) | `gdoc:kind:T` |
| google-drive | `T - Google Drive` | `gdrive:T` |
| asana | `● T - Asana`, unread dot dropped | `asana:T` |
| aws | `res - … Details \| service \| region` | `aws:region:service:res` |
| nuget | `NuGet Gallery \| Pkg 1.2.3` | `nuget:Pkg 1.2.3` |
| claude | `X - Claude` (`exact_only`) | `title:X` |
| title | any multi-word title, including a bare artifact title | `title:<title>` |
| title | a one-word title: report only | `title:<title>` |

The first matching rule wins. To add a site, put a rule in `SiteRules.Rules`
(`src/Rig.Core/Chrome/SiteRules.cs`) before the `title` fallbacks, or a pattern in
`SiteRules.Never`. Add real titles for the new site to
`tests/Rig.Core.Tests/Chrome/DedupeTests.cs`.

## Ranking and the memory budget

`rank_tabs` puts each tab in one of two groups. A **protected** tab is never
closed by the memory budget. Tabs are protected, in this order, for being:

1. a video call, matched by title (see `SiteRules.Calls`);
2. audible, or using live media;
3. pinned;
4. the active tab of its window;
5. a page that `SiteRules` cannot identify.

Every other tab gets a **score** built from named factors:

| Factor | Score |
|---|---|
| your review is requested | +3 |
| your own open PR | +2 |
| ... with failing checks, or with changes requested | +1 each |
| a YouTrack/Jira ticket, a GitHub issue, or a Google doc | +1 |
| someone else's approved PR that isn't waiting on you | -1 |
| someone else's draft PR | -1 |
| a closed-unmerged PR | -1 |
| a merged PR | -2 |
| a weakly identified title (one word, or an Actions run) | -1 |
| in a minimised window | -1 |

The size, draft, review decision, head-commit check rollup, authorship and
review requests all come from the same per-repo GraphQL lookup that reads PR
state (`PrState.details`). PRs with more than 800 changed lines are flagged as
`oversized`. The flag appears in the output but does not change the score.

`--max-memory` totals the memory reported by tabs that are still open after the
PR and site plans. It then closes unprotected loaded tabs until the total fits:
lowest score first, and the biggest first within a score. A tab that another
plan listed for you to decide (a title variant, a report-only match, a
protected duplicate) still counts toward the total but is never closed. The
budget covers the per-tab footprints Chrome prints in its tab names. It does
not include Chrome's browser, GPU and extension processes, so Task Manager will
show a higher figure. Discarded tabs report nothing and cost nothing.

Chrome can't reorder tabs through UI Automation, and injected Ctrl+W and
similar shortcuts don't reach it. That rules out physically sorting the tab
strip, so `rank` prints the order instead.

Call titles: Meet's (`Meet – <meeting>`, `Google Meet`, `Meet`) come from
history. The patterns for Zoom, Teams, Slack huddles, Webex, Jitsi and Whereby
use each service's documented web-client titles and have not been seen live.

## Relief under memory pressure

`relieve` closes tabs when the whole machine runs short of memory, not when
Chrome passes a budget. It reads the kernel's free-memory level
(`kern.memorystatus_level` on macOS) and starts when that is at or below
`--start-percent` (20) or the kernel reports critical pressure. A plain warning
does not start it, because macOS reports one through long, ordinary stretches.
It stops at `--target-percent` (30), and the gap between the two keeps runs from
flapping. Elsewhere there is no free-memory figure, so it does nothing.

Tabs fall in five tiers by their `rank` score: 1 spent (−2 or lower), 2 low
(−1), 3 neutral (0), 4 useful (+1), 5 valuable (+2 or higher). Protected tabs
are never closed: calls, audible tabs, pinned and active tabs, unidentified
tabs, and tabs whose audio state is unknown. A run closes tiers 1 to
`--max-tier` (3). Under critical pressure it goes one tier higher. Within that
range it closes the lowest tier first and the biggest tab first within a tier.

It closes `--batch` (4) tabs at a time, waits 10 seconds, then reads memory and
the tabs again. It stops at the first of these:

- free memory is back at the target;
- the closed tabs' reported memory covers the shortfall (the kernel's figures
  lag the closes);
- nothing is left to close at this pressure;
- it has closed `--max-closes` (12) tabs.

`--unattended` (the `chrome-relieve` job) closes nothing while a call is live
and holds every window's active tab, plus every PR tab GitHub could not
resolve: unresolved, it would rank as neutral though it may be your own open PR.
On Windows it also holds the foreground window. A batch stops at the tab that
covers what is still short, so a run never closes more than it needs.
A dry run prints the reading, the tiers and the closes. When there is no
pressure, it plans as if free memory sat at the start threshold.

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
