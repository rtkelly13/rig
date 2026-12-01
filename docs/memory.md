# Memory

`rig memory` shows where the machine's memory goes and keeps a history of it, so a regression can be
seen, for example after an OS upgrade. It only reports. It never closes or kills anything.

```bash
rig memory report               # pressure, compressor, swap, then families largest first, then findings
rig memory report --instances   # each family's instances and the children each one runs
rig memory history --days 30    # one line per day of recorded samples
```

## Families

Each process belongs to a **family**. The rules in [`config/memory.json`](../config/memory.json) decide which
one. They are built into rig and checked strictly when loaded.

1. The nearest process at or above it that an **owner rule** matches, such as Claude Code or Chrome.
2. Otherwise, the nearest process inside an **app bundle**, named after the outermost `.app`.
3. Otherwise, a **child rule**, such as an MCP server. Child rules name a child but never own one. A child
   process with nothing above it is reported as an orphan.
4. Otherwise, the topmost process in its chain.

An **instance** is one owning process together with everything under it: one agent session, or one browser.
A Chrome helper counts toward its Chrome, and an MCP server counts toward the session that started it.

On macOS, footprint is the kernel's physical footprint, which is what Activity Monitor shows as Memory. It
includes compressed and swapped pages. Other platforms report each process's working set instead, so their
reports and history are not comparable with a Mac's. Processes belonging to other users cannot be read. The report counts them
but does not size them.

## Findings

`report` exits 1 when it has findings:

- **pressure**: the kernel reports warning or critical.
- **swap**: swap in use is at or above `swap_used_gb`.
- **orphans**: child processes are running with no owner above them.
- **repeated child**: at least `repeated_child_instances` instances of one family each run their own copy
  of the same named child. A typical case is one MCP server per agent session.
- **builds**: a family runs at least `builds` builds side by side. A build is identified by its app bundle,
  else the version in its path, else its path. Old sessions still running on an older CLI version show up
  here.

## Build gate

Many agent sessions starting builds at once can push an 8 GB machine into swap until it freezes. The build
gate stops that by giving builds a fixed number of slots. Each agent harness runs a pre-tool-call hook
(`build-gate.mjs`) before every shell command, and the hook asks the `rig web` host
(`POST /api/gate/build`). The host owns the queue, so separate agent processes share one lock.

- **What counts.** A command is a build when one of its shell segments starts with a `heavy_commands`
  pattern from `config/build-gate.json`, once leading `VAR=value` assignments and `wrappers` such as
  `nice` or `uv run` are removed. So `cd x && dotnet test` is a build; `grep 'dotnet build' docs` is not.
  Every other command passes at once.
- **What takes a slot.** A running build process (`build_processes`; a build's own children count with
  it, and lingering MSBuild nodes and compiler servers do not), or a grant from the last `grace_seconds`.
  The hook cannot say when its build ends, so the host derives that from the process list. A grant ends
  early once a build process appears that was not running when it was granted, so a build is not counted
  twice. A command whose work before its build outlasts `grace_seconds` (a slow `git pull; dotnet build`)
  runs that build without a slot; raise `grace_seconds` if that matters on a machine.
- **Waiting.** While every slot is taken, or memory pressure is critical, the hook asks again every five
  seconds and keeps its place in the queue. A waiter that stops asking for 20 seconds loses its place.
  After ten minutes the hook blocks the command, with a reason that names what holds the slots.
- **Slots per machine.** `build_slots` in `config/build-gate.json` is the default (1). A machine overrides
  it with `tools.gate.build_slots` in `~/.workspace/config.json`. `GET /api/gate` shows what holds the
  slots now.
- **Fails open.** If the host is not running, does not have the route yet, or answers slowly, the command
  runs.

| Harness | Wired by | Mechanism |
|---|---|---|
| Claude Code | `rig devenv claude` | `hooks.PreToolUse` on `Bash` in `~/.claude/settings.json` |
| Codex | `rig devenv codex` | `PreToolUse` on `Bash` in `~/.codex/hooks.json`; Codex runs it only once you approve the new hook |
| Antigravity | `rig devenv agy` | the `rig-build-gate` entry in `~/.gemini/config/hooks.json`, `PreToolUse` on `run_command` |
| OpenCode | `rig devenv opencode` | the `plugins/rig-build-gate.js` plugin, whose `execute.before` imports the script |

Each of those commands takes `--check`, which changes nothing and exits 1 when the harness is set up on the machine
and its gate is not wired and current; a harness whose folder is absent passes. `rig doctor` runs all four and counts
each failure. Orca rewrites the Codex and Antigravity hooks files, so this is where a dropped gate shows up; rerun the
named command to put it back. `rig runtime install` and `rollback` rerun all four from the new copy, so the
script stays current with the installed rig. "Installed" means wired in the file, not trusted:
Codex skips a hook nobody has approved, and keys approvals by the hook's position, so a gate re-added after an
Orca rewrite may need approving again in the Codex TUI.

`pnpm run build` and `npm test` are gated, but no process pattern recognises what they run, so their slot is
held only for `grace_seconds`: they are staggered rather than serialised.

A process counts as a running build when its executable is the build tool (`build_processes`), not when a
build command merely appears in its arguments, so an agent session whose prompt mentions `pytest` does not
take a slot.

## History

The `memory-sample` job runs `rig memory record` on every tick. Each sample stores the machine figures, the
OS version and the largest `recorded_families` families in `rig.db` (migration `005_memory_samples`).
Samples older than `retention_days` are pruned. `history` averages each local day and lists every OS
version seen that day, so the day of an upgrade shows both.

Process trees and pressure need macOS. On other platforms, memory reports treat each process as its own
instance and pressure is unknown. The build gate still sees each process's parent and arguments there: rig
reads them from `/proc` on Linux and from the kernel on Windows.
