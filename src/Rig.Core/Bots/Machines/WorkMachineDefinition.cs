namespace Rig.Core.Bots.Machines;

/// <summary>One declared transition edge in the work machine graph.</summary>
/// <param name="From">Source state, or <see langword="null"/> for the initial <c>[*]</c> pseudo-state.</param>
/// <param name="To">Destination state.</param>
/// <param name="Label">Human-readable transition label rendered into the Mermaid state diagram.</param>
public sealed record WorkTransition(WorkState? From, WorkState To, string Label);

/// <summary>
/// Pure data tables defining the single factory work machine (ADR 0031, <c>docs/factory/machines.md</c>,
/// <c>docs/factory/events-and-effects.md</c>). Zero I/O, zero reflection, zero clock, zero threads.
/// </summary>
public static class WorkMachineDefinition
{
    /// <summary>All thirteen states of the work machine.</summary>
    public static ValueList<WorkState> States { get; } = ValueList.Of(
        WorkState.Queued,
        WorkState.Skipped,
        WorkState.Parked,
        WorkState.Held,
        WorkState.Judged,
        WorkState.Changing,
        WorkState.Checking,
        WorkState.Waiting,
        WorkState.Asking,
        WorkState.Dropped,
        WorkState.Closed,
        WorkState.Failed,
        WorkState.Expired);

    /// <summary>Terminal states that have no transition out and never request effects.</summary>
    public static ValueList<WorkState> TerminalStates { get; } = ValueList.Of(
        WorkState.Closed,
        WorkState.Dropped,
        WorkState.Skipped,
        WorkState.Failed,
        WorkState.Expired);

    /// <summary>All twenty-one effects in the closed effect vocabulary.</summary>
    public static ValueList<EffectKind> AllEffects { get; } = ValueList.Of(
        EffectKind.ReadWatermark,
        EffectKind.AcquireLease,
        EffectKind.RenewLease,
        EffectKind.ReleaseLease,
        EffectKind.RunCollector,
        EffectKind.Classify,
        EffectKind.RequestVotes,
        EffectKind.ProduceChange,
        EffectKind.VerifyEvidence,
        EffectKind.EmitFinding,
        EffectKind.OpenDraftPr,
        EffectKind.ApplyLabel,
        EffectKind.CloseDraftPr,
        EffectKind.PushPrBranch,
        EffectKind.ResolveThread,
        EffectKind.PublishBrief,
        EffectKind.PostChat,
        EffectKind.StageVaultNote,
        EffectKind.RunRefinement,
        EffectKind.RunCalibration,
        EffectKind.OpenPolicyPr);

    /// <summary>Control effects permitted in both trust zones.</summary>
    public static ValueList<EffectKind> ControlEffects { get; } = ValueList.Of(
        EffectKind.ReadWatermark,
        EffectKind.AcquireLease,
        EffectKind.RenewLease,
        EffectKind.ReleaseLease,
        EffectKind.RunCollector,
        EffectKind.Classify,
        EffectKind.RequestVotes,
        EffectKind.VerifyEvidence,
        EffectKind.RunRefinement,
        EffectKind.RunCalibration);

    /// <summary>Effects permitted in <see cref="TrustZone.PublicOss"/>.</summary>
    public static ValueList<EffectKind> PublicOssZoneEffects { get; } = ControlEffects.Concat(
    [
        EffectKind.EmitFinding,
        EffectKind.OpenDraftPr,
        EffectKind.CloseDraftPr,
        EffectKind.PushPrBranch,
        EffectKind.ResolveThread,
        EffectKind.ApplyLabel,
        EffectKind.ProduceChange,
        EffectKind.OpenPolicyPr,
    ]);

    /// <summary>Effects permitted in <see cref="TrustZone.PrivateVault"/>.</summary>
    public static ValueList<EffectKind> PrivateVaultZoneEffects { get; } = ControlEffects.Concat(
    [
        EffectKind.EmitFinding,
        EffectKind.PublishBrief,
        EffectKind.PostChat,
        EffectKind.StageVaultNote,
    ]);

    /// <summary>Default allowlisted automated reviewer logins eligible for shepherd fix and thread resolution.</summary>
    public static ValueStringSet DefaultAllowlistedReviewers { get; } = ValueStringSet.Of(
        "chatgpt-codex-connector[bot]",
        "coderabbit",
        "coderabbitai[bot]",
        "codex");

    /// <summary>
    /// Paths immutable to any bot, producer, or refinement candidate: the factory design contract,
    /// ADR 0031, these machine definitions, and the held-out packet suite.
    /// </summary>
    public static ValueList<string> ImmutablePaths { get; } = ValueList.Of(
        "docs/factory/",
        "docs/adr/0031-software-factory-state-machines.md",
        "src/Rig.Core/Bots/Machines/",
        "config/factory/held-out-packets/");

    /// <summary>
    /// The canonical transition table from which <c>docs/factory/machines.md</c>'s Mermaid diagram is generated.
    /// </summary>
    public static ValueList<WorkTransition> Transitions { get; } = ValueList.Of(
        new WorkTransition(null, WorkState.Queued, "Triggered"),
        new WorkTransition(WorkState.Queued, WorkState.Skipped, "nothing changed"),
        new WorkTransition(WorkState.Queued, WorkState.Parked, "cap held by someone else"),
        new WorkTransition(WorkState.Parked, WorkState.Queued, "CapacityFreed"),
        new WorkTransition(WorkState.Queued, WorkState.Held, "lease and slot reserved together"),
        new WorkTransition(WorkState.Held, WorkState.Judged, "collected and classified"),
        new WorkTransition(WorkState.Judged, WorkState.Asking, "a person has to decide"),
        new WorkTransition(WorkState.Judged, WorkState.Changing, "a change is allowed"),
        new WorkTransition(WorkState.Judged, WorkState.Dropped, "muted, duplicate, or suppressed"),
        new WorkTransition(WorkState.Changing, WorkState.Checking, "change produced"),
        new WorkTransition(WorkState.Changing, WorkState.Asking, "the producer asks"),
        new WorkTransition(WorkState.Checking, WorkState.Changing, "check failed, one attempt left"),
        new WorkTransition(WorkState.Checking, WorkState.Waiting, "branch pushed or draft opened"),
        new WorkTransition(WorkState.Checking, WorkState.Failed, "attempts used"),
        new WorkTransition(WorkState.Asking, WorkState.Closed, "verdict, answer, or aged out"),
        new WorkTransition(WorkState.Waiting, WorkState.Closed, "a person acted, or the draft expired"),
        new WorkTransition(WorkState.Held, WorkState.Expired, "lease expired"),
        new WorkTransition(WorkState.Judged, WorkState.Expired, "lease expired"),
        new WorkTransition(WorkState.Changing, WorkState.Expired, "lease expired"),
        new WorkTransition(WorkState.Checking, WorkState.Expired, "lease expired"));

    private static readonly ValueList<EffectKind> QueuedEffects = ValueList.Of(
        EffectKind.ReadWatermark,
        EffectKind.AcquireLease);

    private static readonly ValueList<EffectKind> HeldEffects = ValueList.Of(
        EffectKind.RunCollector,
        EffectKind.ApplyLabel,
        EffectKind.RenewLease,
        EffectKind.ReleaseLease,
        EffectKind.RunCalibration);

    private static readonly ValueList<EffectKind> JudgedEffects = ValueList.Of(
        EffectKind.Classify,
        EffectKind.RequestVotes,
        EffectKind.EmitFinding,
        EffectKind.PublishBrief,
        EffectKind.PostChat,
        EffectKind.StageVaultNote,
        EffectKind.ReleaseLease,
        EffectKind.RenewLease);

    private static readonly ValueList<EffectKind> ChangingEffects = ValueList.Of(
        EffectKind.ProduceChange,
        EffectKind.ApplyLabel,
        EffectKind.EmitFinding,
        EffectKind.ReleaseLease,
        EffectKind.RenewLease,
        EffectKind.RunRefinement);

    private static readonly ValueList<EffectKind> CheckingEffects = ValueList.Of(
        EffectKind.VerifyEvidence,
        EffectKind.OpenDraftPr,
        EffectKind.PushPrBranch,
        EffectKind.ResolveThread,
        EffectKind.ApplyLabel,
        EffectKind.EmitFinding,
        EffectKind.OpenPolicyPr,
        EffectKind.ReleaseLease,
        EffectKind.RenewLease);

    private static readonly ValueList<EffectKind> WaitingEffects = ValueList.Of(
        EffectKind.CloseDraftPr);

    private static readonly ValueList<EffectKind> NarrowedRemoved = ValueList.Of(
        EffectKind.ProduceChange,
        EffectKind.OpenDraftPr,
        EffectKind.PushPrBranch,
        EffectKind.ResolveThread);

    private static readonly ValueList<EffectKind> QuarantinedRemoved = ValueList.Of(
        EffectKind.ProduceChange,
        EffectKind.OpenDraftPr,
        EffectKind.PushPrBranch,
        EffectKind.ResolveThread,
        EffectKind.ApplyLabel);

    /// <summary>Whether <paramref name="state"/> is a terminal state with no path back.</summary>
    public static bool IsTerminal(WorkState state) => TerminalStates.Contains(state);

    /// <summary>Effects that <c>Step</c> may return while authorized by <paramref name="state"/>.</summary>
    public static ValueList<EffectKind> AllowedEffects(WorkState state) => state switch
    {
        WorkState.Queued => QueuedEffects,
        WorkState.Held => HeldEffects,
        WorkState.Judged => JudgedEffects,
        WorkState.Changing => ChangingEffects,
        WorkState.Checking => CheckingEffects,
        WorkState.Waiting => WaitingEffects,
        WorkState.Parked
            or WorkState.Asking
            or WorkState.Skipped
            or WorkState.Dropped
            or WorkState.Closed
            or WorkState.Failed
            or WorkState.Expired => ValueList.Empty<EffectKind>(),
        _ => ValueList.Empty<EffectKind>(),
    };

    /// <summary>Effects permitted in <paramref name="zone"/>.</summary>
    public static ValueList<EffectKind> ZoneAllowedEffects(TrustZone zone) => zone switch
    {
        TrustZone.PublicOss => PublicOssZoneEffects,
        TrustZone.PrivateVault => PrivateVaultZoneEffects,
        _ => ValueList.Empty<EffectKind>(),
    };

    /// <summary>Effects removed by the bot's <paramref name="flag"/>.</summary>
    public static ValueList<EffectKind> StandDownRemovedEffects(StandDownLevel flag) => flag switch
    {
        StandDownLevel.Clear => ValueList.Empty<EffectKind>(),
        StandDownLevel.Narrowed => NarrowedRemoved,
        StandDownLevel.Quarantined => QuarantinedRemoved,
        _ => QuarantinedRemoved,
    };

    /// <summary>
    /// Whether <paramref name="effect"/> is in the intersection of <paramref name="state"/>'s allowed set,
    /// <paramref name="bot"/>'s trust zone, <paramref name="bot"/>'s configured effect set, and what
    /// <paramref name="standDown"/> has not removed.
    /// </summary>
    public static bool IsEffectPermitted(WorkState state, EffectKind effect, BotConfig bot, StandDownLevel standDown)
    {
        ArgumentNullException.ThrowIfNull(bot);
        return AllowedEffects(state).Contains(effect)
            && ZoneAllowedEffects(bot.TrustZone).Contains(effect)
            && bot.AllowsEffect(effect)
            && !StandDownRemovedEffects(standDown).Contains(effect);
    }

    /// <summary>
    /// The intersection of effects allowed by <paramref name="state"/>, <paramref name="bot"/>'s trust zone,
    /// <paramref name="bot"/>'s config, and what <paramref name="standDown"/> has not removed.
    /// </summary>
    public static ValueList<EffectKind> EffectiveAllowedEffects(WorkState state, BotConfig bot, StandDownLevel standDown)
    {
        ArgumentNullException.ThrowIfNull(bot);
        return new ValueList<EffectKind>(
            AllowedEffects(state).Where(effect => IsEffectPermitted(state, effect, bot, standDown)));
    }

    /// <summary>Whether <paramref name="path"/> falls under one of the protected <see cref="ImmutablePaths"/>.</summary>
    public static bool IsImmutablePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var normalized = path.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        normalized = normalized.TrimStart('/');
        foreach (var protectedPath in ImmutablePaths)
        {
            if (protectedPath.Length > 0 && protectedPath[^1] == '/')
            {
                var directory = protectedPath[..^1];
                if (normalized.StartsWith(protectedPath, StringComparison.OrdinalIgnoreCase)
                    || normalized.Equals(directory, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (normalized.Equals(protectedPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
