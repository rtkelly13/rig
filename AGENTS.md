# AGENTS.md

Shared development utilities — desktop workspace management, general tooling, and reusable patterns.

> [!IMPORTANT]
> **Agent Directive**: Always run `uv run help` at the start of every session to familiarize yourself with the available utility toolkit and latest command structures.

## Build & Development Commands

```bash
# Install dependencies (uses uv package manager)
uv sync

# Repo health — git state, lint, types, security (quick, no tests)
uv run status

# Repo health including the test suite
uv run status --tests

# CI-safe tests only (marked @pytest.mark.ci)
uv run status --ci

# Lint and format
uv run ruff check src/
uv run ruff format src/

# Type checking (both gate CI)
uv run basedpyright
uv run ty check src packages/type-ratchet/src

# File extension & filesystem lint (bans .sh and .ps1)
pnpm dlx @ls-lint/ls-lint

# Preview gallery styles (Tailwind 4, CSS-first config - no tailwind.config.js).
# The compiled CSS is committed because the Python CLI inlines it and must work
# without Node; rebuild it after touching templates or styles/gallery.src.css.
pnpm install
pnpm css:build      # -> src/rig/image_drift/templates/gallery.css
pnpm css:check      # fails if the committed CSS is stale
pnpm css:watch

# Run tests
uv run pytest
uv run pytest tests/test_file.py -k "test_name"  # Single test
uv run pytest -m ci                               # CI-safe subset only

# Coverage
uv run pytest --cov=src --cov-report=term-missing -v
```

## Pytest Markers

Mark tests so the CI-safe subset can be run without external dependencies:

- `@pytest.mark.ci` — no Windows APIs, no live system state; runs in any CI environment
- `@pytest.mark.windows` — requires Windows OS with pyvda/win32 APIs
- `@pytest.mark.integration` — requires live state (open windows, virtual desktops running)

CI runs the suite on Ubuntu (`test`, with coverage and Windows portability lint gates). To conserve runner minutes on private repos, `test-windows` on `windows-latest` runs conditionally:
- Automatically on pushes to `main`
- On pull requests whose branch or title contains `windows` or `win32` (or with label `ci:windows`)
- On manual `workflow_dispatch`

Pure Windows unit tests, path semantics, and mock wrappers execute on Linux CI via `as_windows` test doubles; only tests actually requiring live win32 APIs or native Windows subsystem behavior are deferred to `test-windows`. Anything that drives a real desktop, window or UI Automation tree must carry `integration`, or it will run on the Windows runner.

Test isolation guards (autouse, so new tests get them for free):

- `tests/conftest.py` points `LOCALAPPDATA` and `APPDATA` at per-test temp dirs and clears `DESKTOP_MANAGER_LOG_DIR`, so no test writes into the live runtime, restore logs or plans.
- `tests/desktop_manager/integration/conftest.py` fakes desktop navigation, reports every process as not running, and fails a test that reaches the real `move_existing_window_to_entry`. A test exercising window reuse patches that move itself.

Windows-safe tests (the `test-windows` job catches these, but write them right first time):

- **Links**: create directory links with `tests/links.py` `dir_link`. It makes a junction, which needs no privilege. Use `file_symlink_or_skip` when a test truly needs a file symlink. Never call `os.symlink` directly: without Developer Mode it fails with WinError 1314. Product code goes through `rig.fs_links` for the same reason.
- **Encoding**: always pass `encoding="utf-8"` to `read_text`, `write_text` and `open`. The Windows default is cp1252.
- **Paths in output**: render paths with `.as_posix()` wherever a report, snapshot or assertion compares text. Otherwise Windows prints backslashes.
- **Line endings**: when a test hashes a checked-in file, give that file type `-text` in `.gitattributes`, as `*.svg` has. Otherwise CRLF conversion on checkout changes the digest.
- **Machine state**: never depend on the real monitor count, open windows or running processes. `tests/desktop_manager/conftest.py` fakes three monitors, and the integration conftest reports every process as not running.
- **Filenames**: Windows cannot create names containing `:`, `?` or `*`. Mark those tests with `skipif(sys.platform == "win32")`, as `needs_colon_filenames` does in `tests/obsidian/test_lint_manager.py`.
- **Console width**: compare wrapped CLI output with whitespace normalised. The Windows console wraps at 80 columns.

## Standards

- **Package Manager**: `uv` for Python, `pnpm` for the Tailwind build
- **Local Relational & Analytics Database**: DuckDB (`duckdb`). Always prefer DuckDB for local analytics, structured ledger querying, and cross-referencing high-volume JSON/metadata feeds to prevent repetitive API calls.
- **Lint/Format**: Ruff (strict rules), basedpyright (strict type checking, explicit and inferred `Any` banned), ty, Bandit (security)
- **Workflow**:
  - All changes **MUST** be made via Pull Request (no direct pushes to `main`).
  - All CI checks (Lint, Typecheck, Tests) **MUST** pass before merge.
  - Merges **MUST** use Squash only (strictly enforced in repo settings).
- **Quality tools**:
  - **Ruff**: Strict styling, complexity, and logic rules.
  - **basedpyright**: `typeCheckingMode = "strict"` applies to every file; there is no per-path `strict` list. On top of strict, these rules are errors: `reportExplicitAny`, `reportAny`, `reportIgnoreCommentWithoutRule`, `reportImplicitOverride` (mark overrides with `@override`), `reportUnannotatedClassAttribute`, `reportImportCycles` (lazy imports count too; break cycles by moving shared code into a leaf module), `reportUninitializedInstanceVariable`, `reportUnusedParameter` and `reportPrivateLocalImportUsage`. There is no baseline, so every error fails CI.
  - **ty**: `uv run ty check src packages/type-ratchet/src` also gates CI and `uv run status`. It checks with `python-platform = "all"`, so Windows-only code is checked the same way on a Linux runner as on a Windows machine. Untyped Windows modules are listed in `[tool.ty.analysis] replace-imports-with-any`.
  - **Type-soup ratchet**: `uv run ratchet` fails on any fixed tuple, `cast()`, ignore comment, `noqa`, `getattr`, long module, file-level `# pyright:` pragma or string-key read (`x["k"]`, `x.get("k")`, apart from `os.environ` and the `str-key-receivers` in pyproject) under the `paths` in `[tool.repo-health.ratchet]` (`src/` and the ratchet's own package), on any `json`/`yaml` parse or `isinstance(x, dict)` outside the `typed_json`/`typed_yaml` boundary modules (stub untyped libraries in `typings/` instead), and on any `dict[str, object]`, `Mapping[str, object]` or `JsonObject` (`loose-dict`) outside the serializers and config round-trips in `loose-dict-allow`. Follow [docs/python-types.md](docs/python-types.md) for the banned shapes and their replacements. The ratchet is the standalone, stdlib-only `type-ratchet` package in `packages/type-ratchet` (a uv workspace member); its [README](packages/type-ratchet/README.md) covers the rules, config keys and git install for other repos.
  - **Bandit**: Automated security scanning.
  - **Pytest**: Coverage-enforced testing.


## Working Rules

- Start from existing repository conventions and commands.
- Keep edits minimal and avoid broad refactors unless the task requires them.
- Only the repository root should define `AGENTS.md`; do not add duplicate instruction files under `.github/`.
- Never revert unrelated user changes in the worktree.
- Prefer targeted tests, lint, or type checks over broad full-repo runs when scope is small.

## Browser Automation

Use `agent-browser` (by Vercel Labs) for browser automation. See
[`docs/agent-browser/README.md`](docs/agent-browser/README.md) for setup,
profile configuration, connection approaches, and gotchas.

Two named profiles are defined for agent-browser-only sessions:
- **dev** (`~/.agent-browser-profiles/dev`) — default. Localhost, GitHub, personal projects.
- **personal** (`~/.agent-browser-profiles/personal`) — personal services (banking, shopping, etc.).

Run `agent-browser setup` once per machine to provision the env vars.
See [`docs/agent-browser/preferences.md`](docs/agent-browser/preferences.md) for
profile-to-site mapping, session naming conventions, and startup pattern.

For ChatGPT Work cloud schedules, follow
[`docs/agent-browser/chatgpt-work-tasks.md`](docs/agent-browser/chatgpt-work-tasks.md).
Use the explicit dedicated **dev** profile, distinct from normal Chrome sessions;
do not auto-connect or import daily Chrome authentication. The guide covers task
inspection, creation, updates, pause/resume, and GitHub report publication.

## Web Research Guidance

- Read local code and docs first.
- Use browser or web-fetch tools only when the answer is not already in the workspace.
- Prefer authoritative sources (official docs, vendor references) over blog posts or AI summaries.
- Use the narrowest external source that can answer the question.
- Summarize the external guidance used instead of pasting large excerpts.
- If external guidance conflicts with the repository's current implementation, call out the mismatch.

## Review Standard

- Focus first on correctness, regressions, and operational risk.
- Note missing validation, missing tests, and unclear configuration changes.
- Be explicit when a repository has heavy unrelated churn and only scoped files were touched.

## Project Structure

```
src/
  desktop_manager/       # Windows workspace management (pyvda, win32 APIs)
  rig/
    agent_browser/       # agent-browser CLI: setup, launcher, named profiles
tests/
  desktop_manager/       # Unit and integration tests
desktop-manager/         # Workspace plan bundles and startup scripts
docs/
  agent-browser/         # agent-browser CLI guide + connection approach recipes
  desktop-manager/       # Windows workspace restore guides
skills/                  # Reusable agent skill definitions
infra/
  vercel/                # Pulumi: Vercel projects + domains for ryankelly.dev sites
.github/workflows/       # CI, coverage diff, repo assist, docs indexing
```

## Infrastructure — Vercel domains

[`infra/vercel/`](infra/vercel/README.md) is a Pulumi (TypeScript) stack declaring the
Vercel projects and domains behind the ryankelly.dev sites. It is self-contained — its
own `package.json`, `tsconfig.json` and lockfile — and shares nothing with the Python
toolchain beyond living in this repo.

Two conventions matter before touching it:

- **`sites.ts` is the registry; `index.ts` is a loop over it.** Adding a site should be
  an edit to `sites.ts` and nothing else.
- **`ownership: 'adopt'` for anything already serving traffic.** Adopted projects are
  looked up by name, never declared, so `pulumi destroy` cannot take a live site with
  it. `'manage'` is only for projects that do not exist yet.

Build configuration is deliberately absent: Vercel reads `vercel.json` from each repo
at build time and it overrides project settings, so declaring builds here too would
leave two sources of truth with a silent winner.

```bash
cd infra/vercel && pnpm install
pnpm typecheck                   # also runs in CI — nothing else compiles this
pulumi preview
```

## Documentation Reference

- **Agent Consistency**: `docs/agent-consistency.md`
- **Bootable Install Media (Windows)**: [`docs/bootable-usb-windows.md`](docs/bootable-usb-windows.md) — rewriting Ubuntu LTS install sticks
- **Browser Automation (agent-browser CLI)**: [`docs/agent-browser/README.md`](docs/agent-browser/README.md)
- **ChatGPT Work review policies (cloud)**: [`docs/project-reviews/README.md`](docs/project-reviews/README.md) — one editable policy per active schedule plus a shared continuation contract, fetched from main on every run. Change analysis policy here through PRs; retain saved bootstrap paths/keys/fixed issue boundaries and native cadence unless deliberately reconciling them.
- **Scheduled-review evaluations**: [`docs/project-reviews/evaluations.md`](docs/project-reviews/evaluations.md) — independently score run evidence, record due evaluations/refinements in rig #375, compare regression cases and promote policy changes through PRs with a monitored canary. Run this when asked to evaluate scheduled reviews or during their operator maintenance; workers never self-grade or edit policy.
- **Browser Preferences**: [`docs/agent-browser/preferences.md`](docs/agent-browser/preferences.md)
- **Context Management**: `docs/context-management.md`
- **Windows Workspace (desktop-manager)**: [`docs/desktop-manager/README.md`](docs/desktop-manager/README.md) — plans, restore, feature flags, startup task, display guard
- **Work Items**: [`docs/work-items.md`](docs/work-items.md) — `desktop-manager work list`; branches, worktrees, PRs and Claude sessions joined per (repo, branch), lifecycle states, JSON schema
- **Chrome Tabs via UI Automation**: [`docs/chrome-tabs-uia.md`](docs/chrome-tabs-uia.md) — `desktop-manager chrome-tabs list/prune`; reading and closing Chrome tabs without an extension
- **Brand Assets & Image Drift**: [`docs/brand-assets.md`](docs/brand-assets.md) — **authoritative** for asset layout, thresholds, and the promotion gate
- **Image Vectorization Harness**: [`docs/image-vectorization-harness.md`](docs/image-vectorization-harness.md)
- **SVG Simplification & Reverse Engineering**: [`docs/svg-simplification-and-reverse-engineering.md`](docs/svg-simplification-and-reverse-engineering.md)
- **Orca (agent terminals & worktrees)**: [`docs/orca.md`](docs/orca.md) — `workspace orca doctor` checks agent launch flags, workspace folder and repo setup against `config/orca.json`; restoring Claude/agy/opencode sessions into Orca worktrees
- **Runtime copies for scheduled tasks**: [`docs/runtime.md`](docs/runtime.md) — `desktop-manager runtime install/status/rollback`; what Chrome Tabs and Workspace Restore run from
- **Git Strategy**: [`docs/git/README.md`](docs/git/README.md) — stacking, splitting, landing, conflicts, worktrees
- **Observability**: `docs/observability.md`
- **Filesystem & Script Governance (ls-lint)**: [`docs/filesystem-and-filename-governance.md`](docs/filesystem-and-filename-governance.md) — closed allowlists, script language containment, and directory casing
- **Open Source Project Expectations**: [`docs/open-source-project-expectations.md`](docs/open-source-project-expectations.md) — **authoritative hub** for establishing, governing, and maintaining open-source repositories
- **The Vault System Context**: `docs/the-vault-system.md`
- **Skills**:
  - [defuddle](skills/defuddle/SKILL.md) — Web content extraction
  - [Skills catalog](docs/skills-catalog.md) — Curated skill families and overlap decisions
  - [Command policy](docs/command-policy.md) — risk tiers, what is auto-approved, and the harness projection boundary ([source of truth](config/cli-allowlists.json))


## 🛑 Repository Conventions & Workflow Policy

1. **Squash Merge Only**: All pull requests must be merged into `main` using **Squash and Merge** exclusively.
2. **Delete Branch on Merge**: Feature branches must be automatically deleted immediately upon merge into `main`.
3. **Linear History**: Maintain a strictly linear history. Rebase feature branches onto `main` before merging; no merge commits allowed.
4. **Direct Push Protection**: Non-force direct pushes to `main` are blocked; PR mechanism required (force pushes permitted when needed).
5. **Local Temp & Worktree Directory**: All temporary files, local databases, and scratch files MUST go inside the root `/temp/` directory; git worktrees go in `/temp/` or `/.worktrees/` (both gitignored).
6. **Gitignored Local TODO File**: A root `TODO.md` file MUST exist for local task tracking and be gitignored.
7. **Auto-Merge Enabled**: PRs may enable auto-merge (squash) so they merge automatically once required checks pass.
8. **Pinned Action SHAs**: All GitHub Actions workflows MUST use 40-character commit SHAs instead of mutable tags.
9. **Script Language Policy**: Automation scripts in `scripts/` MUST use the repository's approved language stack (e.g., C# `.cs` for .NET, TypeScript/JavaScript for Node, Python `.py` for Python). Alien scripting runtimes (e.g., `.py` in C# repos, `.sh`/`.ps1` everywhere) are strictly prohibited and gated by CI.

- **Estate & disk hygiene** — `estate audit`, `estate apps`, `estate downloads` ([docs/estate.md](./docs/estate.md)).
- **Published packages** — `workspace packages audit` checks npm/NuGet packages against the repos that publish them; bindings live in `config/managed-projects.json` ([docs/packages.md](./docs/packages.md)).

## Brand Asset & Production Cuts Invariants

- **Strict CSV Derivation**: The production cuts for any managed brand asset project **MUST ALWAYS** be derived strictly from `production-cuts.csv` situated within that project's `production-cuts/` folder.
- **Production Cuts Folder Isolation**: All exported production raster cuts (avatars, icons, 1000px/2000px renders, favicons) and their governing `production-cuts.csv` manifest must live inside `assets/<project>/production-cuts/`. Loose cut files must not pollute the project root.
- **Rogue File Exclusion**: Any file present in `production-cuts/` that is not explicitly declared in `production-cuts.csv` is untracked noise, ignored by the catalog indexer, and excluded from distribution.
- **Dual Co-Refinement & Diagnostics**: Vector simplification must be guided by decomposed visual drift diagnostics (`image-reconcile diagnose` / Asset Studio `[ DIAGNOSTICS ]`), attributing differences orthogonally between Luminance (geometry/edges) and Chrominance (palette/tint).
- **The Traced Master Is Authoritative**: `src/rig/image_drift/builder_assets/<project>/master.svg` is the source of truth; `assets/<project>/<project>.svg` is build output kept byte-identical by test. The master may **only** be changed by `image-reconcile promote`, which requires the candidate to beat the incumbent on score.
- **Variants Never Fall Back Silently**: A builder asked for an undeclared variant raises `UnknownVariantError`. A silent fallback to the default ships a wrong drawing that looks like a right one.

See [`docs/brand-assets.md`](docs/brand-assets.md) and [ADR 0018](docs/adr/0018-brand-asset-governance.md) for the full model.

