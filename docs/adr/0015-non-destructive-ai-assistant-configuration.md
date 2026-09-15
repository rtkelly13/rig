# ADR 0015: Non-Destructive AI Assistant Baseline Configuration

- **Status:** Accepted
- **Applies to:** `devenv` AI coding assistant setup step

## Context
AI coding assistants (Claude Code, OpenCode, Codex) require safe baseline permissions for read/test execution (`git`, `uv`, `pytest`, `ruff`, `pyright`, `gh`) to prevent repetitive manual confirmation fatigue. Overwriting user configuration files destroys personal preferences, custom MCP servers, and API tokens.

## Decision
Apply non-destructive union merges when configuring AI coding tools:
- `~/.claude/settings.json`: Merges missing safe commands into `permissions.allow` without modifying personal preferences or keys.
- `~/.config/opencode/opencode.json`: Merges granular `permission.bash` rules while preserving existing keys.
- `~/.codex/rules/default.rules`: Replaces only the marked `shared-utilities` rule block and preserves user rules outside it.
- `~/.gemini`: No command allowlist is generated for AGY because the installed CLI exposes only session-wide permission flags, not a persistent native rule file.
- `~/.agent-browser-profiles/`: Provisions isolated `dev` and `personal` browser data directories with shell environment helpers.

Run `uv run workspace policy sync --dry-run` to preview projections. The generated files are
adapters for each harness; `config/cli-allowlists.json` remains the source of truth.

For agent execution, use `uv run workspace policy exec -- uv run pytest` (with command arguments
before the `--` separator). The wrapper executes direct argv only. Local and external commands
need `--approve`; denied commands cannot be overridden by this wrapper.

## Consequences
- Reduces confirmation friction during AI pair programming sessions.
- Guaranteed safety against configuration data loss.
- Keeps unknown and external commands at the harness approval boundary rather than broadening the allowlist.

## References
- [`src/shared_utilities/devenv/steps/ai_tools/claude_code.py`](../../src/shared_utilities/devenv/steps/ai_tools/claude_code.py)
