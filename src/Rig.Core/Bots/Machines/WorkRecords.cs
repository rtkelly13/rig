namespace Rig.Core.Bots.Machines;

/// <summary>
/// A verified human actor identity required to construct any <see cref="HumanEvent"/>.
/// Rejects blank names and bot or system identities so only a human-sourced path can construct human events.
/// </summary>
public sealed record HumanActor
{
    private HumanActor(string login) => Login = login;

    /// <summary>The verified human login.</summary>
    public string Login { get; }

    /// <summary>Creates a verified <see cref="HumanActor"/> after rejecting empty, bot, or system identities.</summary>
    /// <param name="login">The human account login.</param>
    /// <returns>A validated human actor identity.</returns>
    public static HumanActor Verified(string login)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        var trimmed = login.Trim();
        if (IsBotOrSystemIdentity(trimmed))
        {
            throw new ArgumentException($"Actor '{trimmed}' is a bot or system identity and cannot author a human event.", nameof(login));
        }

        return new HumanActor(trimmed);
    }

    /// <summary>Whether <paramref name="login"/> looks like a bot or system identity.</summary>
    public static bool IsBotOrSystemIdentity(string login)
    {
        ArgumentNullException.ThrowIfNull(login);
        var trimmed = login.Trim();
        return trimmed.Length == 0
            || trimmed.Equals("system", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("bot", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("[bot]", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("bot/", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("rig-bot", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>A pull request targeted by a work item.</summary>
/// <param name="Repository">Repository slug (<c>owner/name</c>).</param>
/// <param name="Number">Pull request number.</param>
/// <param name="BranchName">Head branch name.</param>
/// <param name="DefaultBranchName">Repository default branch name (for example, <c>main</c>).</param>
/// <param name="IsFork">Whether the pull request originates from an external fork.</param>
/// <param name="IsDependencyBotPr">Whether the pull request is maintained by a dependency bot such as Renovate or Dependabot.</param>
public sealed record PullRequestTarget(
    string Repository,
    int Number,
    string BranchName,
    string DefaultBranchName = "main",
    bool IsFork = false,
    bool IsDependencyBotPr = false)
{
    /// <summary>Whether <see cref="BranchName"/> targets the repository default branch.</summary>
    public bool IsDefaultBranch =>
        string.IsNullOrWhiteSpace(BranchName)
        || BranchName.Equals(DefaultBranchName, StringComparison.OrdinalIgnoreCase)
        || BranchName.Equals("main", StringComparison.OrdinalIgnoreCase)
        || BranchName.Equals("master", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A review thread attached to a pull request target.</summary>
/// <param name="ThreadId">Opaque GitHub review thread identifier.</param>
/// <param name="ReviewerLogin">Author login of the review thread.</param>
/// <param name="IsDisputedOrDesignCall">Whether the comment is disputed or calls for a design decision.</param>
public sealed record ReviewThreadTarget(
    string ThreadId,
    string ReviewerLogin,
    bool IsDisputedOrDesignCall = false);

/// <summary>The target of one work item.</summary>
/// <param name="Repository">Repository slug (<c>owner/name</c>).</param>
/// <param name="Scope">Scope identifier (branch, PR, issue, or vault scope).</param>
/// <param name="PullRequest">Targeted pull request, if any.</param>
/// <param name="IssueRef">Targeted issue reference, if any.</param>
/// <param name="ReviewThread">Targeted review thread, if any.</param>
public sealed record WorkTarget(
    string Repository,
    string Scope,
    PullRequestTarget? PullRequest = null,
    string? IssueRef = null,
    ReviewThreadTarget? ReviewThread = null);

/// <summary>Watermark snapshot used during precheck.</summary>
/// <param name="HeadCommit">Head commit SHA.</param>
/// <param name="CheckConclusionsHash">Hash of required-check conclusions.</param>
/// <param name="ReviewThreadWatermark">Review-thread watermark token.</param>
/// <param name="HasConflict">Whether the pull request conflicts with its base.</param>
/// <param name="IsQueuedToLand">Whether auto-merge / landing queue flag is set.</param>
public sealed record WorkWatermark(
    string HeadCommit,
    string CheckConclusionsHash,
    string ReviewThreadWatermark,
    bool HasConflict = false,
    bool IsQueuedToLand = false);

/// <summary>Cap slot reservation taken atomically with a lease.</summary>
/// <param name="Cap">Cap counter reserved.</param>
/// <param name="SlotId">Opaque slot identifier.</param>
public sealed record CapReservation(CapKind Cap, string SlotId);

/// <summary>One claim returned by a collector.</summary>
/// <param name="ClaimId">Stable identifier for this claim.</param>
/// <param name="Category">Finding category (used for per-category muting).</param>
/// <param name="Trust">Trust classification of the claim source.</param>
/// <param name="HasReceipt">Whether the factual claim carries a receipt (commit, reproduction, or issue).</param>
/// <param name="EvidenceHash">Hash of supporting evidence.</param>
/// <param name="Summary">Short summary of the claim.</param>
public sealed record Claim(
    string ClaimId,
    string Category,
    ClaimTrust Trust,
    bool HasReceipt,
    string EvidenceHash,
    string Summary);

/// <summary>One classified cluster of claims produced by <see cref="EffectKind.Classify"/>.</summary>
/// <param name="ClusterId">Cluster identifier.</param>
/// <param name="FindingId">Stable finding identity (<c>&lt;owner&gt;/&lt;repo&gt;:&lt;domain&gt;:&lt;slug&gt;</c>).</param>
/// <param name="Category">Finding category.</param>
/// <param name="Claims">Claims belonging to this cluster.</param>
/// <param name="IsAmbiguous">Whether the cluster is ambiguous and eligible for one discourse round.</param>
/// <param name="PriorRejectionsCount">Number of similar findings previously rejected for this bot.</param>
/// <param name="IsSuppressed">Whether policy suppresses this cluster.</param>
/// <param name="RequiresHumanDecision">Whether the cluster explicitly requires a person to decide.</param>
/// <param name="ChangeRequested">Whether the classifier proposes entering <see cref="WorkState.Changing"/>.</param>
public sealed record ClaimCluster(
    string ClusterId,
    string FindingId,
    string Category,
    ValueList<Claim> Claims,
    bool IsAmbiguous = false,
    int PriorRejectionsCount = 0,
    bool IsSuppressed = false,
    bool RequiresHumanDecision = false,
    bool ChangeRequested = false)
{
    /// <summary>Whether every claim in this cluster is untrusted (or the cluster has no claims).</summary>
    public bool IsUntrustedOnly => Claims.Count == 0 || Claims.All(claim => claim.Trust == ClaimTrust.Untrusted);

    /// <summary>Whether any claim in this cluster lacks a receipt.</summary>
    public bool HasClaimWithoutReceipt => Claims.Any(claim => !claim.HasReceipt);

    /// <summary>Evidence hash representing this cluster.</summary>
    public string EvidenceHash => Claims.Count > 0 ? Claims[0].EvidenceHash : ClusterId;
}

/// <summary>One voter response during a discourse round.</summary>
/// <param name="VoterId">Anonymised voter identifier.</param>
/// <param name="Accepts">Whether the voter supports the cluster.</param>
/// <param name="Summary">Short rationale.</param>
public sealed record Vote(string VoterId, bool Accepts, string Summary);

/// <summary>Finding record folded onto a work item.</summary>
/// <param name="FindingId">Stable finding identity.</param>
/// <param name="Category">Finding category.</param>
/// <param name="EvidenceHash">Evidence hash.</param>
/// <param name="Action">Recorded action or outcome.</param>
/// <param name="Verdict">Latest human verdict, if any.</param>
/// <param name="Open">Whether the finding is still open.</param>
public sealed record FindingRecord(
    string FindingId,
    string Category,
    string EvidenceHash,
    string Action,
    VerdictOutcome? Verdict = null,
    bool Open = true);

/// <summary>Declarative configuration row for one bot (ADR 0031: a bot is data, not code).</summary>
/// <param name="BotId">Unique bot identifier.</param>
/// <param name="TrustZone">Trust zone restricting which effects this bot may ever request.</param>
/// <param name="AllowedEffects">Effects declared in this bot's config.</param>
/// <param name="CollectorModules">Collector plug-in module names launched on <see cref="WorkState.Held"/>.</param>
/// <param name="AllowlistedReviewers">Automated reviewer logins allowed to trigger shepherd fixes and thread resolution.</param>
/// <param name="StopUpdatingLabel">Label toggled by the shepherd on dependency-bot pull requests.</param>
/// <param name="NotUsefulThreshold">Fraction of <see cref="VerdictOutcome.NotUseful"/> verdicts over the window that narrows the bot.</param>
/// <param name="MinVerdictsForNarrowing">Minimum verdicts required before precision narrowing triggers (default 20).</param>
/// <param name="CategoryMuteThreshold">Fraction of <see cref="VerdictOutcome.NotUseful"/> verdicts in one category that mutes it.</param>
/// <param name="MinCategoryVerdictsForMuting">Minimum verdicts in one category before muting triggers.</param>
/// <param name="MaxVerifyRounds">Maximum verification rounds before <see cref="WorkState.Failed"/> (default 2).</param>
public sealed record BotConfig(
    string BotId,
    TrustZone TrustZone,
    ValueList<EffectKind> AllowedEffects,
    ValueList<string> CollectorModules,
    ValueStringSet AllowlistedReviewers,
    string StopUpdatingLabel = "stop-updating",
    double NotUsefulThreshold = 0.10,
    int MinVerdictsForNarrowing = 20,
    double CategoryMuteThreshold = 0.25,
    int MinCategoryVerdictsForMuting = 4,
    int MaxVerifyRounds = 2)
{
    /// <summary>Whether <paramref name="reviewerLogin"/> is in this bot's allowlisted automated reviewers.</summary>
    public bool IsAllowlistedReviewer(string reviewerLogin)
    {
        ArgumentNullException.ThrowIfNull(reviewerLogin);
        return AllowlistedReviewers.ContainsIgnoreCase(reviewerLogin);
    }

    /// <summary>Whether <paramref name="effect"/> is listed in this bot's config.</summary>
    public bool AllowsEffect(EffectKind effect) => AllowedEffects.Contains(effect);
}
