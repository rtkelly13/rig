---
name: claude-session-recover
description: Triage Claude Code sessions that crashed or were closed (finished, waiting on the user, or hung mid-task) and resume the ones that need it inside the Windows Terminal windows already open, driven by UI Automation. Use when the user says Claude sessions crashed, died, or disappeared after a reboot or OOM, or asks which sessions to reopen, or to resume yesterday's sessions on Windows.
platforms: [Windows]
---

# Claude Session Recover

After a crash or restart, most dead sessions don't need reopening. The job is mostly
triage: work out which sessions stopped partway through a task and which had already
finished. Then resume only the ones that need it, inside the terminal the user already
has open.

The tool is `desktop-manager claude-sessions` (in the shared-utilities repo). Every
command except `recover` is read-only.

## 1. Gather the facts

```
desktop-manager claude-sessions list --since 72h --json [--reply-chars 1500]
desktop-manager claude-sessions terminals --json
```

`--since` counts back from each session's *last* message, not its start. A session
left idle since yesterday morning falls outside a 24h window, so use 72h (longer after
a weekend). A crash or reboot often still writes the clean-exit marker, so a whole
batch can show `exited`.

The CLI only gathers facts; the judging is yours. `list --json` returns:

- `candidates`: sessions not running now, newest first. For each one:
  - `ended`: `crashed` (no clean-exit marker) or `exited` (usually a closed tab or a
    restart; it says nothing about whether the work was done).
  - `turn_state`: how the last turn ended. This is where triage starts.
    - `mid-tool`: a tool call or tool result is last, with no reply after it. The
      session died while working.
    - `unanswered`: the user's prompt (or a compaction summary) is last. The session
      died before answering.
    - `answered`: a reply to the user is last. The turn finished.
  - `last_prompt`, `last_reply_tail` (the end of the last reply) and
    `last_reply_truncated`.
  - `start_dir`: where the session started, and where it resumes.
  - `last_dir`: where it was last working, with `exists`, `git_root`, `branch` and
    `is_worktree`. `moved` is true when it differs from `start_dir`.
- `running`: session ids that are live. Never offered, never resumed.
- `skipped`: sessions that can't be resumed, each with a `reason`.

`terminals --json` returns the virtual `desktops` (number, name, current) and each
Windows Terminal window's `hwnd`, `desktop`, `placement` (screen slot, e.g.
`screen 1: halves#2/vertical`, or null if unplaced) and `tabs` (`idle` marks a bare
shell prompt).

For a human-readable view, drop `--json`. `show <id> ...` prints one session's facts
with its last exchange.

## 2. Triage: read how each session stopped

`turn_state` is mechanical. Before recommending anything, read `last_prompt` and
`last_reply_tail`, and sort the sessions into three groups:

| Group | Signals | Recommendation |
|---|---|---|
| **Hung partway through** | `mid-tool` or `unanswered`. The reply announces work it never reported back ("Running the full suite…", "Starting with two things in parallel…"). | Resume. |
| **Finished, but the user has something to act on** | `answered`, and the reply ends with a question, a decision, an approval, or something the user must send or merge ("I can move those…", "waiting for your call", "delete the draft before sending"). | Resume only if the user wants to act on it today. Name the action. |
| **Finished, nothing pending** | `answered`, and the reply is a final summary, a handover with a paste-ready prompt, or an explicit wrap-up ("Nothing is running, so you can restart now", "everything is committed and pushed"). | Leave closed. Point to where the work is picked up (issue, PR, handover file). |

Judge from the reply text, not from `ended`. A session the user closed deliberately
can still be mid-task. A crashed one can have finished its turn cleanly. If the tail
is truncated and ambiguous, raise `--reply-chars`.

Present the result as one short table per group. Give each session's id prefix, title
and a one-line reason quoting or paraphrasing how it stopped. For a session that
`moved`, also give its last repo and branch. Lead with the ones to resume. Then ask
which to reopen. Never resume everything by default: each session costs memory, and
memory pressure is usually what killed them.

## 3. Categorise and fit the desktop layout

The user works across four virtual desktops, defined in shared-utilities by
`desktop-manager/workspace-plan.bundle.json` and `desktop-manager/bundles/*.json`. In
position order they are Review, Work, Admin, Personal. Desktop *names* in
`terminals --json` can be stale after a failed restore (for example "Admin" twice), so
go by `number` and the bundle, not by name.

- **Categorise each session by its directories and title.** Use `last_dir` as well as
  `start_dir`: many sessions start in `C:\code` and move into a repo. Work
  (`C:\code\sentric\...`, `C:\code\workspace`, work tickets, PRs, Slack threads)
  belongs on the Work desktop. Personal (`C:\code\personal\...`) belongs on the
  Personal desktop. If a batch mixes both, recover each group separately, from its own
  desktop.
- **Resume into tabs of the terminal windows already open.** Don't open a window per
  session: the user wants the existing windows, with new tabs added to them. Pick the
  window by topic with `--window <hwnd>`, one `recover` run per window, for example the
  data/linking sessions into the window already running linking work. Never pass
  `--max-tabs 1`.
  - Never put a session in an unrelated window, such as an SSM tunnel or a build log.
- **Open a new window only when no suitable window exists** (say, no terminal on that
  desktop). New windows open on the current desktop, so switch to the right one before
  `recover`. Then move it into a free slot, taken from the `placement` values in
  `terminals --json`:

  ```
  desktop-manager claude-sessions place <hwnd> --screen 3 --mode halves --slot 1 --orientation vertical
  ```

  Tell the user what went where.

## 4. Pick the terminals

From `terminals --json`, idle tabs (a bare shell prompt) are reused first, then new
tabs are added with the window's New Tab button.

## 5. Dry run, then recover

```
desktop-manager claude-sessions recover <id> <id> ... --dry-run
desktop-manager claude-sessions recover <id> <id> ... --stagger 15
```

Id prefixes are fine. The dry run shows which tab, new tab or new window each session
gets. Plan options:

- `--window <hwnd>`: keep everything in one window.
- `--no-reuse-idle`: leave idle tabs alone.
- `--max-tabs`: cap a window's tabs before a new window opens.

The real run does this for each session:

1. Takes focus.
2. Selects the idle tab, or opens a new tab with the terminal's own new-tab button, so
   the user's default profile and colours apply.
3. Types a change to the session's start directory, then `claude --resume <id>`.
4. Waits until the session registers as running.

It hands focus back at the end, prints `N/M running`, and exits 1 if any session
failed. Warn the user not to type while it runs.

## 6. Verify

Run `terminals` again. A resumed tab's title changes to Claude's status glyph plus the
session title (for example `✳ …`). For each session resumed from the hung group, tell
the user what it was doing when it died, so they know what to check.

## Rules

- Never resume a session that is running: two processes would write one transcript.
  The tool refuses. Don't work around it with a bare `claude --resume`. A session
  another agent reports as dead may be alive again, so trust `list`, not the report.
- Never open terminals from a `wt` command line or by launching `pwsh` yourself. That
  picks the wrong profile (unstyled black-and-white tabs) and the wrong window, and it
  can't reuse idle tabs.
- Keep a generous `--stagger` when resuming several large sessions, because resumes
  load whole transcripts into memory.
- If `recover` stops with an automation error, the terminal wasn't in the state the
  plan expected. Run `terminals` again and re-plan with `--dry-run`. Don't retry
  blindly.
- Claude asks "Do you trust this folder?" the first time it runs in a new directory
  (a fresh worktree, say), and registers the session only after the answer. `recover`
  reports it as "waiting at Claude's folder-trust prompt". The default answer is "No,
  exit". Leave the answer to the user; never send keys to accept it.
- A session whose start directory was deleted is skipped (`skipped` in `list --json`).
  Say so, and let the user decide whether to recreate it.
- A session resumes in the directory it **started** in, even if it moved into a
  worktree later. If `last_dir.exists` is false, the worktree it was working in is
  gone: tell the user before resuming, since the session will expect it.
