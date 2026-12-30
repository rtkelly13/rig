# Factory machine

One state machine models the whole operation. A bot, a finding, a policy and a task are layers under it, not
machines of their own. [ADR 0031](../adr/0031-software-factory-state-machines.md) records why. Triggers and
alignment are in [loops.md](loops.md). The overnight order is in [overnight.md](overnight.md). Events and the
closed effect set are in [events-and-effects.md](events-and-effects.md). Nothing here is built yet;
[#514](https://github.com/rtkelly13/rig/issues/514) tracks the work.

The factory's main output is triaged findings and questions. Bots judge independently and meet only in the brief.

## Terms

| Term | Meaning |
|:-----|:--------|
| Bot | A config row: id, trust zone, scope, schedule, plug-ins, effect set, policy file |
| Work item | One pass of the machine: one bot, one target. Its stream is `work/<id>` |
| Plug-in | A process speaking JSON on stdin and stdout: collector, classifier, voter, verifier, producer |
| Finding | A record on a work item, with a stable `finding_id` (`<owner>/<repo>:<domain>:<slug>`) |
| Stand-down | A projection of a bot's verdicts. It only removes effects. A person puts them back |
| Event | An append-only ledger record: stream, sequence, kind, actor, payload, time |
| Effect | A request from `Step` to the host. The host carries it out and appends the result |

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
    Asking --> Closed : verdict, answer, or aged out
    Waiting --> Closed : a person acted, or the draft expired
    Held --> Expired : lease expired
    Judged --> Expired : lease expired
    Changing --> Expired : lease expired
    Checking --> Expired : lease expired
```
<!-- /generated:work-machine -->

- **Queued.** `Triggered` names the bot, the target and why. The precheck reads the watermark. An unchanged
  watermark goes to Skipped and spends nothing.
- **Parked.** A cap refused the reservation. The same work item continues when `CapacityFreed` or the daily
  reset says the counter allows it. It is not a new run.
- **Held.** The lease and the slot are one conditional update. If the counter changed since it was read, the
  lease is not granted and the item is Parked. Heartbeats run in Held, Judged, Changing and Checking. Expiry in
  any of those releases the slot and pushes nothing.
- **Judged.** Collectors, the classifier and at most one discourse round happen here. They are a layer, not
  states. The outcome is Asking, Changing or Dropped.
- **Changing.** `ProduceChange` runs a producer plug-in in a sandbox with no push credentials and no GitHub
  token. It returns a diff. It does not push.
- **Checking.** The host runs the frozen checks in a fresh sandbox the producer never touched. One failed check
  may go back to Changing. A second failure is Failed, or, for the shepherd, Asking.
- **Waiting.** The host has pushed the branch or opened the draft, then released the lease. Merging stays with
  a person.
- **Asking and Closed.** A question, a verdict or an expiry. Terminal states ask for nothing.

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

### Record

The finding is a record on the work item: evidence hash, action, verdict. `brief` lists Open records and does
not reset their age. A later run of the same bot over the same scope does not reset it either. The age clock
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

The shepherd is the same machine on a pull request. One `ProduceChange` per head commit. The push is
`PushPrBranch`. On an owner or bot pull request (never a fork), review threads from allowlisted automated
reviewers (such as CodeRabbit and Codex) may enter Changing and finish with `PushPrBranch` plus `ResolveThread`
citing the fix commit; disputed comments, design calls, and all human or external threads go to Asking. A second
failure on that commit is Asking, not another attempt.

### Stand-down

Verdicts, reverts and calibration scores fold into a projection `bot/<id>`. It is a read model, not a machine.
Its flags only remove effects:

| Flag | Removes |
|:-----|:--------|
| Clear | nothing |
| Narrowed | `ProduceChange`, `OpenDraftPr`, `PushPrBranch`, `ResolveThread` |
| Quarantined | those, plus `ApplyLabel`. Findings stay out of the brief except a deterministic `P0` |

Narrowed follows from the last 20 or more verdicts crossing the bot's "not useful" threshold (default 10% for a
deterministic checker, about 75% useful for `architect` and `perf`), from a calibration score under the
baseline, or from a revert of that bot's pull request. A category over its own threshold is muted for that bot
only. A system or bot event cannot clear a flag or a mute. A person does, by merging a policy change or by
`rig bots unmute`.

A narrowed bot may start one refinement work item a week. That item's only write is `OpenPolicyPr`, and only
when the held-out packets name a winner. The contract, this machine and the held-out packets are immutable to
it. Two refinements with no winner set Quarantined. A private-vault bot does not open that pull request. Its
candidate is a local report.

### Caps and leases

Every cap is one counter and a compare-and-set, taken with the lease and released on Skipped, Dropped, Closed,
Failed, Expired, and when a draft closes.

| Cap | Default | While it is full |
|:----|:--------|:-----------------|
| Open task drafts, estate-wide | 2 | the task stays Parked |
| Open drafts of one bot in one repo | the bot's config | that bot's item stays Parked |
| Owner's open pull requests | 20 | no task starts; the shepherd still runs |
| Tokens today | the bot's config | further items stay Parked until the next day |
| Tokens this item | the bot's config | Expired, slot released |
| Refinements this week | 1 | the refinement trigger is Dropped |
| Verify rounds | 2 | Failed |

The shepherd returns `ApplyLabel` to set a dependency bot's stop-updating label when the item enters Held, and
returns `ApplyLabel` to clear it when the item leaves Held, Changing or Checking, including on expiry. That is
the only label effect.

## Properties

Each one is an FsCheck test over event sequences.

1. Every effect is in the state's set, the bot's config, and whatever stand-down has not removed.
2. The idempotency key is `work/<id>:<sequence>:<index>`, and a replay emits the same indexes.
3. Discourse happens at most once per work item.
4. A private-vault bot never asks for `OpenDraftPr`, `PushPrBranch`, `ResolveThread`, `ProduceChange`,
   `ApplyLabel` or `OpenPolicyPr`. A public bot never asks for `PublishBrief`, `PostChat` or `StageVaultNote`.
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
16. The stop-updating label is gone once the shepherd leaves Held, Changing and Checking.
17. A merge of the landing head appends `Triggered` for the next queued pull request in that repository, and for
    no other.
18. `ResolveThread` names a thread from an allowlisted automated reviewer on the leased non-fork pull request,
    pairs with `PushPrBranch`, and cites that push's commit.
