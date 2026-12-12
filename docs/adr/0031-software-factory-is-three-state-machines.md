# ADR 0031: The Software Factory Is Three Event-Sourced State Machines

- **Status:** Proposed
- **Applies to:** `Rig.Core.Bots`, `rig bots`, the bot fleet's config and ledger
- **Related:** the bot fleet proposed in [rtkelly13/rig#512](https://github.com/rtkelly13/rig/pull/512) (ADRs 0029
  and 0030 there); [target-architecture.md](../target-architecture.md); [factory/](../factory/README.md)

## Context

The fleet proposes eight bots across two trust zones (public OSS specialists and a private vault zone), a quorum
review pipeline, a daily Top-5 brief, human feedback, and a refinement loop that improves a bot's policy. Each piece
was designed on its own. Their rules (one discourse round, no merging, no vault access in the public zone, never
editing your own policy) live in prompts, a contract document and scattered thresholds, so nothing stops a new bot,
a new module or a refinement from quietly breaking them, and every bot added is one more thing to keep aligned.

pi, the coding agent, stays small by keeping one irreducible loop and making everything else a plug-in. The factory
needs the same: one loop every bot runs, with the rules built into the loop rather than into each bot.

## Decision

1. **The factory is three state machines, each a pure function** `Step(state, event) → (state, effects)`:
   - **Run**: one bot working one target, from trigger to emitted findings. Every bot, including `brief` and
     `scout`, is a Run with different plug-ins.
   - **Finding**: one finding's life across runs, keyed by its stable `finding_id`, through human verdicts.
   - **Policy**: one bot's trust, from healthy through noisy and refinement to a policy pull request.
2. **Machines talk only through an append-only event ledger.** No bot messages another bot. A machine's state is the
   fold of its stream's events, so a crash at any point resumes by replay.
3. **Effects are a closed set.** Merge, approve, mark-ready, public comments and editing a policy file are not in it,
   so no state, bot or plug-in can produce them. Adding an effect needs a new ADR.
4. **What a bot may do is an intersection:** the effects its Run state allows, its own config, and what its Policy
   state still permits. Automatic events can only narrow that set; only a human-merged pull request widens it.
5. **A bot is a config row**, not code: its trust zone, scope, schedule, plug-ins and effect set.
6. **The machine definitions are data in code.** The diagrams in [machines.md](../factory/machines.md) are generated
   from them and a test fails when they differ.
7. **Some events need a human actor:** verdicts on findings, a merged policy and lifting a quarantine. The host
   refuses them from a bot identity.

## Consequences

- Nothing here is built yet. [#514](https://github.com/rtkelly13/rig/issues/514) tracks the machines, and #512's
  code moves onto them once it lands.
- rig is public, so a policy pull request is a public write. Only public-zone bots open one; a private-vault bot's
  refinement ends in a local report.
- The fleet's invariants become properties of `Step`, checked by FsCheck over arbitrary event sequences, rather than
  sentences in prompts.
- `rig bots doctor` checks the config rows against the machines (desired → observed → plan → apply) as well as
  against live Orca automations.
- Refinement never writes a policy file. `PromoteCanary` in #512 changes from writing the file to opening a pull
  request.
- Findings need stable identity across runs: #512's per-run cluster IDs (`C001`) give way to `finding_id`.
- Leases need a time-to-live and heartbeats, so a crashed worker's claim expires and another worker can take it.
- Hosts (`rig bots run`, a dev-linux daemon, an ECS task, a Cloudflare Durable Object) differ only in how they carry
  out effects. The machines stay free of reflection and I/O, so the same code can be compiled to WebAssembly later.
