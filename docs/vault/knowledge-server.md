# Retiring the Node OpenKnowledge server (migrating to Rig.Web native MCP)

> **Status: Superseded by Rig.Web's native .NET MCP skill-discovery tools.**
> `dev.rtkelly.rig.open-knowledge` (`@inkeep/open-knowledge`) burned ~238 MB RAM and 4+ minutes of
> CPU per hour on macOS just to serve read-only `SKILL.md` lookups. `Rig.Web` now exposes native
> .NET read-only MCP tools (`list_skills`, `search_skills`, `read_skill`) over both HTTP
> (`/api/mcp`) and stdio (`rig web mcp`) with zero Node dependency, no background file watchers,
> and near-zero idle CPU/memory footprint.

## Migration path

### 1. Start Rig.Web's native MCP service (or use stdio)

For a single shared HTTP endpoint across all agent sessions:

```bash
rig tools install mcp              # starts Rig.Web on http://127.0.0.1:8092/api/mcp
```

`rig tools install web` (port 8090) exposes the exact same `/api/mcp` endpoint if you prefer to
share one process with the dashboard (`--url http://127.0.0.1:8090/api/mcp`).

To override which folders are scanned (default: `<personal>/obsidian-vault/.agents/skills`):

- **CLI flag (repeatable):** `rig web --skills-dir /path/a --skills-dir /path/b` or
  `rig web mcp --skills-dir /path/a`
- **Environment variable:** `RIG_SKILLS_DIRS=/path/a:/path/b` (`;` separated on Windows)

### 2. Point MCP clients at `rig-ops` (`Rig.Web`'s MCP endpoint)

Preview and apply user-level registrations for Claude Code, Codex, OpenCode and Antigravity (`agy`):

```bash
rig web mcp connect                # dry run: shows the commands for each installed CLI
rig web mcp connect --apply        # registers http://127.0.0.1:8092/api/mcp as `rig-ops`
rig web mcp status                 # verifies /api/status health and each installed CLI's entry
```

Equivalent manual commands (pass `--url http://127.0.0.1:8090/api/mcp` if using the dashboard port):

| Client | HTTP command (shared service) | Stdio alternative (no background service) |
|:--|:--|:--|
| Claude Code | `claude mcp add --scope user --transport http rig-ops http://127.0.0.1:8092/api/mcp` | `claude mcp add --scope user rig-ops -- rig web mcp` |
| Codex | `codex mcp add rig-ops --url http://127.0.0.1:8092/api/mcp` | `codex mcp add rig-ops -- rig web mcp` |
| OpenCode | `opencode mcp add rig-ops --url http://127.0.0.1:8092/api/mcp --global` | — |
| Antigravity (`agy`) | `agy mcp add --type http rig-ops http://127.0.0.1:8092/api/mcp` | — |

`ClaudeBaseline` (`~/.claude/settings.json`) intentionally does **not** manage `rig-ops`: user-scope
MCP entries live in `~/.claude.json` and are managed via `claude mcp` (`rig web mcp connect`),
keeping `~/.claude/settings.json` free of per-machine endpoints.

### 3. Retire `dev.rtkelly.rig.open-knowledge` and remove stale client entries

```bash
# 1. Unload and remove the macOS LaunchAgent
rig vault knowledge-server uninstall

# 2. Remove the cached npm prefix (optional; frees disk space)
rm -rf ~/Library/Application\ Support/rig/open-knowledge \
       ~/Library/Application\ Support/shared-utilities/open-knowledge

# 3. Remove legacy open-knowledge entries from installed MCP clients
claude mcp remove --scope user open-knowledge
codex mcp remove open-knowledge
```

Also remove `"open-knowledge"` from:
- `~/.config/opencode/opencode.json` (or `.jsonc`) under `mcp.servers` / `mcp`
- `~/.gemini/config/mcp_config.json` under `mcpServers`
- any per-project local overrides in `~/.claude.json` (`projects.<dir>.mcpServers`) and the vault's
  committed `.mcp.json` (`git rm .mcp.json` in `obsidian-vault`) so old stdio launchers cannot shadow
  sessions.

### 4. Tool mapping for agents

| Legacy OpenKnowledge call | Native `rig-ops` MCP call |
|:--|:--|
| `mcp__open-knowledge__skills({ cwd })` | `mcp__rig-ops__list_skills()` |
| *(full-text search not available)* | `mcp__rig-ops__search_skills({ query: "efcore" })` |
| `mcp__open-knowledge__skills({ cwd, name: "efcore-patterns" })` | `mcp__rig-ops__read_skill({ name: "efcore-patterns" })` |
| *(manual file read)* | `mcp__rig-ops__read_skill({ name: "efcore-patterns", reference: "references/..." })` |

Run `rig workspace sync` to refresh the estate root `AGENTS.md` with the new tool examples.

---

## Legacy reference: `rig vault knowledge-server`

`rig vault knowledge-server` remains available during the transition so machines running the old
LaunchAgent can inspect status and run `uninstall`:

```
rig vault knowledge-server uninstall        # unload and remove dev.rtkelly.rig.open-knowledge
rig vault knowledge-server status           # inspect legacy package, LaunchAgent, and client entries
```

| | |
|:--|:--|
| Legacy LaunchAgent | `dev.rtkelly.rig.open-knowledge` |
| Legacy connector | `http://127.0.0.1:47311/mcp` (streamable HTTP) |
| Legacy package | `@inkeep/open-knowledge` pinned in `KnowledgeServer.Version` (`src/Rig.Core/Vault/KnowledgeServer.cs`) |
| Legacy log | `<rig data>/logs/open-knowledge.log` |
