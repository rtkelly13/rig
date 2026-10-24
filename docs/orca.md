# Orca

Orca (`/Applications/Orca.app`, CLI `orca`) runs the agent terminals and worktrees for the
personal estate. `config/orca.json` declares how it should be set up; `workspace orca
doctor` checks the install against it, and `workspace orca sync` remediates and applies
per-repo configuration.

```bash
uv run workspace orca doctor          # table; exits 1 on any failure
uv run workspace orca doctor --json

uv run workspace orca sync            # dry-run: preview changes against Orca
uv run workspace orca sync --apply    # apply planned changes (live IPC RPC + CLI fallback)
uv run workspace orca sync --apply --repo rig  # target a specific repo
```

## What `config/orca.json` declares

| Key | Meaning |
|---|---|
| `agent_args` | Extra arguments Orca adds when it launches each agent (`agentDefaultArgs`). `""` means none. Agents left out are not checked. |
| `workspace_dir` | Where Orca creates its worktrees (`~` is expanded). |
| `repos.<name>.path` | Optional filesystem path to repo (defaults to `<estate_root>/<name>`). |
| `repos.<name>.setup` | The repo's setup hook script, run in each new Orca worktree. |
| `repos.<name>.archive` | Optional archive hook script run when a worktree is archived. |
| `repos.<name>.external_worktree_visibility` | `show`, `hide` or `inherit`: whether worktrees Orca did not create appear in the sidebar. |
| `repos.<name>.base_ref` | Default base ref for future worktrees (e.g. `main`). |
| `repos.<name>.color` | Hex badge color (e.g. `#6366f1`). |
| `repos.<name>.icon` | Lucide icon name (e.g. `terminal`, `palette`), emoji (`emoji:🛠️`), or image URL. |

Repo names are Orca display names, which match the `managed-projects.json` names. The
doctor also warns about any managed project cloned under the estate root but not
registered in Orca.

Current policy: Claude launches **without** `--dangerously-skip-permissions`; OpenCode
launches with `--auto`; Antigravity (`agy`) with `--dangerously-skip-permissions`.

## Where the doctor reads from

- **Settings**: the newest `profile-state.db.backup.*.db` in Orca's profile folder
  (`~/Library/Application Support/orca/profiles/local-default` on macOS; override with
  `ORCA_PROFILE_DIR`). Orca holds the live `profile-state.db` open and rewrites it, so the
  doctor never opens it. It reports the backup's age and warns past 24 hours.
- **Repos**: `orca repo list --json`, which is safe while Orca runs.

## Fixing what it finds (Sync & Apply)

`workspace orca sync` brings Orca repos into full alignment with `config/orca.json`:

1. **Unregistered repos**: registered using `orca repo add --path <path>`.
2. **Live socket IPC RPC (`repo.update`)**: when Orca is running, `workspace orca sync --apply`
   connects to Orca's Unix domain socket (`~/Library/Application Support/orca/o-*.sock`)
   authenticated with `orca-runtime.json` credentials. This updates `badgeColor`, `repoIcon`,
   `hookSettings` (setup/archive scripts), `worktreeBaseRef`, and `externalWorktreeVisibility`
   atomically in memory and in SQLite, immediately reflected in Orca's UI.
3. **CLI fallback**: if the socket is unreachable (e.g. headless), it falls back to
   `orca repo set` and `orca repo set-base-ref`.
4. **Global settings**: Agent arguments and workspace folder are changed in Orca's Settings UI.

## Restoring agent sessions into Orca

Open a session as a terminal tab in the worktree it belongs to:

```bash
orca terminal create --worktree path:<dir> --title "<name>" --command "<resume command>"
```

The command is typed as given, so it bypasses `agentDefaultArgs`.

| Agent | Resume command | Folder-scoped? |
|---|---|---|
| Claude | `claude --resume <id>` | Apparently not: `--resume <id> --fork-session` from another folder loaded the session and saved under the new folder (Claude Code 2.1.310); plain `--resume` should match. Claude memory is per repo, so copy notes when moving sessions out of `~/code/personal`. |
| Antigravity | `agy --conversation <uuid> --dangerously-skip-permissions` | No. The conversation still records its old folder, so tell it where it now is. |
| OpenCode | `opencode --auto -s <id>` | **Yes.** `-s` creates an empty session when the id is not in the current folder's project, so launch from the original folder or start fresh with a recap. |

`desktop-manager claude-sessions list --json` lists recent Claude sessions with where each
was last working. Warp's history of agent launches and their folders is in the `commands`
table of `warp.sqlite` under `~/Library/Group Containers/*.dev.warp/`.

A first launch in a new folder stops at the agent's "trust this folder" prompt; answer it
in the tab.
