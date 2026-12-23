namespace Rig.Core.Devenv;

/// <summary>
/// The single port through which <see cref="ChurnExclusionReconciler"/> reads OS exclusion state and applies mutations.
/// </summary>
public interface IChurnExclusionPort
{
    /// <summary>Reads current exclusion state for <paramref name="desired"/> without mutating the machine.</summary>
    Task<ObservedExclusions> ObserveAsync(DesiredExclusions desired, CancellationToken cancellationToken = default);

    /// <summary>Applies a single planned <paramref name="change"/> and reports whether it succeeded.</summary>
    Task<ApplyOutcome> ApplyAsync(ExclusionChange change, CancellationToken cancellationToken = default);
}
