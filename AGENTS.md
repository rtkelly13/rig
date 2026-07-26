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

# Type checking
uv run pyright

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

## Standards

- **Package Manager**: `uv`
- **Lint/Format**: Ruff (strict rules), Pyright (strict type checking), Bandit (security)
- **Workflow**:
  - All changes **MUST** be made via Pull Request (no direct pushes to `main`).
  - All CI checks (Lint, Typecheck, Tests) **MUST** pass before merge.
  - Merges **MUST** use Squash only (strictly enforced in repo settings).
- **Quality tools**:
  - **Ruff**: Strict styling, complexity, and logic rules.
  - **Pyright**: Strict-mode type checking.
  - **Bandit**: Automated security scanning.
  - **Pytest**: Coverage-enforced testing.

## Working Rules

- Start from existing repository conventions and commands.
- Keep edits minimal and avoid broad refactors unless the task requires them.
- Only the repository root should define `AGENTS.md`; do not add duplicate instruction files under `.github/`.
- Never revert unrelated user changes in the worktree.
- Prefer targeted tests, lint, or type checks over broad full-repo runs when scope is small.

## Browser Guidance

- Read local code and docs first.
- Use browser or web-fetch tools only when the answer is not already in the workspace.
- Follow `docs/agent-browser.md` for detailed browser usage guidance.

## Review Standard

- Focus first on correctness, regressions, and operational risk.
- Note missing validation, missing tests, and unclear configuration changes.
- Be explicit when a repository has heavy unrelated churn and only scoped files were touched.

## Project Structure

```
src/
  desktop_manager/       # Windows workspace management (pyvda, win32 APIs)
tests/
  desktop_manager/       # Unit and integration tests
desktop-manager/         # Design docs and workspace JSON configs
skills/                  # Reusable agent skill definitions
docs/                    # General development documentation
.github/workflows/       # CI, coverage diff, repo assist, docs indexing
```

## Documentation Reference

- **Agent Consistency**: `docs/agent-consistency.md`
- **Browser Guidance**: `docs/agent-browser.md`
- **Context Management**: `docs/context-management.md`
- **Observability**: `docs/observability.md`
- **The Vault System Context**: `docs/the-vault-system.md`
- **Skills**:
  - [defuddle](skills/defuddle/SKILL.md) — Web content extraction
  - [visual-explainer](skills/visual-explainer/SKILL.md) — Interactive HTML visualizations


## 🛑 Repository Conventions & Workflow Policy

1. **Squash Merge Only**: All pull requests must be merged into `main` using **Squash and Merge** exclusively.
2. **Delete Branch on Merge**: Feature branches must be automatically deleted immediately upon merge into `main`.
3. **Linear History**: Maintain a strictly linear history. Rebase feature branches onto `main` before merging; no merge commits allowed.
4. **Direct Push Protection**: Non-force direct pushes to `main` are blocked; PR mechanism required (force pushes permitted when needed).


## 🛑 Repository Conventions & Workflow Policy

1. **Squash Merge Only**: All pull requests must be merged into `main` using **Squash and Merge** exclusively.
2. **Delete Branch on Merge**: Feature branches must be automatically deleted immediately upon merge into `main`.
3. **Linear History**: Maintain a strictly linear history. Rebase feature branches onto `main` before merging; no merge commits allowed.
4. **Direct Push Protection**: Non-force direct pushes to `main` are blocked; PR mechanism required (force pushes permitted when needed).
5. **Local Temp & Worktree Directory**: All temporary files, local databases, scratch files, and git worktrees MUST go inside the root `/temp/` directory (gitignored).
6. **Gitignored Local TODO File**: A root `TODO.md` file MUST exist for local task tracking and be gitignored.
