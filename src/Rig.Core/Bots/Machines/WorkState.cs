namespace Rig.Core.Bots.Machines;

/// <summary>The lifecycle state of one factory work item in the single work machine (ADR 0031).</summary>
public enum WorkState
{
    /// <summary>Triggered and waiting for precheck and lease acquisition.</summary>
    Queued,

    /// <summary>Watermark did not change; terminal state spending nothing.</summary>
    Skipped,

    /// <summary>Cap refused the reservation; resumes on <c>CapacityFreed</c>.</summary>
    Parked,

    /// <summary>Lease and cap slot reserved; collectors running.</summary>
    Held,

    /// <summary>Collectors met at the barrier; classifier and at most one discourse round run here.</summary>
    Judged,

    /// <summary>Producer running in a credential-free sandbox to produce a diff.</summary>
    Changing,

    /// <summary>Frozen checks running in a fresh sandbox before any write.</summary>
    Checking,

    /// <summary>Branch pushed or draft opened and lease released; awaiting human action or expiry.</summary>
    Waiting,

    /// <summary>Requires a human verdict or answer; lease already released.</summary>
    Asking,

    /// <summary>Muted, duplicate, suppressed, or over refinement cap; terminal state.</summary>
    Dropped,

    /// <summary>Resolved by a person or aged out; terminal state.</summary>
    Closed,

    /// <summary>Verification attempts exhausted; terminal state.</summary>
    Failed,

    /// <summary>Lease or item token budget expired; terminal state.</summary>
    Expired,
}

/// <summary>Trust zone constraining which effects a bot may ever request.</summary>
public enum TrustZone
{
    /// <summary>Public open-source specialist zone.</summary>
    PublicOss,

    /// <summary>Private vault and brief zone.</summary>
    PrivateVault,
}

/// <summary>Monotonic stand-down level projected from verdicts, reverts, calibration and refinement outcomes.</summary>
public enum StandDownLevel
{
    /// <summary>No effects removed by stand-down.</summary>
    Clear = 0,

    /// <summary>Removes <c>ProduceChange</c>, <c>OpenDraftPr</c>, <c>PushPrBranch</c> and <c>ResolveThread</c>.</summary>
    Narrowed = 1,

    /// <summary>Removes everything <see cref="Narrowed"/> removes plus <c>ApplyLabel</c>.</summary>
    Quarantined = 2,
}

/// <summary>The kind of work running on the single work machine.</summary>
public enum WorkKind
{
    /// <summary>An ordinary finding pass.</summary>
    Finding,

    /// <summary>Pull-request shepherd pass.</summary>
    Shepherd,

    /// <summary>Task pass started from a human <c>ready-for-agent</c> label.</summary>
    Task,

    /// <summary>Daily Top-5 brief pass in the private-vault zone.</summary>
    Brief,

    /// <summary>Nightly calibration replay recording a score.</summary>
    Calibration,

    /// <summary>Weekly refinement pass for a narrowed bot.</summary>
    Refinement,
}

/// <summary>Why a work item was triggered.</summary>
public enum WorkTrigger
{
    /// <summary>Scheduled run.</summary>
    Schedule,

    /// <summary>Webhook event.</summary>
    Webhook,

    /// <summary>Daily brief schedule.</summary>
    Brief,

    /// <summary>Human feedback event.</summary>
    Feedback,

    /// <summary>Nightly calibration schedule.</summary>
    Calibration,

    /// <summary>Weekly refinement trigger for a narrowed bot.</summary>
    Refinement,

    /// <summary>Issue labelled <c>ready-for-agent</c> by a human.</summary>
    TaskLabelled,

    /// <summary>Required check failed on the current pull request head.</summary>
    ShepherdCheckFailed,

    /// <summary>New review thread on a pull request.</summary>
    ShepherdReviewThread,

    /// <summary>Pull request conflicted with its base branch.</summary>
    ShepherdConflict,

    /// <summary>Pull request queued for landing by the owner.</summary>
    ShepherdQueued,

    /// <summary>Previous head of the repository landing line merged.</summary>
    LandingHeadMerged,
}

/// <summary>The cap counter checked during reservation or execution.</summary>
public enum CapKind
{
    /// <summary>Estate-wide cap on open task drafts (default 2).</summary>
    OpenTaskDraftsEstate,

    /// <summary>Per-bot, per-repository cap on open drafts.</summary>
    OpenBotDraftsRepo,

    /// <summary>Cap on the owner's open pull requests (default 20).</summary>
    OwnerOpenPullRequests,

    /// <summary>Per-bot daily token budget.</summary>
    DailyTokens,

    /// <summary>Per-item token budget.</summary>
    ItemTokens,

    /// <summary>Per-bot weekly refinement cap (default 1).</summary>
    WeeklyRefinements,

    /// <summary>Per-item verification round cap (default 2).</summary>
    VerifyRounds,
}

/// <summary>Who authored a ledger event.</summary>
public enum EventActor
{
    /// <summary>Appended by the host, clock, or a bot plug-in.</summary>
    System,

    /// <summary>Appended by a verified human actor.</summary>
    Human,
}

/// <summary>Human verdict on a finding.</summary>
public enum VerdictOutcome
{
    /// <summary>The finding was useful.</summary>
    Useful,

    /// <summary>The finding was not useful; counts toward narrowing and category muting.</summary>
    NotUseful,

    /// <summary>Defer the finding.</summary>
    Snooze,

    /// <summary>Accept the reported risk.</summary>
    AcceptRisk,
}

/// <summary>Trust classification of a claim collected during a run.</summary>
public enum ClaimTrust
{
    /// <summary>Derived from trusted first-party code, checks, or verified tooling.</summary>
    Trusted,

    /// <summary>Authored by an allowlisted automated reviewer on a non-fork owner or bot pull request.</summary>
    AllowlistedAutomatedReviewer,

    /// <summary>Derived from untrusted external input (issues, external comments, fork diffs, feeds).</summary>
    Untrusted,
}

/// <summary>Whether <see cref="EffectKind.ApplyLabel"/> sets or clears the label.</summary>
public enum LabelAction
{
    /// <summary>Apply the label.</summary>
    Set,

    /// <summary>Remove the label.</summary>
    Clear,
}

/// <summary>
/// The closed set of effects <c>Step</c> may ask the host to execute (ADR 0031).
/// Merge, approve, mark-ready, general public comments, resolving human or non-allowlisted threads,
/// pushing a default branch, and editing a policy file are intentionally absent.
/// </summary>
public enum EffectKind
{
    /// <summary>Compare target watermark with the last seen watermark.</summary>
    ReadWatermark,

    /// <summary>Acquire the lease and cap slot as one conditional update.</summary>
    AcquireLease,

    /// <summary>Renew an active lease heartbeat.</summary>
    RenewLease,

    /// <summary>Release an active lease and cap slot.</summary>
    ReleaseLease,

    /// <summary>Start a collector plug-in on the target.</summary>
    RunCollector,

    /// <summary>Classify collected claims.</summary>
    Classify,

    /// <summary>Run at most one discourse voting round on an ambiguous cluster.</summary>
    RequestVotes,

    /// <summary>Run a producer plug-in in a credential-free sandbox to create a diff.</summary>
    ProduceChange,

    /// <summary>Run frozen verification commands in a fresh sandbox and check test-file hashes.</summary>
    VerifyEvidence,

    /// <summary>Record a finding on this work item.</summary>
    EmitFinding,

    /// <summary>Open a draft pull request from a diff previously returned by <see cref="ProduceChange"/>.</summary>
    OpenDraftPr,

    /// <summary>Set or clear one label (such as a dependency bot's stop-updating label) on the leased pull request.</summary>
    ApplyLabel,

    /// <summary>Close one of this bot's own aged-out drafts and release its slot.</summary>
    CloseDraftPr,

    /// <summary>Push a diff previously returned by <see cref="ProduceChange"/> onto the leased non-default pull request branch.</summary>
    PushPrBranch,

    /// <summary>Resolve an allowlisted automated reviewer's thread on the leased non-fork pull request, citing the pushed commit.</summary>
    ResolveThread,

    /// <summary>Store the daily brief.</summary>
    PublishBrief,

    /// <summary>Post the brief summary to Orca bot chat.</summary>
    PostChat,

    /// <summary>Write a staged note into the private vault staging folder.</summary>
    StageVaultNote,

    /// <summary>Replay the held-out packet suite for a narrowed bot's refinement.</summary>
    RunRefinement,

    /// <summary>Replay the calibration packet suite and record a score.</summary>
    RunCalibration,

    /// <summary>Open a policy pull request in rig for a winning public-zone refinement candidate.</summary>
    OpenPolicyPr,
}
