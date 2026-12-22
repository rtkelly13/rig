using System.Text.Json.Serialization;

namespace Rig.Core.Factory;

/// <summary>Where a work item sits. The names are the states of the one work machine.</summary>
public enum WorkPhase
{
    /// <summary>Triggered, and not yet leased.</summary>
    Queued,

    /// <summary>The watermark had not moved.</summary>
    Skipped,

    /// <summary>A cap refused the reservation. The same item continues when capacity frees.</summary>
    Parked,

    /// <summary>The lease and the slot are held. Collectors run here.</summary>
    Held,

    /// <summary>Collected and classified. Discourse, a drop, a question or a change is decided here.</summary>
    Judged,

    /// <summary>A person has to decide. The lease is already released.</summary>
    Asking,

    /// <summary>A producer may build a diff. The producer holds no GitHub credential.</summary>
    Changing,

    /// <summary>Muted, duplicate, or suppressed.</summary>
    Dropped,

    /// <summary>The frozen checks run in a sandbox the producer never touched.</summary>
    Checking,

    /// <summary>The branch is pushed or the draft is open. Merging stays with a person.</summary>
    Waiting,

    /// <summary>A person acted, or the draft expired.</summary>
    Closed,

    /// <summary>The verify rounds are used.</summary>
    Failed,

    /// <summary>The lease expired. The slot is released and nothing was pushed.</summary>
    Expired,
}

/// <summary>Who may append an event. The host refuses a human event from a bot.</summary>
public enum ActorKind
{
    /// <summary>The host: a clock, a lease, or a plug-in result.</summary>
    System,

    /// <summary>A person. Verdicts, answers, labels and unmutes.</summary>
    Human,

    /// <summary>A bot. It does not append ledger events. Plug-ins return values and the host appends them.</summary>
    Bot,
}

/// <summary>Which writes a bot's config may name.</summary>
public enum TrustZone
{
    /// <summary>Public repositories. Drafts and policy pull requests. No vault.</summary>
    PublicOss,

    /// <summary>The private vault. The brief, chat and a staging note. No drafts and no pushes.</summary>
    PrivateVault,
}

/// <summary>What started the item. A new bot is a new trigger and a plug-in, on this same machine.</summary>
public enum TriggerKind
{
    /// <summary>A schedule or a webhook whose watermark moved.</summary>
    Schedule,

    /// <summary>The morning brief.</summary>
    Brief,

    /// <summary>A person's verdict or answer on an existing item.</summary>
    Feedback,

    /// <summary>A nightly packet replay that only records a score.</summary>
    Calibration,

    /// <summary>A narrowed bot's weekly policy proposal.</summary>
    Refinement,

    /// <summary>An issue a person labelled <c>ready-for-agent</c>.</summary>
    Task,

    /// <summary>The monthly factory pass: one research packet, one review, and at most one budgeted draft.</summary>
    Improvement,

    /// <summary>A pull request whose checks, threads, conflict or queue flag changed.</summary>
    Shepherd,

    /// <summary>
    /// The fallback after the shepherd has stopped on a conflict or a blocking check.
    /// It runs only for a pull request the owner or the factory app opened.
    /// </summary>
    Triage,

    /// <summary><c>rig bots doctor</c>. This trigger does not start a work item.</summary>
    Reconcile,
}

/// <summary>What the classifier asks the machine to do. The machine may still refuse it.</summary>
public enum JudgeCall
{
    /// <summary>Muted, duplicate, or a claim like three this bot already had rejected.</summary>
    Drop,

    /// <summary>A person has to decide, or the claim has no receipt.</summary>
    Ask,

    /// <summary>A change is allowed.</summary>
    Change,

    /// <summary>The review found nothing to change. An improvement item closes. Any other item is treated as <see cref="Ask"/>.</summary>
    Keep,

    /// <summary>One discourse round, and only while this item has not had one.</summary>
    Discourse,

    /// <summary>An idea stays on record for a later triage. The call itself holds it: the brief leaves it out, and it is not built.</summary>
    Hold,
}

/// <summary>A projection of verdicts. It only removes effects. A person puts them back.</summary>
public enum StandDown
{
    /// <summary>Nothing removed.</summary>
    Clear,

    /// <summary>Removes producing a change, opening a draft and pushing a branch.</summary>
    Narrowed,

    /// <summary>Removes those, and applying a label. Findings stay out of the brief except a deterministic P0.</summary>
    Quarantined,
}

/// <summary>One request the host can carry out. Nothing outside this set can be asked for.</summary>
public enum EffectKind
{
    /// <summary>Compare the watermark with the last one.</summary>
    ReadWatermark,

    /// <summary>Take the lease and the cap slot in one conditional update.</summary>
    AcquireLease,

    /// <summary>Heartbeat the lease.</summary>
    RenewLease,

    /// <summary>Drop the lease and return the slot.</summary>
    ReleaseLease,

    /// <summary>Start one collector on the target.</summary>
    RunCollector,

    /// <summary>Classify the claims.</summary>
    Classify,

    /// <summary>Ask the voters. At most once per item.</summary>
    RequestVotes,

    /// <summary>Build a diff in a sandbox with no push credentials.</summary>
    ProduceChange,

    /// <summary>Run the frozen commands in a fresh sandbox.</summary>
    VerifyEvidence,

    /// <summary>Record the finding on this work item.</summary>
    EmitFinding,

    /// <summary>Open a draft from a diff <see cref="ProduceChange"/> already returned.</summary>
    OpenDraftPr,

    /// <summary>Set or clear one label on the leased pull request.</summary>
    ApplyLabel,

    /// <summary>Close one of this bot's own drafts that aged out.</summary>
    CloseDraftPr,

    /// <summary>Push a diff <see cref="ProduceChange"/> already returned onto the leased pull request.</summary>
    PushPrBranch,

    /// <summary>Store the brief.</summary>
    PublishBrief,

    /// <summary>Post the brief summary to Orca bot chat.</summary>
    PostChat,

    /// <summary>Write a note to the vault's staging folder.</summary>
    StageVaultNote,

    /// <summary>Read the ledger and the outside sources for the monthly factory pass. The result is data.</summary>
    RunResearch,

    /// <summary>Replay the packet suite.</summary>
    RunRefinement,

    /// <summary>Score the bot against its baseline.</summary>
    RunCalibration,

    /// <summary>Open a policy pull request. A private-vault bot does not.</summary>
    OpenPolicyPr,

    /// <summary>
    /// Ask Orca to start a review on a harness other than the one that produced the diff.
    /// The session holds no GitHub credential. The packet is data.
    /// </summary>
    RunReview,

    /// <summary>Move the author's draft out of draft. Once, after <see cref="ReviewReturned"/>.</summary>
    MarkReady,

    /// <summary>Resolve one CodeRabbit thread. The subject is the thread id, after the fix has been pushed.</summary>
    ResolveThread,
}

/// <summary>What the other-model review asked the author to do.</summary>
public enum ReviewCall
{
    /// <summary>The review found nothing to change.</summary>
    Keep,

    /// <summary>The review named a code change. The author produces one diff.</summary>
    Fix,

    /// <summary>The review needs a decision. The draft stays a draft.</summary>
    Ask,
}

/// <summary>The one gate a fix evaluates. The host names it from the pull request. <see cref="WorkMachine.Step"/> does that row.</summary>
public enum PullGate
{
    /// <summary>Behind its base, and not the landing head. Nothing is written.</summary>
    BehindNotHead,

    /// <summary>A required check failed on the current head. One fix, then a push.</summary>
    CheckFailed,

    /// <summary>The pull request conflicts with its base, and it is not the landing head. A finding, and no push.</summary>
    ConflictNotHead,

    /// <summary>A person opened a review thread. The item asks, and nothing is pushed.</summary>
    HumanThread,

    /// <summary>A CodeRabbit thread on a pull request that is already out of draft. One fix, then that thread is resolved.</summary>
    CodeRabbit,

    /// <summary>This pull request is the landing head and needs one rebase.</summary>
    LandingRebase,

    /// <summary>The pull request is still a draft. The author marks it ready. A fix does not.</summary>
    Draft,

    /// <summary>A person requested changes. The item asks.</summary>
    ChangesRequested,

    /// <summary>The pull request is closed. Nothing is written.</summary>
    Closed,
}

/// <summary>Who opened the pull request. The host stamps it. The machine does not read a login.</summary>
public enum PullAuthor
{
    /// <summary>The owner's own pull request.</summary>
    Owner,

    /// <summary>The factory GitHub App opened it.</summary>
    FactoryApp,

    /// <summary>Anyone else. Triage skips it.</summary>
    Other,
}

/// <summary>An append-only ledger record. The actor is fixed by the event type, and the host checks who claimed it.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Triggered), "triggered")]
[JsonDerivedType(typeof(PrecheckPassed), "precheck-passed")]
[JsonDerivedType(typeof(PrecheckSkipped), "precheck-skipped")]
[JsonDerivedType(typeof(LeaseGranted), "lease-granted")]
[JsonDerivedType(typeof(LeaseDenied), "lease-denied")]
[JsonDerivedType(typeof(CapacityFreed), "capacity-freed")]
[JsonDerivedType(typeof(LeaseExpired), "lease-expired")]
[JsonDerivedType(typeof(CollectorReturned), "collector-returned")]
[JsonDerivedType(typeof(CollectorTimedOut), "collector-timed-out")]
[JsonDerivedType(typeof(BarrierClosed), "barrier-closed")]
[JsonDerivedType(typeof(Resolved), "resolved")]
[JsonDerivedType(typeof(VotesReturned), "votes-returned")]
[JsonDerivedType(typeof(EvidenceChecked), "evidence-checked")]
[JsonDerivedType(typeof(ChangeProduced), "change-produced")]
[JsonDerivedType(typeof(ReviewReturned), "review-returned")]
[JsonDerivedType(typeof(GateObserved), "gate-observed")]
[JsonDerivedType(typeof(Emitted), "emitted")]
[JsonDerivedType(typeof(EffectFailed), "effect-failed")]
[JsonDerivedType(typeof(Verdict), "verdict")]
[JsonDerivedType(typeof(Answer), "answer")]
[JsonDerivedType(typeof(LabelledReady), "labelled-ready")]
[JsonDerivedType(typeof(QueuedToLand), "queued-to-land")]
[JsonDerivedType(typeof(RevertAttributed), "revert-attributed")]
[JsonDerivedType(typeof(CalibrationScored), "calibration-scored")]
[JsonDerivedType(typeof(RefinementCompleted), "refinement-completed")]
[JsonDerivedType(typeof(PolicyMerged), "policy-merged")]
[JsonDerivedType(typeof(CategoryUnmuted), "category-unmuted")]
[JsonDerivedType(typeof(QuarantineLifted), "quarantine-lifted")]
[JsonDerivedType(typeof(RunMissed), "run-missed")]
[JsonDerivedType(typeof(AgedOut), "aged-out")]
public abstract record WorkEvent
{
    /// <summary>Who may append it. A caller cannot overwrite it.</summary>
    public abstract ActorKind Actor { get; }
}

/// <summary>An event the host appends: a clock, a lease, or a plug-in result.</summary>
public abstract record SystemEvent : WorkEvent
{
    /// <inheritdoc />
    public override ActorKind Actor => ActorKind.System;
}

/// <summary>An event only a person may append.</summary>
public abstract record HumanEvent : WorkEvent
{
    /// <inheritdoc />
    public override ActorKind Actor => ActorKind.Human;
}

/// <summary>A schedule, a label, a webhook, or the previous landing head merging.</summary>
/// <param name="BotId">The bot config row.</param>
/// <param name="Target">The repository, issue or pull request.</param>
/// <param name="Trigger">Which layer this pass is.</param>
/// <param name="PullRequest">The leased pull request, for a shepherd. Never a branch name.</param>
/// <param name="Gate">The fix gate, when this trigger is a fix. Null on an author draft.</param>
/// <param name="ThreadId">The CodeRabbit thread, when <paramref name="Gate"/> is <see cref="PullGate.CodeRabbit"/>.</param>
/// <param name="Author">Who opened the pull request. Triage reads this.</param>
/// <param name="PrimaryStopped">True when the shepherd has already stopped on this head. A triage write requires it.</param>
public sealed record Triggered(
    string BotId,
    string Target,
    TriggerKind Trigger,
    string? PullRequest,
    PullGate? Gate = null,
    string? ThreadId = null,
    PullAuthor? Author = null,
    bool PrimaryStopped = false) : SystemEvent;

/// <summary>The watermark moved.</summary>
/// <param name="Watermark">Head, check conclusions, review threads, conflict and auto-merge.</param>
public sealed record PrecheckPassed(string Watermark) : SystemEvent;

/// <summary>The watermark had not moved. The item spends nothing.</summary>
/// <param name="Watermark">The unchanged watermark.</param>
public sealed record PrecheckSkipped(string Watermark) : SystemEvent;

/// <summary>The conditional update took the lease and the slot together.</summary>
/// <param name="LeaseId">The lease the host granted.</param>
public sealed record LeaseGranted(string LeaseId) : SystemEvent;

/// <summary>The counter changed, or it was already full. The lease is not granted.</summary>
/// <param name="Counter">Which cap refused.</param>
public sealed record LeaseDenied(string Counter) : SystemEvent;

/// <summary>A draft closed, a day rolled, or a lease released.</summary>
/// <param name="Counter">Which cap now has room.</param>
public sealed record CapacityFreed(string Counter) : SystemEvent;

/// <summary>The clock, with no heartbeat.</summary>
/// <param name="LeaseId">The lease that expired.</param>
public sealed record LeaseExpired(string LeaseId) : SystemEvent;

/// <summary>A collector finished.</summary>
/// <param name="Module">The collector's id.</param>
public sealed record CollectorReturned(string Module) : SystemEvent;

/// <summary>A collector did not return before the timeout.</summary>
/// <param name="Module">The collector's id.</param>
public sealed record CollectorTimedOut(string Module) : SystemEvent;

/// <summary>Every collector has returned, or the timeout has passed.</summary>
/// <param name="Returned">How many collectors answered.</param>
/// <param name="Missing">How many did not.</param>
public sealed record BarrierClosed(int Returned, int Missing) : SystemEvent;

/// <summary>The classifier's call. The machine drops a muted claim and refuses an untrusted change.</summary>
/// <param name="Call">What the classifier asked for.</param>
/// <param name="Receipt">A commit, a reproduction, or an issue.</param>
/// <param name="UntrustedOnly">Every claim in the cluster came from untrusted input.</param>
/// <param name="MutedOrDuplicate">The category is muted, or the claim is like three this bot had rejected.</param>
/// <param name="Idea">True when the claim is an idea. An idea gets a basic feasibility check, then it is surfaced or held.</param>
public sealed record Resolved(JudgeCall Call, bool Receipt, bool UntrustedOnly, bool MutedOrDuplicate, bool Idea = false) : SystemEvent;

/// <summary>The single discourse round finished.</summary>
/// <param name="Call">What the voters ask for, after the round.</param>
/// <param name="Receipt">A commit, a reproduction, or an issue.</param>
/// <param name="UntrustedOnly">Every claim came from untrusted input.</param>
/// <param name="Idea">True when the claim is an idea. Once set, it stays set.</param>
public sealed record VotesReturned(JudgeCall Call, bool Receipt, bool UntrustedOnly, bool Idea = false) : SystemEvent;

/// <summary>The frozen checks finished. A hashed test file that differs is a failure.</summary>
/// <param name="Passed">The commands passed.</param>
/// <param name="TestsIntact">Every hashed test file still matches the hash frozen with the commands.</param>
public sealed record EvidenceChecked(bool Passed, bool TestsIntact) : SystemEvent;

/// <summary>The producer returned. A null hash means it asked instead of producing a diff.</summary>
/// <param name="DiffHash">The diff, when one was produced.</param>
/// <param name="AddsSurface">True when the diff introduces a state, an effect, a trigger, a namespace, or a guide.</param>
/// <param name="TouchesImmutable">True when the diff touches the machine, the contract, or the held-out packets.</param>
public sealed record ChangeProduced(string? DiffHash, bool AddsSurface = false, bool TouchesImmutable = false) : SystemEvent;

/// <summary>The other-model review finished. The author is the session that opened the draft.</summary>
/// <param name="Call">Keep, a code fix, or a decision.</param>
public sealed record ReviewReturned(ReviewCall Call) : SystemEvent;

/// <summary>The host named the one gate a fix evaluates.</summary>
/// <param name="Gate">Which row.</param>
/// <param name="ThreadId">The CodeRabbit thread, when <paramref name="Gate"/> is <see cref="PullGate.CodeRabbit"/>.</param>
public sealed record GateObserved(PullGate Gate, string? ThreadId) : SystemEvent;

/// <summary>A write effect finished.</summary>
/// <param name="FindingId">The finding it recorded, when it recorded one.</param>
/// <param name="PullRequest">The draft or the branch it touched, when it touched one.</param>
public sealed record Emitted(string? FindingId, string? PullRequest) : SystemEvent;

/// <summary>The host could not carry an effect out.</summary>
/// <param name="EffectKey">The idempotency key.</param>
/// <param name="Fatal">A retryable failure leaves the item where it is. A fatal one expires the attempt.</param>
public sealed record EffectFailed(string EffectKey, bool Fatal) : SystemEvent;

/// <summary>A person judged a finding.</summary>
/// <param name="FindingId">The finding.</param>
/// <param name="Useful">Whether they kept it.</param>
public sealed record Verdict(string FindingId, bool Useful) : HumanEvent;

/// <summary>A person answered a question. The item returns to <see cref="WorkPhase.Queued"/> and takes a lease again.</summary>
/// <param name="Text">The answer, or the option chosen.</param>
public sealed record Answer(string Text) : HumanEvent;

/// <summary>The owner applied <c>ready-for-agent</c>. The commands and the test-file hash freeze here.</summary>
/// <param name="Issue">The issue.</param>
/// <param name="Commands">A command a machine can run.</param>
/// <param name="TestFileHash">A hash of the test files that command reads.</param>
public sealed record LabelledReady(string Issue, string Commands, string TestFileHash) : HumanEvent;

/// <summary>The owner queued a pull request to land.</summary>
/// <param name="PullRequest">That pull request.</param>
public sealed record QueuedToLand(string PullRequest) : HumanEvent;

/// <summary>A push to the default branch reverted a bot's change.</summary>
/// <param name="Commit">The revert.</param>
/// <param name="PullRequest">The pull request it came from.</param>
public sealed record RevertAttributed(string Commit, string PullRequest) : SystemEvent;

/// <summary>A nightly score. Below the baseline narrows the bot. It never clears a flag.</summary>
/// <param name="Score">The score.</param>
/// <param name="Baseline">The bar.</param>
public sealed record CalibrationScored(int Score, int Baseline) : SystemEvent;

/// <summary>The weekly refinement finished. Two with no winner quarantine the bot.</summary>
/// <param name="Winner">The held-out packets named a winner.</param>
public sealed record RefinementCompleted(bool Winner) : SystemEvent;

/// <summary>A person merged the policy pull request.</summary>
/// <param name="Commit">The policy commit.</param>
public sealed record PolicyMerged(string Commit) : HumanEvent;

/// <summary>A person unmuted a category.</summary>
/// <param name="Category">The category.</param>
public sealed record CategoryUnmuted(string Category) : HumanEvent;

/// <summary>A person lifted a quarantine.</summary>
/// <param name="Reason">Why.</param>
public sealed record QuarantineLifted(string Reason) : HumanEvent;

/// <summary>The bot missed its window. The brief leads with it. It does not start a work item.</summary>
/// <param name="Window">The window it missed.</param>
public sealed record RunMissed(string Window) : SystemEvent;

/// <summary>The age clock. A human event is the only thing that resets it.</summary>
/// <param name="FindingId">The finding, when the clock is on a finding.</param>
public sealed record AgedOut(string? FindingId) : SystemEvent;

/// <summary>One effect <see cref="WorkMachine.Step"/> returned. The key is <c>work/&lt;id&gt;:&lt;sequence&gt;:&lt;index&gt;</c>.</summary>
/// <param name="Kind">Which executor the host runs.</param>
/// <param name="Key">The idempotency key. A replay of this event returns the same index.</param>
/// <param name="DiffHash">The diff a push or a draft must carry. Null unless <see cref="EffectKind.ProduceChange"/> already returned one.</param>
/// <param name="Subject">The pull request, or the label. Never a default branch.</param>
/// <param name="LabelSet">True when <see cref="EffectKind.ApplyLabel"/> sets the stop-updating label. False when it clears it.</param>
/// <param name="HeldForLater">True when <see cref="EffectKind.EmitFinding"/> records an idea for a later triage. The brief leaves it out.</param>
public sealed record WorkEffect(EffectKind Kind, string Key, string? DiffHash, string? Subject, bool LabelSet, bool HeldForLater = false)
{
    /// <summary>The idempotency key for one effect of one event.</summary>
    /// <param name="workId">The work item id.</param>
    /// <param name="sequence">The event's sequence on <c>work/&lt;id&gt;</c>.</param>
    /// <param name="index">The effect's position in the list <see cref="WorkMachine.Step"/> returned.</param>
    /// <returns><c>work/&lt;id&gt;:&lt;sequence&gt;:&lt;index&gt;</c>.</returns>
    public static string KeyFor(string workId, int sequence, int index) => $"work/{workId}:{sequence}:{index}";
}

/// <summary>A bot config row: zone, trigger, collectors, and the writes it may ask for.</summary>
/// <param name="Id">The bot id.</param>
/// <param name="Zone">Public or private.</param>
/// <param name="Trigger">What starts this bot's items.</param>
/// <param name="Collectors">How many collectors a held item waits for.</param>
/// <param name="DependencyShepherd">A shepherd that sets a dependency bot's stop-updating label.</param>
/// <param name="Writes">The write effects its config lists. The machine still drops anything the zone forbids.</param>
public sealed record BotProfile(
    string Id,
    TrustZone Zone,
    TriggerKind Trigger,
    int Collectors,
    bool DependencyShepherd,
    IReadOnlySet<EffectKind> Writes)
{
    /// <summary>True when this bot may ask for <paramref name="kind"/> before stand-down is applied.</summary>
    /// <param name="kind">The effect.</param>
    /// <returns>False when the zone's allow list omits it, or the config does not list a write.</returns>
    public bool Allows(EffectKind kind) => ZoneAllows(Zone, kind) && (EffectSets.Control.Contains(kind) || Writes.Contains(kind));

    /// <summary>True when that zone's allow list names the effect. A new effect is off until a zone lists it.</summary>
    /// <param name="zone">The bot's zone.</param>
    /// <param name="kind">The effect.</param>
    /// <returns>True when the zone may ask for the effect.</returns>
    public static bool ZoneAllows(TrustZone zone, EffectKind kind) => zone switch
    {
        TrustZone.PublicOss => EffectSets.Control.Contains(kind)
            || kind is EffectKind.EmitFinding or EffectKind.OpenDraftPr or EffectKind.CloseDraftPr
                or EffectKind.PushPrBranch or EffectKind.ApplyLabel or EffectKind.ProduceChange or EffectKind.OpenPolicyPr
                or EffectKind.MarkReady or EffectKind.ResolveThread,
        _ => EffectSets.Control.Contains(kind)
            || kind is EffectKind.EmitFinding or EffectKind.PublishBrief or EffectKind.PostChat or EffectKind.StageVaultNote,
    };
}

/// <summary>The stand-down projection for one bot. Folded from the stream. A system event cannot clear it.</summary>
/// <param name="Flag">What is removed.</param>
/// <param name="CategoryMuted">A muted category is dropped for this bot only.</param>
/// <param name="FailedRefinements">Refinements in a row with no winner. Two quarantine the bot.</param>
public sealed record BotStanding(StandDown Flag, bool CategoryMuted, int FailedRefinements)
{
    /// <summary>A bot nothing has narrowed.</summary>
    public static BotStanding Clear { get; } = new(StandDown.Clear, false, 0);
}

/// <summary>The counters <see cref="WorkMachine.Step"/> reads. The host's conditional update is what changes them.</summary>
/// <param name="OpenTaskDrafts">Estate-wide open task drafts.</param>
/// <param name="OwnerOpenPullRequests">The owner's open pull requests. A full count parks tasks. The shepherd still runs.</param>
/// <param name="TokensToday">Subscription window used today, copied from the window Orca reports for the harness.</param>
/// <param name="TokensThisItem">Subscription window used on this item, copied from the window Orca reports.</param>
/// <param name="RefinementsThisWeek">Refinement items already started this week.</param>
/// <param name="OpenBotRepoDrafts">Open drafts of this bot in this repo.</param>
/// <param name="TaskDraftCap">Estate-wide cap. The default is 2.</param>
/// <param name="OwnerPullRequestCap">The default is 20.</param>
/// <param name="TokenDayCap">The daily subscription window. Spent, further items park until it refills.</param>
/// <param name="TokenItemCap">The per-item subscription window. Spent, the item expires.</param>
/// <param name="RefinementWeekCap">The default is 1.</param>
/// <param name="BotRepoDraftCap">The bot's own per-repo draft cap.</param>
/// <param name="ImprovementsThisMonth">Factory improvement items already started this month.</param>
/// <param name="ImprovementMonthCap">The default is 1.</param>
public sealed record CapSnapshot(
    int OpenTaskDrafts,
    int OwnerOpenPullRequests,
    int TokensToday,
    int TokensThisItem,
    int RefinementsThisWeek,
    int OpenBotRepoDrafts,
    int TaskDraftCap,
    int OwnerPullRequestCap,
    int TokenDayCap,
    int TokenItemCap,
    int RefinementWeekCap,
    int BotRepoDraftCap,
    int ImprovementsThisMonth,
    int ImprovementMonthCap)
{
    /// <summary>Room under every default cap.</summary>
    public static CapSnapshot Open { get; } = new(0, 0, 0, 0, 0, 0, 2, 20, 100, 20, 1, 2, 0, 1);
}

/// <summary>One work item, folded so far. Null on <see cref="FactoryState"/> until <see cref="Triggered"/>.</summary>
/// <param name="Phase">The state.</param>
/// <param name="BotId">The bot.</param>
/// <param name="Target">The repository, issue or pull request.</param>
/// <param name="Trigger">Which layer.</param>
/// <param name="PullRequest">The leased pull request. A push names this and never a branch.</param>
/// <param name="LeaseHeld">True from the grant until the release.</param>
/// <param name="DiscourseUsed">True after the one vote round.</param>
/// <param name="VerifyFailures">Failed checks so far. Two fail a task. The second fails a shepherd into a question.</param>
/// <param name="DiffHash">The diff <see cref="ChangeProduced"/> returned.</param>
/// <param name="StopUpdating">True while the shepherd has set the dependency bot's stop-updating label.</param>
/// <param name="OpenedAtSequence">The sequence that entered <see cref="WorkPhase.Asking"/> or opened the finding. The age clock compares a human event with this.</param>
/// <param name="UntrustedOnly">True once any cluster on this item was only untrusted claims. It never clears.</param>
/// <param name="WriteAsked">True once Checking has asked for the one push, draft or policy pull request.</param>
/// <param name="ReviewAsked">True once the other-model review has been asked.</param>
/// <param name="ReviewDone">True once <see cref="ReviewReturned"/> has been folded.</param>
/// <param name="ReadyAsked">True once <see cref="EffectKind.MarkReady"/> has been asked.</param>
/// <param name="Gate">The fix gate, when this item is a fix.</param>
/// <param name="ThreadId">The CodeRabbit thread a fix resolves.</param>
/// <param name="ThreadResolved">True once <see cref="EffectKind.ResolveThread"/> has been asked.</param>
/// <param name="AddressingReview">True while the author is producing the one diff the review named.</param>
/// <param name="Author">Who opened the pull request. Null until a triage trigger stamps it.</param>
/// <param name="PrimaryStopped">True when the shepherd has already stopped on this head.</param>
/// <param name="Idea">True once a claim on this item was an idea. It never clears, and the item is not built.</param>
public sealed record WorkItem(
    WorkPhase Phase,
    string BotId,
    string Target,
    TriggerKind Trigger,
    string? PullRequest,
    bool LeaseHeld,
    bool DiscourseUsed,
    int VerifyFailures,
    string? DiffHash,
    bool StopUpdating,
    int OpenedAtSequence,
    bool UntrustedOnly,
    bool WriteAsked,
    bool ReviewAsked = false,
    bool ReviewDone = false,
    bool ReadyAsked = false,
    PullGate? Gate = null,
    string? ThreadId = null,
    bool ThreadResolved = false,
    bool AddressingReview = false,
    PullAuthor? Author = null,
    bool PrimaryStopped = false,
    bool Idea = false);

/// <summary>Everything <see cref="WorkMachine.Step"/> reads. Replaying the stream rebuilds it.</summary>
/// <param name="WorkId">The stream id, without the <c>work/</c> prefix.</param>
/// <param name="Profile">The bot row.</param>
/// <param name="Standing">The stand-down projection.</param>
/// <param name="Caps">The counters.</param>
/// <param name="Sequence">How many events have been folded. The next event is <c>Sequence + 1</c>.</param>
/// <param name="LastHumanSequence">The sequence of the last human event. Zero when there has not been one.</param>
/// <param name="FrozenCommands">The task commands, frozen when a person applied the label.</param>
/// <param name="FrozenTestHash">The hash of the test files those commands read.</param>
/// <param name="Item">The item. Null until a trigger that starts one.</param>
public sealed record FactoryState(
    string WorkId,
    BotProfile Profile,
    BotStanding Standing,
    CapSnapshot Caps,
    int Sequence,
    int LastHumanSequence,
    string? FrozenCommands,
    string? FrozenTestHash,
    WorkItem? Item)
{
    /// <summary>A stream that has not started.</summary>
    /// <param name="workId">The stream id.</param>
    /// <param name="profile">The bot row.</param>
    /// <param name="standing">The stand-down projection.</param>
    /// <param name="caps">The counters.</param>
    /// <returns>A state with no item.</returns>
    public static FactoryState Begin(string workId, BotProfile profile, BotStanding? standing = null, CapSnapshot? caps = null) =>
        new(workId, profile, standing ?? BotStanding.Clear, caps ?? CapSnapshot.Open, 0, 0, null, null, null);
}

/// <summary>The lists a state, a zone and a stand-down flag allow.</summary>
public static class EffectSets
{
    /// <summary>Lease, collectors, classify, votes and the frozen checks. A config row does not have to repeat them.</summary>
    public static IReadOnlySet<EffectKind> Control { get; } = new HashSet<EffectKind>
    {
        EffectKind.ReadWatermark,
        EffectKind.AcquireLease,
        EffectKind.RenewLease,
        EffectKind.ReleaseLease,
        EffectKind.RunCollector,
        EffectKind.Classify,
        EffectKind.RequestVotes,
        EffectKind.VerifyEvidence,
        EffectKind.RunRefinement,
        EffectKind.RunCalibration,
        EffectKind.RunResearch,
        EffectKind.RunReview,
    };

    /// <summary>Effects <see cref="WorkMachine.Step"/> may return while the item is in <paramref name="phase"/>.</summary>
    /// <param name="phase">The state the effect is asked from.</param>
    /// <returns>The closed list for that state. Terminal states, <see cref="WorkPhase.Waiting"/> and <see cref="WorkPhase.Asking"/> return nothing.</returns>
    public static IReadOnlySet<EffectKind> In(WorkPhase phase) => phase switch
    {
        WorkPhase.Queued => Queued,
        WorkPhase.Held => Held,
        WorkPhase.Judged => Judged,
        WorkPhase.Changing => Changing,
        WorkPhase.Checking => Checking,
        _ => None,
    };

    /// <summary>True when stand-down has removed the effect.</summary>
    /// <param name="flag">The projection.</param>
    /// <param name="kind">The effect.</param>
    /// <returns>True when the effect must not be asked for.</returns>
    public static bool Removed(StandDown flag, EffectKind kind) => flag switch
    {
        StandDown.Narrowed => kind is EffectKind.ProduceChange or EffectKind.OpenDraftPr or EffectKind.PushPrBranch
            or EffectKind.MarkReady or EffectKind.ResolveThread,
        StandDown.Quarantined => kind is EffectKind.ProduceChange or EffectKind.OpenDraftPr or EffectKind.PushPrBranch
            or EffectKind.MarkReady or EffectKind.ResolveThread or EffectKind.ApplyLabel,
        _ => false,
    };

    /// <summary>True when the phase has no path back. New evidence is a new work item.</summary>
    /// <param name="phase">The state.</param>
    /// <returns>True for skipped, dropped, closed, failed and expired.</returns>
    public static bool Terminal(WorkPhase phase) =>
        phase is WorkPhase.Skipped or WorkPhase.Dropped or WorkPhase.Closed or WorkPhase.Failed or WorkPhase.Expired;

    private static readonly HashSet<EffectKind> None = [];

    private static readonly HashSet<EffectKind> Queued = [EffectKind.ReadWatermark, EffectKind.AcquireLease, EffectKind.EmitFinding];

    private static readonly HashSet<EffectKind> Held =
        [EffectKind.RunCollector, EffectKind.RunResearch, EffectKind.ApplyLabel, EffectKind.RenewLease, EffectKind.ReleaseLease];

    private static readonly HashSet<EffectKind> Judged =
    [
        EffectKind.Classify,
        EffectKind.RequestVotes,
        EffectKind.ApplyLabel,
        EffectKind.RunRefinement,
        EffectKind.EmitFinding,
        EffectKind.PublishBrief,
        EffectKind.PostChat,
        EffectKind.StageVaultNote,
        EffectKind.ReleaseLease,
        EffectKind.RenewLease,
    ];

    private static readonly HashSet<EffectKind> Changing =
    [
        EffectKind.ProduceChange,
        EffectKind.ApplyLabel,
        EffectKind.EmitFinding,
        EffectKind.ReleaseLease,
        EffectKind.RenewLease,
    ];

    private static readonly HashSet<EffectKind> Checking =
    [
        EffectKind.VerifyEvidence,
        EffectKind.OpenDraftPr,
        EffectKind.PushPrBranch,
        EffectKind.ApplyLabel,
        EffectKind.CloseDraftPr,
        EffectKind.EmitFinding,
        EffectKind.OpenPolicyPr,
        EffectKind.ReleaseLease,
        EffectKind.RenewLease,
        EffectKind.RunReview,
        EffectKind.MarkReady,
        EffectKind.ResolveThread,
    ];
}
