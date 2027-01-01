# Memory

`rig memory` shows where the machine's memory goes and keeps a history of it, so a regression can be
seen, for example after an OS upgrade. It only reports. It never closes or kills anything.

```bash
rig memory report                 # pressure, compressor, swap, then families largest first, then findings
rig memory report --instances     # each family's instances and the children each one runs
rig memory history --days 30      # one line per day of recorded samples
rig memory capture --family Orca  # write raw snapshot, Orca diagnostics, and macOS footprint/vmmap files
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
- **family budget**: a family rule with optional `budget_gb` and/or `budget_percent` (tighter limit governs)
  reached or exceeded its budget.

## History and automatic captures

The `memory-sample` job runs `rig memory record` on every tick. Each sample stores the machine figures, the
OS version and the largest `recorded_families` families in `rig.db` (migration `005_memory_samples`).
Samples older than `retention_days` are pruned. `history` averages each local day and lists every OS
version seen that day, so the day of an upgrade shows both.

When `rig memory record` sees a `family_budget` finding, it writes a rate-limited diagnostic bundle under
`<appData>/diagnostics/memory/<timestamp>-<family>/` respecting `capture.cooldown_hours` per family and
keeping the latest `capture.max_retained_bundles` folders (`snapshot.json`, `orca-diagnostics.json` when
capturing Orca, and raw macOS `footprint-<pid>.txt` / `vmmap-<pid>.txt` for the top `capture.top_processes`
processes).

Process trees and pressure need macOS. On other platforms, each process is its own instance and pressure
is unknown.
