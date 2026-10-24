# Orca

Orca (`/Applications/Orca.app`, CLI `orca`) runs the agent terminals and worktrees for the
personal estate. `config/orca.json` declares how it should be set up; `workspace orca
doctor` checks the install against it.

```bash
uv run workspace orca doctor          # table; exits 1 on any failure
uv run workspace orca doctor --json
```

## What `config/orca.json` declares

| Key | Meaning |
|---|---|
| `agent_args` | Extra arguments Orca adds when it launches each agent (`agentDefaultArgs`). `""` means none. Agents left out are not checked. |
| `workspace_dir` | Where Orca creates its worktrees (`~` is expanded). |
| `repos.<name>.setup` | The repo's setup script, run in each new Orca worktree. |
| `repos.<name>.external_worktree_visibility` | `show`, `hide` or `inherit`: whether worktrees Orca did not create appear in the sidebar. |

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

## Fixing what it finds

The doctor is read-only; each finding names its fix.

- Agent arguments, workspace folder and setup scripts change in Orca's Settings UI. Do not
  write `profile-state.db` while Orca runs: it keeps the state in memory, versions each
  document (`revision`, `content_hash`) and will overwrite or conflict with the edit.
- Worktree visibility changes live with `orca repo set --repo path:<repo>
  --external-worktree-visibility show`.
- Unregistered repos: `orca repo add --path <repo>`.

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
