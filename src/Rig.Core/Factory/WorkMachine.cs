namespace Rig.Core.Factory;

/// <summary>What <see cref="WorkMachine.Step"/> did with one event.</summary>
/// <param name="State">The folded state.</param>
/// <param name="Effects">What the host carries out. Empty when the state asks for nothing.</param>
public sealed record StepResult(FactoryState State, IReadOnlyList<WorkEffect> Effects);

/// <summary>
/// The one work machine: <c>Step(state, event) → (state', effects[])</c>. Pure. The host folds <c>work/&lt;id&gt;</c>,
/// calls this, and carries the effects out. ADR 0031.
/// </summary>
public static class WorkMachine
{
    /// <summary>The default branch names a push must not use.</summary>
    private static readonly HashSet<string> DefaultBranches = new(StringComparer.OrdinalIgnoreCase) { "main", "master", "trunk", "HEAD" };

    /// <summary>Folds <paramref name="happened"/> into <paramref name="state"/> and returns the effects of that event.</summary>
    /// <param name="state">The stream so far.</param>
    /// <param name="happened">The event the host accepted.</param>
    /// <returns>The next state and the effects, keyed <c>work/&lt;id&gt;:&lt;sequence&gt;:&lt;index&gt;</c>.</returns>
    public static StepResult Step(FactoryState state, WorkEvent happened)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(happened);

        var sequence = state.Sequence + 1;
        var human = happened.Actor == ActorKind.Human ? sequence : state.LastHumanSequence;
        var standing = Narrow(state.Standing, happened);
        var frozen = Freeze(state, happened);
        var next = state with
        {
            Standing = standing,
            Sequence = sequence,
            LastHumanSequence = human,
            FrozenCommands = frozen.Commands,
            FrozenTestHash = frozen.Hash,
        };

        if (next.Item is { } live && EffectSets.Terminal(live.Phase))
        {
            return new(next, []);
        }

        var transition = Advance(next, happened, sequence);
        var effects = Permit(state.WorkId, sequence, transition.Allow, transition.Item?.PullRequest, next.Profile, standing, transition.Asked);
        var item = LabelStuck(transition, effects);
        return new(next with { Item = item }, effects);
    }

    /// <summary>Folds every event, in order.</summary>
    /// <param name="start">The stream before these events.</param>
    /// <param name="events">The events.</param>
    /// <returns>The state after the last event.</returns>
    public static FactoryState Fold(FactoryState start, IReadOnlyList<WorkEvent> events)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(events);
        var state = start;
        foreach (var happened in events)
        {
            state = Step(state, happened).State;
        }

        return state;
    }

    /// <summary>True when the host may append <paramref name="happened"/> for <paramref name="claimed"/>.</summary>
    /// <param name="happened">The event.</param>
    /// <param name="claimed">The identity the gateway stamped, outside the sandbox.</param>
    /// <returns>False when a bot or the system claims a human event.</returns>
    public static bool HostAccepts(WorkEvent happened, ActorKind claimed)
    {
        ArgumentNullException.ThrowIfNull(happened);
        return happened.Actor == claimed;
    }

    /// <summary>
    /// When a landing head merges, the next event is <see cref="Triggered"/> for the new head only.
    /// A queued pull request that is not the new head stays queued.
    /// </summary>
    /// <param name="botId">The shepherd.</param>
    /// <param name="queuedOldestFirst">The line, oldest queued first, including the head that just merged.</param>
    /// <param name="merged">The pull request that merged.</param>
    /// <returns>The trigger for the new head, or null when the line is empty.</returns>
    public static Triggered? NextHead(string botId, IReadOnlyList<string> queuedOldestFirst, string merged)
    {
        ArgumentNullException.ThrowIfNull(botId);
        ArgumentNullException.ThrowIfNull(queuedOldestFirst);
        ArgumentException.ThrowIfNullOrEmpty(merged);
        string? next = null;
        var seen = false;
        foreach (var pull in queuedOldestFirst)
        {
            if (string.Equals(pull, merged, StringComparison.Ordinal))
            {
                seen = true;
                continue;
            }

            if (seen && next is null)
            {
                next = pull;
            }
        }

        return next is null ? null : new Triggered(botId, next, TriggerKind.Shepherd, next, PullGate.LandingRebase);
    }

    private static Transition Advance(FactoryState state, WorkEvent happened, int sequence)
    {
        if (state.Item is null)
        {
            return Start(state, happened, sequence);
        }

        var item = state.Item;
        if (happened is LeaseExpired && item.LeaseHeld && item.Phase is WorkPhase.Held or WorkPhase.Judged or WorkPhase.Changing or WorkPhase.Checking)
        {
            return Leave(item, WorkPhase.Expired, item.Phase, release: true);
        }

        if (happened is EffectFailed { Fatal: true })
        {
            return item.LeaseHeld && item.Phase is WorkPhase.Held or WorkPhase.Judged or WorkPhase.Changing or WorkPhase.Checking
                ? Leave(item, WorkPhase.Expired, item.Phase, release: true)
                : new Transition(item with { Phase = WorkPhase.Expired, LeaseHeld = false }, item.Phase, []);
        }

        return item.Phase switch
        {
            WorkPhase.Queued => FromQueued(state, item, happened),
            WorkPhase.Parked => happened is CapacityFreed ? new Transition(item with { Phase = WorkPhase.Queued }, WorkPhase.Queued, [Ask(EffectKind.AcquireLease)]) : Stay(item),
            WorkPhase.Held => FromHeld(state, item, happened, sequence),
            WorkPhase.Judged => FromJudged(state, item, happened, sequence),
            WorkPhase.Changing => FromChanging(item, happened, sequence),
            WorkPhase.Checking => FromChecking(state, item, happened),
            WorkPhase.Asking => FromAsking(state, item, happened),
            WorkPhase.Waiting => FromWaiting(item, happened, sequence),
            _ => Stay(item),
        };
    }

    private static Transition Start(FactoryState state, WorkEvent happened, int sequence)
    {
        if (happened is not Triggered triggered || triggered.Trigger == TriggerKind.Reconcile)
        {
            return Stay(null);
        }

        if (triggered.Trigger == TriggerKind.Refinement
            && (state.Standing.Flag != StandDown.Narrowed || state.Caps.RefinementsThisWeek >= state.Caps.RefinementWeekCap))
        {
            return new Transition(Item(state, triggered, WorkPhase.Dropped, sequence), WorkPhase.Queued, []);
        }

        if (triggered.Trigger == TriggerKind.Improvement && state.Caps.ImprovementsThisMonth >= state.Caps.ImprovementMonthCap)
        {
            return new Transition(Item(state, triggered, WorkPhase.Dropped, sequence), WorkPhase.Queued, []);
        }

        if (triggered.Trigger == TriggerKind.Task && (state.FrozenCommands is null || state.FrozenTestHash is null))
        {
            return new Transition(Item(state, triggered, WorkPhase.Asking, sequence), WorkPhase.Queued, []);
        }

        var started = Item(state, triggered, WorkPhase.Queued, sequence);
        if (triggered.Trigger == TriggerKind.Triage && !TriageWrites(started))
        {
            return new Transition(started with { Phase = WorkPhase.Skipped }, WorkPhase.Queued, []);
        }

        if (triggered.Trigger == TriggerKind.Shepherd && triggered.Gate is { } named && !Writes(named))
        {
            return Quiet(started, named, triggered.ThreadId);
        }

        return new Transition(started, WorkPhase.Queued, [Ask(EffectKind.ReadWatermark)]);
    }

    private static Transition FromQueued(FactoryState state, WorkItem item, WorkEvent happened)
    {
        switch (happened)
        {
            case PrecheckSkipped:
                return new Transition(item with { Phase = WorkPhase.Skipped }, WorkPhase.Queued, []);
            case PrecheckPassed when item.Trigger == TriggerKind.Task && !Frozen(state):
                return new Transition(item with { Phase = WorkPhase.Asking, OpenedAtSequence = item.OpenedAtSequence }, WorkPhase.Queued, []);
            case PrecheckPassed when Blocked(state, item.Trigger) is { } blocked:
                return new Transition(item with { Phase = blocked, LeaseHeld = false }, WorkPhase.Queued, []);
            case PrecheckPassed:
                return new Transition(item, WorkPhase.Queued, [Ask(EffectKind.AcquireLease)]);
            case LeaseDenied:
                return new Transition(item with { Phase = WorkPhase.Parked, LeaseHeld = false }, WorkPhase.Queued, []);
            case LeaseGranted:
                return EnterHeld(state, item);
            case GateObserved observed when item.Trigger == TriggerKind.Shepherd:
                return Quiet(item, observed.Gate, observed.ThreadId);
            default:
                return Stay(item);
        }
    }

    private static Transition EnterHeld(FactoryState state, WorkItem item)
    {
        if ((item.Gate is { } gate && Writes(gate)) || TriageWrites(item))
        {
            var fix = new List<Asked>();
            if (state.Profile.DependencyShepherd)
            {
                fix.Add(Ask(EffectKind.ApplyLabel, subject: item.PullRequest, labelSet: true));
            }

            fix.Add(Ask(EffectKind.ProduceChange));
            var changing = item with { Phase = WorkPhase.Changing, LeaseHeld = true, StopUpdating = state.Profile.DependencyShepherd };
            return new Transition(changing, WorkPhase.Changing, fix);
        }

        var asked = new List<Asked>();
        if (state.Profile.DependencyShepherd)
        {
            asked.Add(Ask(EffectKind.ApplyLabel, subject: item.PullRequest, labelSet: true));
        }

        if (item.Trigger == TriggerKind.Improvement)
        {
            asked.Add(Ask(EffectKind.RunResearch));
        }

        for (var collector = 0; collector < state.Profile.Collectors; collector++)
        {
            asked.Add(Ask(EffectKind.RunCollector));
        }

        var held = item with { Phase = WorkPhase.Held, LeaseHeld = true, StopUpdating = state.Profile.DependencyShepherd };
        return new Transition(held, WorkPhase.Held, asked);
    }

    private static Transition FromHeld(FactoryState state, WorkItem item, WorkEvent happened, int sequence) => happened switch
    {
        BarrierClosed => EnterJudged(item),
        Resolved resolved => Judge(state, MarkIdea(Taint(item, resolved.UntrustedOnly), resolved.Idea), resolved.Call, resolved.Receipt, resolved.UntrustedOnly, resolved.MutedOrDuplicate || state.Standing.CategoryMuted, sequence),
        _ => Stay(item),
    };

    /// <summary>The barrier moves the item to Judged and asks the classifier. The stop-updating label stays set.</summary>
    private static Transition EnterJudged(WorkItem item) =>
        new(item with { Phase = WorkPhase.Judged }, WorkPhase.Judged, [Ask(EffectKind.Classify)]);

    private static Transition FromJudged(FactoryState state, WorkItem item, WorkEvent happened, int sequence) => happened switch
    {
        Resolved resolved => Judge(state, MarkIdea(Taint(item, resolved.UntrustedOnly), resolved.Idea), resolved.Call, resolved.Receipt, resolved.UntrustedOnly, resolved.MutedOrDuplicate || state.Standing.CategoryMuted, sequence),
        VotesReturned votes => Judge(state, MarkIdea(Taint(item, votes.UntrustedOnly), votes.Idea), votes.Call == JudgeCall.Discourse ? JudgeCall.Ask : votes.Call, votes.Receipt, votes.UntrustedOnly, state.Standing.CategoryMuted, sequence),
        RefinementCompleted { Winner: true } when item.Trigger == TriggerKind.Refinement => Policy(state, item),
        RefinementCompleted { Winner: false } when item.Trigger == TriggerKind.Refinement => Leave(item, WorkPhase.Dropped, WorkPhase.Judged, release: true),
        _ => Stay(item),
    };

    private static Transition Judge(FactoryState state, WorkItem item, JudgeCall call, bool receipt, bool untrustedOnly, bool muted, int sequence)
    {
        if (muted || call == JudgeCall.Drop)
        {
            return Leave(item, WorkPhase.Dropped, WorkPhase.Judged, release: true);
        }

        if (call == JudgeCall.Discourse && item.DiscourseUsed)
        {
            call = JudgeCall.Ask;
        }

        if (item.DiscourseUsed is false && call == JudgeCall.Discourse)
        {
            return new Transition(item with { Phase = WorkPhase.Judged, DiscourseUsed = true, OpenedAtSequence = sequence }, WorkPhase.Judged, [Ask(EffectKind.RequestVotes)]);
        }

        if (item.Idea || call == JudgeCall.Hold)
        {
            return Idea(item with { Idea = true }, call, receipt, untrustedOnly, sequence);
        }

        if (call == JudgeCall.Keep && item.Trigger == TriggerKind.Improvement)
        {
            var phase = !receipt || item.UntrustedOnly || untrustedOnly ? WorkPhase.Asking : WorkPhase.Closed;
            return Leave(item with { OpenedAtSequence = sequence }, phase, WorkPhase.Judged, release: true, Ask(EffectKind.EmitFinding));
        }

        if (call == JudgeCall.Keep)
        {
            call = JudgeCall.Ask;
        }

        if (item.Trigger == TriggerKind.Refinement)
        {
            if (!receipt || item.UntrustedOnly || untrustedOnly || call == JudgeCall.Ask || !state.Profile.Allows(EffectKind.RunRefinement))
            {
                return Leave(item with { OpenedAtSequence = sequence }, WorkPhase.Asking, WorkPhase.Judged, release: true, Ask(EffectKind.EmitFinding));
            }

            return new Transition(item with { Phase = WorkPhase.Judged }, WorkPhase.Judged, [Ask(EffectKind.RunRefinement)]);
        }

        if (!receipt || item.UntrustedOnly || untrustedOnly || call == JudgeCall.Ask || !CanChange(state, item))
        {
            return Leave(item with { OpenedAtSequence = sequence }, WorkPhase.Asking, WorkPhase.Judged, release: true, Ask(EffectKind.EmitFinding));
        }

        if (item.Trigger == TriggerKind.Shepherd && item.VerifyFailures > 0)
        {
            return Leave(item with { OpenedAtSequence = sequence }, WorkPhase.Asking, WorkPhase.Judged, release: true);
        }

        return new Transition(item with { Phase = WorkPhase.Changing }, WorkPhase.Changing, [Ask(EffectKind.ProduceChange)]);
    }

    /// <summary>A winner opens one policy pull request. A private bot records a finding instead.</summary>
    private static Transition Policy(FactoryState state, WorkItem item)
    {
        if (state.Profile.Allows(EffectKind.OpenPolicyPr) && !EffectSets.Removed(state.Standing.Flag, EffectKind.OpenPolicyPr))
        {
            return new Transition(item with { Phase = WorkPhase.Checking, WriteAsked = true }, WorkPhase.Checking, [Ask(EffectKind.OpenPolicyPr)]);
        }

        return Leave(item with { OpenedAtSequence = state.Sequence }, WorkPhase.Asking, WorkPhase.Judged, release: true, Ask(EffectKind.EmitFinding));
    }

    /// <summary>
    /// An idea gets a basic feasibility check. One of the best is surfaced for review.
    /// The others are held for a later triage. None of them is built.
    /// </summary>
    private static Transition Idea(WorkItem item, JudgeCall call, bool receipt, bool untrustedOnly, int sequence)
    {
        var feasible = (call is JudgeCall.Ask or JudgeCall.Change) && receipt && !untrustedOnly && !item.UntrustedOnly;
        if (feasible)
        {
            return Leave(item with { OpenedAtSequence = sequence }, WorkPhase.Asking, WorkPhase.Judged, release: true, Ask(EffectKind.EmitFinding));
        }

        return Leave(item with { OpenedAtSequence = sequence }, WorkPhase.Closed, WorkPhase.Judged, release: true, Ask(EffectKind.EmitFinding, heldForLater: true));
    }

    private static WorkItem Taint(WorkItem item, bool untrusted) => untrusted ? item with { UntrustedOnly = true } : item;

    private static WorkItem MarkIdea(WorkItem item, bool idea) => idea || item.Idea ? item with { Idea = true } : item;

    private static bool Frozen(FactoryState state) =>
        !string.IsNullOrEmpty(state.FrozenCommands) && !string.IsNullOrEmpty(state.FrozenTestHash);

    /// <summary>A change is a produce. A refinement asks <see cref="EffectKind.RunRefinement"/> instead.</summary>
    private static bool CanChange(FactoryState state, WorkItem item) =>
        state.Profile.Allows(EffectKind.ProduceChange) && !EffectSets.Removed(state.Standing.Flag, EffectKind.ProduceChange);

    /// <summary>
    /// An improvement may edit an existing layer. A new state, effect, trigger, namespace, or guide is surface,
    /// and so is a diff that touches the machine, the contract, or the held-out packets.
    /// </summary>
    private static bool Grows(WorkItem item, ChangeProduced produced) =>
        item.Trigger == TriggerKind.Improvement && (produced.AddsSurface || produced.TouchesImmutable);

    private static Transition FromChanging(WorkItem item, WorkEvent happened, int sequence)
    {
        if (happened is not ChangeProduced produced)
        {
            return Stay(item);
        }

        if (string.IsNullOrEmpty(produced.DiffHash) || Grows(item, produced))
        {
            return Leave(item with { OpenedAtSequence = sequence }, WorkPhase.Asking, WorkPhase.Changing, release: true);
        }

        return new Transition(
            item with { Phase = WorkPhase.Checking, DiffHash = produced.DiffHash },
            WorkPhase.Checking,
            [Ask(EffectKind.VerifyEvidence)]);
    }

    private static Transition FromChecking(FactoryState state, WorkItem item, WorkEvent happened)
    {
        switch (happened)
        {
            case EvidenceChecked when item.WriteAsked:
                return Stay(item);
            case EvidenceChecked checkedResult:
                var passed = checkedResult.Passed && checkedResult.TestsIntact;
                if (!passed)
                {
                    var failures = item.VerifyFailures + 1;
                    var oneAttempt = item.AddressingReview || item.Gate is not null || item.Trigger is TriggerKind.Shepherd or TriggerKind.Improvement;
                    if (!oneAttempt && failures < 2)
                    {
                        return new Transition(item with { Phase = WorkPhase.Changing, VerifyFailures = failures }, WorkPhase.Changing, [Ask(EffectKind.ProduceChange)]);
                    }

                    var phase = oneAttempt ? WorkPhase.Asking : WorkPhase.Failed;
                    return Leave(item with { VerifyFailures = failures, OpenedAtSequence = state.Sequence }, phase, WorkPhase.Checking, release: true);
                }

                if (item.Trigger == TriggerKind.Refinement)
                {
                    return Stay(item);
                }

                var write = Write(item);
                if (write.Kind == EffectKind.PushPrBranch && !NamesLeasedPullRequest(write.Subject, item.PullRequest))
                {
                    return Leave(item with { OpenedAtSequence = state.Sequence }, WorkPhase.Asking, WorkPhase.Checking, release: true);
                }

                return new Transition(item with { WriteAsked = true }, WorkPhase.Checking, [write]);
            case ReviewReturned review when item.ReviewAsked && !item.ReviewDone:
                return FromReview(state, item, review);
            case Emitted emitted when item.WriteAsked:
                return FromEmitted(state, item, emitted);
            default:
                return Stay(item);
        }
    }

    /// <summary>A draft stays a draft until the other model has reviewed it and the author marks it ready.</summary>
    private static Transition FromReview(FactoryState state, WorkItem item, ReviewReturned review)
    {
        var done = item with { ReviewDone = true };
        return review.Call switch
        {
            ReviewCall.Keep when NamesLeasedPullRequest(item.PullRequest, item.PullRequest) && May(state, EffectKind.MarkReady) =>
                new Transition(done with { ReadyAsked = true }, WorkPhase.Checking, [Ask(EffectKind.MarkReady, subject: item.PullRequest)]),
            ReviewCall.Fix => new Transition(done with { AddressingReview = true, Phase = WorkPhase.Changing, WriteAsked = false }, WorkPhase.Changing, [Ask(EffectKind.ProduceChange)]),
            _ => Leave(done with { OpenedAtSequence = state.Sequence }, WorkPhase.Asking, WorkPhase.Checking, release: true),
        };
    }

    /// <summary>
    /// The draft is open. A review comes next, then <see cref="EffectKind.MarkReady"/>.
    /// A CodeRabbit fix resolves its thread. A shepherd push waits.
    /// </summary>
    private static Transition FromEmitted(FactoryState state, WorkItem item, Emitted emitted)
    {
        var updated = item with { PullRequest = emitted.PullRequest ?? item.PullRequest };
        if (updated.Gate == PullGate.CodeRabbit && !updated.ThreadResolved && !string.IsNullOrEmpty(updated.ThreadId) && May(state, EffectKind.ResolveThread))
        {
            return new Transition(updated with { ThreadResolved = true }, WorkPhase.Checking, [Ask(EffectKind.ResolveThread, subject: updated.ThreadId)]);
        }

        if (Establishes(updated) && !updated.ReviewAsked && May(state, EffectKind.MarkReady))
        {
            return new Transition(updated with { ReviewAsked = true }, WorkPhase.Checking, [Ask(EffectKind.RunReview)]);
        }

        if (Establishes(updated) && updated.ReviewDone && !updated.ReadyAsked && NamesLeasedPullRequest(updated.PullRequest, updated.PullRequest) && May(state, EffectKind.MarkReady))
        {
            return new Transition(updated with { ReadyAsked = true }, WorkPhase.Checking, [Ask(EffectKind.MarkReady, subject: updated.PullRequest)]);
        }

        return Leave(updated, WorkPhase.Waiting, WorkPhase.Checking, release: true);
    }

    private static Transition FromWaiting(WorkItem item, WorkEvent happened, int sequence) => happened switch
    {
        GateObserved observed when observed.Gate is PullGate.CheckFailed or PullGate.CodeRabbit => new Transition(
            item with
            {
                Phase = WorkPhase.Queued,
                LeaseHeld = false,
                Gate = observed.Gate,
                ThreadId = observed.ThreadId,
                ThreadResolved = false,
                WriteAsked = false,
                VerifyFailures = 0,
                DiffHash = null,
            },
            WorkPhase.Queued,
            [Ask(EffectKind.ReadWatermark)]),
        GateObserved { Gate: PullGate.HumanThread or PullGate.ChangesRequested } =>
            new Transition(item with { Phase = WorkPhase.Asking, OpenedAtSequence = sequence }, WorkPhase.Waiting, []),
        Verdict or AgedOut => new Transition(item with { Phase = WorkPhase.Closed, LeaseHeld = false }, WorkPhase.Waiting, []),
        _ => Stay(item),
    };

    private static Transition Quiet(WorkItem item, PullGate gate, string? threadId)
    {
        var stored = item with { Gate = gate, ThreadId = threadId };
        return gate switch
        {
            PullGate.ConflictNotHead => new Transition(stored with { Phase = WorkPhase.Asking }, WorkPhase.Queued, [Ask(EffectKind.EmitFinding)]),
            PullGate.HumanThread or PullGate.ChangesRequested => new Transition(stored with { Phase = WorkPhase.Asking }, WorkPhase.Queued, []),
            PullGate.BehindNotHead or PullGate.Draft or PullGate.Closed => new Transition(stored with { Phase = WorkPhase.Skipped }, WorkPhase.Queued, []),
            _ => new Transition(stored, WorkPhase.Queued, [Ask(EffectKind.ReadWatermark)]),
        };
    }

    private static bool Writes(PullGate gate) =>
        gate is PullGate.CheckFailed or PullGate.CodeRabbit or PullGate.LandingRebase;

    /// <summary>
    /// Triage resolves a conflict or a blocking check after the shepherd has stopped,
    /// and only for a pull request the owner or the factory app opened.
    /// </summary>
    private static bool TriageWrites(WorkItem item) =>
        item.Trigger == TriggerKind.Triage
        && item.PrimaryStopped
        && item.Author is PullAuthor.Owner or PullAuthor.FactoryApp
        && item.Gate is PullGate.ConflictNotHead or PullGate.CheckFailed;

    private static bool Establishes(WorkItem item) =>
        item.Trigger is TriggerKind.Task or TriggerKind.Improvement;

    private static bool May(FactoryState state, EffectKind kind) =>
        state.Profile.Allows(kind) && !EffectSets.Removed(state.Standing.Flag, kind);

    private static Transition FromAsking(FactoryState state, WorkItem item, WorkEvent happened)
    {
        if (happened is AgedOut && state.LastHumanSequence > item.OpenedAtSequence)
        {
            return Stay(item);
        }

        return happened switch
        {
            Answer when item.Trigger == TriggerKind.Task && !Frozen(state) => Stay(item),
            Answer => new Transition(item with { Phase = WorkPhase.Queued, LeaseHeld = false }, WorkPhase.Queued, [Ask(EffectKind.ReadWatermark)]),
            Verdict or AgedOut => new Transition(item with { Phase = WorkPhase.Closed, LeaseHeld = false }, WorkPhase.Asking, []),
            _ => Stay(item),
        };
    }

    private static Asked Write(WorkItem item)
    {
        if (item.Trigger is TriggerKind.Shepherd or TriggerKind.Triage || item.AddressingReview || (item.Gate is { } gate && Writes(gate)))
        {
            return Ask(EffectKind.PushPrBranch, item.DiffHash, item.PullRequest);
        }

        return Ask(EffectKind.OpenDraftPr, item.DiffHash, item.PullRequest);
    }

    private static WorkPhase? Blocked(FactoryState state, TriggerKind trigger)
    {
        var caps = state.Caps;
        if (caps.TokensThisItem >= caps.TokenItemCap)
        {
            return WorkPhase.Expired;
        }

        if (caps.TokensToday >= caps.TokenDayCap)
        {
            return WorkPhase.Parked;
        }

        if (trigger == TriggerKind.Task
            && (caps.OpenTaskDrafts >= caps.TaskDraftCap
                || caps.OwnerOpenPullRequests >= caps.OwnerPullRequestCap
                || caps.OpenBotRepoDrafts >= caps.BotRepoDraftCap))
        {
            return WorkPhase.Parked;
        }

        if (trigger == TriggerKind.Improvement
            && (caps.OwnerOpenPullRequests >= caps.OwnerPullRequestCap || caps.OpenBotRepoDrafts >= caps.BotRepoDraftCap))
        {
            return WorkPhase.Parked;
        }

        return null;
    }

    private static BotStanding Narrow(BotStanding standing, WorkEvent happened) => happened switch
    {
        RevertAttributed => standing with { Flag = Lower(standing.Flag, StandDown.Narrowed) },
        CalibrationScored scored when scored.Score < scored.Baseline => standing with { Flag = Lower(standing.Flag, StandDown.Narrowed) },
        RefinementCompleted { Winner: false } when standing.FailedRefinements + 1 >= 2 => standing with { Flag = StandDown.Quarantined, FailedRefinements = standing.FailedRefinements + 1 },
        RefinementCompleted { Winner: true } => standing with { FailedRefinements = 0 },
        RefinementCompleted { Winner: false } => standing with { FailedRefinements = standing.FailedRefinements + 1 },
        PolicyMerged => standing with { Flag = StandDown.Clear, FailedRefinements = 0 },
        QuarantineLifted => standing with { Flag = StandDown.Clear, FailedRefinements = 0 },
        CategoryUnmuted => standing with { CategoryMuted = false },
        _ => standing,
    };

    private static StandDown Lower(StandDown current, StandDown floor) =>
        current == StandDown.Quarantined ? current : floor;

    private static (string? Commands, string? Hash) Freeze(FactoryState state, WorkEvent happened) => happened switch
    {
        LabelledReady ready when !string.IsNullOrEmpty(ready.Commands) && !string.IsNullOrEmpty(ready.TestFileHash) => (ready.Commands, ready.TestFileHash),
        _ => (state.FrozenCommands, state.FrozenTestHash),
    };

    private static WorkItem Item(FactoryState state, Triggered triggered, WorkPhase phase, int sequence) => new(
        phase,
        triggered.BotId,
        triggered.Target,
        triggered.Trigger,
        triggered.PullRequest,
        LeaseHeld: false,
        DiscourseUsed: false,
        VerifyFailures: 0,
        DiffHash: null,
        StopUpdating: false,
        OpenedAtSequence: sequence,
        UntrustedOnly: false,
        WriteAsked: false,
        Gate: triggered.Gate,
        ThreadId: triggered.ThreadId,
        Author: triggered.Author,
        PrimaryStopped: triggered.PrimaryStopped);

    private static Transition Leave(WorkItem item, WorkPhase phase, WorkPhase allow, bool release, params Asked[] extra)
    {
        var asked = new List<Asked>(extra);
        if (release && EffectSets.In(allow).Contains(EffectKind.ReleaseLease))
        {
            asked.Add(Ask(EffectKind.ReleaseLease));
        }

        if (item.StopUpdating)
        {
            asked.Add(Ask(EffectKind.ApplyLabel, subject: item.PullRequest, labelSet: false));
        }

        return new Transition(item with { Phase = phase, LeaseHeld = !release && item.LeaseHeld, StopUpdating = false }, allow, asked);
    }

    /// <summary>
    /// A set that stand-down removed was never applied, so the item does not remember one. A clear that was
    /// removed left the label in place.
    /// </summary>
    private static WorkItem? LabelStuck(Transition transition, IReadOnlyList<WorkEffect> effects)
    {
        var item = transition.Item;
        if (item is null)
        {
            return null;
        }

        var wantedSet = false;
        var wantedClear = false;
        foreach (var asked in transition.Asked)
        {
            if (asked.Kind != EffectKind.ApplyLabel)
            {
                continue;
            }

            if (asked.LabelSet)
            {
                wantedSet = true;
            }
            else
            {
                wantedClear = true;
            }
        }

        var keptSet = effects.Any(effect => effect.Kind == EffectKind.ApplyLabel && effect.LabelSet);
        var keptClear = effects.Any(effect => effect.Kind == EffectKind.ApplyLabel && !effect.LabelSet);
        if (wantedSet && !keptSet)
        {
            return item with { StopUpdating = false };
        }

        if (wantedClear && !keptClear)
        {
            return item with { StopUpdating = true };
        }

        return item;
    }

    private static Transition Stay(WorkItem? item) => new(item, item?.Phase ?? WorkPhase.Queued, []);

    private static Asked Ask(EffectKind kind, string? diffHash = null, string? subject = null, bool labelSet = false, bool heldForLater = false) =>
        new(kind, diffHash, subject, labelSet, heldForLater);

    private static List<WorkEffect> Permit(
        string workId,
        int sequence,
        WorkPhase allow,
        string? pullRequest,
        BotProfile profile,
        BotStanding standing,
        IReadOnlyList<Asked> asked)
    {
        var kept = new List<WorkEffect>(asked.Count);
        var allowed = EffectSets.In(allow);
        foreach (var effect in asked)
        {
            if (!allowed.Contains(effect.Kind) || !profile.Allows(effect.Kind) || EffectSets.Removed(standing.Flag, effect.Kind))
            {
                continue;
            }

            if (effect.Kind is EffectKind.PushPrBranch or EffectKind.OpenDraftPr && string.IsNullOrEmpty(effect.DiffHash))
            {
                continue;
            }

            if (effect.Kind == EffectKind.PushPrBranch && !NamesLeasedPullRequest(effect.Subject, pullRequest))
            {
                continue;
            }

            if (effect.Kind == EffectKind.MarkReady && !NamesLeasedPullRequest(effect.Subject, pullRequest))
            {
                continue;
            }

            if (effect.Kind == EffectKind.ResolveThread && (string.IsNullOrEmpty(effect.Subject) || effect.Subject.Contains('/', StringComparison.Ordinal)))
            {
                continue;
            }

            kept.Add(new WorkEffect(effect.Kind, WorkEffect.KeyFor(workId, sequence, kept.Count), effect.DiffHash, effect.Subject, effect.LabelSet, effect.HeldForLater));
        }

        return kept;
    }

    private static bool NamesLeasedPullRequest(string? subject, string? pullRequest) =>
        subject is not null
        && string.Equals(subject, pullRequest, StringComparison.Ordinal)
        && !subject.Contains('/', StringComparison.Ordinal)
        && !DefaultBranches.Contains(subject);

    private readonly record struct Asked(EffectKind Kind, string? DiffHash, string? Subject, bool LabelSet, bool HeldForLater);

    private readonly record struct Transition(WorkItem? Item, WorkPhase Allow, IReadOnlyList<Asked> Asked);
}
