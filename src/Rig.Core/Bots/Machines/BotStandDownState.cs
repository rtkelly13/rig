namespace Rig.Core.Bots.Machines;

/// <summary>Verdict tallies for a single finding category inside one bot's stand-down projection.</summary>
/// <param name="Category">Finding category name.</param>
/// <param name="Total">Total verdicts recorded in this category.</param>
/// <param name="NotUseful">Number of <see cref="VerdictOutcome.NotUseful"/> verdicts in this category.</param>
public sealed record CategoryVerdictTally(string Category, int Total, int NotUseful);

/// <summary>
/// Read-model projection <c>bot/&lt;id&gt;</c> of a bot's verdicts, reverts, calibration scores, and refinements.
/// It only removes effects; automatic/system events can never clear a flag or unmute a category.
/// </summary>
/// <param name="Flag">Current stand-down level.</param>
/// <param name="MutedCategories">Categories muted for this bot only.</param>
/// <param name="TotalVerdicts">Total verdicts recorded since the last human policy merge.</param>
/// <param name="NotUsefulVerdicts">Number of <see cref="VerdictOutcome.NotUseful"/> verdicts since the last policy merge.</param>
/// <param name="CategoryTallies">Per-category verdict tallies, kept sorted by category for structural equality.</param>
/// <param name="ConsecutiveFailedRefinements">Count of consecutive refinements that produced no winner (2 sets <see cref="StandDownLevel.Quarantined"/>).</param>
public sealed record BotStandDownState(
    StandDownLevel Flag,
    ValueStringSet MutedCategories,
    int TotalVerdicts,
    int NotUsefulVerdicts,
    ValueList<CategoryVerdictTally> CategoryTallies,
    int ConsecutiveFailedRefinements)
{
    /// <summary>A clean initial stand-down projection with no flags or muted categories.</summary>
    public static BotStandDownState Clear { get; } = new(
        StandDownLevel.Clear,
        ValueStringSet.Empty,
        0,
        0,
        ValueList.Empty<CategoryVerdictTally>(),
        0);
}

/// <summary>Pure fold projecting <see cref="WorkEvent"/>s into <see cref="BotStandDownState"/>.</summary>
public static class StandDownProjection
{
    /// <summary>
    /// Applies one <paramref name="workEvent"/> to <paramref name="state"/>.
    /// No <see cref="SystemEvent"/> ever lowers <see cref="BotStandDownState.Flag"/> or removes a category from
    /// <see cref="BotStandDownState.MutedCategories"/>.
    /// </summary>
    public static BotStandDownState Apply(BotStandDownState state, WorkEvent workEvent, BotConfig config)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(workEvent);
        ArgumentNullException.ThrowIfNull(config);

        return workEvent switch
        {
            RevertAttributedEvent => state with { Flag = Raise(state.Flag, StandDownLevel.Narrowed) },

            CalibrationScoredEvent calibration when calibration.Score < calibration.Baseline =>
                state with { Flag = Raise(state.Flag, StandDownLevel.Narrowed) },

            RefinementCompletedEvent refinement => ApplyRefinement(state, refinement),

            VerdictEvent verdict => ApplyVerdict(state, verdict, config),

            PolicyMergedEvent => state.Flag == StandDownLevel.Narrowed
                ? state with
                {
                    Flag = StandDownLevel.Clear,
                    TotalVerdicts = 0,
                    NotUsefulVerdicts = 0,
                    ConsecutiveFailedRefinements = 0,
                }
                : state,

            CategoryUnmutedEvent unmuted => state with
            {
                MutedCategories = state.MutedCategories.Remove(unmuted.Category),
                CategoryTallies = RemoveCategoryTally(state.CategoryTallies, unmuted.Category),
            },

            QuarantineLiftedEvent => state with
            {
                Flag = StandDownLevel.Clear,
                ConsecutiveFailedRefinements = 0,
            },

            _ => state,
        };
    }

    /// <summary>Folds a sequence of events into <see cref="BotStandDownState"/>.</summary>
    public static BotStandDownState Fold(BotStandDownState initial, IReadOnlyList<WorkEvent> events, BotConfig config)
    {
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(config);

        var current = initial;
        for (var i = 0; i < events.Count; i++)
        {
            current = Apply(current, events[i], config);
        }

        return current;
    }

    private static BotStandDownState ApplyRefinement(BotStandDownState state, RefinementCompletedEvent refinement)
    {
        if (refinement.Winner)
        {
            // A winning candidate still requires a human PolicyMerged event to clear Narrowed.
            return state with { ConsecutiveFailedRefinements = 0 };
        }

        var failed = state.ConsecutiveFailedRefinements + 1;
        var flag = failed >= 2 ? Raise(state.Flag, StandDownLevel.Quarantined) : state.Flag;
        return state with { ConsecutiveFailedRefinements = failed, Flag = flag };
    }

    private static BotStandDownState ApplyVerdict(BotStandDownState state, VerdictEvent verdict, BotConfig config)
    {
        var total = state.TotalVerdicts + 1;
        var notUseful = state.NotUsefulVerdicts + (verdict.Outcome == VerdictOutcome.NotUseful ? 1 : 0);

        var flag = state.Flag;
        if (total >= config.MinVerdictsForNarrowing && (double)notUseful / total >= config.NotUsefulThreshold)
        {
            flag = Raise(flag, StandDownLevel.Narrowed);
        }

        var (tallies, categoryTally) = IncrementCategoryTally(state.CategoryTallies, verdict.Category, verdict.Outcome == VerdictOutcome.NotUseful);
        var muted = state.MutedCategories;
        if (categoryTally.Total >= config.MinCategoryVerdictsForMuting
            && (double)categoryTally.NotUseful / categoryTally.Total >= config.CategoryMuteThreshold)
        {
            muted = muted.Add(verdict.Category);
        }

        return state with
        {
            Flag = flag,
            MutedCategories = muted,
            TotalVerdicts = total,
            NotUsefulVerdicts = notUseful,
            CategoryTallies = tallies,
        };
    }

    private static StandDownLevel Raise(StandDownLevel current, StandDownLevel target) =>
        target > current ? target : current;

    private static (ValueList<CategoryVerdictTally> Tallies, CategoryVerdictTally Updated) IncrementCategoryTally(
        ValueList<CategoryVerdictTally> tallies,
        string category,
        bool notUseful)
    {
        var existing = tallies.FirstOrDefault(t => t.Category.Equals(category, StringComparison.Ordinal));
        var updated = existing is null
            ? new CategoryVerdictTally(category, 1, notUseful ? 1 : 0)
            : new CategoryVerdictTally(category, existing.Total + 1, existing.NotUseful + (notUseful ? 1 : 0));

        var remaining = tallies
            .Where(t => !t.Category.Equals(category, StringComparison.Ordinal))
            .Append(updated)
            .OrderBy(t => t.Category, StringComparer.Ordinal);
        return (new ValueList<CategoryVerdictTally>(remaining), updated);
    }

    private static ValueList<CategoryVerdictTally> RemoveCategoryTally(ValueList<CategoryVerdictTally> tallies, string category) =>
        new(tallies.Where(t => !t.Category.Equals(category, StringComparison.Ordinal)));
}
