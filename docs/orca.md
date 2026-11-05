# Orca

Orca (`/Applications/Orca.app`, CLI `orca`) runs the agent terminals and worktrees for the
personal estate. `config/orca.json` declares how it should be set up; `workspace orca
doctor` checks the install against it, and `workspace orca sync` remediates and applies
per-repo configuration.

```bash
uv run workspace orca doctor          # table; exits 1 on any failure
uv run workspace orca doctor --json

uv run workspace orca sync            # dry-run: preview changes against Orca
uv run workspace orca sync --apply    # apply planned changes
uv run workspace orca sync --apply --repo rig  # target a specific repo

# a second Orca instance, such as the personal one on a work machine, from outside it
uv run workspace orca sync --orca-data "$APPDATA/orca-personal" --root C:/code --apply
```

Both commands take `--orca-data <folder>`, an Orca instance's user-data folder. Without it they
use the Orca whose terminal they run in (Orca sets `ORCA_USER_DATA_PATH` there), and outside Orca
the platform default (`~/Library/Application Support/orca`, `%APPDATA%/orca`, `~/.config/orca`). With it, the profile, `orca-runtime.json` and token come from that folder and the
`orca` CLI is pointed at it through `ORCA_USER_DATA_PATH`. A terminal Orca launched is bound to that
instance, so pass the folder of the instance you are running in or the CLI reports
`runtime_source_mismatch`.

## What `config/orca.json` declares

| Key | Meaning |
|---|---|
| `agent_args` | Extra arguments Orca adds when it launches each agent (`agentDefaultArgs`). `""` means none. Agents left out are not checked. |
| `workspace_dir` | Where Orca creates its worktrees (`~` is expanded). |
| `repos.<name>.path` | Optional filesystem path to repo (defaults to `<estate_root>/<name>`). |
| `repos.<name>.setup` | The setup script each new Orca worktree should run. The repo's committed `orca.yaml` should declare it (see below). |
| `repos.<name>.archive` | The archive script, run when a worktree is archived; same rule as `setup`. |
| `repos.<name>.external_worktree_visibility` | `show`, `hide` or `inherit`: whether worktrees Orca did not create appear in the sidebar. |
| `repos.<name>.base_ref` | Default base ref for future worktrees (e.g. `main`). |
| `repos.<name>.worktree_base_path` | Orca's per-repo Worktree Location. Relative paths resolve from the repo root; `""` means the global workspace folder. |
| `repos.<name>.color` | Hex badge color (e.g. `#6366f1`). |
| `repos.<name>.icon` | One of the lucide names Orca's icon picker offers (e.g. `SquareTerminal`, `Palette`), an emoji (`emoji:🛠️`), or an image URL. See [Repo icons](#repo-icons). |

Repo names are Orca display names, which match the `managed-projects.json` names. The
doctor also warns about any managed project cloned under the estate root but not
registered in Orca.

Current policy: Claude launches **without** `--dangerously-skip-permissions`; OpenCode
launches with `--auto`; Copilot with `--experimental --assisted-approval` (its safety judge
reviews each permission request); Antigravity (`agy`) with `--dangerously-skip-permissions`.

The rule behind it: no constant prompting, and nothing run dangerously. An agent uses its own
auto mode where it has a workable one (Claude Code's `defaultMode: "auto"`, which keeps the allow
and deny rules `workspace policy sync` projects; OpenCode's `--auto`). A skip-permissions flag is
only for a tool that prompts on every step and has no workable auto mode, as Antigravity does.
Orca ships its own yolo defaults for agents the policy leaves out (codex, gemini and others), so
add an agent to `agent_args` before using it from Orca.

## Where the doctor reads from

- **Agent arguments**: live from the running app through `settings.get`, so a sync shows at
  once. When Orca is not reachable they come from the backup below.
- **Settings**: the newest `profile-state.db.backup.*.db` in Orca's profile folder
  (`<user-data>/profiles/local-default`; for the default instance `ORCA_PROFILE_DIR` overrides it). Orca holds the live `profile-state.db` open and rewrites it, so the
  doctor never opens it. It reports the backup's age and warns past 24 hours.
- **Repos**: `orca repo list --json`, which is safe while Orca runs.

## Repo icons

Orca draws only the lucide icons its picker offers, matched by exact name: `Folder`, `Code2`,
`SquareTerminal`, `Bot`, `Package`, `Database`, `Globe`, `Server`, `Cpu`, `Layers`, `Braces`,
`Rocket`, `Wrench`, `Briefcase`, `Building2`, `Palette`, `Gauge`, `Sparkles`, `Shapes`, `Box`.
Any other name shows as a folder, and `repo.update` ignores names that are not alphanumeric (such
as `git-compare`) but still reports success. For anything else, use `emoji:` (up to 16 characters)
or an image URL. The doctor fails an icon outside that set, and a test holds `config/orca.json`
to it. `ORCA_LUCIDE_ICONS` in `src/rig/workspace/orca.py` mirrors the list; update it when Orca's
picker changes.

## Worktrees under each repo's `temp/`

Every managed repo gitignores `temp/`, and `worktree_base_path: "temp"` makes Orca create new
worktrees there instead of under `workspace_dir`. Orca's "nest workspaces" setting (on here)
still adds the repo's folder name, so a new rig worktree lands at
`~/code/personal/rig/temp/rig/<name>`; with nesting off it is `temp/<name>`. That setting is
global and only changes in Orca's Settings. Existing worktrees stay where they are.

## Setup and archive scripts belong in `orca.yaml`

Orca reads `orca.yaml` from the root of each new worktree:

```yaml
scripts:
  setup: |
    set -e
    mkdir -p temp
    [ -e TODO.md ] || printf '# TODO: %s\n\n- [ ] Local tasks and notes (gitignored)\n' "$(git branch --show-current)" > TODO.md
    uv sync && pnpm install
```

Each managed repo's setup starts with `set -e`, so the first failure fails the setup,
then the same two lines: they create the gitignored `temp/`
scratch folder and a gitignored `TODO.md` naming the branch, then install dependencies.

Orca also keeps its own local script per repo, in its per-repo settings.
`commandSourcePolicy` chooses between them, and when it is unset **any local script wins and
`orca.yaml` is ignored**. So the doctor reports a script as:

| Status | Meaning |
|---|---|
| OK | `orca.yaml` declares it and Orca uses it |
| WARN | it runs, but only from Orca's local settings, or a local copy overrides `orca.yaml` |
| FAIL | a new worktree would run something else, or nothing |

Because `orca.yaml` is read from the worktree, it takes effect once it is committed on the
base branch. The doctor reads `orca.yaml` from the repo's checkout at its registered path, so a
file there that is not yet committed reads OK while new worktrees will not get it. `sync` never writes repo files and never copies scripts from
`config/orca.json` into Orca; add `orca.yaml` to a repo through a PR.

## Fixing what it finds: `sync`

`workspace orca sync` plans changes and makes them with `--apply`. It sends only the fields
that differ:

1. **Unregistered repos**: `orca repo add --path <path>`. Run `sync` again for their settings.
2. **External worktrees and base ref**: `orca repo set` and `orca repo set-base-ref`.
3. **Badge colour, icon and worktree location**: no CLI command exists, so these use `repo.update`, the call
   Orca's own CLI makes over the running app's Unix socket, or its named pipe on Windows,
   authenticated with the token in `orca-runtime.json`. It is not a documented interface. It needs
   Orca running; when the socket or pipe refuses or is unreachable the row is an error, not a silent
   success.
4. **Local scripts shadowing `orca.yaml`**: cleared through `repo.update`, and
   `commandSourcePolicy` set to `shared-only`. Orca replaces `hookSettings` whole, so the
   other hook settings are read first and sent back unchanged. A local script with no
   `orca.yaml` equivalent is never cleared; that row is `manual`.
5. **Scripts `orca.yaml` lacks**: `manual`, with the script to commit.
6. **Agent arguments**: `settings.get`, then `settings.update` with `agentDefaultArgs`, over the
   same socket or pipe. Orca replaces the map whole, so agents the policy leaves out are sent back
   unchanged. Orca strips flags an agent does not accept; a value it did not keep is an error.
   Skipped with `--repo`.
7. **Workspace folder**: change it in Orca's Settings.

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

## Updates

On the Work desktop two Orca profiles run side by side: `Work Orca` on the default profile and
`Personal Orca` on `--user-data-dir=%APPDATA%\orca-personal`. Orca's in-app "restart to update"
runs the NSIS installer, which closes *every* `Orca.exe` but relaunches only the profile that
asked. rig applies updates instead, so dismiss Orca's update prompts.

- electron-updater stages each download in `%LOCALAPPDATA%\orca-updater\pending\`
  (`update-info.json` and `orca-windows-setup.exe`) and never clears it after installing. An update
  is pending only when the installer's file version is newer than the installed build (the
  per-user Uninstall entry's `DisplayVersion`).
- **At restore**, before any window is inventoried, a pending update is installed silently
  (`--updated /S`, after checking the recorded SHA-512) when no Orca is running. The restore then
  launches both profiles as usual. With Orca already running the update stays staged and the run
  log points at the command below.
- **On demand**:

  ```bash
  uv run desktop-manager workspace update-orca --config <plan> [--dry-run] [--close-timeout 60]
  ```

  It asks every Orca window to close and waits (Orca saves sessions as it quits) before
  force-killing survivors, waits out any installer Orca started itself on quit, installs if still
  behind, then relaunches every enabled Orca entry in its planned placement, Work before Personal.
  It exits 0 with nothing to do when Orca is current, and 1 when the installer failed (Orca is
  still relaunched on the old build).
- If an update was applied from inside Orca anyway, `restart-app --name "Personal Orca"` or the
  next restore brings the missing profile back.
