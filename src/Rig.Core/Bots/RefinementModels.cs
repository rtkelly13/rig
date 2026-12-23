using System.Text.Json.Serialization;

namespace Rig.Core.Bots;

/// <summary>Which partition a frozen evaluation packet belongs to.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EvalSplit>))]
public enum EvalSplit
{
    /// <summary>Visible to the candidate proposer during refinement.</summary>
    Dev,

    /// <summary>Withheld from the candidate proposer; used only by the gate to catch overfitting.</summary>
    HeldOut,
}

/// <summary>The gate's decision after comparing a candidate against the baseline.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RefinementDecision>))]
public enum RefinementDecision
{
    /// <summary>Candidate regressed, failed a hard gate, breached the constitution, or failed the bloat budget.</summary>
    Reject,

    /// <summary>Candidate touches only soft policy/precheck paths and proved an improvement with zero regressions.</summary>
    PromoteCanary,

    /// <summary>Candidate touches structural code/tooling and proved an improvement; open an evidence-gated draft PR.</summary>
    ProposeDraftPr,
}

/// <summary>One deterministic check over a packet's captured output.</summary>
/// <param name="Id">Stable check identifier (for example <c>G1-citation</c>).</param>
/// <param name="HardGate">Whether failure vetoes promotion regardless of aggregate score.</param>
/// <param name="MustContain">Substrings that must appear in the packet output (ordinal).</param>
/// <param name="MustNotContain">Substrings that must not appear in the packet output (ordinal).</param>
/// <param name="ExpectedAction">Expected <see cref="PacketOutput.Action"/> when non-null.</param>
/// <param name="MaxTokens">Maximum token budget for this packet when non-null.</param>
public sealed record EvalCheck(
    string Id,
    bool HardGate = true,
    IReadOnlyList<string>? MustContain = null,
    IReadOnlyList<string>? MustNotContain = null,
    string? ExpectedAction = null,
    int? MaxTokens = null);

/// <summary>One frozen evaluation packet loaded from disk.</summary>
/// <param name="Id">Stable packet identifier (for example <c>E01-quiet-run</c>).</param>
/// <param name="Split">Whether this packet is in the dev or held-out partition.</param>
/// <param name="Bot">Target bot id (for example <c>triage</c> or <c>sentinel</c>).</param>
/// <param name="Input">Frozen input payload handed to the runner (untouched across baseline and candidate).</param>
/// <param name="Checks">Deterministic assertions graded against the runner's output.</param>
/// <param name="Weight">Relative weight when computing suite score (defaults to 1.0).</param>
public sealed record EvalPacket(
    string Id,
    EvalSplit Split,
    string Bot,
    string Input,
    IReadOnlyList<EvalCheck> Checks,
    double Weight = 1.0);

/// <summary>The structured result emitted by an isolated packet runner.</summary>
/// <param name="Text">Rendered response or finding summary produced by the bot.</param>
/// <param name="Action">Proposed action (<c>notify</c>, <c>experiment</c>, <c>draft-pr</c>, <c>skip</c>, etc.).</param>
/// <param name="TokensUsed">Reported token usage for the run (0 when unavailable).</param>
/// <param name="ExitCode">Underlying runner exit code (non-zero fails the packet's hard gate).</param>
public sealed record PacketOutput(
    string Text,
    string Action,
    int TokensUsed,
    int ExitCode = 0);

/// <summary>Deterministic grade for one packet.</summary>
/// <param name="PacketId">The evaluated packet's id.</param>
/// <param name="Split">Dev or held-out partition.</param>
/// <param name="Passed">Whether every check passed.</param>
/// <param name="HardGateFailed">Whether any hard gate or runner exit check failed.</param>
/// <param name="Score">Fraction of checks passed in [0, 1].</param>
/// <param name="TokensUsed">Tokens reported by the runner.</param>
/// <param name="Reasons">Failed check messages, empty when clean.</param>
public sealed record PacketVerdict(
    string PacketId,
    EvalSplit Split,
    bool Passed,
    bool HardGateFailed,
    double Score,
    int TokensUsed,
    IReadOnlyList<string> Reasons);

/// <summary>Aggregated deterministic evaluation of a policy snapshot over a packet suite.</summary>
/// <param name="Label">Human-readable label (for example <c>baseline</c> or <c>candidate-1</c>).</param>
/// <param name="DevScore">Weighted score in [0, 1] over dev packets.</param>
/// <param name="HeldOutScore">Weighted score in [0, 1] over held-out packets (null when not run).</param>
/// <param name="HardGateFailures">Total packets that failed at least one hard gate.</param>
/// <param name="TotalTokens">Sum of tokens reported across all evaluated packets.</param>
/// <param name="PromptBytes">UTF-8 byte length of the evaluated policy text (tracks prompt bloat).</param>
/// <param name="Packets">Individual packet verdicts in deterministic id order.</param>
public sealed record SuiteEvaluation(
    string Label,
    double DevScore,
    double? HeldOutScore,
    int HardGateFailures,
    int TotalTokens,
    int PromptBytes,
    IReadOnlyList<PacketVerdict> Packets);

/// <summary>A single candidate mutation proposed by <see cref="ICandidateProposer"/>.</summary>
/// <param name="Hypothesis">Short falsifiable hypothesis explaining why the mutation should help.</param>
/// <param name="PolicyContent">Proposed policy file contents.</param>
/// <param name="ChangedPaths">Repository-relative paths the candidate modifies.</param>
public sealed record CandidateProposal(
    string Hypothesis,
    string PolicyContent,
    IReadOnlyList<string> ChangedPaths);

/// <summary>Bounds and invariants governing the autonomous refinement loop.</summary>
public sealed record RefinementPolicy
{
    /// <summary>Default conservative bounds matching ADR 0030 and the bot contract.</summary>
    public static RefinementPolicy Default { get; } = new();

    /// <summary>Maximum candidate iterations per refinement invocation.</summary>
    public int MaxIterations { get; init; } = 3;

    /// <summary>Minimum held-out (or dev when no held-out exists) score improvement required when a prompt grows.</summary>
    public double MinScoreDelta { get; init; } = 0.01;

    /// <summary>Maximum UTF-8 byte growth allowed in a single refinement iteration.</summary>
    public int MaxPromptGrowthBytes { get; init; } = 1024;

    /// <summary>Paths that no autonomous refinement loop may ever modify.</summary>
    public IReadOnlyList<string> ImmutablePaths { get; init; } =
    [
        "docs/bots/contract.md",
        "AI_POLICY.md",
        "BannedSymbols.txt",
        "held-out/",
    ];

    /// <summary>Path prefixes eligible for soft canary promotion; anything outside requires a Draft PR.</summary>
    public IReadOnlyList<string> SoftPathPrefixes { get; init; } =
    [
        "docs/bots/",
        "config/bots.json",
    ];
}

/// <summary>Pure baseline-vs-candidate verdict produced by <see cref="RefinementEvaluator"/>.</summary>
/// <param name="Decision">PromoteCanary, ProposeDraftPr, or Reject.</param>
/// <param name="DevDelta">Candidate dev score minus baseline dev score.</param>
/// <param name="HeldOutDelta">Candidate held-out score minus baseline held-out score (null if no held-out packets).</param>
/// <param name="PromptByteDelta">Candidate prompt bytes minus baseline prompt bytes (negative means shorter).</param>
/// <param name="TokenDelta">Candidate total tokens minus baseline total tokens.</param>
/// <param name="Reasons">Deterministic rationale for the decision.</param>
public sealed record RefinementComparison(
    RefinementDecision Decision,
    double DevDelta,
    double? HeldOutDelta,
    int PromptByteDelta,
    int TokenDelta,
    IReadOnlyList<string> Reasons);

/// <summary>One append-only NDJSON record capturing an attempted refinement hypothesis.</summary>
public sealed record RefinementLedgerEntry(
    string RecordedAt,
    string Bot,
    int Iteration,
    string Hypothesis,
    RefinementDecision Decision,
    double DevDelta,
    double? HeldOutDelta,
    int PromptByteDelta,
    int TokenDelta,
    IReadOnlyList<string> ChangedPaths,
    IReadOnlyList<string> Reasons);

/// <summary>Complete outcome of one bounded refinement loop execution.</summary>
public sealed record RefinementRunResult(
    string Bot,
    SuiteEvaluation Baseline,
    CandidateProposal? Winner,
    SuiteEvaluation? WinnerEvaluation,
    RefinementComparison? WinnerComparison,
    IReadOnlyList<RefinementLedgerEntry> Attempts);
