# The shared OpenKnowledge server

OpenKnowledge serves the vault's skill library (`skills({ cwd: <vault> })`) and its editing tools.
Registered the way `ok init` does it, as a stdio server, every Claude session starts its own
`npx … ok mcp`: about 120 MB each (npm exec plus node), measured on this Mac. One resident server
serves the same tools to every session instead.

`vault knowledge-server` runs that server as a macOS LaunchAgent (`dev.rtkelly.rig.open-knowledge`):

```
rig vault knowledge-server install          # pinned package + LaunchAgent; idempotent
rig vault knowledge-server connect          # dry run: shows the claude mcp commands
rig vault knowledge-server connect --apply  # point Claude Code's user-scope entry at it
rig vault knowledge-server status           # package, agent, health, Claude entry; exit 1 if any fail
rig vault knowledge-server restart
rig vault knowledge-server uninstall
```

| | |
|:--|:--|
| Connector | `http://127.0.0.1:47311/mcp` (streamable HTTP) |
| Editor | `http://127.0.0.1:47311/` |
| Package | `@inkeep/open-knowledge` pinned in `KnowledgeServer.Version` (`src/Rig.Core/Vault/KnowledgeServer.cs`), installed under rig's data folder |
| Log | `<rig data>/logs/open-knowledge.log` |

## What it serves

The server is rooted at the vault repository (`~/code/personal/obsidian-vault`), so every call must
name the vault: a `cwd` elsewhere is refused with "escapes the configured root". That is how rig
already uses it ([ADR 0019](../adr/0019-skills-split-between-harness-baseline-and-vault-library.md)):
the domain skills live in the vault and every lookup passes `cwd: <vault>`. The vault is the only
OpenKnowledge project on this machine; a second one would need its own server.

## Choices, and why

- **Full mode, not `--only server`.** Server-only answers `/` with 404, so there is no editor; full
  mode adds the browser editor for reviewing Markdown. Memory did not separate by mode: it varies
  with indexing, roughly 60–330 MB observed in either.
- **`--idle-shutdown off`.** The default shuts down after 30 minutes without clients, and with
  `KeepAlive` launchd would restart it every half hour.
- **Node runs the CLI module directly.** launchd has no shell `PATH`, so the plist names the
  absolute `node` and `dist/cli.mjs` rather than the `ok` shebang script.
- **Pinned, not `@latest`.** The resident server changes only through a PR that bumps `VERSION`.
- **`claude mcp`, not a file edit.** Every running session rewrites `~/.claude.json`, so `connect`
  goes through `claude mcp remove` and `claude mcp add --transport http`.

## One server per project

OpenKnowledge holds one server per project through `.ok/local/server.lock` in the vault. A second
`ok start` for the vault finds the running one and leaves it ("already running on this project"),
so `ok open`, `ok status` and `ok audit` from the vault use the shared server.

## What it does not cover

- **Folders with their own entry.** Claude Code resolves a server name local scope first, then an
  approved project `.mcp.json`, then user scope. The vault commits a `.mcp.json` (written by
  `ok init`) whose stdio entry wins over the user-scope one unless `disabledMcpjsonServers` turns
  it off, and any folder can hold a local-scope entry in `~/.claude.json`. `status` lists each as a
  shadow; `connect --apply` gives those folders a local-scope entry for the shared server through
  `claude mcp add --scope local`. That covers this checkout only: vault worktrees and other
  machines still read the committed file until the vault stops committing it.
- **Other agents** (Codex, OpenCode, Antigravity) keep whatever entry they were given.
- **Running sessions** keep the connector they started with until they restart.
- **The OK Desktop app** is not installed here. It would find the vault's lock held by this
  server; whether it attaches to a server it did not start has not been tested. If you install it,
  check `ok status` from the vault and the app together before relying on both.

If `ok init` or the Desktop app rewrites the user-scope entry back to stdio, `status` reports the
`claude entry` row as failed; run `connect --apply` again.
