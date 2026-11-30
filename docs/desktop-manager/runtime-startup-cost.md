# Startup cost of the background copy: JIT, ReadyToRun and NativeAOT

The tick agent starts a fresh `rig` for the coordinator and for every job it runs, every 15 minutes. This page
is why `runtime install` publishes that copy ReadyToRun: it records what ReadyToRun and NativeAOT save against
plain JIT, what they cost to build, and what breaks. The evaluation was measured on 2026-11-29 from `main` at
e5992634.

**Decision: ReadyToRun.** `RuntimeManager` publishes `rig` with `-r <host RID> --self-contained false
-p:PublishReadyToRun=true`, still framework-dependent, and signs it as before. When that publish fails, it
publishes plain IL and prints why, because a slower `rig` beats no install. The Paket sidecar stays plain IL:
the tick never runs it. ReadyToRun takes about 0.3–0.4 s of CPU off a calm tick, for one publish flag and no
code changes.

**NativeAOT is rejected.** It would save about 1 s a tick against JIT (0.6 s against ReadyToRun), but every command crashes at exit until rig's
reflection JSON is replaced, and about 100 call sites would need to be made trim-safe first (see below).

## ReadyToRun as installed

Measured from the implementation's own publish (the `RuntimeManager` arguments, run in a scratch copy of the
commit, with a scratch `XDG_DATA_HOME`; the live install was not touched):

- **Publish:** 53 s, peak tree RSS 450 MB (`crossgen2` 337 MB), 211 MB folder. The sidecar adds 10 s.
- **Checks:** `chrome-tabs organise --help`, `jobs run --help`, `jobs install --help` and the sidecar's
  `--check` all pass.
- **Per command (CPU seconds, median of 7):** startup 0.09, relieve 0.09, organise dry run 1.50, otel status
  0.19, `memory record` 0.12.
- **Calm tick:** about 2.0 s of CPU, against 2.3 s on JIT. Organise's share varies by a tenth of a second
  between runs, because most of it is osascript and the network.

## How it was measured

- **Machine:** an 8 GB Apple-silicon Mac, with other agents running, under memory pressure throughout
  (free memory 29–46%).
- **Builds:** three publishes of the same commit into a scratch folder. JIT is `dotnet publish -c Release`,
  as install does it. ReadyToRun adds `-r osx-arm64 --self-contained false -p:PublishReadyToRun=true`.
  NativeAOT adds `-r osx-arm64 -p:PublishAot=true` (warnings not fatal).
- **Build memory:** the RSS of the whole process tree, polled every second, because `ilc` is a grandchild
  of `dotnet` and `/usr/bin/time` alone misses it.
- **Command cost:** `/usr/bin/time -l` on the command each tick job runs, median of 7, pointed at a scratch
  `XDG_DATA_HOME`:
  - Relief ran with `--start-percent 1` so that it could not close a tab.
  - Organise ran as `--dry-run --wait-minutes 0`.
  - The otel row is `collector status`, not the job's `ensure`.

## Build cost

| | JIT | ReadyToRun | NativeAOT |
|---|---|---|---|
| Publish wall time (projects already built) | 58 s | 34 s | 239 s (130 s rebuilt) |
| Peak tree RSS | 1.16 GB (VBCSCompiler) | 0.78 GB | 1.30–1.41 GB (`ilc` alone 1.16–1.32 GB) |
| Output folder | 734 MB (every RID's natives) | 201 MB | 437 MB (55 MB `rig` + natives + dSYM) |

None of them pushed free memory below 29%. NativeAOT is the heaviest, but this Mac can build it.
ReadyToRun's smaller folder comes mostly from publishing for one RID, not from ReadyToRun itself: the JIT
copy carries Playwright and SkiaSharp natives for every platform.

## Run cost per command (CPU seconds, user plus system, median of 7)

| Command (job) | JIT | ReadyToRun | NativeAOT, reflection JSON on |
|---|---|---|---|
| startup only (`jobs --help`) | 0.14 | 0.09 | 0.04 |
| `chrome-tabs relieve` (chrome-relieve), calm | 0.14 | 0.09 | 0.04 |
| `chrome-tabs organise --dry-run` (chrome-organise) | 1.55 | 1.39 | 1.01 |
| `otel-stack collector status` (otel-collector) | 0.26 | 0.19 | 0.14 |
| `memory record` (memory-sample) | 0.19 | 0.12 | fails, see below |
| `jobs status` | 0.18 | 0.10 | 0.05 |

Peak RSS per process: 73–93 MB on JIT, 86–107 MB on ReadyToRun (bigger images are mapped), and 62–70 MB on
NativeAOT.

Organise's cost is mostly its osascript snapshots (about 330 ms each, three per run) and the GitHub lookup.
These run in child processes and over the network, so no compilation mode removes them.

**A calm tick:** the coordinator plus relieve, organise, otel-collector and memory-sample. Recent ticks run
3 to 5 jobs.

| | JIT | ReadyToRun | NativeAOT (if every command worked) |
|---|---|---|---|
| CPU per tick | 2.3 s | 1.9 s (−18%) | about 1.3 s (−44%) |
| CPU per day (96 ticks) | 3.7 min | 3.0 min | about 2.1 min |

## What breaks under NativeAOT

**As published, every command crashes on the way out.** NativeAOT turns reflection-based
`System.Text.Json` off. The trace writer (`TraceFileWriter.WriteLocked`) serialises by reflection when the
process ends, so every command exits 134 after doing its work. Turning reflection back on with
`-p:JsonSerializerIsReflectionEnabledByDefault=true` makes most commands match JIT output exactly:
- `jobs --help` and `jobs status`
- relieve and organise
- `otel-stack collector status`
- `status`
- `runtime doctor`
- `web --help`

**`memory record` and `memory report` still fail.** The trimmer removed `MemoryRules`' constructor, which
JSON needs to deserialise it.

**Warnings.** A clean NativeAOT publish on CI's arm64 Mac (`macos-latest`) succeeded in 341 s from a cold
checkout and produced the same 55 MB `rig`. It logs 356 trim and AOT warnings, 200 of them distinct by
source line. That is about 100 call sites, because IL2026 and IL3050 come in pairs. By project:

- **Rig.Core (69) and Rig.Cli (52):** `JsonSerializer.Serialize/Deserialize<T>` and `JsonArray.Add<T>`
  with no `JsonTypeInfo`, plus `JsonStringEnumConverter`. Each one needs a source-generated
  `JsonSerializerContext` entry. Rig has one context today.
- **Rig.Web (74):** minimal-API `MapGet`, `MapPost` and `MapMethods` with reflection-bound delegates. The
  request delegate generator would cover these. The background copy never serves the web app, but it ships
  in the same binary.
- **Playwright (5) and `Program.cs`:** `Assembly.Location` (IL3000), which is empty in a single-file
  native binary, plus Playwright's own trim warnings, reported once for the package.

**Signing.** A NativeAOT `rig` is one Mach-O, so it can be signed the same way, with the identity and
`dev.rtkelly.rig`. The Accessibility grant is tied to the designated requirement, and that would stay the
same.

## What NativeAOT would still take

- Move every reflection-JSON call to a source-generated context, and make the records it reads
  constructor-bindable.
- Turn on the request delegate generator for Rig.Web, or keep Rig.Web out of the background binary.
- Replace `Assembly.Location` with `AppContext.BaseDirectory`.
- Gate CI on zero IL warnings, so that new code stays trim-safe.

On top of ReadyToRun, all that work buys about a minute of CPU a day on this Mac. Re-measure if the tick ever
runs many more rig processes, or if `rig` becomes the PATH command that people run constantly.
