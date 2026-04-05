# AGENTS.md

Shared development utilities — desktop workspace management, general tooling, and reusable patterns.

> [!IMPORTANT]
> **Agent Directive**: Always run `uv run help` at the start of every session to familiarize yourself with the available utility toolkit and latest command structures.

## Build & Development Commands

```bash
# Install dependencies (uses uv package manager)
uv sync

# Lint and format
uv run ruff check src/
uv run ruff format src/

# Type checking
uv run pyright

# Run tests
uv run pytest
uv run pytest tests/test_file.py -k "test_name"  # Single test

# Coverage
uv run pytest --cov=src --cov-report=term-missing -v
```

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
- **Context Management**: `docs/context-management.md`
- **Observability**: `docs/observability.md`
- **Skills**:
  - [defuddle](skills/defuddle/SKILL.md) — Web content extraction
  - [visual-explainer](skills/visual-explainer/SKILL.md) — Interactive HTML visualizations
