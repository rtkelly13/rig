using Rig.Core.Reconciliation;

namespace Rig.Core.Devenv;

/// <summary>The completed result of planning and optionally applying OS churn exclusions.</summary>
/// <param name="Plan">The resulting plan, with rows updated when <paramref name="Applied"/> is true.</param>
/// <param name="Applied">True when <c>--apply</c> was requested.</param>
/// <param name="ExitCode">Process exit code: 0 clean, 1 drift/manual steps remaining, 2 error.</param>
public sealed record ExclusionRun(ExclusionPlan Plan, bool Applied, ExitCode ExitCode);

/// <summary>
/// Drives OS churn exclusion reconciliation through <see cref="IChurnExclusionPort"/>:
/// desired -> observed -> pure plan -> optional apply. Read-only unless apply is explicitly requested.
/// </summary>
/// <param name="port">Reads and applies OS exclusion state.</param>
public sealed class ChurnExclusionReconciler(IChurnExclusionPort port)
{
    private readonly IChurnExclusionPort _port = port ?? throw new ArgumentNullException(nameof(port));

    /// <summary>Reads observed state and produces a pure plan without writing anything.</summary>
    public async Task<ExclusionPlan> PlanAsync(ExclusionTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var desired = ChurnExclusionPlanner.Desired(target);
        var observed = await _port.ObserveAsync(desired, cancellationToken).ConfigureAwait(false);
        return ChurnExclusionPlanner.Plan(desired, observed);
    }

    /// <summary>
    /// Applies every automatable <see cref="ChangeKind.WouldChange"/> row in <paramref name="plan"/>.
    /// Manual-only rows and rows requiring elevation when not privileged are marked <see cref="ChangeKind.Refused"/>
    /// without invoking <see cref="IChurnExclusionPort.ApplyAsync"/>.
    /// </summary>
    public async Task<ExclusionPlan> ApplyAsync(ExclusionPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var updated = new List<ExclusionChange>(plan.Changes.Count);
        var errors = new List<string>(plan.Errors);

        foreach (var change in plan.Changes)
        {
            if (change.Kind != ChangeKind.WouldChange)
            {
                updated.Add(change);
                continue;
            }

            if (change.Action is ExclusionActionKind.None or ExclusionActionKind.ManualOnly)
            {
                updated.Add(change with { Kind = ChangeKind.Refused });
                continue;
            }

            if (change.RequiresElevation && !plan.IsAdmin)
            {
                updated.Add(change with { Kind = ChangeKind.Refused });
                continue;
            }

            var outcome = await _port.ApplyAsync(change, cancellationToken).ConfigureAwait(false);
            if (outcome.Succeeded)
            {
                updated.Add(change with { Kind = ChangeKind.Changed, Detail = outcome.Detail });
            }
            else
            {
                updated.Add(change with { Kind = ChangeKind.Error, Detail = outcome.Detail });
                errors.Add($"{change.Subject}: {outcome.Detail}");
            }
        }

        // Keep elevated commands only when elevated rows remain unapplied.
        var elevatedRemaining = updated.Any(c => c.RequiresElevation && c.Kind is ChangeKind.WouldChange or ChangeKind.Refused);
        var elevatedCommands = elevatedRemaining ? plan.ElevatedCommands : [];

        return plan with
        {
            Changes = updated,
            ElevatedCommands = elevatedCommands,
            Errors = errors,
        };
    }

    /// <summary>Plans and optionally applies exclusions, returning the final plan and exit code.</summary>
    public async Task<ExclusionRun> RunAsync(ExclusionTarget target, bool apply, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(target, cancellationToken).ConfigureAwait(false);
        var finalPlan = apply ? await ApplyAsync(plan, cancellationToken).ConfigureAwait(false) : plan;
        return new ExclusionRun(finalPlan, apply, finalPlan.ComputeExitCode());
    }
}
