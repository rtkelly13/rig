namespace Rig.Core.Bots.Machines;

/// <summary>
/// Closed hierarchy of domain events in the factory work machine (<c>docs/factory/events-and-effects.md</c>).
/// System events derive from <see cref="SystemEvent"/>; human-only events derive from <see cref="HumanEvent"/>.
/// </summary>
public abstract record WorkEvent
{
    private protected WorkEvent()
    {
    }

    /// <summary>Whether this event was authored by the system or a verified human actor.</summary>
    public abstract EventActor Actor { get; }
}

/// <summary>Base type for all system-sourced events. System events can never clear stand-down flags, unmute categories, or reset the age clock.</summary>
public abstract record SystemEvent : WorkEvent
{
    private protected SystemEvent()
    {
    }

    /// <inheritdoc />
    public sealed override EventActor Actor => EventActor.System;
}

/// <summary>
/// Base type for all human-sourced events (<c>Verdict</c>, <c>Answer</c>, <c>LabelledReady</c>,
/// <c>QueuedToLand</c>, <c>PolicyMerged</c>, <c>CategoryUnmuted</c>, <c>QuarantineLifted</c>).
/// Requires a verified <see cref="HumanActor"/> so no bot or system path can construct one.
/// </summary>
public abstract record HumanEvent : WorkEvent
{
    private protected HumanEvent(HumanActor humanActor)
    {
        ArgumentNullException.ThrowIfNull(humanActor);
        HumanActor = humanActor;
    }

    /// <summary>The verified human actor who authored this event.</summary>
    public HumanActor HumanActor { get; }

    /// <inheritdoc />
    public sealed override EventActor Actor => EventActor.Human;
}

/// <summary>One append-only ledger record on stream <c>work/&lt;id&gt;</c>.</summary>
/// <param name="StreamId">Stream identifier (<c>work/&lt;id&gt;</c>).</param>
/// <param name="Sequence">Monotonic sequence number within the stream.</param>
/// <param name="Payload">Typed domain event payload.</param>
/// <param name="OccurredAt">Event timestamp supplied by the host (never read from a clock inside <c>Step</c>).</param>
/// <param name="PolicyCommit">Policy commit SHA active when this event was recorded.</param>
/// <param name="ModelId">Model identifier active when this event was recorded.</param>
public sealed record LedgerEvent(
    string StreamId,
    long Sequence,
    WorkEvent Payload,
    DateTimeOffset OccurredAt,
    string PolicyCommit = "policy-sha",
    string ModelId = "model-id");

// --- Human events (7) ---

/// <summary>Human verdict on a finding (<c>useful</c>, <c>not useful</c>, <c>snooze</c>, <c>accept risk</c>).</summary>
public sealed record VerdictEvent(
    HumanActor HumanActor,
    string FindingId,
    string Category,
    VerdictOutcome Outcome) : HumanEvent(HumanActor);

/// <summary>Human answer to a question on a work item.</summary>
public sealed record AnswerEvent(
    HumanActor HumanActor,
    string QuestionId,
    string Response,
    string? ChosenOption = null,
    bool Requeue = false) : HumanEvent(HumanActor);

/// <summary>Human applied <c>ready-for-agent</c> to an issue, freezing its verification commands and test-file hash.</summary>
public sealed record LabelledReadyEvent(
    HumanActor HumanActor,
    string IssueRef,
    ValueList<string> FrozenCommands,
    string TestFileHash) : HumanEvent(HumanActor);

/// <summary>Human queued a pull request to land (enabled auto-merge).</summary>
public sealed record QueuedToLandEvent(
    HumanActor HumanActor,
    PullRequestTarget PullRequest,
    bool RepositoryHasMergeQueue = false) : HumanEvent(HumanActor);

/// <summary>Human merged a policy pull request.</summary>
public sealed record PolicyMergedEvent(
    HumanActor HumanActor,
    string PolicyCommit) : HumanEvent(HumanActor);

/// <summary>Human unmuted a category for this bot.</summary>
public sealed record CategoryUnmutedEvent(
    HumanActor HumanActor,
    string Category) : HumanEvent(HumanActor);

/// <summary>Human lifted a quarantine on this bot.</summary>
public sealed record QuarantineLiftedEvent(
    HumanActor HumanActor,
    string Reason) : HumanEvent(HumanActor);

// --- System events (21) ---

/// <summary>Starts a work item for one bot over one target.</summary>
public sealed record TriggeredEvent(
    string BotId,
    WorkTarget Target,
    WorkTrigger Trigger,
    WorkKind WorkKind = WorkKind.Finding) : SystemEvent;

/// <summary>Watermark changed during precheck.</summary>
public sealed record PrecheckPassedEvent(WorkWatermark Watermark) : SystemEvent;

/// <summary>Watermark did not change during precheck.</summary>
public sealed record PrecheckSkippedEvent(WorkWatermark Watermark) : SystemEvent;

/// <summary>Lease and cap slot were granted atomically.</summary>
public sealed record LeaseGrantedEvent(string LeaseId, CapReservation Reservation) : SystemEvent;

/// <summary>Lease and cap slot reservation was denied because a cap was held.</summary>
public sealed record LeaseDeniedEvent(string LeaseId, CapReservation Reservation) : SystemEvent;

/// <summary>A cap counter freed capacity so a parked item may resume.</summary>
public sealed record CapacityFreedEvent(CapKind Counter) : SystemEvent;

/// <summary>An active lease expired without a heartbeat (or per-item token budget elapsed).</summary>
public sealed record LeaseExpiredEvent(string LeaseId) : SystemEvent;

/// <summary>One collector plug-in returned claims.</summary>
public sealed record CollectorReturnedEvent(string Module, ValueList<Claim> Claims) : SystemEvent;

/// <summary>One collector plug-in timed out.</summary>
public sealed record CollectorTimedOutEvent(string Module) : SystemEvent;

/// <summary>All collectors returned or timed out; barrier closed.</summary>
public sealed record BarrierClosedEvent(
    ValueList<string> ModulesReturned,
    ValueList<string> ModulesMissing) : SystemEvent;

/// <summary>Classifier resolved claims into clusters.</summary>
public sealed record ResolvedEvent(ValueList<ClaimCluster> Clusters) : SystemEvent;

/// <summary>Voters returned results for one ambiguous cluster.</summary>
public sealed record VotesReturnedEvent(string ClusterId, ValueList<Vote> Votes) : SystemEvent;

/// <summary>Fresh-sandbox verification of frozen commands completed.</summary>
public sealed record EvidenceCheckedEvent(
    bool Passed,
    string? Receipt,
    ValueList<string> CommandsExecuted,
    string? ObservedTestFileHash) : SystemEvent;

/// <summary>Producer sandbox finished with a diff hash or a question for a human.</summary>
public sealed record ChangeProducedEvent(
    string DiffHash,
    string? CommitSha = null,
    ValueList<string>? TouchedPaths = null,
    string? ProducerQuestion = null) : SystemEvent;

/// <summary>Host recorded completion of a write effect.</summary>
public sealed record EmittedEvent(
    string FindingId,
    PullRequestTarget? PullRequest = null,
    string? Category = null) : SystemEvent;

/// <summary>Host reported failure of an effect execution.</summary>
public sealed record EffectFailedEvent(
    string EffectKey,
    bool Fatal,
    string Reason) : SystemEvent;

/// <summary>A bot-originated pull request was reverted on the default branch.</summary>
public sealed record RevertAttributedEvent(
    string RevertedCommit,
    PullRequestTarget OriginatingPullRequest) : SystemEvent;

/// <summary>Nightly calibration replay produced a score against baseline.</summary>
public sealed record CalibrationScoredEvent(double Score, double Baseline) : SystemEvent;

/// <summary>Refinement packet replay finished with or without a winner.</summary>
public sealed record RefinementCompletedEvent(
    bool Winner,
    string? CandidatePolicyDiffHash = null) : SystemEvent;

/// <summary>Liveness watcher noticed a missed schedule window.</summary>
public sealed record RunMissedEvent(string ExpectedWindow) : SystemEvent;

/// <summary>Age clock expired an open finding or draft with no human event inside the expiry window.</summary>
public sealed record AgedOutEvent(string FindingId) : SystemEvent;
