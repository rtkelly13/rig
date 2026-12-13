# Events and effects

The vocabulary of the [factory machines](machines.md): every event, who may append it, every effect the host can
carry out, and which effects each state, trust zone and Policy state allows. This is the proposed design; nothing
here is built yet.

## Events

The actor is who may append the event: the host carrying out an effect (system), a bot's own run (bot), or a
person (human). The host refuses a human event from any other identity.

| Event | Stream | Actor | Carries | Answers |
|:------|:-------|:------|:--------|:--------|
| `Triggered` | run | system | bot, target, trigger, budget snapshot | an Orca automation or webhook |
| `PrecheckPassed`, `PrecheckSkipped` | run | system | watermark, reason | `ReadWatermark` |
| `LeaseGranted`, `LeaseDenied`, `LeaseExpired` | run | system | lease id, time-to-live | `AcquireLease`, `RenewLease` |
| `CollectorReturned`, `CollectorTimedOut` | run | system | module, claims | `RunCollector` |
| `BarrierClosed` | run | system | modules returned and missing | the last collector, or the timeout |
| `Resolved` | run | system | clusters: consensus, suppressed, ambiguous | `Classify` |
| `VotesReturned` | run | system | cluster, votes | `RequestVotes` |
| `EvidenceChecked` | run | system | cluster, pass or fail, evidence | `VerifyEvidence` |
| `Emitted`, `Completed` | run | system | finding ids, draft pull request refs | the Emitting effects |
| `EffectFailed` | any | system | effect key, fatal or retryable | any effect |
| `FindingObserved` | finding | bot | evidence hash, run, policy and preferences commits | `EmitFinding` |
| `NotReobserved` | finding | bot | commit | `EmitFinding` from a later run |
| `FindingSurfaced` | finding | bot | brief id | `PublishBrief` |
| `Verdict` | finding | human | useful, not useful, snooze until, accept risk | `rig web` or Orca bot chat |
| `Answer` | finding | human | the answer, or the option chosen | `rig web` or Orca bot chat |
| `RevisitTriggerMet`, `SnoozeElapsed`, `AgedOut` | finding | system | new evidence hash | a watcher on the revisit trigger, or the clock |
| `PrecisionDropped` | policy | system | rejection rate, sample size | tallying verdicts |
| `CategoryMuted` | policy | system or human | category, rejection rate | tallying verdicts, or `rig bots mute` |
| `CategoryUnmuted` | policy | human | category | `rig bots unmute` |
| `RevertAttributed` | policy | system | reverted commit, originating pull request | a GitHub push webhook |
| `RunMissed` | policy | system | expected window, last trigger | the liveness watcher ([loops.md](loops.md)) |
| `CalibrationScored`, `CalibrationRegressed` | policy | system | score, baseline | `RunCalibration` |
| `RefinementStarted`, `RefinementCompleted` | policy | system | winner or none, ledger entries | `RunRefinement` |
| `PolicyPrOpened`, `PolicyPrClosed` | policy | system | pull request url | `OpenPolicyPr`, a GitHub webhook |
| `PolicyMerged` | policy | human | policy commit | a GitHub merge webhook |
| `QuarantineLifted` | policy | human | reason | `rig bots` from a person's shell |
| `BudgetSpent` | policy | bot | tokens, draft pull requests | any effect that spends |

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
| `CloseDraftPr` | Close one of the bot's own `bot/<bot>/*` draft pull requests that has aged out |
| `PushPrBranch` | Push a rebase or a fix to the head branch of the one open pull request the run holds a lease on, with `--force-with-lease`. Never a default branch, never another person's fork |
| `RunTask` | Start the implementer plug-in in a sandbox with a worktree and no push credentials ([overnight.md](overnight.md)) |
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
| Emitting | `EmitFinding`, `OpenDraftPr`, `CloseDraftPr`, `PushPrBranch`, `ApplyLabel`, `PublishBrief`, `PostChat`, `StageVaultNote`, `ReleaseLease` |
| Skipped, Done, Expired, Failed | none |

| Trust zone | Effects a bot's config may contain |
|:-----------|:-----------------------------------|
| Public OSS | `EmitFinding`, `OpenDraftPr`, `CloseDraftPr`, `PushPrBranch`, `ApplyLabel`, `RunTask` and the run-control effects |
| Private vault | `EmitFinding`, `PublishBrief`, `PostChat`, `StageVaultNote` and the run-control effects |

| Policy state | Removes |
|:-------------|:--------|
| Healthy | nothing |
| Noisy, Refining, AwaitingReview | `OpenDraftPr`, `PushPrBranch`, `RunTask` |
| Quarantined | `OpenDraftPr`, `PushPrBranch`, `RunTask`, `ApplyLabel`. Its findings stay out of the brief unless they are deterministic `P0`s |

The Policy machine has its own table:

| Policy state | Effects the state allows |
|:-------------|:-------------------------|
| Healthy, AwaitingReview, Quarantined | `RunCalibration` |
| Noisy | `RunCalibration`, `RunRefinement` (at most one a week) |
| Refining | `OpenPolicyPr`, once `RefinementCompleted` names a winner |

rig is a public repository, so `OpenPolicyPr` is a public write. It is allowed only for public-zone bots. A
private-vault bot's candidate policy is derived from vault material, so its refinement ends in a local report
that a person reads.

