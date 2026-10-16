# Worktree cleanup on Windows: progress, lessons and gaps

What happened when `estate` was first used to clean a Windows machine's code
estate (October 2026). The cleanup took `C:` from 36 GB free to about 65 GB. It
also showed that most of the remaining space was held by worktrees that `tidy`
cannot touch. This page covers how that happened, what running the tools for
real taught us, and what is still open.

The design of the commands is in [`estate.md`](estate.md). The runbook is the
[`disk-cleanup`](../skills/disk-cleanup/SKILL.md) skill.

## Where it stands

| Area | State |
|:---|:---|
| Windows `estate` (sizing, registry apps, WizTree `volume`) | PR #201 |
| `estate shelve` / `unshelve` / `shelved` | PR #202, stacked on #201 |
| Estate-wide dry run | 305 worktrees planned: 174 resolvable, 131 need a decision |
| First real shelve | `data-platform/report-main`, shelf at `shelved/<user>/report-main` |
| Shelve `--apply` across the 174 resolvable worktrees | Not run |
| Ignored-file triage for the 131 decisions | Classified; decisions not made |
| `unshelve` on a real repository | Not run |

The 131 worktrees that need a decision break down as follows:

| Bucket | Worktrees | Size | What blocks them |
|:---|---:|---:|:---|
| Discard | 66 | 71.6 GB | Ignored files that are all regenerable output |
| Rescue | 47 | 54.8 GB | About 11 MB of hand-written files in ignored dirs, mostly `temp/` |
| Live | 17 | — | Touched in the last 2 hours |
| Nested repository | 1 | — | Holds another repository's worktree |

About 127 GB sits behind that rescue decision.

## How the estate got here

These causes compound. No single one of them explains the 127 GB.

1. **Agents create worktrees and nothing removes them.** Each agent task starts
   in a fresh `.worktrees/<name>`. Its session ends without the worktree being
   cleaned up. This machine had 299 registered worktrees.
2. **Squash merges strand the branch.** The PR's commits never become ancestors
   of `main`. `git branch --merged` reports nothing, and `rev-list --not
   --remotes` calls the commits local-only forever. `tidy --merged` asks GitHub
   to break this tie.
3. **`tidy` refuses anything dirty, and nothing else clears it.** This is
   correct, because a dirty worktree is the one place work can be lost. Without
   a second tool, though, the refusals pile up: 59 of 299 worktrees on the first
   pass.
4. **`temp/` holds two kinds of file.**
   - Report runs, pytest basetemp dirs (`temp/pt*`, `pytest-*`) and exports
     write gigabytes of output to `temp/`, which is gitignored.
   - Hand-written work lands in the same `temp/`: analysis notes, `edit_*.py`,
     SQL drafts.
   - Because `temp/` mixes the two, it can be neither discarded nor kept
     wholesale. That is why 47 worktrees need a rescue decision.
5. **Each worktree carries its own build output.** That includes `.venv`,
   `node_modules`, `bin/obj`, `packages` and `paket-files`. 300 copies of a
   1–3 GB dependency tree is most of a drive.
6. **The tools could not see it on Windows.** Every size read 0 (see
   [Measuring on Windows](#measuring-on-windows)), so `reclaim` reported nothing
   to reclaim while the drive filled up.

## Lessons by area

### Measuring on Windows

- **Native Python has no `du`.** Sizing failed silently and returned 0, so a
  report of "0 bytes" proves nothing on Windows. A tool that sizes things needs
  a test that the size is not 0.
- **uv hardlinks overstate size by 2–3x.** A `.venv` is mostly hardlinks into
  the uv cache, so deleting one frees far less than its logical size. Count a
  hardlinked file only when every link to it is inside the tree being removed.
- **Volume-scale questions need the MFT.** Walking `C:\code` took more than 40
  minutes, while WizTree reads the MFT in about a minute. Its export is about
  400 MB, and it stalls silently on a drive with less free space than that.
- **Trust allocated size, not size.** Sparse and compressed files differ a lot
  between the two.

### Worktree lifecycle

- **The convention is `<repo>/.worktrees/<name>`.** Worktrees outside the clone
  are still found through `git worktree list`, but per-repo scans miss them.
- **A worktree holding another repository cannot be removed.**
  `data-platform-reports` had registered a worktree inside an ignored dir of a
  `data-platform` worktree. `git worktree remove --force` would have deleted
  it. `--discard-ignored` was one keystroke away from doing so.
- **Commit identity is per repository.** `data-platform` has its own
  `user.email`, so its shelves went to a different `shelved/<user>/` namespace.
  Shelving derives the namespace from the repository's config, not the global
  one.

### Shelve design

- **Snapshot without moving anything.** A temporary `GIT_INDEX_FILE` with
  `write-tree` and `commit-tree` captures the working tree, untracked files
  included. No hook runs, the worktree's own index is untouched and the PR
  branch stays where it is.
- **Every shelf is a `TEMP-SHELVED:` marker commit, even a clean one.** One
  shape means `unshelve` always drops exactly one commit. The trailers are the
  record, so nothing else needs to be stored.
- **Check the push before removing anything.** `ls-remote` must return the
  pushed SHA, and after a fetch `rev-list --not --remotes` must count 0. A
  pre-receive rejection leaves the worktree and index exactly as they were.
- **The idle window stands in for "is an agent working here?"** A tree touched
  in the last 2 hours is treated as live. Nothing outside the session can know
  that for certain.
- **The regenerable-output list has to grow with use.** Each real repository
  added entries: `.husky/_`, `.wireit`, `paket-files`, `packages`, `logs`,
  `*.feature.cs` and `TestResults`. Every miss turns a removable worktree into a
  decision.

### Bugs found only by running for real

None of these showed up in the 27 unit tests against a throwaway remote. Each
one surfaced the first time the command met the real estate.

| Bug | Symptom | Fix |
|:---|:---|:---|
| Merged-PR lookup capped at 200 | PR #494 was outside the window, so its worktree looked unmerged | Window raised to 1000 |
| `--all` fell through to the current directory | Planned the cwd's repository, not the estate | Fallthrough removed |
| Default root resolved to the worktrees dir | Run from inside a worktree, it scanned only siblings | Root resolution fixed |
| Junction leftovers | `git worktree remove` left 4,860 pnpm junctions in 2,339 empty dirs | `sweep_link_skeleton` removes links without following them, and only when no regular file remains |
| Nested repository | Removal would have deleted another repository's worktree | Planned as a decision that no flag clears |
| Estate outputs counted as hand-written | Shelving tool outputs blocked their own worktrees | Outputs classified as regenerable |

### Safety and guardrails

- **Every actuator is a dry run first.** `shelve` exits 2 when a decision is
  needed. A whole-estate dry run cost nothing and found several of the bugs above.
- **Run one real item before the batch.** The single `report-main` shelve found
  the junction leftover and the per-repository email. Neither would have been
  found by a dry run.
- **The agent's permission classifier blocks bulk deletes, and it is right
  to.** The classifier blocked `shelve --apply` and a sweep of a real directory
  until the user approved each one. Go back to the user rather than around the
  block.
- **Secret detection needs context.** Name patterns alone flagged
  `tokens.css` and a `node_modules/**/Secret.js`. Check output dirs before
  secret patterns. The only real secret in the estate was one `.env.local`.

### Triaging ignored files

- **Classify by directory first, then by file.**
  1. Anything under a known output dir is output. That covers dependency
     dirs, caches, and runs that match pytest, `run-`, `out` or `tmp`.
  2. In what remains, a file that matches a secret pattern is a secret.
  3. A small source-like file is hand-written. Anything else is output.
- **The hand-written set is small.** About 11 MB across 47 worktrees decides
  what happens to 54.8 GB. Archive those files, then discard the rest.
- **People decide in a page, not a terminal.** The scan feeds a review page.
  Each worktree gets a discard, archive or keep choice. The agent reads the
  choices back and acts only on those.

## Gaps

| Gap | Why it matters | Next step |
|:---|:---|:---|
| `tidy` probably leaves the same junction skeleton | Each removal on Windows strands empty dirs | Call `sweep_link_skeleton` from `cleanup.py` |
| No guard against merging a shelf | A `TEMP-SHELVED:` commit could reach `main` | A PR check that fails on that subject prefix |
| Archiving is not in the CLI | The triage classifier is a one-off script | `estate shelve --archive-handwritten <dir>`, using the same classifier |
| `unshelve` not run on a real repository | The round trip is only proven in tests | Unshelve `report-main` and diff the result |
| The 174 resolvable worktrees are still on disk | This is the largest remaining win | `estate shelve --all --apply`, after approval |
| 131 decisions are pending | They hold 127 GB | Record choices in the triage page, then apply each one |
| A path-separator test fails on Windows | `test_a_worktree_outside_the_clone_does_not_crash_rendering` fails, and fails on `main` too | Normalise separators in the assertion |
| Space outside the code estate | Claude temp (27 GB), Docker VHDX, `vm_bundles` (13 GB) | Phase 5 of the skill |
| No team-wide procedure | This page and the skill live in a personal repository | A playbook skill for resolving worktrees |
| Worktrees still accumulate | Cleanup treats the symptom | End-of-task worktree removal in the agent workflow |
