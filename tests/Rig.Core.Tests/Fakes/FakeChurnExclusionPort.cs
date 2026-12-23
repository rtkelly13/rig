using Rig.Core.Devenv;

namespace Rig.Core.Tests.Fakes;

/// <summary>An in-memory <see cref="IChurnExclusionPort"/> for testing planners, reconcilers, and CLI handlers.</summary>
public sealed class FakeChurnExclusionPort : IChurnExclusionPort
{
    private readonly Queue<ObservedExclusions> _observations = new();
    private readonly Dictionary<(ExclusionActionKind Action, string Subject), ApplyOutcome> _outcomes = [];

    /// <summary>Every <see cref="DesiredExclusions"/> passed to <see cref="ObserveAsync"/>.</summary>
    public List<DesiredExclusions> ObservedRequests { get; } = [];

    /// <summary>Every <see cref="ExclusionChange"/> passed to <see cref="ApplyAsync"/>.</summary>
    public List<ExclusionChange> AppliedChanges { get; } = [];

    /// <summary>Fallback observation returned when the queue is empty.</summary>
    public ObservedExclusions? DefaultObservation { get; set; }

    /// <summary>Default outcome for <see cref="ApplyAsync"/> when no specific outcome is queued.</summary>
    public Func<ExclusionChange, ApplyOutcome> DefaultOutcome { get; set; } =
        change => new ApplyOutcome(true, $"applied {change.Action}");

    /// <summary>Enqueues an observation returned by the next <see cref="ObserveAsync"/> call.</summary>
    public FakeChurnExclusionPort WithObservation(ObservedExclusions observation)
    {
        _observations.Enqueue(observation);
        DefaultObservation ??= observation;
        return this;
    }

    /// <summary>Configures a specific <see cref="ApplyOutcome"/> for a given action and subject.</summary>
    public FakeChurnExclusionPort WithOutcome(ExclusionActionKind action, string subject, ApplyOutcome outcome)
    {
        _outcomes[(action, subject)] = outcome;
        return this;
    }

    /// <inheritdoc />
    public Task<ObservedExclusions> ObserveAsync(DesiredExclusions desired, CancellationToken cancellationToken = default)
    {
        ObservedRequests.Add(desired);
        var obs = _observations.Count > 0
            ? _observations.Dequeue()
            : DefaultObservation ?? new ObservedExclusions(desired.Platform, IsAdmin: false);
        return Task.FromResult(obs);
    }

    /// <inheritdoc />
    public Task<ApplyOutcome> ApplyAsync(ExclusionChange change, CancellationToken cancellationToken = default)
    {
        AppliedChanges.Add(change);
        return Task.FromResult(_outcomes.TryGetValue((change.Action, change.Subject), out var outcome)
            ? outcome
            : DefaultOutcome(change));
    }
}
