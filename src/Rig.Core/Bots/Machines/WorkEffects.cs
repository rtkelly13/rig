namespace Rig.Core.Bots.Machines;

/// <summary>
/// Closed hierarchy of effects that <see cref="WorkMachine.Step"/> may request from the host (ADR 0031).
/// Merge, approve, mark-ready, general public comments, resolving human or non-allowlisted threads,
/// pushing a default branch, and writing policy files are not represented in this type.
/// </summary>
public abstract record WorkEffect
{
    private protected WorkEffect()
    {
    }

    /// <summary>The closed-set kind of this effect.</summary>
    public abstract EffectKind Kind { get; }
}

/// <summary>An effect returned by <see cref="WorkMachine.Step"/> with its deterministic idempotency key.</summary>
/// <param name="IdempotencyKey">Deterministic key in the form <c>work/&lt;id&gt;:&lt;sequence&gt;:&lt;index&gt;</c>.</param>
/// <param name="Index">Zero-based index of this effect in the step's returned effect list.</param>
/// <param name="AuthorizingState">The work state whose allowed-effect set authorizes this effect.</param>
/// <param name="Effect">The requested effect.</param>
public sealed record ScheduledEffect(
    string IdempotencyKey,
    int Index,
    WorkState AuthorizingState,
    WorkEffect Effect);

/// <summary>Read and compare the target's watermark.</summary>
public sealed record ReadWatermarkEffect(WorkTarget Target) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.ReadWatermark;
}

/// <summary>Atomically acquire the lease and cap slot.</summary>
public sealed record AcquireLeaseEffect(string WorkItemId, WorkTarget Target, CapKind Cap) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.AcquireLease;
}

/// <summary>Renew an active lease heartbeat.</summary>
public sealed record RenewLeaseEffect(string LeaseId) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.RenewLease;
}

/// <summary>Release an active lease and cap slot.</summary>
public sealed record ReleaseLeaseEffect(string LeaseId) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.ReleaseLease;
}

/// <summary>Start one collector plug-in on the target.</summary>
public sealed record RunCollectorEffect(string Module, WorkTarget Target) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.RunCollector;
}

/// <summary>Run the classifier over anonymised claims.</summary>
public sealed record ClassifyEffect(ValueList<Claim> Claims) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.Classify;
}

/// <summary>Run one discourse voting round on an ambiguous cluster.</summary>
public sealed record RequestVotesEffect(string ClusterId, ValueList<Claim> Claims) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.RequestVotes;
}

/// <summary>Run the producer plug-in in a credential-free sandbox to return a diff.</summary>
public sealed record ProduceChangeEffect(
    WorkTarget Target,
    int Attempt,
    ValueList<string> FrozenCommands) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.ProduceChange;
}

/// <summary>Run the frozen verification commands in a fresh sandbox and verify test-file hashes.</summary>
public sealed record VerifyEvidenceEffect(
    string DiffHash,
    ValueList<string> FrozenCommands,
    string? ExpectedTestFileHash) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.VerifyEvidence;
}

/// <summary>Record a finding on this work item.</summary>
public sealed record EmitFindingEffect(
    string FindingId,
    string Category,
    string EvidenceHash,
    string Summary) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.EmitFinding;
}

/// <summary>Open a draft pull request from a diff previously returned by <see cref="ProduceChangeEffect"/>.</summary>
public sealed record OpenDraftPrEffect(
    string Repository,
    string BranchName,
    string DiffHash,
    PullRequestTarget? TargetPullRequest = null) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.OpenDraftPr;
}

/// <summary>Set or clear one label on the leased pull request.</summary>
public sealed record ApplyLabelEffect(
    PullRequestTarget PullRequest,
    string Label,
    LabelAction Action) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.ApplyLabel;
}

/// <summary>Close one of this bot's own aged-out drafts and release its slot.</summary>
public sealed record CloseDraftPrEffect(
    PullRequestTarget PullRequest,
    string Reason) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.CloseDraftPr;
}

/// <summary>Push a diff previously returned by <see cref="ProduceChangeEffect"/> onto the leased non-default pull request branch.</summary>
public sealed record PushPrBranchEffect(
    PullRequestTarget PullRequest,
    string BranchName,
    string DiffHash,
    string CommitSha) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.PushPrBranch;
}

/// <summary>
/// Resolve a review thread authored by an allowlisted automated reviewer on the leased non-fork pull request,
/// paired with <see cref="PushPrBranchEffect"/> and citing its commit SHA.
/// </summary>
public sealed record ResolveThreadEffect(
    PullRequestTarget PullRequest,
    string ThreadId,
    string ReviewerLogin,
    string FixCommitSha) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.ResolveThread;
}

/// <summary>Store the daily brief.</summary>
public sealed record PublishBriefEffect(ValueList<string> FindingIds) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.PublishBrief;
}

/// <summary>Post a brief summary to Orca bot chat.</summary>
public sealed record PostChatEffect(string Summary) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.PostChat;
}

/// <summary>Stage a note in the private vault staging folder.</summary>
public sealed record StageVaultNoteEffect(string FindingId, string NoteSlug) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.StageVaultNote;
}

/// <summary>Replay the held-out packet suite during refinement.</summary>
public sealed record RunRefinementEffect(string BotId) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.RunRefinement;
}

/// <summary>Replay the calibration packet suite and score against baseline.</summary>
public sealed record RunCalibrationEffect(string BotId) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.RunCalibration;
}

/// <summary>Open a policy pull request in rig for a winning public-zone refinement candidate.</summary>
public sealed record OpenPolicyPrEffect(string BotId, string CandidatePolicyDiffHash) : WorkEffect
{
    /// <inheritdoc />
    public override EffectKind Kind => EffectKind.OpenPolicyPr;
}
