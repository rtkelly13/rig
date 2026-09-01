# ADR 0015: Non-Destructive AI Assistant Baseline Configuration

- **Status:** Accepted
- **Applies to:** `devenv` AI coding assistant setup step

## Context
AI coding assistants (Claude Code, OpenCode, Codex) require safe baseline permissions for read/test execution (`git`, `uv`, `pytest`, `ruff`, `pyright`, `gh`) to prevent repetitive manual confirmation fatigue. Overwriting user configuration files destroys personal preferences, custom MCP servers, and API tokens.

## Decision
Apply non-destructive union merges when configuring AI coding tools:
- `~/.claude/settings.json`: Merges missing safe commands into `permissions.allow` without modifying personal preferences or keys.
- `~/.config/opencode/config.json`: Non-destructively populates recommended model profiles.
- `~/.agent-browser-profiles/`: Provisions isolated `dev` and `personal` browser data directories with shell environment helpers.

## Consequences
- Reduces confirmation friction during AI pair programming sessions.
- Guaranteed safety against configuration data loss.

## References
- [`src/shared_utilities/devenv/steps/ai_tools/claude_code.py`](../../src/shared_utilities/devenv/steps/ai_tools/claude_code.py)
