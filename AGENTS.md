# AGENTS.md

Shared development utilities — desktop workspace management, general tooling, and reusable patterns.

> [!IMPORTANT]
> **Agent Directive**: Always run `rig help` at the start of every session to familiarize yourself with the available utility toolkit and latest command structures. It prints the `rig` overview, the desktop tools (`rig desktop`) included. Inside a rig checkout, `dotnet run --project src/Rig.Cli -- <command>` runs that checkout's code instead of the installed copy.

## Commands

```bash
dotnet run --project src/Rig.Cli -- status          # git state
dotnet run --project src/Rig.Cli -- status --tests  # the same plus the C# test suite
dotnet test --project tests/Rig.Core.Tests -- --filter-class "*SomeTests"  # one test class
(cd tools/image-drift && uv sync && uv run ruff check . && uv run pytest)  # the Python brand pipeline
pnpm lint:fs                     # filename and script-language lint (bans .sh and .ps1), pinned in pnpm-lock.yaml
dotnet build rig.slnx -m:2              # fast local Debug inner loop (nullable + warnings-as-errors; analyzers off)
dotnet build rig.slnx -c Release -m:2   # full strict analyzer + XML doc check (ADR 0022, matches CI analyze)
dotnet test --solution rig.slnx         # C# tests (xUnit v3 on Microsoft.Testing.Platform)
dotnet format rig.slnx                  # C# formatting and whitespace enforcement
```

Every CLI's `--help` documents its flags, findings and defaults: read it before the docs.

**Landing a PR**: run `rig gh pr land <PR> --repo owner/name` or `rig gh pr land <PR-URL>` (queues squash
auto-merge, then waits; it never guesses the repo) or `rig gh pr wait <PR>` when the merge is already queued.
Never loop on `gh pr view` or `gh pr checks --watch`: they hang on a PR blocked by anything but a failed
check. Exit 0 is merged; exit 1 names what to fix, and for open review threads that is
`rig gh threads resolve`. [docs/git/waiting-for-a-pr.md](docs/git/waiting-for-a-pr.md).

[docs/development.md](docs/development.md) has the rest: which tests run where, the Windows-safe test rules,
every quality gate, and the Tailwind gallery build. Read it before writing tests. Shared test doubles live in
`tests/Rig.Core.Tests/Fakes/` (one per port); reuse them ([docs/testing.md](docs/testing.md#shared-fakes)).

## Working Rules

- Start from existing repository conventions and commands.
- Keep edits minimal and avoid broad refactors unless the task requires them.
- Only the repository root should define `AGENTS.md`; do not add duplicate instruction files under `.github/`.
- Never revert unrelated user changes in the worktree.
- Prefer targeted tests, lint, or type checks over broad full-repo runs when scope is small.
- Prefer DuckDB for local analytics and for cross-referencing large JSON feeds instead of repeating API calls.

## Web Research and Review

- Read local code and docs first; go to the web only when the answer is not in the workspace.
- Prefer authoritative sources (official docs, vendor references), summarise rather than paste,
  and call out where external guidance conflicts with the current implementation.
- In review, focus first on correctness, regressions and operational risk, then missing
  validation, missing tests and unclear configuration. Say so when only scoped files were touched
  in a repo with heavy unrelated churn.

## Where to look

[docs/README.md](docs/README.md) indexes every guide by subject. The ones that carry rules:

- **Target architecture**: [docs/target-architecture.md](docs/target-architecture.md) is the end state rig
  converges on (desired → plan → apply, one port per external state, behaviour tests through seams).
  Structural changes cite an item in the #30 plan.
- **Browser automation**: use `agent-browser` with the dedicated **dev** profile; never auto-connect
  to or import daily Chrome sessions. [docs/agent-browser/README.md](docs/agent-browser/README.md).
- **Scheduled ChatGPT reviews**: policy lives in [docs/project-reviews/](docs/project-reviews/README.md)
  and changes only through PRs. Workers never grade themselves or edit policy;
  [evaluations.md](docs/project-reviews/evaluations.md) is the operator's process.
- **Brand assets**: [docs/brand-assets/README.md](docs/brand-assets/README.md) is authoritative.
  The traced master changes only through `image-reconcile promote`, and cuts derive only from
  `production-cuts.csv`.
- **Vercel infra**: [infra/vercel/README.md](infra/vercel/README.md). `sites.ts` is the registry,
  and anything already serving traffic is `adopt`, never `manage`.
- **Git technique**: [docs/git/README.md](docs/git/README.md); stacking, splitting, landing, waiting on a merge, conflicts.
- **Estate and packages**: [docs/estate/README.md](docs/estate/README.md) and
  [docs/packages/README.md](docs/packages/README.md).
- **Command policy**: [docs/agents/command-policy.md](docs/agents/command-policy.md); what an agent
  may run unprompted ([source of truth](config/cli-allowlists.json)).
- **Clone migration**: [docs/git/moving-a-clone-across-a-history-restart.md](docs/git/moving-a-clone-across-a-history-restart.md).

## 🛑 Repository Conventions & Workflow Policy

1. **Squash Merge Only**: All pull requests must be merged into `main` using **Squash and Merge** exclusively.
2. **Delete Branch on Merge**: Feature branches must be automatically deleted immediately upon merge into `main`.
3. **Linear History**: Maintain a strictly linear history. Rebase feature branches onto `main` before merging; no merge commits allowed.
4. **Direct Push Protection**: Non-force direct pushes to `main` are blocked; PR mechanism required (force pushes permitted when needed).
5. **Local Temp & Worktree Directory**: All temporary files, local databases, scratch files and ephemeral clones MUST go inside the root `/temp/` directory; git worktrees go beside the repo in `../.worktrees/rig/<name>`, never inside the checkout, because MSBuild picks up the parent's `Directory.Packages.props` and `.globalconfig` (in-repo `/.worktrees/` stays gitignored for older worktrees). Ephemeral clones live in `/temp/tries/`; see [docs/git/local-scratch.md](docs/git/local-scratch.md).
6. **Gitignored Local TODO File**: A root `TODO.md` file MUST exist for local task tracking and be gitignored.
7. **Auto-Merge Enabled**: PRs may enable auto-merge (squash) so they merge automatically once required checks pass.
8. **Pinned Action SHAs**: All GitHub Actions workflows MUST use 40-character commit SHAs instead of mutable tags.
9. **Script Language Policy**: Automation scripts in `scripts/` MUST use the repository's approved language stack (e.g., C# `.cs` for .NET, TypeScript/JavaScript for Node, Python `.py` for Python). Alien scripting runtimes (e.g., `.py` in C# repos, `.sh`/`.ps1` everywhere) are strictly prohibited and gated by CI.
