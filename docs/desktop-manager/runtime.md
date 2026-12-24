# Runtime copies for the scheduled tasks

The background tasks (`jobs install`'s Logon, Tick and Display Guard tasks) run from a pinned copy of one commit, not from a checkout. Pulling,
switching branches, a half-finished edit or a merge from another machine changes
nothing until you install a new copy.

```bash
rig runtime install            # fetch, build origin/main, check it, switch to it
rig runtime install --ref HEAD --no-fetch   # this checkout's commit instead
rig runtime status             # current, previous, commits behind origin/main
rig runtime rollback           # back to the previous copy
```

The `desktop-manager runtime` spelling is gone. Install with the C# from the commit you are installing,
or a newer one: an older checkout's `rig runtime install` still checks for `desktop-manager --help` in the
copy, and refuses any commit after its removal.

## Layout

```text
%LOCALAPPDATA%\rig\
  runtime\
    <sha12>\                     the commit's files (git archive)
      rig\                        rig, published from the commit
      installed.json             sha, ref, source repo, install time
    current                      junction to the copy in use
    state.json                   current and previous copy, source repo
  workspace-restore\logs\        restore logs, kept across updates
  chrome-tabs\                   traces, kept across updates
```

Before the repo was renamed the folder was `%LOCALAPPDATA%\shared-utilities\`. The first
`rig runtime install` into `rig\` copies everything from the old folder except `runtime\`
(`rig.db`, jobs state, logs, traces), keeping anything `rig\` already has, and leaves the old folder
alone. Then `rig jobs install` moves the scheduled tasks from `\Shared Utilities\` to `\Rig\`. Once
a restore has worked from the new copy, the old folder can be deleted.

A copy keeps the repo's layout, so the workspace plan (`desktop-manager/`) and
anything else found relative to the code is pinned with it. It has no Python environment. `rig` is
published from the commit's `src/Rig.Cli` into `rig\` with `dotnet publish`.
A `rig` started from `<copy>\rig\` (by its own name or through `current`) runs as
that copy: its jobs use the copy's bundled plan.

Copies are plain directories, not git worktrees, so they never hold a branch and
`estate` and `git worktree list` don't see them.

## Install

1. Fetch `origin` (for an `origin/*` ref) and resolve the ref to a commit. Installing
   the commit already current does nothing.
1. Extract the commit to `<sha12>.partial`, rename it to `<sha12>`
   and publish its `rig`.
1. Check it runs: `rig chrome-tabs organise --help`, `rig jobs run --help`, `rig jobs install --help`, and `workspace validate-plan` on the copy's plan.
   A failure leaves `current` where it was and removes the new copy.
1. Write `installed.json`, repoint `current`, record the old copy as previous and
   remove anything older. A copy still in use is left and removed by a later install.
1. Refresh the files rig keeps outside the copy (see [Refreshing the shared files](#refreshing-the-shared-files)).

Repointing `current` doesn't stop a run in progress. The repo's own code resolves
to the old copy's real path, which stays on disk as the previous copy. A library
the run first imports after the switch is found through `current`, so it comes
from the new copy.

## Refreshing the shared files

A copy also carries files rig writes into each agent harness's home: the Claude Code settings
baseline and permissions policy, and the [build gate](../memory.md#build-gate) hook in Claude Code,
Codex, Antigravity and OpenCode. A new copy changes nothing there by itself, so after switching,
install and rollback run the `current` copy's own rig:

```bash
rig devenv claude     # then codex, agy and opencode, in that order
rig tools install web # only when the web host runs an older copy
```

Each prints under a `── rig <command>` line. The web host reads its copy's sha once at startup and
reports it in `GET /api/status`, so a host that is still running an older copy (or a host too old to
report one) is restarted through `tools install web`, but only when the web service is registered: a
host started by hand is never turned into a service. A host started from a checkout reports a null
sha and is left alone, as is a port nobody answers on.

A step that fails is printed with its exit code and error, and the install exits 1, but the new copy
stays current: rerun the named command once its cause is fixed. `rig runtime doctor` and `rig doctor`
report anything still out of date. The harness steps are the four gate-owning ones only; `rig devenv ai`
still does the rest (browser profiles, Obsidian plugins, skills).

## Pointing the tasks at `current`

Run the installers once from the copy itself. Each one detects that it is running
from a copy and registers paths through `current`, so later installs and rollbacks
move the tasks without registering them again:

```bash
"%LOCALAPPDATA%\rig\runtime\current\rig\rig.exe" jobs install
"%LOCALAPPDATA%\rig\runtime\current\rig\rig.exe" chrome-tabs install
```

`jobs install` registers the Logon, Tick and Display Guard tasks that run every
machine job (see [desktop-manager/jobs.md](jobs.md)), and removes
the standalone tasks older installers registered ("Workspace Restore", "Chrome Tabs
Organise", "Chrome Tabs Prune", "Workspace Display Guard"). `chrome-tabs install`
only writes the `chrome-tabs` command shim, pointed at the published rig in `current`.

## `rig` on PATH

Every `runtime install` also writes a `rig` command to `~/.local/bin/rig` (`rig.cmd` on Windows) that
runs `rig` from `current`. Like the tasks, it moves with later installs and rollbacks and is never
rewritten. That gives every shell the same pinned rig the web service and background jobs use,
including an agent's shell in another repo's worktree, which is where
[`rig estate wrapup report`](../estate/wrapup.md#reporting) runs.

The shim carries a `Written by desktop-manager runtime install` line. A file at that path without it
belongs to something else: install leaves it alone and says so. `~/.local/bin` must be on `PATH`, and
a shell function or alias named `rig` takes precedence over it.

## macOS: keeping the Accessibility grant across installs

macOS stores an Accessibility grant for a bare executable against its real path and its designated
requirement. A .NET apphost is ad-hoc signed, so its requirement is the build's hash. Every install
then has a new path and a new hash, macOS treats it as a new program, and the grant has to be given
again. Two changes keep one grant valid:

- **A stable signature.** The first `rig runtime install` run from a terminal creates a self-signed
  certificate called `rig local code signing` in the login keychain. The key is usable only by
  `codesign`. Install then trusts that certificate for code signing and nothing else; macOS asks for
  your password in a dialog. From then on every install signs the copy's `rig` with that certificate
  and the fixed identifier `dev.rtkelly.rig`, so the requirement stays the same from build to build.
  Setup checks this by signing a throwaway file. An identity that already exists is never touched:
  its hash is part of the requirement, so a new certificate means granting again. An install with no
  terminal (stdin or stdout redirected, as from an agent) never creates or trusts one: it installs an
  ad-hoc build and lists `signing-missing` as remaining. The first signature may make macOS ask
  whether `codesign` may use the key: click **Always Allow**. Plain Allow lets one signature through,
  and every later install then waits on the same dialog until `codesign` times out after 60 seconds.
  Setup signs a second time to show the answer stuck.
- **A loud signing failure.** When the identity exists but `codesign` fails or times out, install
  still makes the new copy current, but it leaves a signed launch folder on the build it already
  runs, so the grant holds. It says so and exits 1. The next install that signs refreshes the folder.
- **A fixed path.** `runtime/launch/` is a real folder that holds an APFS clone of the current copy.
  Install and rollback refresh it, and pruning never removes it. `current` is a symlink, and macOS
  resolves it to the copy's own `<sha12>` path. Reinstalling the current commit rebuilds a missing
  launch folder and re-signs one that is unsigned.

`rig jobs install` writes the jobs LaunchAgent, `~/Library/LaunchAgents/dev.rtkelly.rig.jobs.plist`,
pointing at the launch folder, and reloads it. Its `ProgramArguments[0]` and `WorkingDirectory` are:

```text
~/Library/Application Support/rig/runtime/launch/rig/rig   jobs run --trigger tick --scheduled
~/Library/Application Support/rig/runtime/launch           (WorkingDirectory)
```

`rig jobs install --dry-run` prints the plist without writing it. `rig jobs status` reports an agent
that starts any other `rig`.

### `rig runtime doctor`

`rig runtime doctor` lists every runtime finding, each with the command that resolves it, in the shape
`rig estate doctor` uses. `--json` prints them as `{root, platform, issues, findings: [{id, severity,
subject, message, fix, install_fixes}]}`. It exits 1 while any finding above `info` is open. Off macOS
the only checks are whether anything is installed and which copy the web host runs.

| Check | Severity | Fix |
|---|---|---|
| `runtime-missing` | error | `rig runtime install` |
| `signing-missing`, `signing-untrusted` | warn | `rig runtime install`, from a terminal |
| `launch-missing` | error | `rig runtime install` |
| `launch-stale`: the launch copy is not the current commit | warn | `rig runtime install` |
| `launch-unsigned`: the launch copy is ad-hoc signed | warn | `rig runtime install`, once signing is fixed |
| `agent-not-launch`: an installed rig LaunchAgent starts an installed copy other than the launch copy | warn | `rig runtime install` |
| `agent-workdir-copy`: an installed rig LaunchAgent's `WorkingDirectory` is a runtime copy install prunes | warn | `rig runtime install` |
| `agent-unreadable`: a rig LaunchAgent's plist cannot be read or parsed; the others are still checked | warn | check the plist, or reinstall the agent |
| `accessibility-untrusted` | warn | `rig runtime install`, from a terminal |
| `accessibility-unknown`: the check gave no verdict | warn | rerun the doctor; check the launch copy starts |
| `accessibility-unchecked`: the launch copy is too old to answer | info | `rig runtime install` |
| `accessibility-job-lingering`: booting the check's job out took over 10s | warn | the `launchctl bootout` it names |
| `web-stale`: the web host on port 8090 runs another copy, or is too old to say which | warn | `rig runtime install` |
| `web-checkout`: the web host runs from a checkout, not a runtime copy | info | `rig tools install web` |

The doctor is read-only, and the command policy lets agents run it without asking. It never signs,
writes a LaunchAgent or prompts. Its Accessibility check only reads trust.

### What install fixes

After the copy is in place, `rig runtime install` works through the doctor's findings in order, and
leaves alone anything already right:

1. With no trusted signing identity, it sets one up as above, but only from a terminal.
2. It signs and refreshes the launch folder, and fails loudly when signing does.
3. It points installed rig LaunchAgents (`dev.rtkelly.rig.jobs` and `com.rtkelly.rig.*`) that start
   another installed copy at the launch copy, by the rule `jobs install` and `tools install` follow. An
   agent whose `WorkingDirectory` is a runtime copy (a `<sha>` folder or `current`) moves to the launch
   folder in the same write, since pruning that copy would leave launchd unable to start it. Only
   `ProgramArguments[0]` and `WorkingDirectory` change; every other byte of the plist stays. A loaded agent is reloaded. An
   agent that is not loaded only has its plist changed, so install never starts one that was stopped.
   It never installs an agent. An agent that runs a checkout or `dotnet` is left alone.
4. When the launch copy lacks Accessibility, an install from a terminal has macOS ask (below) and waits
   for the switch. With no terminal it prints one line saying to rerun it from one.

Then, on every platform, it refreshes the shared files as [above](#refreshing-the-shared-files),
which clears `web-stale`.

It ends with a `Fixed:` line for each finding it cleared, then `Runtime: no open findings.` or
`Remaining (n):` and the table of what is left. Remaining findings do not fail the install. It exits 1
only when the install itself, signing, signing setup or a refresh step failed.

### Asking for Accessibility

macOS credits a terminal's children to the terminal, so neither command asks from the terminal.
Instead, each writes a one-shot plist next to the jobs state, never in `~/Library/LaunchAgents`, and
bootstraps it under a unique label. launchd then starts the launch folder's hidden
`rig runtime accessibility --check`, or `--prompt`. The caller reads the verdict from the job's output
as soon as it is written or the job exits (`launchctl print` shows it not running after a run), then
boots the job out and deletes its plist and log. The bootout gets 10 seconds; the files are deleted
either way, and a bootout that ran over is reported as `accessibility-job-lingering`. A job that exits without a verdict, such as an older
copy without the command, is reported at once as `accessibility-unknown`. The doctor only ever runs `--check`, which reads trust and never shows a dialog.
Install runs `--prompt` only from a terminal. That calls `AXIsProcessTrustedWithOptions` with the prompt
option, which adds `rig` to the Accessibility list and offers to open System Settings, and the job
reports its trust and exits at once. It never waits for the switch: macOS caches a process's trust for
the life of the process, so a job that asked would not see the grant. Install waits instead, for up to
two minutes. It prints `switch rig on, then press Enter (or wait; checking every 3s ...)` and runs a fresh
`--check` job every 3 seconds, or at once when Enter is pressed. Each check is a new process, so it sees
the switch. Only a launch copy built from the current commit is asked; an older one may not have the
command.

Programs a job starts, such as `chrome-tabs organise`, inherit the job's responsible
process, so they need no grant of their own. `rig tools install` points the services it installs,
`rig web` among them, at the launch copy too, so every rig LaunchAgent runs the one signed build.

A tick that starts while the launch folder is being swapped can load files from two versions. The
swap is a pair of renames, so the window is short. The next tick, 15 minutes later, runs cleanly.
