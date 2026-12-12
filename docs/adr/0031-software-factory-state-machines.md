# ADR 0031: The Software Factory Is Event-Sourced State Machines That Triage and Ask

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

The owner's limit is review, not implementation: more than a hundred open pull requests across personal and work
repositories. Agent-written code adds to that queue. What helps is independent bots that triage, keep existing pull
requests landable, and turn what they cannot decide into precise questions.

## Decision

1. **The factory is four state machines, each a pure function** `Step(state, event) → (state, effects)`:
   - **Run**: one bot working one target, from trigger to emitted findings. Every bot, including `brief`, `scout`
     and the pull request shepherd, is a Run with different plug-ins.
   - **Finding**: one finding's life across runs, keyed by its stable `finding_id`, through human verdicts. A
     finding can be a question, which a person answers.
   - **Policy**: one bot's trust, from healthy through noisy and refinement to a policy pull request.
   - **Task**: one issue a person marked ready, implemented in a sandbox and checked by commands frozen when it was
     marked, ending in at most one draft pull request. Capped, and only started while the review queue is short.
     [overnight.md](../factory/overnight.md) sets the order: shepherd first, findings second, tasks last.
2. **Machines talk only through an append-only event ledger.** No bot messages another bot. A machine's state is the
   fold of its stream's events, so a crash at any point resumes by replay.
3. **Effects are a closed set.** Merge, approve, mark-ready, public comments and editing a policy file are not in it,
   so no state, bot or plug-in can produce them. Adding an effect needs a new ADR.
4. **What a bot may do is an intersection:** the effects its Run state allows, its own config, and what its Policy
   state still permits. Automatic events can only narrow that set; only a human-merged pull request widens it.
5. **A bot is a config row**, not code: its trust zone, scope, schedule, plug-ins and effect set.
6. **The machine definitions are data in code.** The diagrams in [factory/](../factory/README.md) are generated
   from them and a test fails when they differ.
7. **Some events need a human actor:** verdicts on findings, answers to questions, marking a task ready, a merged
   policy, unmuting a category and lifting a quarantine. The host refuses them from a bot identity.
8. **Bots judge independently and meet only in the brief.** A bot reads its own findings and answers, never
   another bot's. Untrusted input (issue text, comments, fork diffs, feeds) can raise a finding or a question but
   never lead to a write.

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
- Pushing to a pull request's own branch (`PushPrBranch`) and running an implementer (`RunTask`) join the effect
  set, for public-zone bots only, under a lease and a budget. Merge and mark-ready stay out.
- Drafts and findings expire when nobody looks at them, so the queue cannot grow without limit.
- Precision thresholds are per bot, and categories can be muted on their own. A revert of a bot's change counts
  against it.
- The first host is the two Linux boxes, which have the capacity; no new machine is needed.
- Hosts (`rig bots run`, a dev-linux daemon, an ECS task, a Cloudflare Durable Object) differ only in how they carry
  out effects. The machines stay free of reflection and I/O, so the same code can be compiled to WebAssembly later.
