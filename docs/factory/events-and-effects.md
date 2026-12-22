# Events and effects

The vocabulary of the [work machine](machines.md). One stream, `work/<id>`, replays the item. Stand-down is a
projection of those events, not a second stream. The records live in `Rig.Core.Factory`. `rig factory plan`
stores a gather in `factory_plan`. `rig factory apply` evaluates one clip of that plan. With `factory-dry-run`
on, it prints the clip and does not call `rig factory run`. `rig factory run` writes the stream into this
machine's `rig.db`, carries out the watermark check, the lease and a finding, and stops at a harness effect.
The remaining executors are still [#514](https://github.com/rtkelly13/rig/issues/514).

## Events

The actor is who may append the event. The host refuses a human event from a bot.

| Event | Actor | Carries | When |
|:------|:------|:--------|:-----|
| `Triggered` | system | bot, target, trigger; triage also carries the author and that the shepherd has stopped | a schedule, a webhook, a label, the previous landing head merging, or a triage fallback |
| `PrecheckPassed`, `PrecheckSkipped` | system | watermark | `ReadWatermark` |
| `LeaseGranted`, `LeaseDenied` | system | lease id, reservation | the conditional update |
| `CapacityFreed` | system | which counter | a draft closed, a day rolled, or a lease released |
| `LeaseExpired` | system | lease id | the clock, with no heartbeat |
| `CollectorReturned`, `CollectorTimedOut` | system | module, claims | `RunCollector` |
| `BarrierClosed` | system | modules returned and missing | the last collector, or the timeout |
| `Resolved` | system | clusters | `Classify` |
| `VotesReturned` | system | cluster, votes | `RequestVotes` |
| `EvidenceChecked` | system | pass or fail, receipt | `VerifyEvidence` |
| `ChangeProduced` | system | diff hash, whether it adds surface, whether it touches the immutable set | `ProduceChange` |
| `ReviewReturned` | system | keep, a code fix, or a decision | `RunReview` |
| `GateObserved` | system | one fix gate, and the thread id when it is CodeRabbit | the host read the pull request |
| `Emitted` | system | finding id, pull request | the write effects |
| `EffectFailed` | system | effect key, fatal or retryable | any effect |
| `Verdict` | human | useful, not useful, snooze, accept risk | `rig web` or Orca bot chat |
| `Answer` | human | the answer, or the option chosen | `rig web` or Orca bot chat |
| `LabelledReady` | human | issue, frozen commands, test-file hash | the owner applies `ready-for-agent` |
| `QueuedToLand` | human | pull request | the owner enables auto-merge |
| `RevertAttributed` | system | reverted commit, originating pull request | a push to the default branch |
| `CalibrationScored` | system | score, baseline | `RunCalibration` |
| `RefinementCompleted` | system | winner or none | `RunRefinement` |
| `PolicyMerged` | human | policy commit | a person merges the policy pull request |
| `CategoryUnmuted`, `QuarantineLifted` | human | category or reason | a person's shell |
| `RunMissed` | system | expected window | the liveness watcher |
| `AgedOut` | system | finding id | the age clock, which a human event resets |

`FindingObserved`, a mute and a precision drop are not separate events. They are fields of `Emitted`, `Verdict`
and `CalibrationScored`, folded into the finding record and the `bot/<id>` projection.

## Effects

The closed set. The host has an executor for each, and nothing else can be asked for.

| Effect | What the host does |
|:-------|:-------------------|
| `ReadWatermark` | Compare head, check conclusions, review threads, conflict and auto-merge with the last watermark |
| `AcquireLease`, `RenewLease`, `ReleaseLease` | The lease and the cap reservation, as one conditional update |
| `RunCollector` | Ask Orca to start a collector session on the target with its declared mounts |
| `Classify`, `RequestVotes` | Ask Orca to start the classifier, or the voters, on anonymised claims |
| `ProduceChange` | Ask Orca to start a producer session in a sandbox with no GitHub credential. It returns a diff and does not push |
| `VerifyEvidence` | The host runs the frozen commands in a fresh sandbox. Fail if a hashed test file changed |
| `EmitFinding` | Record the finding. `HeldForLater` keeps an idea out of the brief for a later triage |
| `OpenDraftPr` | Open a draft from a diff `ProduceChange` returned |
| `ApplyLabel` | Set or clear one label on the leased pull request. The shepherd uses it for a dependency bot's stop-updating label |
| `CloseDraftPr` | Close one of this bot's own drafts that aged out, and release its slot |
| `PushPrBranch` | Push a diff `ProduceChange` returned onto the leased pull request, with `--force-with-lease` |
| `PublishBrief`, `PostChat` | Store the brief and post its summary to Orca bot chat |
| `StageVaultNote` | Write a note to the vault's staging folder |
| `RunResearch` | Ask Orca to start the monthly research session. The packet is data |
| `RunReview` | Ask Orca to start a review on a harness other than the one that produced the diff. The packet is data |
| `MarkReady` | The author moves the draft out of draft. Once, after the review has returned |
| `ResolveThread` | Resolve one CodeRabbit thread at the head the fix just pushed |
| `RunRefinement`, `RunCalibration`, `OpenPolicyPr` | Replay the packet suite, or open a policy pull request in rig |

Not in the set: merge, approve, a public comment, push to a default branch, edit a policy file. `MarkReady` is
the author's, once. The shepherd does not ask for it. `ResolveThread` names a CodeRabbit thread.

The idempotency key is `work/<id>:<sequence>:<index>`, the index being the effect's position in that `Step`'s
list. Replay keeps the index. The host records the key, so a retry does not run the effect again.

## What a state may ask for

What a bot may ask for is the row below, intersected with its config, minus whatever stand-down has removed.

| State | Effects `Step` may return while the item is in it |
|:------|:---------------------------------------------------|
| Queued | `ReadWatermark`, `AcquireLease`, `EmitFinding` |
| Parked | none |
| Held | `RunCollector`, `RunResearch`, `ApplyLabel`, `RenewLease`, `ReleaseLease` |
| Judged | `Classify`, `RequestVotes`, `ApplyLabel`, `RunRefinement`, `EmitFinding`, `PublishBrief`, `PostChat`, `StageVaultNote`, `ReleaseLease`, `RenewLease` |
| Changing | `ProduceChange`, `ApplyLabel`, `EmitFinding`, `ReleaseLease`, `RenewLease` |
| Checking | `VerifyEvidence`, `OpenDraftPr`, `PushPrBranch`, `ApplyLabel`, `CloseDraftPr`, `EmitFinding`, `OpenPolicyPr`, `RunReview`, `MarkReady`, `ResolveThread`, `ReleaseLease`, `RenewLease` |
| Waiting, Asking, Skipped, Dropped, Closed, Failed, Expired | none |

A write is the transition out of Judged, Changing or Checking. Waiting and Asking have already released the
lease. `PushPrBranch` and `OpenDraftPr` are returned from Checking and must name a diff `ProduceChange` already
returned. A refinement item's config lists `OpenPolicyPr` and not `ProduceChange`.

| Trust zone | Config may contain |
|:-----------|:-------------------|
| Public OSS | `EmitFinding`, `OpenDraftPr`, `CloseDraftPr`, `PushPrBranch`, `ApplyLabel`, `ProduceChange`, `OpenPolicyPr`, and the control effects |
| Private vault | `EmitFinding`, `PublishBrief`, `PostChat`, `StageVaultNote`, and the control effects |

| Stand-down | Removes |
|:-----------|:--------|
| Clear | nothing |
| Narrowed | `ProduceChange`, `OpenDraftPr`, `PushPrBranch` |
| Quarantined | those, plus `ApplyLabel` |

`OpenPolicyPr` is a public write, so only a public-zone bot may have it. A private-vault bot's refinement ends
in a local report.
