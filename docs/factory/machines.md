# Factory machines

The state machines every bot runs on and the properties that must hold for any sequence of events.
[ADR 0031](../adr/0031-software-factory-state-machines.md) records why. How they are driven and kept aligned is in [loops.md](loops.md); the fourth machine, Task, and the
overnight lane are in [overnight.md](overnight.md). Events, effects and what each state may ask for are in
[events-and-effects.md](events-and-effects.md). This is the proposed design and none of it is built yet;
[#514](https://github.com/rtkelly13/rig/issues/514) tracks the work.

The factory's main output is not code. It is triaged findings and questions for a person, raised by bots that
judge independently and meet only in the brief.

## Terms

| Term | Meaning |
|:-----|:--------|
| Bot | A config row: id, trust zone, scope (repos and domain), schedule, plug-ins, effect set, policy file |
| Plug-in | A process speaking JSON on stdin and stdout in one role: collector, classifier, voter, verifier, proposer, implementer |
| Untrusted input | Text a person outside the estate can write: issue and pull request bodies, comments, fork diffs, feeds, web pages |
| Question | A finding whose action is `ask`: the bot cannot decide without a person, and says exactly what it needs |
| Run | One execution of the Run machine: one bot, one target (`repo@ref`, the ledger, or a feed) |
| Finding | A durable record with a stable `finding_id` (`<owner>/<repo>:<domain>:<slug>`) |
| Event | An append-only ledger record: stream, sequence, kind, actor, payload, idempotency key, time |
| Effect | A request from `Step` to the host. The host carries it out and reports the result as an event |

## The core

```text
Step(state, event) → (state', effects[])
```

`Step` is pure: no I/O, no clock, no randomness. Time arrives as events (`LeaseExpired`, `SnoozeElapsed`). Each
effect carries an idempotency key (stream id plus sequence number), so the host can retry it after a crash
without doing it twice. A host loop is: fold the stream to get the state, take the next event, call `Step`, append
the new events, carry out the effects, and append their results.

Facts from outside reach `Step` only as event payloads. `Triggered` carries a snapshot of the bot's budgets: its
open draft pull requests in this repo and its tokens left today. The lease key is bot plus repo, so only one run
per bot touches a repo at a time and the per-repo cap is exact. The daily token budget can be overrun by at most
the number of concurrent runs times the per-run cap. Counters that span runs live in the bot's `policy/<bot>`
stream, which a run updates by appending events to it.

## Run

One bot over one target. Collectors run blind and in parallel, a barrier waits for all of them or a timeout, and
only then are claims compared.

<!-- generated:run-machine -->
```mermaid
stateDiagram-v2
    [*] --> Prechecking : Triggered
    Prechecking --> Skipped : PrecheckSkipped
    Prechecking --> Claiming : PrecheckPassed
    Claiming --> Skipped : LeaseDenied
    Claiming --> Leased : LeaseGranted
    state Leased {
        [*] --> Collecting
        Collecting --> Emitting : barrier closed, no claims
        Collecting --> Classifying : barrier closed
        Classifying --> Gating : Resolved, none ambiguous
        Classifying --> Discoursing : Resolved, some ambiguous
        Discoursing --> Gating : all votes returned
        Gating --> Emitting : all evidence checked
        Emitting --> [*] : Emitted
    }
    Leased --> Done : Completed
    Leased --> Expired : LeaseExpired
    Leased --> Failed : fatal EffectFailed
    Skipped --> [*]
    Done --> [*]
    Expired --> [*]
    Failed --> [*]
```
<!-- /generated:run-machine -->

- **Prechecking** spends nothing: it compares the bot's watermark with git or ledger state. An unchanged target skips.
- **Collecting** marks each claim trusted or untrusted by its inputs. A collector that reads untrusted input gets it
  as a data field, never as instructions, and runs with no shell, no credentials and no network writes; `doctor`
  checks its plug-in spec.
- **Classifying** correlates claims and scores them. Each cluster resolves as consensus, suppressed or ambiguous.
  Before that, a claim is suppressed when its category is muted for the bot, or when the classifier finds it like
  three or more findings the bot had rejected.
- **Discoursing** is entered at most once per run, and only for ambiguous clusters. It has no path back to itself or
  to Classifying, so a second round cannot be represented. Each cluster leaves as consensus, split or suppressed.
  A split cluster can only become an `experiment` (its settling experiment), never a `draft-pr`.
- **Gating** chooses each cluster's action: `notify`, `ask`, `experiment` or `draft-pr`. `draft-pr` needs verified
  evidence (a failing test, a measured benchmark, a Diffra comparison), a bot whose effect set allows it, and room
  under the bot's open draft pull request cap. A `notify` that states a fact about the world ("already fixed",
  "duplicate of", "safe to close") needs a receipt too: a commit, a reproduction run or a linked issue. Without one
  it becomes an `ask`. A cluster supported only by untrusted claims can be `notify` or `ask`, nothing that writes.
- **Emitting** writes findings first, then any draft pull request, which names its finding. It also closes the
  bot's own draft pull requests that have had no human activity for the bot's expiry period, which frees the cap.
  Expiry of the lease before Emitting writes nothing.

`brief` and `scout` are Runs too. `brief` collects open findings from the ledger, classifies them by deduplicating
and ranking, gates them with the Top-5 cap, and emits a brief. `scout` collects feeds, gates them with
`rig vault lint`, and emits staged vault notes. Neither enters Discoursing.

## Finding

One finding across runs and verdicts. The states are the bot contract's, plus `Acknowledged`, for a finding a
person agreed with but has not fixed yet, `Answered`, for a question a person has answered, and `Expired`.

<!-- generated:finding-machine -->
```mermaid
stateDiagram-v2
    [*] --> Open : FindingObserved
    Open --> Open : re-observed or surfaced in a brief
    Open --> Acknowledged : Verdict useful
    Open --> Rejected : Verdict not useful
    Open --> Snoozed : Verdict snooze
    Open --> AcceptedRisk : Verdict accept risk
    Open --> Answered : Answer
    Open --> Resolved : NotReobserved
    Open --> Expired : AgedOut
    Acknowledged --> Resolved : NotReobserved
    Acknowledged --> Open : re-observed with new evidence
    Answered --> Resolved : NotReobserved
    Answered --> Open : re-observed with new evidence
    Snoozed --> Open : SnoozeElapsed or RevisitTriggerMet
    AcceptedRisk --> Open : RevisitTriggerMet
    Rejected --> Open : RevisitTriggerMet
    Expired --> Open : re-observed with new evidence
    Resolved --> Open : re-observed, a regression
```
<!-- /generated:finding-machine -->

- `Verdict` and `Answer` events need a human actor.
- A question names what would settle it: a choice between options, a fact only the owner knows, or permission for
  an experiment. Its answer goes into the asking bot's next run as input; a bot may read its own findings, never
  another bot's.
- `brief` ranks unanswered questions above notifications of the same severity: they are the work only a person can
  do.
- `AgedOut`: an `Open` finding that has not been surfaced, re-observed or answered within its bot's expiry period
  leaves the queue. It counts as neither useful nor not useful.
- `NotReobserved` is emitted by a later run of the same bot over the same scope at a newer commit.
- `RevisitTriggerMet` must carry an evidence hash different from the one recorded at the verdict. Without new
  evidence, a rejected finding stays rejected.
- `brief` only considers `Open` findings. Rejections and usefulness verdicts count towards the reporting bot's
  precision.

## Policy

One bot's standing. It narrows what the bot may do when its output gets worse, and only a person widens it again.

<!-- generated:policy-machine -->
```mermaid
stateDiagram-v2
    [*] --> Healthy
    Healthy --> Healthy : PolicyMerged
    Healthy --> Healthy : CategoryMuted
    Healthy --> Noisy : PrecisionDropped, CalibrationRegressed or RevertAttributed
    Noisy --> Refining : RefinementStarted
    Noisy --> Quarantined : RefinementsExhausted
    Noisy --> Healthy : PolicyMerged
    Refining --> AwaitingReview : PolicyPrOpened
    Refining --> Noisy : RefinementCompleted, no winner
    Refining --> Healthy : PolicyMerged
    AwaitingReview --> Healthy : PolicyMerged
    AwaitingReview --> Noisy : PolicyPrClosed
    Quarantined --> Healthy : PolicyMerged or QuarantineLifted
```
<!-- /generated:policy-machine -->

- `PrecisionDropped`: over the last 20 or more verdicts, more than the bot's threshold were "not useful". The
  default is 10%, Tricorder's bar for deterministic analysers. Judgement-heavy bots (`architect`, `perf`) need a
  looser one: mature LLM review bots aim for about 75% useful.
- `CategoryMuted`: precision is also tallied per category. A category over the threshold is muted for that bot
  automatically, so one bad pattern stops without the whole bot turning `Noisy`. Only a person unmutes it.
- `RevertAttributed`: a revert of a change that came from one of the bot's pull requests counts as "not useful"
  and moves a `Healthy` bot straight to `Noisy`.
- `CalibrationRegressed`: the bot's nightly packet suite scored below its recorded baseline. This catches a model
  upgrade that changes behaviour while the policy stays the same.
- `RefinementsExhausted`: two refinements in a row found no winner.
- `PolicyMerged` and `QuarantineLifted` need a human actor. `PolicyMerged` comes from the merge of any change to
  the bot's policy file in rig, whether a person or a refinement wrote it. A merge while refining discards the
  refinement's result.
- The numbers above, and the brief's five items, are defaults in each bot's config row, not constants in the
  machine.

## Properties

The allowed sets named below are tabled in [events-and-effects.md](events-and-effects.md#what-may-be-asked-for-and-when).
Each property is an FsCheck test over arbitrary event sequences, and each one stops one way a bot could drift:

1. Every effect a Run's `Step` returns is in `RunState ∩ BotConfig ∩ PolicyState`, and every effect the Policy
   machine returns is in its state's row.
2. A run enters Discoursing at most once.
3. A private-vault bot, or its Policy machine, never asks for `OpenDraftPr`, `PushPrBranch`, `RunTask`,
   `ApplyLabel` or `OpenPolicyPr`, and a public bot never asks for `PublishBrief`, `PostChat` or `StageVaultNote`.
4. No run that reached Expired asks for `EmitFinding`.
5. Replay: folding a stream that was cut short at any event, then continuing, gives the same state and effects as an
   uninterrupted run. Re-sent effects keep their idempotency keys.
6. Monotonic trust: no event with a bot or system actor grows any bot's allowed effects or unmutes a category.
7. A `Rejected` finding reopens only on new evidence.
8. A cluster supported only by untrusted claims never leads to `OpenDraftPr`, `PushPrBranch` or `RunTask`.
9. `PushPrBranch` names the pull request the run holds a lease on, and never a default branch. A rebase is pushed
   only for the pull request at the head of its repository's landing line.
10. A fact-stating `notify` without a receipt is emitted as an `ask`.
11. The Task machine properties in [overnight.md](overnight.md) hold.
12. Each diagram in `docs/factory/` equals the one generated from the machine definitions.
