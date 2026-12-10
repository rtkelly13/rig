# Orca

Orca (`/Applications/Orca.app`, CLI `orca`) runs the agent terminals and worktrees for the
personal estate. `config/orca.json` declares how it should be set up; `workspace orca
doctor` checks the install against it, and `workspace orca sync` remediates and applies
per-repo configuration.

```bash
rig workspace orca doctor          # table; exits 1 on any failure
rig workspace orca doctor --json

rig workspace orca sync            # dry-run: preview changes against Orca
rig workspace orca sync --apply    # apply planned changes
rig workspace orca sync --apply --repo rig  # target a specific repo

# a specific Orca instance, from outside it
rig workspace orca sync --orca-data "$APPDATA/orca" --root C:/code --apply
```

[Orca setup](orca-setup.md) covers repo icons, `orca.yaml` scripts and updates. [Driving Orca](orca-driving.md) covers choosing the instance (`--orca-data`, `--root`), the daily scheduled sync, closed agent tabs and driving Orca from outside.

## What `config/orca.json` declares

| Key | Meaning |
|---|---|
| `agent_args` | Each agent's custom launch arguments (Settings → Agents, stored as `agentDefaultArgs`). `""` means none. Agents left out are not checked. Never put a permission flag here: that is what `agent_permissions` is for. |
| `agent_permissions` | Each agent's permission mode (Settings → Agents): `own`, `ask`, `accept-edits`, `auto` or `full-access`. `default` covers agents not named in `agents`. See [Agent permissions](#agent-permissions). |
| `workspace_dir` | Where Orca creates its worktrees (`~` is expanded). |
| `agent_sleep` | Orca's experimental Agent sleep (`experimentalAgentHibernation`, `agentHibernationIdleMs`): `{"enabled": true, "idle_minutes": 30}`. Orca stops an agent terminal once its turn has been done for the idle window, and resumes it (`claude --resume <id>`) when the tab is opened again. The tab on screen, agents with running sub-agents and unsent drafts are never stopped. See [Agent sleep](#agent-sleep). |
| `keep_awake` | Orca's *Keep computer awake while agents run* (`keepComputerAwakeWhileAgentsRun`). While any agent works, Orca holds a sleep lock, on Linux a systemd `sleep:handle-lid-switch` block. See [Keep awake](#keep-awake). |
| `repos.<name>.path` | Optional filesystem path to repo (defaults to `<estate_root>/<name>`). |
| `repos.<name>.setup` | The setup script each new Orca worktree should run. The repo's committed `orca.yaml` should declare it (see below). |
| `repos.<name>.archive` | The archive script, run when a worktree is archived; same rule as `setup`. |
| `repos.<name>.external_worktree_visibility` | `show`, `hide` or `inherit`: whether worktrees Orca did not create appear in the sidebar. |
| `repos.<name>.base_ref` | Default base ref for future worktrees. Every repo in the policy declares one, `origin/main` unless the repository still uses `master`. A remote-tracking ref starts each worktree from the remote, so a stale or dirty local `main` cannot leak into it. See [Base refs and stale local `main`](#base-refs-and-stale-local-main). |
| `repos.<name>.worktree_base_path` | Orca's per-repo Worktree Location. Relative paths resolve from the repo root; `""` means the global workspace folder. |
| `repos.<name>.color` | Hex badge color (e.g. `#6366f1`). |
| `repos.<name>.icon` | One of the lucide names Orca's icon picker offers (e.g. `SquareTerminal`, `Palette`), an emoji (`emoji:🛠️`), or an image URL. See [Repo icons](orca-setup.md#repo-icons). |

Repo names are Orca display names, which match the `managed-projects.json` names. The
doctor also warns about any managed project cloned under the estate root but not
registered in Orca.

Current policy: Claude and Claude agent teams launch in **Auto** (`--permission-mode auto`), never
with `--dangerously-skip-permissions`, and Codex in **Auto** (`--approve-for-me`). OpenCode 2
(`opencode2`) launches with its own `--auto`, as a custom argument, since Orca offers OpenCode no
permission mode. Antigravity (`agy`) runs in **Full access**. The default for every other agent is
**Own**, so Orca adds no flags to them. The original OpenCode, Copilot and Muse are not in the
policy: they are uninstalled, so Orca does not detect them.

The rule behind it: no constant prompting, and nothing run dangerously. An agent uses its own
auto mode where it has a workable one: Claude Code's auto mode keeps the allow and deny rules that
`rig policy sync` projects, and OpenCode has `--auto`. Full access is only for a tool that
prompts on every step and has no workable auto mode, as Antigravity does.

## Where the doctor reads from

- **Launch arguments**: live from the running app through `settings.get`, which serves each
  agent's whole launch line (permission flags plus custom arguments). Skipped when Orca is not running.
- **Settings**, including custom arguments and permission modes: Orca's `profile-state.db` in its
  profile folder (`<user-data>/profiles/local-default`; for the default instance `ORCA_PROFILE_DIR`
  overrides it), opened read-only. Orca holds it open and rewrites it, so rig never writes to it.
  When it cannot be read, the newest `profile-state.db.backup.*.db` beside it is used instead.
  The `source` row names which, with its age, and warns past 24 hours.
- **Repos**: `orca repo list --json`, which is safe while Orca runs.
- **Local base branches**: for each policy repo with a `base_ref`, one `git for-each-ref` reads
  every local branch with its upstream track. When that upstream is the policy ref the counts come
  from `%(upstream:track)`; otherwise a single `git rev-list --count --left-right` compares the two.
  Repos are read with bounded concurrency. This is the read behind the
  [stale local `main`](#base-refs-and-stale-local-main) warning.

## Worktrees beside each repo

`worktree_base_path: "../.worktrees"` makes Orca create new worktrees in the scope folder,
beside the repo, instead of inside it or under `workspace_dir`. Orca's "nest workspaces" setting
(on here) adds the repo's folder name, so a new rig worktree lands at
`<code root>/personal/.worktrees/rig/<name>`; with nesting off every repo in a scope would share
`.worktrees/<name>`, so keep nesting on. That setting is global and only changes in Orca's
Settings. Existing worktrees under `temp/` stay where they are.

Nesting a worktree inside its checkout breaks builds: MSBuild, tsconfig, eslint and pnpm all walk
up the tree for config, so the worktree inherits the parent checkout's. See
[git/worktrees.md](git/worktrees.md).

## Base refs and stale local `main`

`config/orca.json` gives every repo a `base_ref`, normally `origin/main`. Orca accepts a remote-tracking ref there: when it creates a worktree it
resolves the ref (`refs/remotes/origin/main`), checks it exists, and starts the checkout from it. A
local `main` that is dirty, behind, or mid-rebase therefore cannot leak into the new worktree, and
a PR merged seconds before the worktree is created is picked up as soon as the tracking ref has
been fetched.

The doctor adds defense in depth: it compares each policy repo's local branches with their remote
(read as in [Where the doctor reads from](#where-the-doctor-reads-from)).
When the local branch is behind (`behind > 0`) it reports a **warn** on `repo <name>` / `local base`,
naming the commits. A branch that is only behind gets a directory-scoped fetch, switch and fast-forward
command; a diverged branch says to reconcile the local commits manually instead:

```text
repo rig  local base  warn  main is 3 commits behind origin/main
fix: cd ~/code/personal/rig && git fetch origin && git switch main && git merge --ff-only origin/main
```

A missing local branch or remote-tracking ref is not reported: there is nothing to compare. The
check is read-only, and a repo whose `base_ref` names a tag or commit is skipped.

The integration check is opt-in because it creates a real sibling worktree. It asks the running
Orca to create one without an explicit base branch, then starts a session in it and reads back
`HEAD` and `origin/main`; both must be the same commit. The session unsets `GIT_DIR` and the other
git location variables, since an Orca terminal inherits the launcher's environment and would
otherwise read the caller's checkout.

```bash
RIG_LIVE_ORCA=1 dotnet test --project tests/Rig.Cli.Tests -- --filter-class "*OrcaBaseRefLiveTests"
```

Run `rig workspace orca sync --apply` first so Orca has the policy's `origin/main`.

## Fixing what it finds: `sync`

`workspace orca sync` plans changes and makes them with `--apply`. It sends only the fields
that differ:

1. **Unregistered repos**: `orca repo add --path <path>`. Run `sync` again for their settings.
2. **External worktrees and base ref**: `orca repo set` and `orca repo set-base-ref`. The policy's
   `origin/main` is stored as-is; Orca resolves it when it creates a worktree.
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
6. **Agent launch lines** (permission mode and custom arguments): sent through `settings.update`
   for each policy agent whose live line differs. Skipped with `--repo`. See
   [Agent permissions](#agent-permissions) for how Orca splits a line.
7. **Workspace folder**: change it in Orca's Settings.
8. **Agent sleep**: `manual`, naming the change to make under Settings → Experimental.
9. **Keep awake**: `manual`, naming the Settings toggle.

### Agent permissions

Orca 1.4.255 split an agent's launch line into a **permission mode** and **custom arguments**. The
upgrade folded the old per-agent flags into a single **Full access** default
(`agentPermissionDefault`, with `agentPermissionOverrides` per agent) and emptied the custom
arguments. From then on Claude launched with `--dangerously-skip-permissions`, although
`config/orca.json` still read correctly.

The flags each mode adds come from Orca's `tui-agent-permissions.ts`. Only Claude, Claude
agent teams and Codex have an Auto mode:

| Mode | claude, claude-agent-teams | codex | others |
|---|---|---|---|
| Own | none | none | none |
| Ask | `--permission-mode default` | `-a on-request -s read-only -c approvals_reviewer=user` | varies |
| Accept edits | `--permission-mode acceptEdits` | — | — |
| Auto | `--permission-mode auto` | `--approve-for-me` | — |
| Full access | `--dangerously-skip-permissions` | `--dangerously-bypass-approvals-and-sandbox` | e.g. `--yolo` (copilot, gemini) |

`doctor` checks three things:

- **permission**: the default mode and each agent's mode, as stored. An agent's override wins
  over the default, and an override the policy does not expect fails. Agents Orca offers no mode
  for (OpenCode, OpenCode 2, omp: not in its flag tables) are not checked: Orca can keep an
  override for them, such as the Full access the upgrade left on OpenCode, but launches them the
  same in every mode and shows no choice in Settings.
- **custom args**: the stored `agentDefaultArgs`.
- **launch args**: what the running Orca would launch the agent with, against its mode's flags
  plus its custom arguments, compared as sets of tokens. An agent and mode not in the table above
  is not checked.

`settings.update` rejects `agentPermissionOverrides` (`Unrecognized key`), but it takes whole
launch lines in `agentDefaultArgs` and splits each again, as the Settings field does: a mode's flags
set that agent's mode and the rest become its custom arguments. A changed line with no flags sets
**Own**; an unchanged one changes nothing. So `sync` sends each policy agent's composed line,
merged onto the live map (Orca replaces the map whole), and reads back what Orca then serves. A
line Orca serves differently is an error naming the Settings change instead. That happens moving a
flagless agent with unchanged arguments back to Own, since Orca keeps its mode.

Send only lines rig composed from the policy. Before Orca 1.4.255 recorded `agentLaunchChoices`,
a line with arguments it could not split left them "mixed", and Orca refused to change that agent's
mode until they were edited by hand ("Edit custom launch arguments before choosing a permission
mode").

A sleeping agent keeps the launch line it started with, in the session's saved launch config, and
resuming it reuses that line. After changing a mode, start the agent's session again rather than
resuming it.

### Agent sleep

Every idle Claude session keeps 300–500 MB resident. On an 8 GB Mac, two dozen idle sessions pushed
the machine deep into swap while CPU sat mostly free, so the policy turns Agent sleep on. Sleeping
stops the terminal; the worktree and the session are kept, and opening the tab resumes it.

Neither half can be set by rig while Orca runs: `settings.update` rejects the keys
(`Unrecognized key: "experimentalAgentHibernation"`, Orca 1.4.250), and Orca's database is never
edited under it. So `doctor` checks it from the newest settings backup, and `sync` reports a
`manual` row. A backup can trail a Settings change by up to a day; the `source` row says how old it is.

A sleeping session has no live terminal, so [`estate wrapup`](estate/wrapup.md) shows it as
`no-terminal` and cannot ask it. Run wrap-up inside the idle window, or open the tab first.

### Keep awake

The policy turns *Keep computer awake while agents run* on, so a machine with agents working never
sleeps under them, and the desktop's own idle timers can stay long rather than off. On Linux Orca
runs `systemd-inhibit --what=sleep:handle-lid-switch --who=Orca --mode=block` for as long as an
agent is working; `systemd-inhibit --list` shows it. On Omarchy the idle service only blanks and
locks the screen, so this lock is what keeps an unattended run going (see
[Omarchy: sleep on this machine](omarchy.md)).

Like Agent sleep, rig cannot set it while Orca runs: `doctor` checks it from the newest settings
backup and `sync` reports a `manual` row naming the toggle in Orca's Settings.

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

`rig work list --sessions` shows the sessions it has recorded, per work item;
Claude's own transcripts under `~/.claude/projects` hold each session's folder. Warp's
history of agent launches and their folders is in the `commands` table of `warp.sqlite`
under `~/Library/Group Containers/*.dev.warp/`.

A first launch in a new folder stops at the agent's "trust this folder" prompt; answer it
in the tab.
