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

Read-only by default. `reclaim`, `trim` and `tidy` need `--apply`.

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

## What it does not do

- **Decide what to delete.** Every actuator is opt-in and every refusal is
  printed with its reason.
- **Touch remotes.** `sync` fetches; nothing pushes. The `push` commands in
  `estate risk` are printed for you to run.
- **Judge whether a clone is still wanted.** It reports last-commit age and
  duplicate origins; abandonment is your call.
