namespace Rig.Core.Factory;

/// <summary>Whether a gathered row is an idea or an action. An idea is never applied.</summary>
public enum PlanKind
{
    /// <summary>Gathered for a person. Apply leaves it on the plan.</summary>
    Idea,

    /// <summary>A candidate the clip can hand to the work machine.</summary>
    Action,
}

/// <summary>One row the gather step reads. The caller supplies it. Gather does not call GitHub.</summary>
/// <param name="Bot">The bot id.</param>
/// <param name="Target">The repository.</param>
/// <param name="Watermark">Head, required checks, review threads, conflict and auto-merge.</param>
/// <param name="Pull">The pull request, when a gate names one.</param>
/// <param name="Gate">The fix gate, when the pull named one.</param>
/// <param name="Author">owner, factory-app, or other.</param>
/// <param name="Idea">True when this row is an idea. It is stored and never applied.</param>
public sealed record PlanSource(string Bot, string Target, string Watermark, string? Pull, string? Gate, string? Author, bool Idea);

/// <summary>One stored row. The work id is the daily check's id, so the same inputs stay the same row.</summary>
/// <param name="WorkId">Sixteen lowercase hex characters.</param>
/// <param name="Kind">Idea or action.</param>
/// <param name="Bot">The bot id.</param>
/// <param name="Target">The repository.</param>
/// <param name="Watermark">The watermark this row carried.</param>
/// <param name="Pull">The pull request, when a gate names one.</param>
/// <param name="Gate">The fix gate, when the pull named one.</param>
/// <param name="Author">owner, factory-app, or other.</param>
/// <param name="Observation">Recorded, or start. An unchanged watermark is left out of the plan.</param>
public sealed record PlannedItem(
    string WorkId,
    PlanKind Kind,
    string Bot,
    string Target,
    string Watermark,
    string? Pull,
    string? Gate,
    string? Author,
    DailyObservation Observation);

/// <summary>The gathered plan. Ideas and actions stay apart so a later batch can apply actions on their own.</summary>
/// <param name="Items">Gather order. An unchanged watermark is absent.</param>
public sealed record WorkPlan(IReadOnlyList<PlannedItem> Items)
{
    /// <summary>The ideas, in gather order.</summary>
    public IReadOnlyList<PlannedItem> Ideas { get; } = [.. Items.Where(item => item.Kind == PlanKind.Idea)];

    /// <summary>The actions, in gather order. This is the list a clip batches.</summary>
    public IReadOnlyList<PlannedItem> Actions { get; } = [.. Items.Where(item => item.Kind == PlanKind.Action)];
}

/// <summary>One batch of actions, and the actions left for a later batch.</summary>
/// <param name="Evaluate">The actions this batch evaluates. At most the clip size.</param>
/// <param name="Remainder">The actions still pending after this batch.</param>
public sealed record PlanClip(IReadOnlyList<PlannedItem> Evaluate, IReadOnlyList<PlannedItem> Remainder);

/// <summary>
/// The gather and the clip. Gather only classifies. The clip bounds how many actions a batch evaluates.
/// Ideas stay on the plan. Nothing here starts work.
/// </summary>
public static class FactoryPlan
{
    /// <summary>The batch the daily job evaluates.</summary>
    public const int DefaultClip = 1;

    /// <summary>The reason <paramref name="source"/> cannot be gathered, or null when it can.</summary>
    /// <param name="source">The row.</param>
    /// <returns>The refusal, or null.</returns>
    public static string? Refuse(PlanSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrEmpty(source.Bot) || string.IsNullOrEmpty(source.Target) || string.IsNullOrEmpty(source.Watermark))
        {
            return "observation needs a bot, a target and a watermark";
        }

        if (source.Author is not null && source.Author is not ("owner" or "factory-app" or "other"))
        {
            return "author is owner, factory-app, or other";
        }

        if (source.Gate is not null && !KnownGate(source.Gate))
        {
            return "gate is BehindNotHead, CheckFailed, ConflictNotHead, HumanThread, CodeRabbit, LandingRebase, Draft, ChangesRequested, or Closed";
        }

        if (!source.Idea && source.Gate is not null && string.IsNullOrEmpty(source.Pull))
        {
            return "pull is required when a gate is set";
        }

        return null;
    }

    /// <summary>
    /// Classifies <paramref name="sources"/>. An idea stays an idea. An unchanged watermark is omitted.
    /// A repeated work id keeps the first row. The previous watermark is the one the caller has stored.
    /// </summary>
    /// <param name="sources">The rows, in file order.</param>
    /// <param name="previous">The watermark already stored for a bot and target. Null when nothing is stored.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="ArgumentException">A row failed <see cref="Refuse"/>.</exception>
    public static WorkPlan Gather(IReadOnlyList<PlanSource> sources, Func<string, string, string?> previous)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(previous);
        var items = new List<PlannedItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (Refuse(source) is { } reason)
            {
                throw new ArgumentException(reason);
            }

            var observation = DailyCheck.Decide(previous(source.Bot, source.Target), source.Watermark, source.Gate is not null);
            if (observation == DailyObservation.Unchanged)
            {
                continue;
            }

            // Apply opens the stream with the trigger's enum name, so the stored id has to use that same word.
            var trigger = source.Idea ? "idea" : nameof(TriggerKind.Shepherd);
            var workId = DailyCheck.WorkId(source.Bot, source.Target, source.Pull, source.Watermark, source.Gate, trigger);
            if (!seen.Add(workId))
            {
                continue;
            }

            var kind = source.Idea ? PlanKind.Idea : PlanKind.Action;
            items.Add(new PlannedItem(workId, kind, source.Bot, source.Target, source.Watermark, source.Pull, source.Gate, source.Author, observation));
        }

        return new WorkPlan(items);
    }

    /// <summary>The first <paramref name="limit"/> actions, and the actions after them. Ideas are left out of both.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="limit">How many actions this batch evaluates. Zero evaluates none.</param>
    /// <returns>The batch.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is negative.</exception>
    public static PlanClip Clip(WorkPlan plan, int limit)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (limit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The clip is zero or more.");
        }

        var actions = plan.Actions;
        return new PlanClip(actions.Take(limit).ToArray(), actions.Skip(limit).ToArray());
    }

    /// <summary>True when <paramref name="gate"/> is one <see cref="PullGate"/> name.</summary>
    /// <param name="gate">The word.</param>
    /// <returns>True when the daily pull would accept it.</returns>
    public static bool KnownGate(string gate) =>
        Enum.TryParse<PullGate>(gate, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed);
}
