# Factory machines

The three state machines every bot runs on, the events that drive them, the effects they may ask for, and the
properties that must hold for any sequence of events. [ADR 0031](../adr/0031-software-factory-is-three-state-machines.md)
records why. How they are driven and kept aligned is in [loops.md](loops.md).

## Terms

| Term | Meaning |
|:-----|:--------|
| Bot | A config row: id, trust zone, scope (repos and domain), schedule, plug-ins, effect set, policy file |
| Plug-in | A process speaking JSON on stdin and stdout in one role: collector, classifier, voter, verifier, proposer |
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
- **Classifying** correlates claims and scores them. Each cluster resolves as consensus, suppressed or ambiguous.
- **Discoursing** is entered at most once per run, and only for ambiguous clusters. It has no path back to itself or
  to Classifying, so a second round cannot be represented.
- **Gating** chooses each cluster's action: `notify`, `experiment` or `draft-pr`. `draft-pr` needs verified
  evidence (a failing test, a measured benchmark, a Diffra comparison), a bot whose effect set allows it, and room
  under the bot's open draft pull request cap.
- **Emitting** writes findings first, then any draft pull request, which names its finding. Expiry before Emitting
  writes nothing.

`brief` and `scout` are Runs too. `brief` collects open findings from the ledger, classifies them by deduplicating
and ranking, gates them with the Top-5 cap, and emits a brief. `scout` collects feeds, gates them with
`rig vault lint`, and emits staged vault notes. Neither enters Discoursing.

## Finding

One finding across runs and verdicts. The states are the bot contract's, plus `Acknowledged`, for a finding a
person agreed with but has not fixed yet.

<!-- generated:finding-machine -->
```mermaid
stateDiagram-v2
    [*] --> Open : FindingObserved
    Open --> Open : re-observed or surfaced in a brief
    Open --> Acknowledged : Verdict useful
    Open --> Rejected : Verdict not useful
    Open --> Snoozed : Verdict snooze
    Open --> AcceptedRisk : Verdict accept risk
    Open --> Resolved : NotReobserved
    Acknowledged --> Resolved : NotReobserved
    Acknowledged --> Open : re-observed with new evidence
    Snoozed --> Open : SnoozeElapsed or RevisitTriggerMet
    AcceptedRisk --> Open : RevisitTriggerMet
    Rejected --> Open : RevisitTriggerMet
    Resolved --> Open : re-observed, a regression
```
<!-- /generated:finding-machine -->

- `Verdict` events need a human actor.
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
    Healthy --> Noisy : PrecisionDropped or CalibrationRegressed
    Noisy --> Refining : RefinementStarted
    Noisy --> Quarantined : RefinementsExhausted
    Refining --> AwaitingReview : PolicyPrOpened
    Refining --> Noisy : NoWinner
    AwaitingReview --> Healthy : PolicyMerged
    AwaitingReview --> Noisy : PolicyPrClosed
    Quarantined --> Healthy : PolicyMerged or QuarantineLifted
```
<!-- /generated:policy-machine -->

- `PrecisionDropped`: over the last 20 or more verdicts, more than 10% were "not useful".
- `CalibrationRegressed`: the bot's nightly packet suite scored below its recorded baseline. This catches a model
  upgrade that changes behaviour while the policy stays the same.
- `RefinementsExhausted`: two refinements in a row found no winner.
- `PolicyMerged` and `QuarantineLifted` need a human actor. `PolicyMerged` comes from the merge of a policy pull
  request in rig.

## Effects

The closed set. The host has an executor for each, and nothing else can be asked for.

| Effect | What the host does |
|:-------|:-------------------|
| `ReadWatermark` | Compare the bot's last-seen commit, alert or ledger position with now |
| `AcquireLease`, `RenewLease`, `ReleaseLease` | Claim the target in the claim store, with a time-to-live |
| `RunCollector` | Start a collector plug-in on the target with its declared mounts |
| `Classify`, `RequestVotes` | Start the classifier, or the voters, on anonymised claims |
| `VerifyEvidence` | Run the verifier: the repo's tests, a benchmark, a Diffra comparison, `rig vault lint` |
| `EmitFinding` | Append a finding event to the ledger |
| `OpenDraftPr`, `ApplyLabel` | Push `bot/<bot>/<slug>` and open a draft pull request, or set a label |
| `PublishBrief`, `PostChat` | Store the brief and post its summary to Orca bot chat |
| `StageVaultNote` | Write a note to the vault's staging folder |
| `RunRefinement`, `RunCalibration`, `OpenPolicyPr` | Run the bounded refinement loop or the packet suite; open a pull request in rig |

Not in the set: merge, approve, mark ready, post a public comment, push to a default branch, edit a policy file.

## What may be asked for, and when

What a bot may ask for is `RunState ∩ BotConfig ∩ PolicyState`.

| Run state | Effects the state allows |
|:----------|:-------------------------|
| Prechecking | `ReadWatermark` |
| Claiming | `AcquireLease` |
| Collecting | `RunCollector`, `RenewLease` |
| Classifying | `Classify`, `RenewLease` |
| Discoursing | `RequestVotes`, `RenewLease` |
| Gating | `VerifyEvidence`, `RenewLease` |
| Emitting | `EmitFinding`, `OpenDraftPr`, `ApplyLabel`, `PublishBrief`, `PostChat`, `StageVaultNote`, `ReleaseLease` |
| Skipped, Done, Expired, Failed | none |

| Trust zone | Effects a bot's config may contain |
|:-----------|:-----------------------------------|
| Public OSS | `EmitFinding`, `OpenDraftPr`, `ApplyLabel` and the run-control effects |
| Private vault | `EmitFinding`, `PublishBrief`, `PostChat`, `StageVaultNote` and the run-control effects |

| Policy state | Removes |
|:-------------|:--------|
| Healthy | nothing |
| Noisy, Refining, AwaitingReview | `OpenDraftPr` |
| Quarantined | `OpenDraftPr`, `ApplyLabel`. Its findings stay out of the brief unless they are deterministic `P0`s |

The Policy machine itself asks only for `RunRefinement`, `RunCalibration` and `OpenPolicyPr`.

## Properties

Each property is an FsCheck test over arbitrary event sequences, and each one stops one way a bot could drift:

1. Every effect `Step` returns is in `RunState ∩ BotConfig ∩ PolicyState`.
2. A run enters Discoursing at most once.
3. A private-vault bot never asks for `OpenDraftPr` or `ApplyLabel`, and a public bot never asks for
   `PublishBrief`, `PostChat` or `StageVaultNote`.
4. No run that reached Expired asks for `EmitFinding`.
5. Replay: folding a stream that was cut short at any event, then continuing, gives the same state and effects as an
   uninterrupted run. Re-sent effects keep their idempotency keys.
6. Monotonic trust: no event with a bot or system actor grows any bot's allowed effects.
7. A `Rejected` finding reopens only on new evidence.
8. Each diagram on this page equals the one generated from the machine definitions.
