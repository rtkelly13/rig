namespace Rig.Core.Bots.Machines;

/// <summary>Complete, immutable state of one work item folded from stream <c>work/&lt;id&gt;</c>.</summary>
/// <param name="WorkItemId">Unique work item identifier (stream is <c>work/&lt;id&gt;</c>).</param>
/// <param name="Phase">Current <see cref="WorkState"/>.</param>
/// <param name="Bot">Declarative bot configuration.</param>
/// <param name="StandDown">Current stand-down projection for this bot.</param>
/// <param name="Triggered">Whether the item has received its initial trigger or task label.</param>
/// <param name="WorkKind">Kind of work being executed.</param>
/// <param name="Target">Target repository, pull request, issue, or review thread.</param>
/// <param name="LeaseId">Active lease identifier, or <see langword="null"/> when no lease is held.</param>
/// <param name="LeasedPullRequest">Pull request covered by the current or just-released lease.</param>
/// <param name="TargetThread">Review thread targeted by this item, if any.</param>
/// <param name="StopUpdatingLabelActive">Whether the shepherd currently holds the dependency-bot stop-updating label.</param>
/// <param name="DiscourseUsed">Whether the single allowed discourse voting round has already been requested.</param>
/// <param name="CollectedClaims">Claims collected during <see cref="WorkState.Held"/>.</param>
/// <param name="PendingClusters">Clusters resolved by the classifier and awaiting votes if ambiguous.</param>
/// <param name="AwaitingChangeProduction">Whether a <see cref="ProduceChangeEffect"/> has been requested and not yet returned.</param>
/// <param name="ProducedDiffHashes">Diff hashes legitimately returned by <see cref="ProduceChangeEffect"/> on this item.</param>
/// <param name="PendingDiffHash">Current diff hash under verification in <see cref="WorkState.Checking"/>.</param>
/// <param name="PendingCommitSha">Commit SHA associated with <paramref name="PendingDiffHash"/>.</param>
/// <param name="FrozenCommands">Verification commands frozen when a human applied <c>ready-for-agent</c>.</param>
/// <param name="FrozenTestFileHash">Test-file hash frozen when a human applied <c>ready-for-agent</c>.</param>
/// <param name="HasFrozenTaskSpec">Whether a human <see cref="LabelledReadyEvent"/> froze commands for this task.</param>
/// <param name="VerifyAttempts">Number of verification attempts consumed so far.</param>
/// <param name="AgeClockAnchor">Timestamp of the age-clock anchor, reset only by a <see cref="HumanEvent"/>.</param>
/// <param name="Finding">Latest finding record folded onto this item.</param>
/// <param name="WeeklyRefinementCapExceeded">Whether this bot already used its weekly refinement slot.</param>
/// <param name="OpenedDraftBranch">Branch name requested via <see cref="OpenDraftPrEffect"/> by this work item, if any.</param>
/// <param name="OwnedDraftPullRequest">Bot-owned draft pull request created by this work item and recorded from <see cref="EmittedEvent"/>.</param>
public sealed record WorkMachineState(
    string WorkItemId,
    WorkState Phase,
    BotConfig Bot,
    BotStandDownState StandDown,
    bool Triggered,
    WorkKind WorkKind,
    WorkTarget Target,
    string? LeaseId,
    PullRequestTarget? LeasedPullRequest,
    ReviewThreadTarget? TargetThread,
    bool StopUpdatingLabelActive,
    bool DiscourseUsed,
    ValueList<Claim> CollectedClaims,
    ValueList<ClaimCluster> PendingClusters,
    bool AwaitingChangeProduction,
    ValueStringSet ProducedDiffHashes,
    string? PendingDiffHash,
    string? PendingCommitSha,
    ValueList<string> FrozenCommands,
    string? FrozenTestFileHash,
    bool HasFrozenTaskSpec,
    int VerifyAttempts,
    DateTimeOffset? AgeClockAnchor,
    FindingRecord? Finding,
    bool WeeklyRefinementCapExceeded = false,
    string? OpenedDraftBranch = null,
    PullRequestTarget? OwnedDraftPullRequest = null)
{
    /// <summary>The canonical ledger stream name <c>work/&lt;id&gt;</c>.</summary>
    public string StreamId => $"work/{WorkItemId}";

    /// <summary>Whether the work item currently holds an active lease.</summary>
    public bool HasActiveLease => !string.IsNullOrEmpty(LeaseId);
}

/// <summary>Output of one pure <see cref="WorkMachine.Step"/> or <see cref="WorkMachine.Fold"/> call.</summary>
/// <param name="State">Next state after applying the event(s).</param>
/// <param name="Effects">Ordered effects requested, each with its deterministic idempotency key.</param>
public sealed record StepResult(WorkMachineState State, ValueList<ScheduledEffect> Effects);

/// <summary>
/// Pure event-sourced work machine (<c>Step(state, event) -&gt; (state', effects[])</c>) from ADR 0031.
/// Zero I/O, zero clock, zero randomness, zero threads, zero reflection.
/// </summary>
public static class WorkMachine
{
    /// <summary>Creates the initial <see cref="WorkState.Queued"/> state for one work item.</summary>
    public static WorkMachineState Initial(
        string workItemId,
        BotConfig bot,
        BotStandDownState? standDown = null,
        WorkTarget? target = null,
        bool weeklyRefinementCapExceeded = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workItemId);
        ArgumentNullException.ThrowIfNull(bot);

        return new WorkMachineState(
            WorkItemId: workItemId,
            Phase: WorkState.Queued,
            Bot: bot,
            StandDown: standDown ?? BotStandDownState.Clear,
            Triggered: false,
            WorkKind: WorkKind.Finding,
            Target: target ?? new WorkTarget("owner/repo", workItemId),
            LeaseId: null,
            LeasedPullRequest: null,
            TargetThread: target?.ReviewThread,
            StopUpdatingLabelActive: false,
            DiscourseUsed: false,
            CollectedClaims: ValueList.Empty<Claim>(),
            PendingClusters: ValueList.Empty<ClaimCluster>(),
            AwaitingChangeProduction: false,
            ProducedDiffHashes: ValueStringSet.Empty,
            PendingDiffHash: null,
            PendingCommitSha: null,
            FrozenCommands: ValueList.Empty<string>(),
            FrozenTestFileHash: null,
            HasFrozenTaskSpec: false,
            VerifyAttempts: 0,
            AgeClockAnchor: null,
            Finding: null,
            WeeklyRefinementCapExceeded: weeklyRefinementCapExceeded);
    }

    /// <summary>
    /// Advances <paramref name="state"/> by one <paramref name="ledgerEvent"/> and returns the next state
    /// plus any permitted effects keyed by <c>work/&lt;id&gt;:&lt;sequence&gt;:&lt;index&gt;</c>.
    /// </summary>
    public static StepResult Step(WorkMachineState state, LedgerEvent ledgerEvent)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(ledgerEvent);

        if (WorkMachineDefinition.IsTerminal(state.Phase))
        {
            return new StepResult(state, ValueList.Empty<ScheduledEffect>());
        }

        var nextAgeClock = NextAgeClock(state, ledgerEvent);
        var nextStandDown = ledgerEvent.Payload is RefinementCompletedEvent && state.WorkKind != WorkKind.Refinement
            ? state.StandDown
            : StandDownProjection.Apply(state.StandDown, ledgerEvent.Payload, state.Bot);

        var updated = state with
        {
            AgeClockAnchor = nextAgeClock,
            StandDown = nextStandDown,
        };

        var effects = new EffectCollector(updated.StreamId, ledgerEvent.Sequence, updated.Bot, nextStandDown.Flag);

        var next = updated.Phase switch
        {
            WorkState.Queued => StepQueued(updated, ledgerEvent.Payload, effects),
            WorkState.Parked => StepParked(updated, ledgerEvent.Payload, effects),
            WorkState.Held => StepHeld(updated, ledgerEvent.Payload, effects),
            WorkState.Judged => StepJudged(updated, ledgerEvent.Payload, effects),
            WorkState.Changing => StepChanging(updated, ledgerEvent.Payload, effects),
            WorkState.Checking => StepChecking(updated, ledgerEvent.Payload, effects),
            WorkState.Asking => StepAsking(updated, ledgerEvent.Payload, effects),
            _ => StepWaiting(updated, ledgerEvent.Payload, effects),
        };

        return new StepResult(next, effects.ToValueList());
    }

    /// <summary>Folds a stream of ledger events from <paramref name="initial"/>, collecting every emitted effect in order.</summary>
    public static StepResult Fold(WorkMachineState initial, IReadOnlyList<LedgerEvent> events)
    {
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(events);

        var current = initial;
        var allEffects = new List<ScheduledEffect>();
        for (var i = 0; i < events.Count; i++)
        {
            var step = Step(current, events[i]);
            current = step.State;
            foreach (var effect in step.Effects)
            {
                allEffects.Add(effect);
            }
        }

        return new StepResult(current, new ValueList<ScheduledEffect>(allEffects));
    }

    private static DateTimeOffset? NextAgeClock(WorkMachineState state, LedgerEvent ledgerEvent)
    {
        if (ledgerEvent.Payload is HumanEvent)
        {
            return ledgerEvent.OccurredAt;
        }

        if (state.AgeClockAnchor is null && ledgerEvent.Payload is TriggeredEvent)
        {
            return ledgerEvent.OccurredAt;
        }

        return state.AgeClockAnchor;
    }

    private static WorkMachineState StepQueued(WorkMachineState state, WorkEvent payload, EffectCollector effects) =>
        payload switch
        {
            TriggeredEvent triggered => HandleTriggered(state, triggered, effects),
            LabelledReadyEvent labelled => HandleLabelledReady(state, labelled, effects),
            PrecheckSkippedEvent => state with { Phase = WorkState.Skipped },
            PrecheckPassedEvent => HandlePrecheckPassed(state, effects),
            LeaseDeniedEvent => state with
            {
                Phase = WorkState.Parked,
                LeaseId = null,
                LeasedPullRequest = null,
            },
            LeaseGrantedEvent granted => HandleLeaseGranted(state, granted, effects),
            _ => state,
        };

    private static WorkMachineState HandleTriggered(WorkMachineState state, TriggeredEvent triggered, EffectCollector effects)
    {
        if (state.Triggered)
        {
            return state;
        }

        var next = state with
        {
            Triggered = true,
            WorkKind = triggered.WorkKind,
            Target = triggered.Target,
            TargetThread = triggered.Target.ReviewThread,
        };

        if (triggered.WorkKind == WorkKind.Refinement && state.WeeklyRefinementCapExceeded)
        {
            return next with { Phase = WorkState.Dropped };
        }

        effects.TryAdd(WorkState.Queued, new ReadWatermarkEffect(triggered.Target));
        return next;
    }

    private static WorkMachineState HandleLabelledReady(WorkMachineState state, LabelledReadyEvent labelled, EffectCollector effects)
    {
        var repository = state.Target.Repository;
        var hashIndex = labelled.IssueRef.IndexOf('#', StringComparison.Ordinal);
        if (!state.Triggered && hashIndex > 0 && labelled.IssueRef[..hashIndex].Contains('/', StringComparison.Ordinal))
        {
            repository = labelled.IssueRef[..hashIndex];
        }

        var target = state.Target with { Repository = repository, IssueRef = labelled.IssueRef };
        if (labelled.FrozenCommands.Count == 0)
        {
            return state with
            {
                Triggered = true,
                Phase = WorkState.Asking,
                WorkKind = WorkKind.Task,
                Target = target,
                FrozenCommands = ValueList.Empty<string>(),
                FrozenTestFileHash = labelled.TestFileHash,
                HasFrozenTaskSpec = false,
            };
        }

        var next = state with
        {
            Triggered = true,
            WorkKind = WorkKind.Task,
            Target = target,
            FrozenCommands = labelled.FrozenCommands,
            FrozenTestFileHash = labelled.TestFileHash,
            HasFrozenTaskSpec = true,
        };

        if (!state.Triggered)
        {
            effects.TryAdd(WorkState.Queued, new ReadWatermarkEffect(target));
        }

        return next;
    }

    private static WorkMachineState HandlePrecheckPassed(WorkMachineState state, EffectCollector effects)
    {
        effects.TryAdd(WorkState.Queued, new AcquireLeaseEffect(state.WorkItemId, state.Target, CapFor(state.WorkKind)));
        return state;
    }

    private static WorkMachineState HandleLeaseGranted(WorkMachineState state, LeaseGrantedEvent granted, EffectCollector effects)
    {
        var pr = state.Target.PullRequest;
        var labelSet = false;
        if (state.WorkKind == WorkKind.Calibration)
        {
            effects.TryAdd(WorkState.Held, new RunCalibrationEffect(state.Bot.BotId));
        }
        else
        {
            if (ShouldHoldStopUpdatingLabel(state, pr)
                && effects.TryAdd(WorkState.Held, new ApplyLabelEffect(pr!, state.Bot.StopUpdatingLabel, LabelAction.Set)))
            {
                labelSet = true;
            }

            foreach (var module in state.Bot.CollectorModules)
            {
                effects.TryAdd(WorkState.Held, new RunCollectorEffect(module, state.Target));
            }
        }

        return state with
        {
            Phase = WorkState.Held,
            LeaseId = granted.LeaseId,
            LeasedPullRequest = pr,
            StopUpdatingLabelActive = labelSet,
        };
    }

    private static WorkMachineState StepParked(WorkMachineState state, WorkEvent payload, EffectCollector effects)
    {
        if (payload is not CapacityFreedEvent)
        {
            return state;
        }

        effects.TryAdd(WorkState.Queued, new AcquireLeaseEffect(state.WorkItemId, state.Target, CapFor(state.WorkKind)));
        return state with { Phase = WorkState.Queued };
    }

    private static WorkMachineState StepHeld(WorkMachineState state, WorkEvent payload, EffectCollector effects)
    {
        switch (payload)
        {
            case CollectorReturnedEvent returned:
                RenewIfLeased(state, WorkState.Held, effects);
                return state with { CollectedClaims = state.CollectedClaims.Concat(returned.Claims) };

            case CollectorTimedOutEvent:
                RenewIfLeased(state, WorkState.Held, effects);
                return state;

            case CalibrationScoredEvent calibration when state.WorkKind == WorkKind.Calibration:
                var afterCalLabel = ClearStopUpdatingLabelIfActive(state, WorkState.Held, effects);
                ReleaseIfLeased(afterCalLabel, WorkState.Held, effects);
                var findingId = FindingIdFor(afterCalLabel);
                var action = calibration.Score < calibration.Baseline
                    ? "calibration-below-baseline"
                    : "calibration-passed";
                return afterCalLabel with
                {
                    Phase = WorkState.Closed,
                    LeaseId = null,
                    Finding = new FindingRecord(
                        findingId,
                        "calibration",
                        FormattableString.Invariant($"{calibration.Score:G}/{calibration.Baseline:G}"),
                        action,
                        Open: false),
                };

            case BarrierClosedEvent:
                var afterLabel = ClearStopUpdatingLabelIfActive(state, WorkState.Held, effects);
                effects.TryAdd(WorkState.Judged, new ClassifyEffect(afterLabel.CollectedClaims));
                return afterLabel with { Phase = WorkState.Judged };

            case LeaseExpiredEvent:
                var cleared = ClearStopUpdatingLabelIfActive(state, WorkState.Held, effects);
                return cleared with { Phase = WorkState.Expired, LeaseId = null };

            default:
                return state;
        }
    }

    private static WorkMachineState StepJudged(WorkMachineState state, WorkEvent payload, EffectCollector effects)
    {
        switch (payload)
        {
            case ResolvedEvent resolved:
                return EvaluateClusters(state, resolved.Clusters, allowDiscourse: true, effects);

            case VotesReturnedEvent votes:
                if (votes.Votes.Count > 0 && votes.Votes.All(vote => !vote.Accepts))
                {
                    ReleaseIfLeased(state, WorkState.Judged, effects);
                    return state with { Phase = WorkState.Dropped, LeaseId = null, PendingClusters = ValueList.Empty<ClaimCluster>() };
                }

                return EvaluateClusters(state, state.PendingClusters, allowDiscourse: false, effects);

            case LeaseExpiredEvent:
                ReleaseIfLeased(state, WorkState.Judged, effects);
                return state with { Phase = WorkState.Expired, LeaseId = null };

            default:
                return state;
        }
    }

    private static WorkMachineState EvaluateClusters(
        WorkMachineState state,
        ValueList<ClaimCluster> clusters,
        bool allowDiscourse,
        EffectCollector effects)
    {
        var surviving = clusters
            .Where(cluster =>
                !state.StandDown.MutedCategories.Contains(cluster.Category)
                && cluster.PriorRejectionsCount < 3
                && !cluster.IsSuppressed)
            .ToArray();

        if (surviving.Length == 0)
        {
            ReleaseIfLeased(state, WorkState.Judged, effects);
            return state with { Phase = WorkState.Dropped, LeaseId = null, PendingClusters = ValueList.Empty<ClaimCluster>() };
        }

        if (allowDiscourse && !state.DiscourseUsed)
        {
            var ambiguous = surviving.FirstOrDefault(cluster => cluster.IsAmbiguous);
            if (ambiguous is not null
                && effects.TryAdd(WorkState.Judged, new RequestVotesEffect(ambiguous.ClusterId, ambiguous.Claims)))
            {
                return state with
                {
                    DiscourseUsed = true,
                    PendingClusters = new ValueList<ClaimCluster>(surviving),
                };
            }
        }

        var primary = surviving[0];
        if (CanEnterChanging(state, primary))
        {
            if (state.WorkKind == WorkKind.Refinement)
            {
                effects.TryAdd(WorkState.Changing, new RunRefinementEffect(state.Bot.BotId));
                return state with
                {
                    Phase = WorkState.Changing,
                    PendingClusters = new ValueList<ClaimCluster>(surviving),
                };
            }

            var labelSet = false;
            if (ShouldHoldStopUpdatingLabel(state, state.LeasedPullRequest)
                && effects.TryAdd(WorkState.Changing, new ApplyLabelEffect(state.LeasedPullRequest!, state.Bot.StopUpdatingLabel, LabelAction.Set)))
            {
                labelSet = true;
            }

            effects.TryAdd(WorkState.Changing, new ProduceChangeEffect(state.Target, state.VerifyAttempts + 1, state.FrozenCommands));
            return state with
            {
                Phase = WorkState.Changing,
                PendingClusters = new ValueList<ClaimCluster>(surviving),
                AwaitingChangeProduction = true,
                StopUpdatingLabelActive = labelSet,
            };
        }

        return EnterAskingFromJudged(state, primary, surviving, effects);
    }

    private static bool CanEnterChanging(WorkMachineState state, ClaimCluster primary)
    {
        if (state.WorkKind == WorkKind.Refinement)
        {
            return WorkMachineDefinition.IsEffectPermitted(WorkState.Changing, EffectKind.RunRefinement, state.Bot, state.StandDown.Flag);
        }

        if (!primary.ChangeRequested
            || primary.RequiresHumanDecision
            || primary.IsUntrustedOnly
            || primary.HasClaimWithoutReceipt)
        {
            return false;
        }

        if (state.WorkKind == WorkKind.Task && (!state.HasFrozenTaskSpec || state.FrozenCommands.Count == 0))
        {
            return false;
        }

        if (state.WorkKind == WorkKind.Shepherd)
        {
            if (state.LeasedPullRequest is not { IsFork: false, IsDefaultBranch: false })
            {
                return false;
            }

            if (state.TargetThread is { } thread
                && (thread.IsDisputedOrDesignCall || !state.Bot.IsAllowlistedReviewer(thread.ReviewerLogin)))
            {
                return false;
            }
        }

        return WorkMachineDefinition.IsEffectPermitted(WorkState.Changing, EffectKind.ProduceChange, state.Bot, state.StandDown.Flag);
    }

    private static WorkMachineState EnterAskingFromJudged(
        WorkMachineState state,
        ClaimCluster primary,
        ClaimCluster[] surviving,
        EffectCollector effects)
    {
        var summary = primary.Claims.Count > 0 ? primary.Claims[0].Summary : primary.ClusterId;
        effects.TryAdd(WorkState.Judged, new EmitFindingEffect(primary.FindingId, primary.Category, primary.EvidenceHash, summary));

        if (state.WorkKind == WorkKind.Brief)
        {
            var findingIds = new ValueList<string>(surviving.Select(c => c.FindingId));
            effects.TryAdd(WorkState.Judged, new PublishBriefEffect(findingIds));
            effects.TryAdd(WorkState.Judged, new PostChatEffect(summary));
        }
        else if (state.Bot.TrustZone == TrustZone.PrivateVault)
        {
            effects.TryAdd(WorkState.Judged, new StageVaultNoteEffect(primary.FindingId, Slug(primary.FindingId)));
        }

        ReleaseIfLeased(state, WorkState.Judged, effects);
        return state with
        {
            Phase = WorkState.Asking,
            LeaseId = null,
            PendingClusters = ValueList.Empty<ClaimCluster>(),
            Finding = new FindingRecord(primary.FindingId, primary.Category, primary.EvidenceHash, "asking"),
        };
    }

    private static WorkMachineState StepChanging(WorkMachineState state, WorkEvent payload, EffectCollector effects)
    {
        switch (payload)
        {
            case ChangeProducedEvent produced:
                return HandleChangeProduced(state, produced, effects);

            case RefinementCompletedEvent refinement when state.WorkKind == WorkKind.Refinement:
                return HandleRefinementCompleted(state, refinement, effects);

            case EffectFailedEvent failed:
                if (!failed.Fatal)
                {
                    RenewIfLeased(state, WorkState.Changing, effects);
                    return state;
                }

                return ExitChangingToAsking(state, "effect-failed", failed.Reason, effects);

            case LeaseExpiredEvent:
                var cleared = ClearStopUpdatingLabelIfActive(state, WorkState.Changing, effects);
                ReleaseIfLeased(cleared, WorkState.Changing, effects);
                return cleared with
                {
                    Phase = WorkState.Expired,
                    LeaseId = null,
                    AwaitingChangeProduction = false,
                };

            default:
                return state;
        }
    }

    private static WorkMachineState HandleChangeProduced(WorkMachineState state, ChangeProducedEvent produced, EffectCollector effects)
    {
        if (!string.IsNullOrWhiteSpace(produced.ProducerQuestion))
        {
            return ExitChangingToAsking(state, "producer-question", produced.ProducerQuestion, effects);
        }

        var touchesImmutable = produced.TouchedPaths is { } paths && paths.Any(WorkMachineDefinition.IsImmutablePath);
        if (!state.AwaitingChangeProduction || string.IsNullOrWhiteSpace(produced.DiffHash) || touchesImmutable)
        {
            var reason = touchesImmutable ? "immutable-path-touched" : "invalid-diff";
            return ExitChangingToAsking(state, reason, reason, effects);
        }

        effects.TryAdd(WorkState.Checking, new VerifyEvidenceEffect(produced.DiffHash, state.FrozenCommands, state.FrozenTestFileHash));
        return state with
        {
            Phase = WorkState.Checking,
            AwaitingChangeProduction = false,
            ProducedDiffHashes = state.ProducedDiffHashes.Add(produced.DiffHash),
            PendingDiffHash = produced.DiffHash,
            PendingCommitSha = produced.CommitSha,
        };
    }

    private static WorkMachineState HandleRefinementCompleted(WorkMachineState state, RefinementCompletedEvent refinement, EffectCollector effects)
    {
        if (refinement.Winner && !string.IsNullOrWhiteSpace(refinement.CandidatePolicyDiffHash))
        {
            var diffHash = refinement.CandidatePolicyDiffHash;
            effects.TryAdd(WorkState.Checking, new VerifyEvidenceEffect(diffHash, state.FrozenCommands, state.FrozenTestFileHash));
            return state with
            {
                Phase = WorkState.Checking,
                ProducedDiffHashes = state.ProducedDiffHashes.Add(diffHash),
                PendingDiffHash = diffHash,
            };
        }

        return ExitChangingToAsking(state, "refinement-no-winner", "refinement produced no winning candidate", effects);
    }

    private static WorkMachineState ExitChangingToAsking(WorkMachineState state, string action, string summary, EffectCollector effects)
    {
        var findingId = FindingIdFor(state);
        var category = CategoryFor(state);
        effects.TryAdd(WorkState.Changing, new EmitFindingEffect(findingId, category, state.PendingDiffHash ?? findingId, summary));
        var cleared = ClearStopUpdatingLabelIfActive(state, WorkState.Changing, effects);
        ReleaseIfLeased(cleared, WorkState.Changing, effects);
        return cleared with
        {
            Phase = WorkState.Asking,
            LeaseId = null,
            AwaitingChangeProduction = false,
            Finding = new FindingRecord(findingId, category, state.PendingDiffHash ?? findingId, action),
        };
    }

    private static WorkMachineState StepChecking(WorkMachineState state, WorkEvent payload, EffectCollector effects)
    {
        switch (payload)
        {
            case EvidenceCheckedEvent checkedEvent:
                return HandleEvidenceChecked(state, checkedEvent, effects);

            case AgedOutEvent:
                var afterClose = ClearStopUpdatingLabelIfActive(state, WorkState.Checking, effects);
                ReleaseIfLeased(afterClose, WorkState.Checking, effects);
                return afterClose with
                {
                    Phase = WorkState.Closed,
                    LeaseId = null,
                    Finding = afterClose.Finding is { } existing ? existing with { Open = false } : null,
                };

            case LeaseExpiredEvent:
                var cleared = ClearStopUpdatingLabelIfActive(state, WorkState.Checking, effects);
                ReleaseIfLeased(cleared, WorkState.Checking, effects);
                return cleared with { Phase = WorkState.Expired, LeaseId = null };

            default:
                return state;
        }
    }

    private static WorkMachineState HandleEvidenceChecked(WorkMachineState state, EvidenceCheckedEvent checkedEvent, EffectCollector effects)
    {
        var hashMismatch = state.FrozenTestFileHash is not null
            && !string.Equals(checkedEvent.ObservedTestFileHash, state.FrozenTestFileHash, StringComparison.Ordinal);
        var commandsMismatch = state.FrozenCommands.Count > 0
            && !checkedEvent.CommandsExecuted.SequenceEqual(state.FrozenCommands, StringComparer.Ordinal);
        var effectivePass = checkedEvent.Passed && !hashMismatch && !commandsMismatch;

        if (!effectivePass)
        {
            return HandleCheckFailure(state, effects);
        }

        if (state.WorkKind == WorkKind.Refinement)
        {
            return HandleRefinementPass(state, effects);
        }

        if (state.WorkKind == WorkKind.Shepherd)
        {
            return HandleShepherdPass(state, effects);
        }

        return HandleDraftPass(state, effects);
    }

    private static WorkMachineState HandleRefinementPass(WorkMachineState state, EffectCollector effects)
    {
        if (state.PendingDiffHash is { } diffHash
            && state.ProducedDiffHashes.Contains(diffHash)
            && effects.TryAdd(WorkState.Checking, new OpenPolicyPrEffect(state.Bot.BotId, diffHash)))
        {
            ReleaseIfLeased(state, WorkState.Checking, effects);
            return state with { Phase = WorkState.Waiting, LeaseId = null };
        }

        return ExitCheckingToAsking(state, "refinement-local-report", "policy refinement local report", effects);
    }

    private static WorkMachineState HandleShepherdPass(WorkMachineState state, EffectCollector effects)
    {
        if (state.HasActiveLease
            && state.LeasedPullRequest is { IsFork: false, IsDefaultBranch: false } pr
            && state.PendingDiffHash is { } diffHash
            && state.ProducedDiffHashes.Contains(diffHash)
            && !string.IsNullOrWhiteSpace(state.PendingCommitSha)
            && effects.TryAdd(WorkState.Checking, new PushPrBranchEffect(pr, pr.BranchName, diffHash, state.PendingCommitSha)))
        {
            if (state.TargetThread is { IsDisputedOrDesignCall: false } thread
                && state.Bot.IsAllowlistedReviewer(thread.ReviewerLogin))
            {
                effects.TryAdd(
                    WorkState.Checking,
                    new ResolveThreadEffect(pr, thread.ThreadId, thread.ReviewerLogin, state.PendingCommitSha));
            }

            var cleared = ClearStopUpdatingLabelIfActive(state, WorkState.Checking, effects);
            ReleaseIfLeased(cleared, WorkState.Checking, effects);
            return cleared with { Phase = WorkState.Waiting, LeaseId = null };
        }

        return ExitCheckingToAsking(state, "shepherd-cannot-push", "shepherd guard blocked push", effects);
    }

    private static WorkMachineState HandleDraftPass(WorkMachineState state, EffectCollector effects)
    {
        var forkTarget = state.LeasedPullRequest is { IsFork: true };
        var branchName = $"bot/{state.Bot.BotId}/{Slug(state.WorkItemId)}";
        if (state.HasActiveLease
            && !forkTarget
            && state.PendingDiffHash is { } diffHash
            && state.ProducedDiffHashes.Contains(diffHash)
            && effects.TryAdd(WorkState.Checking, new OpenDraftPrEffect(state.Target.Repository, branchName, diffHash, state.LeasedPullRequest)))
        {
            var cleared = ClearStopUpdatingLabelIfActive(state, WorkState.Checking, effects);
            ReleaseIfLeased(cleared, WorkState.Checking, effects);
            return cleared with
            {
                Phase = WorkState.Waiting,
                LeaseId = null,
                OpenedDraftBranch = branchName,
            };
        }

        return ExitCheckingToAsking(state, "draft-blocked", "draft guard blocked opening pull request", effects);
    }

    private static WorkMachineState HandleCheckFailure(WorkMachineState state, EffectCollector effects)
    {
        var attempts = state.VerifyAttempts + 1;
        if (state.WorkKind == WorkKind.Shepherd)
        {
            var asking = ExitCheckingToAsking(state, "shepherd-check-failed", "shepherd check failed", effects);
            return asking with { VerifyAttempts = attempts };
        }

        if (attempts < state.Bot.MaxVerifyRounds
            && effects.TryAdd(WorkState.Changing, new ProduceChangeEffect(state.Target, attempts + 1, state.FrozenCommands)))
        {
            return state with
            {
                Phase = WorkState.Changing,
                VerifyAttempts = attempts,
                AwaitingChangeProduction = true,
                PendingDiffHash = null,
                PendingCommitSha = null,
            };
        }

        var findingId = FindingIdFor(state);
        var category = CategoryFor(state);
        effects.TryAdd(WorkState.Checking, new EmitFindingEffect(findingId, category, state.PendingDiffHash ?? findingId, "verification attempts exhausted"));
        var cleared = ClearStopUpdatingLabelIfActive(state, WorkState.Checking, effects);
        ReleaseIfLeased(cleared, WorkState.Checking, effects);
        return cleared with
        {
            Phase = WorkState.Failed,
            LeaseId = null,
            VerifyAttempts = attempts,
            Finding = new FindingRecord(findingId, category, state.PendingDiffHash ?? findingId, "failed"),
        };
    }

    private static WorkMachineState ExitCheckingToAsking(WorkMachineState state, string action, string summary, EffectCollector effects)
    {
        var findingId = FindingIdFor(state);
        var category = CategoryFor(state);
        effects.TryAdd(WorkState.Checking, new EmitFindingEffect(findingId, category, state.PendingDiffHash ?? findingId, summary));
        var cleared = ClearStopUpdatingLabelIfActive(state, WorkState.Checking, effects);
        ReleaseIfLeased(cleared, WorkState.Checking, effects);
        return cleared with
        {
            Phase = WorkState.Asking,
            LeaseId = null,
            Finding = new FindingRecord(findingId, category, state.PendingDiffHash ?? findingId, action),
        };
    }

    private static WorkMachineState StepAsking(WorkMachineState state, WorkEvent payload, EffectCollector effects) =>
        payload switch
        {
            VerdictEvent verdict => state with
            {
                Phase = WorkState.Closed,
                Finding = state.Finding is { } existing
                    ? existing with { Verdict = verdict.Outcome, Open = false }
                    : new FindingRecord(verdict.FindingId, verdict.Category, verdict.FindingId, "closed", verdict.Outcome, Open: false),
            },
            AnswerEvent { Requeue: true } => RequeueFromAsking(state, effects),
            AnswerEvent => state with
            {
                Phase = WorkState.Closed,
                Finding = state.Finding is { } existing ? existing with { Open = false } : null,
            },
            AgedOutEvent => state with
            {
                Phase = WorkState.Closed,
                Finding = state.Finding is { } existing ? existing with { Open = false } : null,
            },
            _ => state,
        };

    private static WorkMachineState RequeueFromAsking(WorkMachineState state, EffectCollector effects)
    {
        effects.TryAdd(WorkState.Queued, new ReadWatermarkEffect(state.Target));
        return state with { Phase = WorkState.Queued };
    }

    private static WorkMachineState StepWaiting(WorkMachineState state, WorkEvent payload, EffectCollector effects) =>
        payload switch
        {
            VerdictEvent verdict => state with
            {
                Phase = WorkState.Closed,
                OwnedDraftPullRequest = null,
                Finding = state.Finding is { } existing
                    ? existing with { Verdict = verdict.Outcome, Open = false }
                    : new FindingRecord(verdict.FindingId, verdict.Category, verdict.FindingId, "closed", verdict.Outcome, Open: false),
            },
            AnswerEvent or QueuedToLandEvent or PolicyMergedEvent => state with
            {
                Phase = WorkState.Closed,
                OwnedDraftPullRequest = null,
                Finding = state.Finding is { } existing ? existing with { Open = false } : null,
            },
            AgedOutEvent aged => HandleAgedOutInWaiting(state, aged, effects),
            EmittedEvent emitted => HandleEmittedInWaiting(state, emitted),
            _ => state,
        };

    private static WorkMachineState HandleAgedOutInWaiting(WorkMachineState state, AgedOutEvent aged, EffectCollector effects)
    {
        if (state.OwnedDraftPullRequest is { } draftPr && IsOwnedBotDraft(state, draftPr))
        {
            effects.TryAdd(WorkState.Waiting, new CloseDraftPrEffect(draftPr, $"aged out: {aged.FindingId}"));
        }

        return state with
        {
            Phase = WorkState.Closed,
            OwnedDraftPullRequest = null,
            Finding = state.Finding is { } existing ? existing with { Open = false } : null,
        };
    }

    private static WorkMachineState HandleEmittedInWaiting(WorkMachineState state, EmittedEvent emitted)
    {
        var ownedDraft = state.OwnedDraftPullRequest;
        if (emitted.PullRequest is { } pr && IsOwnedBotDraft(state, pr))
        {
            ownedDraft = pr;
        }

        return state with
        {
            OwnedDraftPullRequest = ownedDraft,
            Finding = new FindingRecord(emitted.FindingId, emitted.Category ?? CategoryFor(state), emitted.FindingId, "emitted"),
        };
    }

    private static bool IsOwnedBotDraft(WorkMachineState state, PullRequestTarget pr) =>
        state.OpenedDraftBranch is { Length: > 0 } expectedBranch
        && !pr.IsFork
        && !pr.IsDefaultBranch
        && pr.Repository.Equals(state.Target.Repository, StringComparison.OrdinalIgnoreCase)
        && pr.BranchName.Equals(expectedBranch, StringComparison.Ordinal);

    private static bool ShouldHoldStopUpdatingLabel(WorkMachineState state, PullRequestTarget? pr) =>
        state.WorkKind == WorkKind.Shepherd
        && pr is { IsDependencyBotPr: true }
        && !string.IsNullOrWhiteSpace(state.Bot.StopUpdatingLabel);

    private static WorkMachineState ClearStopUpdatingLabelIfActive(WorkMachineState state, WorkState authorizingState, EffectCollector effects)
    {
        if (!state.StopUpdatingLabelActive || state.LeasedPullRequest is not { } pr)
        {
            return state;
        }

        effects.TryAdd(authorizingState, new ApplyLabelEffect(pr, state.Bot.StopUpdatingLabel, LabelAction.Clear));
        return state with { StopUpdatingLabelActive = false };
    }

    private static void RenewIfLeased(WorkMachineState state, WorkState authorizingState, EffectCollector effects)
    {
        if (state.LeaseId is { Length: > 0 } leaseId)
        {
            effects.TryAdd(authorizingState, new RenewLeaseEffect(leaseId));
        }
    }

    private static void ReleaseIfLeased(WorkMachineState state, WorkState authorizingState, EffectCollector effects)
    {
        if (state.LeaseId is { Length: > 0 } leaseId)
        {
            effects.TryAdd(authorizingState, new ReleaseLeaseEffect(leaseId));
        }
    }

    private static CapKind CapFor(WorkKind kind) => kind switch
    {
        WorkKind.Task => CapKind.OpenTaskDraftsEstate,
        WorkKind.Refinement => CapKind.WeeklyRefinements,
        _ => CapKind.OpenBotDraftsRepo,
    };

    private static string FindingIdFor(WorkMachineState state) =>
        state.Finding?.FindingId
        ?? (state.PendingClusters.Count > 0 ? state.PendingClusters[0].FindingId : $"{state.Target.Repository}:{state.Bot.BotId}:{state.WorkItemId}");

    private static string CategoryFor(WorkMachineState state) =>
        state.Finding?.Category
        ?? (state.PendingClusters.Count > 0 ? state.PendingClusters[0].Category : state.WorkKind.ToString().ToLowerInvariant());

    private static string Slug(string value)
    {
        var chars = value
            .ToLowerInvariant()
            .Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-')
            .ToArray();
        var collapsed = new string(chars).Trim('-');
        return collapsed.Length == 0 ? "item" : collapsed;
    }

    private sealed class EffectCollector(string streamId, long sequence, BotConfig bot, StandDownLevel standDown)
    {
        private readonly List<ScheduledEffect> _items = [];

        public bool TryAdd(WorkState authorizingState, WorkEffect effect)
        {
            if (!WorkMachineDefinition.IsEffectPermitted(authorizingState, effect.Kind, bot, standDown))
            {
                return false;
            }

            var index = _items.Count;
            _items.Add(new ScheduledEffect($"{streamId}:{sequence}:{index}", index, authorizingState, effect));
            return true;
        }

        public ValueList<ScheduledEffect> ToValueList() => new(_items);
    }
}
