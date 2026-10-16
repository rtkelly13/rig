# `estate` — managing the code cloned on this machine

**Siblings:** [`repo-governance.md`](./repo-governance.md) (GitHub-side settings) ·
[`git/`](./git/) (the manual techniques this automates)

Twenty-odd clones under one code root accumulate two things that pull in opposite
directions, and the whole tool exists to keep them apart:

**Work that exists only here.** Uncommitted files, stash entries, commits on no
remote. A dead disk takes all of it, and nothing else on the machine is
irreplaceable.

**Disk that regenerates from a command.** `node_modules`, `.venv`, build output,
scratch in `temp/`. Deleting it costs one `pnpm install`.

They live in the same directory tree, which is why "clean up my repos" is not a
one-liner. Measured on this estate at first run: **539 commits on no remote** and
**14 GB reclaimable**, of which `temp/` was 9.2 GB.

## The commands

| | |
|---|---|
| `estate audit` | the dashboard — one row per clone, sorted by risk. `--json` for a machine |
| `estate risk` | only what exists here and nowhere else, with the `push` command per branch |
| `estate reclaim` | the regenerable disk, biggest first. `--min 500MB` to cut the noise |
| `estate trim` | `node_modules`, venvs and build output inside worktrees idle 7+ days |
| `estate tidy` | stale worktrees, and branches that are provably finished |
| `estate apps` | installed application sizes, versions, and age; flags dormant apps (>180d) |
| `estate downloads` | `~/Downloads` triage: categorizes large files & flags Google Drive duplicates |
| `estate doctor` | one clone, every finding, each with its fix. Defaults to the cwd's repo |
| `estate sync` | `fetch --prune` everywhere, so `tidy` tells the truth about gone upstreams |
| `estate clones` | the cached clone list and its age |
| `estate prune-caches` | the tool caches that refill themselves: uv, pnpm, NuGet http, Claude temp, Docker build |
| `estate decisions` | what only a human can decide: dubious ownership, unpushed or PR-less idle worktrees, leftovers |
| `estate volume` | (Windows) a whole drive from a WizTree MFT scan: drill-down, dev-artefact partition, known hogs |
| `estate shelve` | resolve a worktree `tidy` refuses: push its unpushed work to `shelved/<user>/<name>`, verify, remove |
| `estate unshelve` / `shelved` | restore a shelf as a worktree; list shelves and `--prune` the ones that landed |

Read-only by default. `reclaim`, `trim`, `tidy`, `prune-caches` and `shelve` need `--apply`.
`decisions` never changes anything; each entry carries the command that would.

The ordering encodes two real dependencies: **`risk` before any `--apply`**, and
**`sync` before `tidy`** — an upstream only reads `gone` after a fetch has pruned
the ref.

## Trimming idle worktrees

A worktree stays until its branch is provably finished, which can take weeks,
but the bulk inside it, such as `node_modules`, `.venv` and `obj`, comes back from
one install. `estate trim` deletes that bulk from worktrees nobody has used for
`--idle-days` (7 by default) and leaves the worktree itself in place. The
scheduled `estate-trim` job runs it daily with `--apply`.

**Idle comes from git's bookkeeping, not file timestamps.** The worktree's
admin `index`, `HEAD` and `logs/HEAD` change on every commit, checkout, stage
and status refresh. A build rewrites `node_modules` long after anyone looked at
the branch, so tree mtimes would keep a dead worktree "active" forever.
Bookkeeping that cannot be read counts as active.

Every candidate directory has to prove it is safe on its own:

| refused when | why |
|---|---|
| git does not ignore it, or tracks a file inside it | a vendored patch or a committed `bin/` is source |
| it resolves outside the worktree | a symlink or junction points at someone else's data |
| a `.git` exists anywhere below it | a checkout is parked inside it |

`bin`/`obj` count as build output only beside a .NET project file, `packages`
only beside a `.sln`, and `target` only beside `Cargo.toml`. The main checkout,
locked worktrees and each worktree's `temp/` are never touched. Sizes are
measured in Python rather than with `du`, because `du` is not on a scheduled
task's PATH. A file hard-linked from the uv cache or pnpm store frees nothing
when it is deleted, so it does not count as freeable.

The scheduled jobs pass `--root` explicitly. Left to itself, `estate` puts the
code root beside the checkout its own code runs from. For the installed runtime
copy that directory is `%LOCALAPPDATA%\shared-utilities\runtime`, which holds
no clones.

## Pruning tool caches

`estate prune-caches` prunes the caches each tool can rebuild, and reports the
bytes each category gave back. The scheduled `estate-prune-caches` job runs it
daily with `--apply`.

| category | command | measured by |
|---|---|---|
| uv cache | `uv cache prune` | walking `uv cache dir` before and after |
| pnpm store | `pnpm store prune` | walking `pnpm store path` before and after |
| nuget http-cache | `dotnet nuget locals http-cache --clear` | walking the listed http-cache |
| claude temp | deletes `<temp>/claude/<project>/<session-id>` dirs idle `--idle-days` (7) | the dirs themselves |
| docker build cache | `docker builder prune -f --filter until=168h` | Docker's own `Total:` line |

Every tool is optional. A tool that cannot be found is `skipped` with that
reason, and so is Docker when its daemon does not answer `docker info`. A
scheduled task starts with a thinner PATH than a terminal, so each tool is also
looked for where its installer puts it (`~/.local/bin`, WinGet `Links`,
`%LOCALAPPDATA%\pnpm`, `%APPDATA%\npm`, `Program Files\dotnet`, Docker's
`resources\bin`).

A dry run runs only the read-only commands that locate each cache, so its
`frees` column is filled in only where that is knowable without pruning: the
NuGet http-cache is cleared outright, and the idle Claude sessions are listed
exactly. A Claude session counts as idle when neither its newest file nor the
directory itself has been written for `--idle-days`. `--json` prints the
results; the command exits 1 when any category failed.

## Reclaiming merged work worktrees

The scheduled `worktree-reclaim` job runs the workspace repo's
`workspace worktree reclaim --all-repos --apply` daily, with the workspace
checkout's own Python. That command owns the work repos' worktree policy: it
removes worktrees whose work is merged and keeps any holding untracked files,
so hand-written notes in a worktree are never lost to it. Like
`workspace-maintain`, the job is skipped, not failed, when the workspace
checkout or its venv is missing.

## The decision feed

`estate decisions` lists what the cleanup jobs leave for a human, one entry per
path, in the first kind that applies:

| kind | means | command |
|---|---|---|
| `dubious-ownership` | git refuses to read the checkout: another account owns it | `git config --global --add safe.directory <path>` (or `takeown`) |
| `unpushed-worktree` | an idle worktree holds uncommitted files or commits on no remote | `git push -u origin <branch>`, or `git status` |
| `closed-pr-worktree` | an idle worktree's branch had its newest PR closed unmerged | `git worktree remove` |
| `no-pr-worktree` | an idle worktree's branch never had a PR, or is detached | `git worktree remove` |
| `locked-path` | a worktree directory git no longer tracks, which an earlier delete left behind | `cmd /c rmdir /s /q`, which removes junctions without entering them |

Idle uses the same git-bookkeeping test as `trim` (7 days), so live work never
appears. Locked worktrees are not judged on PR state, and merged or open PRs are
not decisions. PR state comes from `gh` and is fetched only for clones with an
idle, clean, pushed worktree; when `gh` cannot reach the clone's GitHub origin,
those worktrees are left out rather than reported as having no PR. A
`locked-path` is a directory under `.worktrees/` or `temp/worktrees/` with no
live `.git` pointer, or one directly under `temp/` whose `.git` file points at an
admin directory that is gone. Sizes never follow symlinks or junctions, so a
leftover workspace checkout does not count the clones linked under its
`projects/`.

`--root` repeats; without it the personal code root and, when it exists,
`C:\code\sentric` are scanned. `--json` prints the feed and `--write PATH`
writes it. Each entry is a `Decision`:

```json
{
  "kind": "no-pr-worktree",
  "repo": "shared-utilities",
  "path": "C:\\code\\personal\\shared-utilities\\.worktrees\\spike",
  "reason": "`spike` has never had a PR; untouched for 7+ days",
  "size_bytes": 1048576,
  "suggested_action": "Open a PR if the work is wanted; otherwise remove the worktree",
  "command": "git -C C:\\code\\personal\\shared-utilities worktree remove ..."
}
```

The scheduled `estate-decisions` job runs daily after `worktree-reclaim`, over
the personal root, `C:\code\sentric` and `C:\code\workspace`, and writes the
feed to **`%LOCALAPPDATA%\shared-utilities\jobs\decisions.json`**, beside the
coordinator's own state. The file is a JSON array of `Decision` objects,
replaced in one step; its modified time is when it was collected.
`shared_utilities.estate.decisions.read_feed` reads it back.

## Discovery is two levels and stops at the repo

`discovery.scan` walks at most two directories below the code root and **stops
descending the moment it finds a `.git`**. A root holding twenty clones costs
about twenty `stat` calls rather than a walk of every `node_modules` beneath
them.

Stopping at the boundary has a second effect worth knowing: a worktree carries a
`.git` *file*, and the convention puts worktrees at `<repo>/temp/<name>` — inside
a clone. Because the scan halts at the clone, worktrees are never discovered as
clones of their own. They are enumerated from their parent by
`git worktree list`, the only place that knows the relationship.

The result caches to `~/.estate-repos.json`, keyed by root, with a 12-hour TTL.
Clones appear rarely and a filesystem walk on every invocation is the kind of
cost that stops a tool being run. A cached path that has since vanished is
dropped without forcing a rescan — a deleted clone is far more common than a new
one, and reporting findings for a path that is gone is worse than a stale count.

## Safety is per item, and it took two goes

The first cut refused any clone holding a dirty file or an unpushed worktree.
Run for real, that was wrong twice over:

- **`reclaim` refused 100% of the 14 GB.** Every clone with build output also had
  local-only commits. But a *commit* is not endangered by deleting
  `node_modules` — it is already committed. Conflating the two made the command
  refuse all of its own targets.
- **`tidy` refused 9 of 17 clones**, hiding 23 provably safe deletions. An
  uncommitted file in `src/` says nothing about whether a branch whose upstream
  was deleted can go.

So each handler proves its own target instead:

| target | the proof |
|---|---|
| a branch | nothing is lost — either no commits outside a remote, or `--merged` confirms a merged PR for its head ref |
| a worktree | clean — no modified *or untracked* files — and the same two-signal test on its own HEAD |
| a branch checked out elsewhere | refused; git would refuse too, but with the reason it is obvious |
| anything resolving outside the clone | refused rather than followed |

A registered worktree always goes through `git worktree remove`, never `rmtree` —
the latter leaves the parent's administrative files behind, which is exactly how
a clone ends up with prunable entries pointing at nothing.

## Why merged branches need care

Under a squash-merge policy a branch's commits never become ancestors of `main`,
so `git branch --merged` reports nothing: `repo_governance.branch_cleanup`
measured **zero on a repo with 36 merged PRs**. Asking GitHub is the only
reliable answer, and that is a network call per clone — which fights the point of
a cheap sweep.

So `estate` **detects** with what git can prove — an upstream marked `gone`, true
ancestry — and **authorises** deletion with `--merged`, which reads merged head
refs from `gh`, one call per clone.

`--merged` is not a nicety, and getting this wrong is the most instructive thing
that happened while building the tool. A squash merge replaces a branch's
commits with one new commit on `main`; deleting the remote branch afterwards
strands the originals on no remote **permanently**. So the local "nothing is
lost" test refuses every branch that actually landed. Measured on
`design-system`: 12 of 12 branches whose upstream was gone reported 1–6
local-only commits, and all 12 had a merged PR. Without `--merged`, `tidy`
refused 100% of its own purpose.

The same mistake had two more sites, both found by running it:

- **Worktrees were measured with `@{upstream}..HEAD`.** A worktree tracking
  `origin/main` after its branch squash-merged reports its originals as "ahead"
  forever — `temp/feat-headless-table` showed 4 ahead and **0** on no remote, a
  refusal for nothing. `orphaned_count` is the honest measure and
  `unpushed_count` is kept only for callers that genuinely want "ahead".
- **A finished worktree was judged by age**, so three worktrees holding
  already-merged branches went unreported because none was 14 days idle. A
  worktree exists to carry a branch; the branch landing is what finishes it.
  That is now `worktree-merged`.

`repo-governance prune-branches` remains the authority for *remote* branches.

### A dirty worktree is never removed, by any route

Two independent layers, and `--force` only relaxes the first:

1. **This tool** refuses when `git status --porcelain` is non-empty, which
   includes untracked files — the likeliest form of unsaved work, and invisible
   to any commit-based check.
2. **git itself** declines `worktree remove` on a tree with *modified or
   untracked files* unless given its own `--force`, which `estate` never passes.

So `--force` on a dirty worktree produces a loud `failed`, not a deletion. The
only thing neither layer counts is **ignored** files — a worktree holding
nothing but `node_modules` is removable, which is the intent.

## Cleanup cascades, so run it twice

Removing a worktree frees the branch it held, which until then was refused as
"checked out in another worktree". A first pass on `design-system` deleted 12
branches and 4 worktrees; a second pass then found one more branch that the
worktree removal had released. Two passes is usually enough.

## Windows is a parallel implementation, not a port

`apps`, `downloads` and `reclaim` were written against macOS: they shelled out to
`du` and walked `/Applications` for `.app` bundles. On Windows there is no `du`
on a native Python's PATH, so every size read **0** and failed silently —
`reclaim` reported nothing reclaimable and `downloads` dropped every directory.

- **Sizing** (`estate.disksize.du`) keeps `du` on POSIX and walks the tree on
  Windows, counting a hardlinked file only when *every* link is inside the tree.
  uv builds `.venv`s from hardlinks into its cache, so logical size overstates
  what deleting one frees by 2-3x; the walker reports what deletion would
  actually free.
- **Apps** (`estate.apps_windows`) reads the three Uninstall registry hives.
  Windows keeps no reliable last-used time, so "dormant" means *not installed or
  updated in 180 days*. Side-by-side IDE and SDK versions are the stronger
  signal.
- **Volume** (`estate volume`) answers the question the clone-scoped commands
  cannot: where did the *drive* go. Walking is hopeless at volume scale (a
  repo-root `du` ran 40+ minutes), so it drives WizTree, which reads the MFT and
  exports allocated sizes in about a minute. It needs a UAC approval, and its
  export is ~400 MB: on a drive with less free space than that, the elevated
  child stalls silently with zero CPU. Free a little first.

## Shelving: what `tidy` refuses, made safe to remove

`tidy` refuses a worktree with uncommitted changes or commits on no remote, and
nothing else ever clears one. Measured on this estate: 59 of 299 registered
worktrees were in that state. `estate shelve` resolves them:

1. **Snapshot without touching the branch.** The working tree, untracked files
   included, is staged into a throwaway index and written with `commit-tree` on
   top of HEAD. No hook runs, the worktree's own index is untouched, and the PR
   branch does not move.
2. **One marker commit per shelf.** Its subject starts `TEMP-SHELVED:` and its
   trailers (`Shelved-Branch`, `-Base`, `-Path`, `-PR`, `-At`, `-By`) are the
   record. A clean worktree with local commits gets a marker too, with an
   unchanged tree, so every shelf looks the same and `unshelve` always drops
   exactly one commit.
3. **Push to `refs/heads/shelved/<user>/<name>`**, never the PR branch.
   `--to-upstream` also fast-forwards the branch's own upstream with the real
   commits; the marker still goes only to the shelf.
4. **Prove it, then remove.** `ls-remote` must report the pushed SHA and the
   commit must be on a remote-tracking ref. Only then does `git worktree remove`
   run, and the branch is deleted only if nothing on it is local-only.

A plan carries `decision_needed`, and `shelve` exits 2, when a snapshot would
silently lose or leak something: ignored files that do not regenerate (an
`.env`: choose `--include-ignored` or `--discard-ignored`), an untracked file
over 50 MB, a locked worktree,
another repository nested inside it (no flag clears that: `git worktree remove`
would delete it), a shelf already on origin holding other content,
or a tree touched within `--idle` (default 2h), which is how a live agent
session looks from outside.

`estate unshelve <name>` recreates the worktree at `Shelved-Path` on
`Shelved-Branch`, and the snapshot comes back as unstaged changes. Whether a
change was staged is not preserved. `estate shelved --prune` drops a shelf whose
PR merged or whose base reached the default branch, and never drops a snapshot.

`TEMP-SHELVED:` is a contract, and it makes a guard easy: a PR check that fails
on any commit with that subject prefix stops a shelf being merged by accident.

## What it does not do

- **Decide what to delete.** Every actuator is opt-in and every refusal is
  printed with its reason.
- **Push to a branch you work on.** `sync` fetches, and `shelve` pushes only to
  `shelved/*` refs unless `--to-upstream` is passed. The `push` commands in
  `estate risk` are printed for you to run.
- **Judge whether a clone is still wanted.** It reports last-commit age and
  duplicate origins; abandonment is your call.

## Lessons from the first real run

Progress, root causes and open gaps from cleaning a Windows estate with these
commands: [`estate-worktree-cleanup-lessons.md`](estate-worktree-cleanup-lessons.md).
