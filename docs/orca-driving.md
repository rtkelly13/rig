# Driving Orca

Part of the [Orca guide](orca.md): choosing the instance, recovering agent tabs after a Windows shutdown and driving Orca from outside.

## Choosing the Orca instance

`workspace orca doctor` and `sync` take `--orca-data <folder>`, an Orca instance's user-data folder. Without it they
use the Orca whose terminal they run in (Orca sets `ORCA_USER_DATA_PATH` there), and outside Orca
the platform default (`~/Library/Application Support/orca`, `%APPDATA%/orca`, `~/.config/orca`). With it, the profile, `orca-runtime.json` and token come from that folder and the
`orca` CLI is pointed at it through `ORCA_USER_DATA_PATH`. A terminal Orca launched is bound to that
instance, so pass the folder of the instance you are running in or the CLI reports
`runtime_source_mismatch`.

Repo paths in the policy are written `~/code/<group>/<name>`. They resolve under this machine's
code root (`rig.roots`, `C:/code` on the Windows work machine), not literally under the home
folder. `--root` is the personal folder, for repos the policy names without a path.

## Agent tabs closed by a Windows shutdown

**Symptom.** After a restart, some or all of an instance's agent tabs are gone: the worktrees
are still in the sidebar but their Claude tabs are not, or only a fresh `pwsh` tab is left. One
instance can lose everything while the other keeps most of its tabs.

**Cause** (Orca 1.4.247, Windows). At sign-out Windows kills the console processes under
Orca's terminal daemon before Orca's window is told the session is ending. The daemon reports
each one as `session-exited` with `cause: "exited"` (often code `1073807364`, `0x40010004`),
the still-running window takes that as the shell ending, closes the tab and saves. The
`system_session_end` notice arrives a second or two later. Whichever instance hears about more
exits first loses more tabs; it is a race, not a profile setting. This is Orca's bug, and
nothing in rig causes or prevents it.

**Evidence**, all under the instance's user-data folder (`%APPDATA%/orca`):

- `logs/daemon.log`: a burst of `session-exited` / `"cause":"exited"` at shutdown, before the
  next `startup`.
- `logs/main.trace.ndjson`: the `system_session_end` breadcrumb (`reasons: shutdown`) after
  that burst.
- `profiles/local-default/profile-state.db`, domain `workspaceSession`:
  `activeWorktreeIdsOnShutdown` and `unifiedTabs` shrink compared with the newest
  `profile-state.db.backup.*.db` from before the restart.

**Nothing is lost for good.** The transcripts stay in `~/.claude/projects`, and the backup
still records each tab's worktree, title and agent session id (`unifiedTabs[].aiVaultTitle`,
plus `sleepingAgentSessionsByPaneKey[].providerSession` with the session's own `cwd`).

**Recover** with the read-only `rig workspace orca lost-tabs`:

```bash
rig workspace orca lost-tabs --orca-data "$APPDATA/orca"   # --json for machines; --before <backup.db> picks the snapshot
```

It compares the newest backup saved before the running Orca started with the live state, skips
sessions already open again, and prints an `orca terminal create` line per lost agent tab. Each
line reopens the tab in the worktree it sat in. When the agent session ran in another folder,
the command `cd`s there first: `--worktree path:` only accepts worktrees Orca has registered,
and a session started in a worktree the sidebar hides fails with `selector_not_found`.

**Recover the same day.** Orca writes a backup about once an hour and keeps only the newest
five, so the pre-restart snapshot rotates away roughly five hours after Orca comes back up.
Once it has, the command stops with `no backup saved before this Orca started`, and the
fallback is `daemon.log` (`session-exited` at the shutdown time) plus the session's
transcript under `~/.claude/projects`.

A tab opened after the newest pre-restart backup is not in it. Check `daemon.log` for
`session-created` events after the backup's time, and `~/.claude/projects` for their
sessions.

### Driving the other instance's CLI

A terminal Orca launched is bound to it, so pointing `ORCA_USER_DATA_PATH` at the other
instance is refused with `runtime_source_mismatch`. Clear the binding for that one call:

```bash
env -u ORCA_RUNTIME_SOURCE_ID ORCA_USER_DATA_PATH="$APPDATA/orca" orca repo list --json
```

Write paths with forward slashes in `--command`: it is typed into `pwsh`, and backslashes
picked up shell escaping on the way.

## Driving Orca from outside

What a tool outside Orca (a script, a Stream Deck key, a scheduled job) can use, as found on
Orca 1.4.250 on Windows. Everything below the CLI is an Orca internal, not a published API, so
check it again after an Orca update.

- **The CLI is the stable surface.** It has 312 commands; `orca agent-context --json` prints
  every command with its usage and flags, which is quicker than reading `--help` one at a time.
  The ones that start work:

  ```bash
  orca agent launch --agent claude --worktree id:<repoId>::<path> --focus   # an agent in an existing worktree
  orca worktree create --repo id:<repoId> --agent claude --activate         # a new worktree with an agent in it
  ```

  `--worktree` also takes `name:`, `branch:`, `path:`, `active` and other selectors. From
  outside an Orca terminal, pick the instance with `ORCA_USER_DATA_PATH` and clear the other
  `ORCA_*` variables (see [Driving the other instance's CLI](#driving-the-other-instances-cli)).
- **The runtime API tells you which agents need input.** It is the socket or named pipe in each
  instance's `orca-runtime.json` (`%APPDATA%\orca`), one JSON line per request (`{id, authToken, method, params}`), the same transport
  `OrcaRuntime` uses for [the sidebar](estate/orca.md). Methods seen working:
  - `worktree.ps`: every agent with its state, one of `working`, `blocked`, `waiting`, `done`
    or `idle`. `blocked` and `waiting` mean it needs a human.
  - `terminal.list`, `terminal.focus {terminal, navigation: "host"}` (raises its window; not
    yet exercised), `terminal.send`, `worktree.list`, `worktree.create`, `status.get`,
    `settings.get` and the `repo.*` methods.

  Only some agent panes keep a terminal handle; for the rest, focus the worktree's terminal.
- **`orca://` links only reach the default instance.** The scheme is registered once, to the
  default Orca, so a link cannot open anything in another `--user-data-dir` profile. Use the CLI or the runtime API.
- **Agent hooks.** Orca sets `ORCA_AGENT_HOOK_*` variables in agent terminals, and has its own
  plugin system and automations; none of these are used by rig yet.

## The daily scheduled sync

The [job coordinator](desktop-manager/jobs.md) runs `sync --apply` and `estate orca --apply`
daily against the default instance, which holds the work repos and the estate.
