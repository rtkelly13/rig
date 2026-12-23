using System.Text.Json.Serialization;

namespace Rig.Core.Bots;

/// <summary>Whether a silent collector is deterministic static analysis or probabilistic LLM inference.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CollectorKind>))]
public enum CollectorKind
{
    /// <summary>Deterministic analyzer (CodeQL, Qodana, Diffra, ls-lint, failing test).</summary>
    Deterministic,

    /// <summary>LLM-backed reviewer or specialist (Pi on Bedrock, OpenCode, PR-Agent, Roborev, Kodus).</summary>
    Llm,
}

/// <summary>Security and data-egress boundary assigned to a factory module.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TrustZone>))]
public enum TrustZone
{
    /// <summary>Public-safe OSS automation: zero access to obsidian-vault, hearth, or personal Drive.</summary>
    PublicSdlc,

    /// <summary>Private professional zone (obsidian-vault / open-knowledge): zero public GitHub write access.</summary>
    PrivateVault,
}

/// <summary>Decision-model classification of how two review claims relate.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimRelation>))]
public enum ClaimRelation
{
    /// <summary>Same issue restated by two tools.</summary>
    Duplicate,

    /// <summary>Different symptoms tracing back to one root defect.</summary>
    SameRootCause,

    /// <summary>Claims directly disagree on whether code is defective or how to change it.</summary>
    Contradictory,

    /// <summary>Unrelated concerns.</summary>
    Independent,
}

/// <summary>Structured vote cast during bounded 1-round anonymized cross-examination.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DiscourseVoteKind>))]
public enum DiscourseVoteKind
{
    /// <summary>Confirms the concern with independent reasoning.</summary>
    Concur,

    /// <summary>Concedes after seeing counter-evidence.</summary>
    Withdraw,

    /// <summary>Maintains disagreement and names a falsifiable check or experiment to settle it.</summary>
    MaintainDissent,
}

/// <summary>Final quorum disposition for a correlated cluster of claims.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClusterOutcome>))]
public enum ClusterOutcome
{
    /// <summary>Cleared weighted quorum and binary evidence gates; ready to surface or escalate.</summary>
    Consensus,

    /// <summary>Reviewers disagreed after 1 anonymized round; surfaced explicitly as SPLIT with settling experiment.</summary>
    SplitDissent,

    /// <summary>Filtered as low-signal noise, nitpick, unsupported claim, or withdrawn during discourse.</summary>
    Suppressed,
}

/// <summary>Normalized claim emitted by any silent collector (static analyzer or LLM reviewer).</summary>
public sealed record ReviewClaim(
    string Id,
    string Collector,
    CollectorKind Kind,
    string ModelFamily,
    string File,
    int StartLine,
    int EndLine,
    string Category,
    string Severity,
    string Claim,
    IReadOnlyList<string> Evidence,
    string? ProposedFix = null);

/// <summary>Pairwise relationship score emitted by <see cref="IDecisionClassifier"/>.</summary>
public sealed record ClaimCorrelation(
    string ClaimAId,
    string ClaimBId,
    ClaimRelation Relation,
    double Confidence);

/// <summary>Binary pass/fail probabilities (Jev Noul / Kev style) for a single claim.</summary>
public sealed record ClaimGateScore(
    string ClaimId,
    double HasEvidenceProbability,
    double ActionableProbability,
    double NitpickOnlyProbability);

/// <summary>Output of Stage 2 fast decision-model classification across all collected claims.</summary>
public sealed record ClassificationBatch(
    IReadOnlyList<ClaimCorrelation> Correlations,
    IReadOnlyList<ClaimGateScore> Scores);

/// <summary>Anonymized package handed to Stage 3 cross-examination (strips model/tool prestige names).</summary>
public sealed record AnonymizedDiscoursePrompt(
    string ClusterId,
    string File,
    bool HasContradiction,
    IReadOnlyList<AnonymizedClaim> Claims);

/// <summary>Single claim with source identity scrubbed for unbiased cross-examination.</summary>
public sealed record AnonymizedClaim(
    string Label,
    string Severity,
    string Category,
    string Claim,
    IReadOnlyList<string> Evidence);

/// <summary>Structured vote returned by a Stage 3 cross-examination voter.</summary>
public sealed record DiscourseVote(
    string VoterFamily,
    DiscourseVoteKind Vote,
    string Rationale,
    string? SettlingExperiment = null);

/// <summary>Correlated cluster of claims with its final quorum outcome.</summary>
public sealed record QuorumCluster(
    string ClusterId,
    ClusterOutcome Outcome,
    int WeightedSupport,
    IReadOnlyList<string> DistinctFamilies,
    string MaxSeverity,
    double ActionableProbability,
    bool Contradictory,
    IReadOnlyList<ReviewClaim> Claims,
    IReadOnlyList<DiscourseVote> Votes,
    IReadOnlyList<string> SettlingExperiments,
    IReadOnlyList<string> Reasons);

/// <summary>Thresholds governing silent-collector quorum, ambiguity routing, and bounded discourse.</summary>
public sealed record QuorumPolicy
{
    /// <summary>Conservative defaults aligned with Tricorder (&lt;10% noise) and 1-round anti-sycophancy research.</summary>
    public static QuorumPolicy Default { get; } = new();

    /// <summary>Vote weight assigned to deterministic static analyzers (auto-quorum by default).</summary>
    public int DeterministicWeight { get; init; } = 2;

    /// <summary>Vote weight assigned to each distinct LLM model family.</summary>
    public int LlmFamilyWeight { get; init; } = 1;

    /// <summary>Minimum weighted support required for consensus without discourse.</summary>
    public int PublishWeightThreshold { get; init; } = 2;

    /// <summary>Calibrated probability at or above which a binary decision-model gate counts as clear pass.</summary>
    public double HighConfidenceThreshold { get; init; } = 0.80;

    /// <summary>Calibrated probability at or below which a binary decision-model gate counts as clear fail/noise.</summary>
    public double SuppressThreshold { get; init; } = 0.25;

    /// <summary>Maximum anonymized discourse rounds for ambiguous clusters (research ceiling is 1).</summary>
    public int MaxDiscourseRounds { get; init; } = 1;

    /// <summary>Maximum line distance in the same file considered for pairwise correlation.</summary>
    public int ProximityLines { get; init; } = 25;
}

/// <summary>Complete output of one silent-collector quorum review run.</summary>
public sealed record QuorumReviewResult(
    string Repo,
    string Ref,
    int TotalClaims,
    IReadOnlyList<QuorumCluster> Published,
    IReadOnlyList<QuorumCluster> SplitDissents,
    IReadOnlyList<QuorumCluster> Suppressed,
    int DiscourseCalls);
