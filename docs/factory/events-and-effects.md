# Events and effects

The vocabulary of the [work machine](machines.md). One stream, `work/<id>`, replays the item. Stand-down is a
projection of those events, not a second stream. Nothing here is built yet.

## Events

The actor is who may append the event. The host refuses a human event from a bot.

| Event | Actor | Carries | When |
|:------|:------|:--------|:-----|
| `Triggered` | system | bot, target, trigger | a schedule, a webhook, a label, or the previous landing head merging |
| `PrecheckPassed`, `PrecheckSkipped` | system | watermark | `ReadWatermark` |
| `LeaseGranted`, `LeaseDenied` | system | lease id, reservation | the conditional update |
| `CapacityFreed` | system | which counter | a draft closed, a day rolled, or a lease released |
| `LeaseExpired` | system | lease id | the clock, with no heartbeat |
| `CollectorReturned`, `CollectorTimedOut` | system | module, claims | `RunCollector` |
| `BarrierClosed` | system | modules returned and missing | the last collector, or the timeout |
| `Resolved` | system | clusters | `Classify` |
| `VotesReturned` | system | cluster, votes | `RequestVotes` |
| `EvidenceChecked` | system | pass or fail, receipt | `VerifyEvidence` |
| `ChangeProduced` | system | diff hash | `ProduceChange` |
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
| `RunCollector` | Start a collector on the target with its declared mounts |
| `Classify`, `RequestVotes` | Start the classifier, or the voters, on anonymised claims |
| `ProduceChange` | Run a producer in a sandbox with no push credentials. It returns a diff and does not push |
| `VerifyEvidence` | Run the frozen commands in a fresh sandbox. Fail if a hashed test file changed |
| `EmitFinding` | Record the finding on this work item |
| `OpenDraftPr` | Open a draft from a diff `ProduceChange` returned |
| `ApplyLabel` | Set or clear one label on the leased pull request. The shepherd uses it for a dependency bot's stop-updating label |
| `CloseDraftPr` | Close one of this bot's own drafts that aged out, and release its slot |
| `PushPrBranch` | Push a diff `ProduceChange` returned onto the leased pull request, with `--force-with-lease` |
| `ResolveThread` | Resolve a review thread from an allowlisted automated reviewer on the leased non-fork pull request, citing the commit `PushPrBranch` pushed (`rig gh threads resolve --sha`). Never resolves a human or fork thread |
| `PublishBrief`, `PostChat` | Store the brief and post its summary to Orca bot chat |
| `StageVaultNote` | Write a note to the vault's staging folder |
| `RunRefinement`, `RunCalibration`, `OpenPolicyPr` | Replay the packet suite, or open a policy pull request in rig |

Not in the set: merge, approve, mark ready, general public comments, resolving a human or non-allowlisted review thread, push to a default branch, edit a policy file.

The idempotency key is `work/<id>:<sequence>:<index>`, the index being the effect's position in that `Step`'s
list. Replay keeps the index. The host records the key, so a retry does not run the effect again.

## What a state may ask for

What a bot may ask for is the row below, intersected with its config, minus whatever stand-down has removed.

| State | Effects `Step` may return while the item is in it |
|:------|:---------------------------------------------------|
| Queued | `ReadWatermark`, `AcquireLease` |
| Parked | none |
| Held | `RunCollector`, `ApplyLabel`, `RenewLease`, `ReleaseLease`, `RunCalibration` |
| Judged | `Classify`, `RequestVotes`, `EmitFinding`, `PublishBrief`, `PostChat`, `StageVaultNote`, `ReleaseLease`, `RenewLease` |
| Changing | `ProduceChange`, `ApplyLabel`, `EmitFinding`, `ReleaseLease`, `RenewLease`, `RunRefinement` |
| Checking | `VerifyEvidence`, `OpenDraftPr`, `PushPrBranch`, `ResolveThread`, `ApplyLabel`, `EmitFinding`, `OpenPolicyPr`, `ReleaseLease`, `RenewLease` |
| Waiting | `CloseDraftPr` |
| Asking, Skipped, Dropped, Closed, Failed, Expired | none |

A write is the transition out of Judged, Changing or Checking, except `CloseDraftPr`, which runs when a
Waiting bot-owned draft ages out. Waiting and Asking have already released the lease. `PushPrBranch` and
`OpenDraftPr` are returned from Checking and must name a diff `ProduceChange` already returned. `ResolveThread`
is returned only alongside `PushPrBranch`, only for a thread from an allowlisted reviewer bot on a non-fork
pull request, and must cite that push's commit. A refinement item's config lists `OpenPolicyPr` and not
`ProduceChange`.

| Trust zone | Config may contain |
|:-----------|:-------------------|
| Public OSS | `EmitFinding`, `OpenDraftPr`, `CloseDraftPr`, `PushPrBranch`, `ResolveThread`, `ApplyLabel`, `ProduceChange`, `OpenPolicyPr`, and the control effects |
| Private vault | `EmitFinding`, `PublishBrief`, `PostChat`, `StageVaultNote`, and the control effects |

| Stand-down | Removes |
|:-----------|:--------|
| Clear | nothing |
| Narrowed | `ProduceChange`, `OpenDraftPr`, `PushPrBranch`, `ResolveThread` |
| Quarantined | those, plus `ApplyLabel` |

`OpenPolicyPr` is a public write, so only a public-zone bot may have it. A private-vault bot's refinement ends
in a local report.
