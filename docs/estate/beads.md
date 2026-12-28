# Beads

The software factory keeps its cross-repo state in [Beads](https://github.com/gastownhall/beads)
(`bd`), the Dolt-backed issue graph. The database is the private repository
[rtkelly-labs/estate-memory](https://github.com/rtkelly-labs/estate-memory).

This is agent working state: ready work, claims, and closes. It is separate from the public
factory product repository, from `rtkelly-labs/handoffs` (markdown handoffs), and from the
Run / Finding / Policy / Task ledger.

## Where a clone lives

The clone path is `~/code/rtkelly-labs/estate-memory`. GitHub Issues and the wiki are off on
that repository, because the issue tracker is `bd`. A normal `git clone` fetches the git
branch and leaves the database behind. Dolt history is the ref `refs/dolt/data` on the same
remote.

## First machine

Install the CLI from Homebrew. The formula is `beads` and the binary is `bd`. That formula
also installs Dolt, which embedded mode uses.

```bash
brew install beads
mkdir -p ~/code/rtkelly-labs
git clone git@github.com:rtkelly-labs/estate-memory.git ~/code/rtkelly-labs/estate-memory
cd ~/code/rtkelly-labs/estate-memory
bd bootstrap
bd ready
```

`bd bootstrap` clones `refs/dolt/data` and configures the remote. After that, `bd dolt pull`
and `bd dolt push` move the database. `.beads/issues.jsonl` is an export for viewers. The
Dolt database is the source of truth.

A later clone that already has a `.beads/` database left in place is left alone by
`bd bootstrap`. Preview with `bd bootstrap --dry-run` and check the remote URL before
running it.

## What the factory uses it for

Workers run `bd dolt pull` before selecting work, then take it with `bd ready`,
`bd update <id> --claim`, and `bd close <id> --reason "..."`. Push claims and closes promptly
with `bd dolt push`; two clones can still claim the same issue simultaneously until the next
sync.

Scheduled chores use GitHub Agentic Workflows (`gh-aw`). The agent job stays read-only, and
writes go out through its safe outputs as draft pull requests. Merge, approval, and
ready-for-review stay with a person.

When `bd` is absent, the hash-ID git adapter on the bots branch can stand in for one
machine. That adapter is a fallback. It does not replace this repository.

## Publishing the database

`bd dolt push` writes `refs/dolt/data` through the git remote
`git+ssh://git@github.com/rtkelly-labs/estate-memory.git`. Check it with:

```bash
git ls-remote origin refs/dolt/data
```

Push that ref only from the clone whose database is the one you mean to keep. A force push
of `refs/dolt/data` drops history.
