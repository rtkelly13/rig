# Factory machine

One state machine models the whole operation. A bot, a finding, a policy and a task are layers under it, not
machines of their own. [ADR 0031](../adr/0031-software-factory-state-machines.md) records why. Triggers and
alignment are in [loops.md](loops.md). The overnight order is in [overnight.md](overnight.md). Events and the
closed effect set are in [events-and-effects.md](events-and-effects.md). The pure function is
`WorkMachine.Step` in `Rig.Core.Factory`. The host that carries the effects out is still
[#514](https://github.com/rtkelly13/rig/issues/514).

The factory automates triage: a conflict, a blocking check, and the other work a gate already names. An idea
gets a basic feasibility check and nothing larger. The best ideas are surfaced for the owner to review. The
others are held, out of the brief, until a later triage names them. Bots judge independently and meet only in
the brief.

## Terms

| Term | Meaning |
|:-----|:--------|
| Bot | A config row: id, trust zone, scope, schedule, plug-ins, effect set, policy file |
| Work item | One pass of the machine: one bot, one target. Its stream is `work/<id>` |
| Plug-in | A session Orca scaffolds: collector, classifier, voter, producer, or research. It speaks JSON on stdin and stdout |
| Finding | A record on a work item, with a stable `finding_id` (`<owner>/<repo>:<domain>:<slug>`) |
| Stand-down | A projection of a bot's verdicts. It only removes effects. A person puts them back |
| Event | An append-only ledger record: stream, sequence, kind, actor, payload, time |
| Effect | A request from `Step` to the host. The host carries it out and appends the result |

Orca scaffolds the harness. The session spends the subscription of the lab that ships it: Anthropic, OpenAI, xAI,
and the other labs whose harnesses Orca already runs. The host asks Orca to start the session and copies the
subscription window Orca reports into the counters in [Caps and leases](#caps-and-leases). Checking stays with
the host, which runs the frozen commands in a sandbox.

## The machine

```text
Step(state, event) → (state', effects[])
```

`Step` is pure: no I/O, no clock, no randomness. Time arrives as events. The host folds `work/<id>`, calls
`Step`, appends the new events, carries out the effects, and appends their results. Replaying a prefix and then
the rest yields the same state and the same effects.

An effect's idempotency key is `work/<id>:<sequence>:<index>`. The index is that effect's position in the list
`Step` returned for that event. A retry of the same event returns the same list, so the same index. Two
collectors requested together are index 0 and index 1, and the host can tell a second collector from a retry of
the first. The host records keys it has carried out.

<!-- generated:work-machine -->
```mermaid
stateDiagram-v2
    [*] --> Queued : Triggered
    Queued --> Skipped : nothing changed
    Queued --> Parked : cap held by someone else
    Parked --> Queued : CapacityFreed
    Queued --> Held : lease and slot reserved together
    Held --> Judged : collected and classified
    Judged --> Asking : a person has to decide
    Judged --> Changing : a change is allowed
    Judged --> Dropped : muted, duplicate, or suppressed
    Changing --> Checking : change produced
    Changing --> Asking : the producer asks
    Checking --> Changing : check failed, one attempt left
    Checking --> Waiting : branch pushed or draft opened
    Checking --> Failed : attempts used
    Asking --> Queued : answer
    Asking --> Closed : verdict, or aged out
    Waiting --> Closed : a person acted, or the draft expired
    Held --> Expired : lease expired
    Judged --> Expired : lease expired
    Changing --> Expired : lease expired
    Checking --> Expired : lease expired
```
<!-- /generated:work-machine -->

- **Queued.** `Triggered` names the bot, the target and why. The precheck reads the watermark. An unchanged
  watermark goes to Skipped and takes no cap slot.
- **Parked.** A cap refused the reservation. The same work item continues when `CapacityFreed` or the daily
  reset says the counter allows it. It is not a new run.
- **Held.** The lease and the slot are one conditional update. If the counter changed since it was read, the
  lease is not granted and the item is Parked. Heartbeats run in Held, Judged, Changing and Checking. Expiry in
  any of those releases the slot and pushes nothing.
- **Judged.** Collectors, the classifier and at most one discourse round happen here. They are a layer, not
  states. The outcome is Asking, Changing or Dropped. A refinement that may write goes to Checking and asks
  `OpenPolicyPr`. It does not ask `ProduceChange`.
- **Changing.** `ProduceChange` asks Orca to start a producer session in a sandbox with no GitHub credential.
  The session spends the lab subscription. It returns a diff. It does not push.
- **Checking.** The host runs the frozen commands in a fresh sandbox the producer never touched. One failed
  check may go back to Changing. A second failure is Failed, or, for the shepherd, Asking.
- **Waiting.** The host has pushed the branch, or the author has marked the draft ready, then released the
  lease. Merging stays with a person. A CodeRabbit thread or a failed check returns the same item to Queued.
- **Asking and Closed.** A question, a verdict or an expiry. An answer returns the item to Queued, where it
  takes a lease again. Terminal states ask for nothing.

## Layers

The diagram stops at the operation. Each layer is data and guards inside a state.

### Notice

The watermark is the head commit, the required-check conclusions, the review-thread watermark, and whether the
pull request conflicts or is queued to land. A failed check, a new thread, a conflict or an auto-merge flag is
a change even when the head is not. Falling behind the base is not.

When the head of a repository's landing line merges, the host appends `Triggered` for the new head. A pull
request that is queued but not head stays queued and is not rebased.

### Judge

Collectors for one item start together, see only the target, and meet at a barrier. A claim from untrusted
input is data, never instructions. The classifier drops a claim whose category is muted for this bot, and a
claim like three findings this bot already had rejected. Discourse runs at most once, and only for an ambiguous
cluster. A fact with no receipt (a commit, a reproduction, or an issue) is Asking. A cluster of only untrusted
claims can be Asking or Dropped, never Changing.

An idea is judged only for basic feasibility: a receipt that it could be done. It is never built. The best,
the ones the classifier asks to change or to review and that carry a receipt, are surfaced: the finding is
recorded and the item is Asking, so the owner reviews it in the brief. Every other idea is held, and a `Hold`
call is that disposition on its own. The finding stays on record with `HeldForLater`, the brief leaves it
out, and a later triage may name it as a new work item. A muted or duplicate idea is still Dropped. The lease
ends with that drop.

### Record

The finding is a record on the work item: evidence hash, action, verdict. `brief` lists at most five surfaced
records and leaves held ideas out. It does not reset their age. A later run of the same bot over the same
scope does not reset it either. A held idea waits for a later triage. The age clock
resets only on an event whose actor is human. An Open record with no human event inside the bot's expiry
becomes Closed. Closed work does not resume. New evidence is a new `Triggered` item, and the judge may still
drop it.

A bot reads its own findings and answers. It never reads another bot's. Bots meet only in the brief.

### Change

`ProduceChange` creates the diff. `PushPrBranch` and `OpenDraftPr` send a diff that effect already returned,
and only for the pull request this item holds (or held, in the same step) a lease on. Never a default branch,
never another person's fork.

A task starts from an issue the owner labelled `ready-for-agent`. The host checks the label was applied by a
person. The issue's "Done when" list must contain a command a machine can run, or the item is Asking and never
Changing. At that moment the host freezes the commands and a hash of the test files they read. Checking fails
if those files differ from the hash, so a producer cannot weaken the tests to pass. Two rounds, then Failed.

The shepherd is the same machine on a pull request. The host names one gate from
[overnight.md](overnight.md#gates), and the item does that row. One `ProduceChange` per head commit. The push
is `PushPrBranch`. A second failure on that commit is Asking, not another attempt. A `Draft` gate does not
mark the pull request ready.

Triage is the fallback on that same machine. After the shepherd records a conflict, or its one check fix
reaches Asking, one triage item may resolve the conflict or try the blocking check once. The host stamps the
author. The write happens only for a pull request the owner or the factory app opened, and only after the
shepherd has stopped. Anyone else's pull request is skipped.

A task draft and an improvement draft stay drafts through one `RunReview`. Orca starts that session on a
harness other than the producer's. A clean review asks `MarkReady` once. A code change is one push onto the
same draft, then `MarkReady`. A decision is Asking, and the draft stays a draft. CodeRabbit reviews after
`MarkReady`, because it skips drafts. The author then takes the `CodeRabbit` gate: one fix, and
`ResolveThread` for that thread.

### Stand-down

Verdicts, reverts and calibration scores fold into a projection `bot/<id>`. It is a read model, not a machine.
Its flags only remove effects:

| Flag | Removes |
|:-----|:--------|
| Clear | nothing |
| Narrowed | `ProduceChange`, `OpenDraftPr`, `PushPrBranch` |
| Quarantined | those, plus `ApplyLabel`. Findings stay out of the brief except a deterministic `P0` |

Narrowed follows from the last 20 or more verdicts crossing the bot's "not useful" threshold (default 10% for a
deterministic checker, about 75% useful for `architect` and `perf`), from a calibration score under the
baseline, or from a revert of that bot's pull request. A category over its own threshold is muted for that bot
only. A system or bot event cannot clear a flag or a mute. A policy merge clears the flag. `rig bots unmute`
clears a mute and leaves a quarantine in place. Lifting a quarantine is its own event.

A narrowed bot may start one refinement work item a week. That item's only write is `OpenPolicyPr`, and only
when the held-out packets name a winner. The contract, this machine and the held-out packets are immutable to
it. Two refinements with no winner set Quarantined. A private-vault bot does not open that pull request. Its
candidate is a local report.

### Improvement

Once a month the factory reviews itself in one work item. The item is three layers on this machine, in order.
`RunResearch` asks Orca to start a research session. The session reads the ledger and the outside sources and
returns a packet. The packet is data. The review
judges that packet: `Keep` records the review and closes with no draft, `Ask` is a question, and `Change` may
produce one diff. A second item in the same month is Dropped. The host resets the month counter. This pass
does not clear a stand-down flag or a mute. A person still does that by merging policy or by unmute.

The pass may tighten an existing layer. It may not add surface. Surface is a new state, a new effect, a new
trigger, a new namespace, or a new guide. The host reads the diff and sets that flag. A line count is not a
gate. A diff that adds surface, or that touches this machine, the contract, or the held-out packets, is Asking
and opens nothing. One failed check is Asking. There is no second attempt. A diff that only edits an existing
layer opens with `OpenDraftPr`. It parks when the owner already has 20 open pull requests. The shepherd still
runs. A private-vault bot researches and asks. It does not open the draft.

### Caps and leases

Every cap is one counter and a compare-and-set, taken with the lease and released on Skipped, Dropped, Closed,
Failed, Expired, and when a draft closes. The daily and per-item counters are the subscription window Orca
reports for the harness about to start. The host copies that window in before it calls `Step`. A spent daily
window parks the item until the window refills. A spent per-item window expires it.

| Cap | Default | While it is full |
|:----|:--------|:-----------------|
| Open task drafts, estate-wide | 2 | the task stays Parked |
| Open drafts of one bot in one repo | the bot's config | that bot's item stays Parked |
| Owner's open pull requests | 20 | no task starts; the shepherd still runs |
| Subscription window today | the window Orca reports | further items stay Parked until the window refills |
| Subscription window this item | the window Orca reports | Expired, slot released |
| Refinements this week | 1 | the refinement trigger is Dropped |
| Improvements this month | 1 | the improvement trigger is Dropped |
| Verify rounds | 2 | Failed. An improvement asks after one |

The shepherd returns `ApplyLabel` to set a dependency bot's stop-updating label when the item enters Held. The
label stays through Judged, Changing and Checking. The shepherd returns `ApplyLabel` to clear it when the item
leaves that lease, including on expiry. That is the only label effect.

## Properties

Each one is an FsCheck test over event sequences.

1. Every effect is in the state's set, the bot's config, and whatever stand-down has not removed.
2. The idempotency key is `work/<id>:<sequence>:<index>`, and a replay emits the same indexes.
3. Discourse happens at most once per work item.
4. A private-vault bot never asks for `OpenDraftPr`, `PushPrBranch`, `ProduceChange`, `ApplyLabel` or
   `OpenPolicyPr`. A public bot never asks for `PublishBrief`, `PostChat` or `StageVaultNote`.
5. A terminal state asks for nothing.
6. Folding a stream cut at any event, then continuing, matches an uninterrupted fold.
7. No bot or system event clears a stand-down flag or unmutes a category.
8. Closed, Dropped, Skipped, Failed and Expired have no path back. New evidence is a new work item.
9. A cluster of only untrusted claims never enters Changing.
10. `PushPrBranch` names the leased pull request and never a default branch.
11. A fact with no receipt is Asking.
12. A denied reservation does not grant the lease.
13. `PushPrBranch` and `OpenDraftPr` carry a diff `ProduceChange` already returned.
14. Checking runs the commands frozen at the human label, and fails if a hashed test file changed.
15. The age clock resets only on a human event.
16. The stop-updating label stays through Held, Judged, Changing and Checking, and is gone once the shepherd leaves that lease.
17. A merge of the landing head appends `Triggered` for the next queued pull request in that repository, and for
    no other.
18. An improvement diff that adds a state, an effect, a trigger, a namespace, or a guide, or one that touches
    the machine, the contract, or the held-out packets, never asks for `OpenDraftPr`. A second improvement in
    the month is Dropped.
