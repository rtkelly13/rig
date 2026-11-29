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

Repointing `current` doesn't stop a run in progress. The repo's own code resolves
to the old copy's real path, which stays on disk as the previous copy. A library
the run first imports after the switch is found through `current`, so it comes
from the new copy.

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

- **A stable signature.** `rig runtime signing-setup`, run once, creates a self-signed certificate
  called `rig local code signing` in the login keychain. The key is usable only by `codesign`. It then
  trusts that certificate for code signing and nothing else. macOS asks for your password in a dialog.
  From then on every install signs the copy's `rig` with that certificate and the fixed identifier
  `dev.rtkelly.rig`, so the requirement stays the same from build to build. The command checks this
  by signing a throwaway file. Never recreate the certificate: its hash is part of the requirement,
  so a new certificate means granting again. With no trusted identity, install still works. It says
  the build is ad-hoc signed and goes on. The first signature may make macOS ask whether `codesign`
  may use the key: click **Always Allow**. Plain Allow lets one signature through, and every later
  install then waits on the same dialog until `codesign` times out after 60 seconds. Setup signs a
  second time to show the answer stuck.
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
that starts any other `rig`. After installing, grant Accessibility once to the `rig` in the launch
folder. Install prints a hint, because a tick never asks.

`rig runtime accessibility` says whether that `rig` is trusted and names the binary. It cannot ask
from the terminal, since macOS credits a terminal's children to the terminal. So it writes a one-shot
plist next to the jobs state, never in `~/Library/LaunchAgents`, and bootstraps it. launchd then
starts the launch folder's `rig runtime accessibility --check`, and the command reads the verdict
from the job's output and boots the job out. `--request` runs `--prompt` the same way. That calls
`AXIsProcessTrustedWithOptions` with the prompt option, which adds `rig` to the Accessibility list
and offers to open System Settings, then waits up to two minutes for the switch. Exit 0 means
trusted.

Programs a job starts, such as `chrome-tabs organise`, inherit the job's responsible
process, so they need no grant of their own. `rig web` stays on `current` because it needs no grant.

A tick that starts while the launch folder is being swapped can load files from two versions. The
swap is a pair of renames, so the window is short. The next tick, 15 minutes later, runs cleanly.
