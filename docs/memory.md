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

## History

The `memory-sample` job runs `rig memory record` on every tick. Each sample stores the machine figures, the
OS version and the largest `recorded_families` families in `rig.db` (migration `005_memory_samples`).
It also stores as many of the busiest families by CPU that are not already among them. Samples older than
`retention_days` are pruned. `history` averages each local day and lists every OS version seen that day,
so the day of an upgrade shows both. A second line names the busiest families by CPU.

Process trees and pressure need macOS. On other platforms, each process is its own instance and pressure
is unknown.

## CPU

Each sample stores cumulative counters (migration `006_cpu_samples`):

- the machine's CPU ticks (user, system, idle, nice) and its swap and compressor page counts
- each process's CPU time so far

A sample's rate is the difference from the previous stored sample. Nothing sleeps and reads again, so a
sample costs one reading.

- **Interval.** Measured on the awake clock (`mach_absolute_time`), which stops during sleep. A gap that
  includes a lid-closed night is not averaged into the rate.
- **Per process.** Each process is diffed against its own previous reading, keyed by pid and start time,
  so a reused pid is a new process. A process that started since the previous sample counts in full.
- **Families.** A family's CPU is the sum of its processes' diffs. Family totals are never diffed
  directly, because one drops whenever a process exits.
- **No rate.** There is none for the first sample, after a reboot (the awake clock restarts), or after a
  gap of more than an hour.

`report` shows the machine's CPU since the last recorded sample, split into user and kernel, and each
family's cores. `kernel_task`'s compressor and swap work shows only in the kernel share, because its
own process cannot be read. Off macOS there are no machine ticks; families still get CPU, measured
against the wall clock.

`chrome-tabs relieve` reads the swap-out counts of the last stored samples plus one fresh reading, and
treats 1500 MB or more a minute as distress (see `docs/desktop-manager/chrome-tabs-uia.md`). The same
rules apply: a pair with no interval gives no rate, and no rate is never distress.

## Telemetry

After storing a sample, `record` sends it to the local collector (`rig otel-stack`, OTLP/HTTP on
`127.0.0.1:4318`, scope `rig.memory`) as metrics and one log record:

| Metric | What |
|---|---|
| `system.memory.limit`, `system.memory.usage{state}` | installed, free and compressed bytes |
| `system.paging.usage{state}` | swap used and free |
| `system.cpu.utilization{state}` | user, system and idle share since the previous sample |
| `system.paging.operations{direction}` | pages swapped in and out since the previous sample (delta sum) |
| `rig.memory.compressor.operations{direction}` | pages compressed and decompressed since the previous sample (delta sum) |
| `rig.memory.pressure{level}`, `rig.memory.measured` | the pressure level and the measured footprint |
| `rig.family.memory.footprint{family}`, `rig.family.processes{family}`, `rig.family.cpu.utilization{family}` | each recorded family |
| `rig.sampler.duration`, `rig.sampler.cpu_time` | what the sample cost: wall time, and the process's CPU including startup |

The log record carries the one-line summary, with its headline figures as attributes.

The send has a 2-second timeout. A collector that is down or refuses the batch costs a note on the
output line and never fails the job. `--no-otel` stores the sample without sending it.
