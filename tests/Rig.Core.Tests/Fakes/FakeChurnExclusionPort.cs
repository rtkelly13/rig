using Rig.Core.Devenv;

namespace Rig.Core.Tests.Fakes;

/// <summary>In-memory <see cref="IChurnExclusionPort"/> for planner, reconciler, and CLI tests.</summary>
public sealed class FakeChurnExclusionPort : IChurnExclusionPort
{
    private readonly Queue<ObservedExclusions> _observations = new();
    private readonly Dictionary<(string Category, string Subject), string?> _errors = [];

    public List<ExclusionChange> AppliedChanges { get; } = [];
    public ObservedExclusions? DefaultObservation { get; set; }

    public FakeChurnExclusionPort WithObservation(ObservedExclusions observation)
    {
        _observations.Enqueue(observation);
        DefaultObservation ??= observation;
        return this;
    }

    public FakeChurnExclusionPort WithError(string category, string subject, string error)
    {
        _errors[(category, subject)] = error;
        return this;
    }

    public Task<ObservedExclusions> ObserveAsync(DesiredExclusions desired, CancellationToken cancellationToken = default) =>
        Task.FromResult(_observations.Count > 0 ? _observations.Dequeue() : DefaultObservation ?? new ObservedExclusions(desired.Platform, false));

    public Task<string?> ApplyAsync(ExclusionChange change, CancellationToken cancellationToken = default)
    {
        AppliedChanges.Add(change);
        return Task.FromResult(_errors.GetValueOrDefault((change.Category, change.Subject)));
    }
}
