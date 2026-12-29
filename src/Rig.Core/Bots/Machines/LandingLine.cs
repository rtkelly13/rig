namespace Rig.Core.Bots.Machines;

/// <summary>Ordered FIFO landing queue for one repository.</summary>
/// <param name="Repository">Repository slug (<c>owner/name</c>).</param>
/// <param name="PullRequests">Queued pull requests, oldest first; index 0 is the landing head.</param>
public sealed record RepositoryLandingLine(string Repository, ValueList<PullRequestTarget> PullRequests);

/// <summary>Per-repository landing line state across the estate.</summary>
/// <param name="Queues">Queues kept sorted by repository slug for structural equality.</param>
public sealed record LandingLineState(ValueList<RepositoryLandingLine> Queues)
{
    /// <summary>Empty landing line across all repositories.</summary>
    public static LandingLineState Empty { get; } = new(ValueList.Empty<RepositoryLandingLine>());

    /// <summary>Returns the ordered pull requests queued for <paramref name="repository"/>.</summary>
    public ValueList<PullRequestTarget> QueueFor(string repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var match = Queues.FirstOrDefault(q => q.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase));
        return match?.PullRequests ?? ValueList.Empty<PullRequestTarget>();
    }
}

/// <summary>Result of a pull request merging against <see cref="LandingLineState"/>.</summary>
/// <param name="State">Updated landing line state.</param>
/// <param name="Triggers">
/// <see cref="TriggeredEvent"/>s appended by this merge: at most one, and only for the next queued pull request
/// in the merged repository when its landing head merged.
/// </param>
public sealed record LandingMergeResult(LandingLineState State, ValueList<TriggeredEvent> Triggers);

/// <summary>
/// Pure landing-line coordinator (<c>docs/factory/machines.md</c> and <c>docs/factory/overnight.md</c>).
/// One pull request per repository is the landing head (oldest queued first). Merging the head appends
/// <see cref="TriggeredEvent"/> for the next queued pull request in that repository and for no other.
/// Repositories with a native GitHub merge queue are left alone.
/// </summary>
public static class LandingLine
{
    /// <summary>Queues a pull request after a human <see cref="QueuedToLandEvent"/>.</summary>
    public static LandingLineState Enqueue(LandingLineState state, QueuedToLandEvent queued)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(queued);

        if (queued.RepositoryHasMergeQueue)
        {
            return state;
        }

        var pr = queued.PullRequest;
        var existing = state.QueueFor(pr.Repository);
        if (existing.Any(item => item.Number == pr.Number))
        {
            return state;
        }

        return WithQueue(state, pr.Repository, existing.Add(pr));
    }

    /// <summary>
    /// Handles a pull request merging in <paramref name="repository"/>.
    /// When <paramref name="mergedPullRequestNumber"/> was the head of <paramref name="repository"/>'s line and
    /// another pull request is queued behind it, returns a single <see cref="TriggeredEvent"/> for that new head
    /// and none for any other pull request or repository.
    /// </summary>
    public static LandingMergeResult OnHeadMerged(
        LandingLineState state,
        string repository,
        int mergedPullRequestNumber,
        string shepherdBotId)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        ArgumentException.ThrowIfNullOrWhiteSpace(shepherdBotId);

        var queue = state.QueueFor(repository);
        if (queue.Count == 0)
        {
            return new LandingMergeResult(state, ValueList.Empty<TriggeredEvent>());
        }

        var wasHead = queue[0].Number == mergedPullRequestNumber;
        if (!wasHead)
        {
            if (!queue.Any(pr => pr.Number == mergedPullRequestNumber))
            {
                return new LandingMergeResult(state, ValueList.Empty<TriggeredEvent>());
            }

            var withoutMerged = new ValueList<PullRequestTarget>(queue.Where(pr => pr.Number != mergedPullRequestNumber));
            return new LandingMergeResult(WithQueue(state, repository, withoutMerged), ValueList.Empty<TriggeredEvent>());
        }

        var remaining = new ValueList<PullRequestTarget>(queue.Skip(1));
        var updatedState = WithQueue(state, repository, remaining);
        if (remaining.Count == 0)
        {
            return new LandingMergeResult(updatedState, ValueList.Empty<TriggeredEvent>());
        }

        var nextHead = remaining[0];
        var trigger = new TriggeredEvent(
            shepherdBotId,
            new WorkTarget(nextHead.Repository, $"pr/{nextHead.Number}", PullRequest: nextHead),
            WorkTrigger.LandingHeadMerged,
            WorkKind.Shepherd);
        return new LandingMergeResult(updatedState, ValueList.Of(trigger));
    }

    private static LandingLineState WithQueue(LandingLineState state, string repository, ValueList<PullRequestTarget> pullRequests)
    {
        var others = state.Queues.Where(q => !q.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase));
        var updated = pullRequests.Count == 0
            ? others
            : others.Append(new RepositoryLandingLine(repository, pullRequests));
        return new LandingLineState(new ValueList<RepositoryLandingLine>(updated.OrderBy(q => q.Repository, StringComparer.OrdinalIgnoreCase)));
    }
}
