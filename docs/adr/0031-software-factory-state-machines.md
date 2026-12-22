# ADR 0031: The Software Factory Is One Event-Sourced State Machine That Triages and Asks

- **Status:** Proposed
- **Applies to:** `Rig.Core.Factory`, `rig bots`, the bot fleet's config and ledger
- **Related:** the bot fleet proposed in [rtkelly13/rig#512](https://github.com/rtkelly13/rig/pull/512) (ADRs 0029
  and 0030 there); [target-architecture.md](../target-architecture.md); [factory/](../factory/README.md)

## Context

The fleet proposes eight bots across two trust zones (public OSS specialists and a private vault zone), a quorum
review pipeline, a daily Top-5 brief, human feedback, and a refinement loop that improves a bot's policy. Each piece
was designed on its own. Their rules (one discourse round, no merging, no vault access in the public zone, never
editing your own policy) live in prompts, a contract document and scattered thresholds, so nothing stops a new bot,
a new module or a refinement from quietly breaking them, and every bot added is one more thing to keep aligned.

The work design stays small: one loop, and everything else a plug-in. One machine models the operation.
Findings, stand-down, the shepherd and tasks are layers under its states, so a new bot is a config row and a
plug-in rather than a new machine to keep aligned. Orca scaffolds each harness. A plug-in session spends the
subscription of the lab that ships that harness.

The owner's limit is review, not implementation: more than a hundred open pull requests across personal and work
repositories. Agent-written code adds to that queue. What helps is independent bots that triage, keep existing pull
requests landable, and turn what they cannot decide into precise questions. An idea gets a basic feasibility
check. The best are surfaced for review. The others are held for a later triage, and none of them is built.

## Decision

1. **The factory is one state machine,** a pure function `Step(state, event) → (state, effects)`. One work item is
   one bot over one target, from trigger to a question, a draft, or a drop. `brief`, `scout`, the shepherd, a
   refinement and a task are that machine with different triggers and plug-ins.
   [overnight.md](../factory/overnight.md) sets the order when several items are waiting: shepherd first, findings
   second, tasks last.
2. **The layers are records and guards, not further machines.** A finding is a record on the work item. Stand-down
   is a projection that only removes effects. The producer, the frozen checks and the caps sit inside Changing,
   Checking and the lease. A crash resumes by replaying `work/<id>`.
3. **Effects are a closed set.** Merge, approve, mark-ready, public comments and editing a policy file are not in it,
   so no state, bot or plug-in can produce them. Adding an effect needs a new ADR. `ProduceChange` creates a diff.
   `PushPrBranch` and `OpenDraftPr` only send a diff that effect already returned.
4. **What a bot may do is an intersection:** the effects its state allows, its own config, and whatever stand-down
   has not removed. Automatic events can only narrow that set. Only a person puts an effect back, by merging a
   policy change or by unmuting a category.
5. **A bot is a config row**, not code: its trust zone, scope, schedule, plug-ins and effect set.
6. **The machine definitions are data in code.** The diagrams in [factory/](../factory/README.md) are generated
   from them and a test fails when they differ.
7. **Some events need a human actor:** verdicts on findings, answers to questions, marking a task ready, a merged
   policy, unmuting a category and lifting a quarantine. The host refuses them from a bot identity.
8. **Bots judge independently and meet only in the brief.** A bot reads its own findings and answers, never
   another bot's. Untrusted input (issue text, comments, fork diffs, feeds) can raise a finding or a question but
   never lead to a write.

## Consequences

- `WorkMachine.Step` in `Rig.Core.Factory` is the pure function. [#514](https://github.com/rtkelly13/rig/issues/514)
  tracks the host that carries effects out, and #512's code moves onto this machine once it lands.
- Once a month one improvement item researches, reviews, and may open one draft that adds no surface. A line
  count is not the gate. It does not grade itself: a person merges the draft, and the pass cannot clear stand-down.
- rig is public, so a policy pull request is a public write. Only public-zone bots open one; a private-vault bot's
  refinement ends in a local report.
- The fleet's invariants become properties of the one `Step`, checked by FsCheck over arbitrary event sequences,
  rather than sentences in prompts.
- `rig bots doctor` checks the config rows against the machine (desired → observed → plan → apply) as well as
  against live Orca automations.
- Refinement never writes a policy file. `PromoteCanary` in #512 changes from writing the file to opening a pull
  request.
- Findings need stable identity across runs: #512's per-run cluster IDs (`C001`) give way to `finding_id`.
- Leases need a time-to-live and heartbeats, so a crashed worker's claim expires and another worker can take it.
- `ProduceChange`, `PushPrBranch` and `OpenDraftPr` are in the effect set for public-zone bots only, under a lease
  and a budget. Orca scaffolds the harness, and the session spends the lab subscription. The producer holds no
  GitHub credential. The host copies the subscription window Orca reports into the counters `Step` already checks.
  A spent daily window parks the item. A spent per-item window expires it. A draft stays a draft through one
  review on another harness. The author then marks it ready, once. CodeRabbit reviews after that, and the author
  actions those comments. A fix evaluates one gate. After the shepherd stops on a conflict or a blocking check,
  triage may take one more pass, and only when the owner or the factory app opened the pull request. Merge and
  approval stay out.
- Drafts and findings expire when nobody looks at them, so the queue cannot grow without limit.
- Precision thresholds are per bot, and categories can be muted on their own. A revert of a bot's change counts
  against it.
- The first host is the two Linux boxes, which have the capacity; no new machine is needed.
- Hosts (`rig bots run`, a dev-linux daemon, an ECS task, a Cloudflare Durable Object) differ only in how they carry
  out effects. `Step` stays free of reflection and I/O, so the same code can be compiled to WebAssembly later.
