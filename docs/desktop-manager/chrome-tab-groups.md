# Chrome tab groups

Part of [Chrome tabs through UI Automation](chrome-tabs-uia.md): how tabs are grouped, organised and saved.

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
