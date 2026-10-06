# Phase 2: Estate Worktrees & Squash-Merge Tidy (Sustainable SWE Relief)

**Rule: Worktrees are the #1 source of code estate bloat. Prune verified-merged branches via GitHub and discover external worktrees.**

---

## 1. The Squash-Merge Stranding Problem

In an estate with a **Squash-and-Merge** policy:
1. Feature branch commits are squashed into a single new commit on `main`.
2. The remote branch is deleted on GitHub.
3. The local branch's original commits **never become ancestors of `main`**.
4. Git commands like `git branch --merged` report 0 merged branches, and `rev-list <branch> --not --remotes` reports those commits as "local-only" forever.

To safely autorise pruning without deleting unmerged work, `estate tidy --merged` queries the GitHub API (`gh pr list --state merged`) to confirm that each branch's head ref actually landed in a merged PR:

```bash
# 1. Fetch and prune dead remote tracking refs across all clones
uv run estate sync

# 2. Dry run: inspect which branches/worktrees have landed PRs
uv run estate tidy --merged

# 3. Apply: delete confirmed merged branches and clean worktrees
uv run estate tidy --merged --apply
```

---

## 2. External Worktree Pitfall (Estate Root Worktrees)

A registered git worktree can live anywhere on disk.
- **The Convention**: Worktrees belong at `<repo>/temp/<name>`.
- **The Pitfall**: An agent or script checks out a worktree at the virtual monorepo root: `<estate-root>/temp/<name>` (e.g. `personal/temp/obsidian-drop-claude-md`).
- **The Consequence**: If the parent repository contains large binary files (e.g. an Obsidian vault or video assets), this loose worktree duplicates the entire 15 GB footprint outside normal per-repo scans!

### Discovery & Removal:
`estate reclaim` traverses `git worktree list` from each clone to find external worktrees:
```bash
uv run estate reclaim
```

To remove a worktree cleanly:
```bash
git -C <parent-repo> worktree remove <worktree-path>
```

> [!CAUTION]
> **Never `rm -rf` a registered worktree**:
> Deleting the directory directly leaves git's administrative files in `.git/worktrees/`, creating prunable or corrupt entries. Always use `git worktree remove`.
