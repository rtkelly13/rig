# Startup cost of the background copy: JIT, ReadyToRun and NativeAOT

The tick agent starts a fresh `rig` for the coordinator and for every job it runs, every 15 minutes. That
copy is published framework-dependent and JIT-compiled (`RuntimeManager.Publish`). This page records what
ReadyToRun or NativeAOT would save, what they would cost to build, and what breaks. It was measured on
2026-11-29 from `main` at e5992634.

**Recommendation.** Leave the copy on JIT for now and don't adopt NativeAOT: it saves about a minute and
a half of CPU a day, and rig would first need about 100 call sites made trim-safe. ReadyToRun is the cheap
option if tick CPU matters later: one publish flag, and about 0.4 s less CPU per calm tick.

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

## What adopting either would take

- **ReadyToRun:** pass `-r <rid> --self-contained false -p:PublishReadyToRun=true` to the `rig` publish in
  `RuntimeManager`, with the RID chosen per platform. Then re-check that the Paket sidecar still finds
  `rig.deps.json` natives, and that the signed requirement still matches. Nothing in rig's code changes.
- **NativeAOT:**
  - Move every reflection-JSON call to a source-generated context, and make the records it reads
    constructor-bindable.
  - Turn on the request delegate generator for Rig.Web, or keep Rig.Web out of the background binary.
  - Replace `Assembly.Location` with `AppContext.BaseDirectory`.
  - Gate CI on zero IL warnings, so that new code stays trim-safe.

  All that work buys about a minute and a half of CPU a day on this Mac. Re-measure if the tick ever runs
  many more rig processes, or if `rig` becomes the PATH command that people run constantly.
