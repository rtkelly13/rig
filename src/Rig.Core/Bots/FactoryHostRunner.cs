using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rig.Core.Bots.Machines;

namespace Rig.Core.Bots;

/// <summary>Parsed target specification from <c>--target &lt;repo@ref&gt;</c>.</summary>
/// <param name="Repository">Repository slug (<c>owner/name</c>).</param>
/// <param name="Ref">Reference part (for example, <c>pr/42</c> or a branch name).</param>
/// <param name="PullRequestNumber">Parsed pull request number when <paramref name="Ref"/> refers to a PR.</param>
public sealed record FactoryTargetSpec(string Repository, string Ref, int? PullRequestNumber)
{
    /// <summary>Canonical target key <c>&lt;owner/name&gt;@&lt;ref&gt;</c>.</summary>
    public string Canonical => $"{Repository}@{Ref}";

    /// <summary>
    /// Parses <c>owner/name@pr/42</c>, <c>owner/name#42</c>, or <c>owner/name@ref</c>.
    /// </summary>
    public static FactoryTargetSpec Parse(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        var trimmed = target.Trim();

        var hashIndex = trimmed.IndexOf('#', StringComparison.Ordinal);
        if (hashIndex > 0 && !trimmed.Contains('@', StringComparison.Ordinal))
        {
            var repo = trimmed[..hashIndex].Trim();
            var numberText = trimmed[(hashIndex + 1)..].Trim();
            ValidateRepoSlug(repo);
            if (!int.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out var prNum) || prNum <= 0)
            {
                throw new ArgumentException($"Invalid pull request number in target '{target}'.", nameof(target));
            }

            return new FactoryTargetSpec(repo, $"pr/{prNum.ToString(CultureInfo.InvariantCulture)}", prNum);
        }

        var atIndex = trimmed.IndexOf('@', StringComparison.Ordinal);
        if (atIndex <= 0 || atIndex == trimmed.Length - 1)
        {
            throw new ArgumentException($"Target '{target}' must have the form '<owner/repo>@<ref>' (for example, 'rtkelly-labs/Diffra@pr/42').", nameof(target));
        }

        var repository = trimmed[..atIndex].Trim();
        var reference = trimmed[(atIndex + 1)..].Trim();
        ValidateRepoSlug(repository);

        int? pullRequestNumber = null;
        if (reference.StartsWith("pr/", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(reference[3..], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedPr)
            && parsedPr > 0)
        {
            pullRequestNumber = parsedPr;
            reference = $"pr/{parsedPr.ToString(CultureInfo.InvariantCulture)}";
        }

        return new FactoryTargetSpec(repository, reference, pullRequestNumber);
    }

    private static void ValidateRepoSlug(string repo)
    {
        var slash = repo.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == repo.Length - 1 || repo.AsSpan(slash + 1).Contains('/'))
        {
            throw new ArgumentException($"Repository '{repo}' must have the form '<owner>/<name>'.", nameof(repo));
        }
    }
}

/// <summary>Execution options for <see cref="FactoryHostRunner.RunAsync"/>.</summary>
/// <param name="DryRun">Validate and plan without running sandbox containers, acquiring leases, or mutating GitHub.</param>
/// <param name="RepoRoot">Optional repository root used by <see cref="BotFleetDoctor"/> to verify policy files.</param>
/// <param name="WorkItemId">Optional explicit work item id (defaults to deterministic id from bot + target).</param>
/// <param name="MaxPerRepoLeases">Per-repository active lease cap.</param>
/// <param name="MaxGlobalLeases">Global active lease cap.</param>
/// <param name="MaxNewEvents">
/// Optional ceiling on newly appended events for this invocation; when reached, returns <c>interrupted</c> so
/// callers (and crash-recovery tests) can simulate a kill at any event boundary and resume cleanly.
/// </param>
public sealed record FactoryHostRunOptions(
    bool DryRun = false,
    string? RepoRoot = null,
    string? WorkItemId = null,
    int MaxPerRepoLeases = 1,
    int MaxGlobalLeases = 4,
    int? MaxNewEvents = null);

/// <summary>Result of running one bot work item through <see cref="FactoryHostRunner"/>.</summary>
public sealed record FactoryRunResult(
    string Status,
    int ExitCode,
    string BotId,
    string Target,
    string WorkItemId,
    string Stream,
    WorkState FinalPhase,
    StandDownLevel StandDown,
    string MemoryBackend,
    string? PushedCommitSha,
    IReadOnlyList<string> ResolvedThreads,
    IReadOnlyList<string> PlannedOrAppliedEffects,
    IReadOnlyList<BotDoctorFinding> DoctorFindings,
    string Detail);

/// <summary>
/// Runs one ADR 0031 factory bot work item: validates config via <see cref="BotFleetDoctor"/>, acquires or resumes a
/// conditional lease, folds <c>work/&lt;id&gt;</c> and <c>bot/&lt;id&gt;</c> streams, steps <see cref="WorkMachine"/>,
/// persists events to <see cref="FactoryEventLedger"/>, and executes authorized effects idempotently.
/// </summary>
public sealed class FactoryHostRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private readonly FactoryEventLedger _ledger;
    private readonly FactoryLeaseStore _leases;
    private readonly IShepherdGitHubPort _github;
    private readonly IShepherdSandboxPort _sandbox;
    private readonly IMemoryStore _memory;
    private readonly TimeProvider _clock;

    /// <summary>Creates a factory host runner wired to its storage, GitHub, sandbox, and memory ports.</summary>
    public FactoryHostRunner(
        FactoryEventLedger ledger,
        FactoryLeaseStore leases,
        IShepherdGitHubPort github,
        IShepherdSandboxPort sandbox,
        IMemoryStore memory,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(leases);
        ArgumentNullException.ThrowIfNull(github);
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentNullException.ThrowIfNull(memory);
        _ledger = ledger;
        _leases = leases;
        _github = github;
        _sandbox = sandbox;
        _memory = memory;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Executes or dry-runs one bot work item for <paramref name="botId"/> against <paramref name="targetSpec"/>.</summary>
    public async Task<FactoryRunResult> RunAsync(
        BotFleetConfig fleetConfig,
        string botId,
        string targetSpec,
        FactoryHostRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fleetConfig);
        ArgumentException.ThrowIfNullOrWhiteSpace(botId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetSpec);

        var opts = options ?? new FactoryHostRunOptions();
        var parsedTarget = FactoryTargetSpec.Parse(targetSpec);
        var workItemId = string.IsNullOrWhiteSpace(opts.WorkItemId)
            ? DefaultWorkItemId(botId, parsedTarget.Canonical)
            : opts.WorkItemId.Trim();
        var stream = $"work/{workItemId}";

        var doctor = BotFleetDoctor.Validate(fleetConfig, opts.RepoRoot);
        if (!doctor.IsHealthy)
        {
            return new FactoryRunResult(
                Status: "doctor_failed",
                ExitCode: 1,
                BotId: botId,
                Target: parsedTarget.Canonical,
                WorkItemId: workItemId,
                Stream: stream,
                FinalPhase: WorkState.Queued,
                StandDown: StandDownLevel.Clear,
                MemoryBackend: _memory.BackendName,
                PushedCommitSha: null,
                ResolvedThreads: [],
                PlannedOrAppliedEffects: [],
                DoctorFindings: doctor.Findings,
                Detail: $"Refusing to run: config/bots.json failed doctor with {doctor.Findings.Count} finding(s).");
        }

        var botRow = fleetConfig.FindBot(botId);
        if (botRow is null)
        {
            return new FactoryRunResult(
                Status: "unknown_bot",
                ExitCode: 1,
                BotId: botId,
                Target: parsedTarget.Canonical,
                WorkItemId: workItemId,
                Stream: stream,
                FinalPhase: WorkState.Queued,
                StandDown: StandDownLevel.Clear,
                MemoryBackend: _memory.BackendName,
                PushedCommitSha: null,
                ResolvedThreads: [],
                PlannedOrAppliedEffects: [],
                DoctorFindings: [],
                Detail: $"Unknown bot '{botId}'.");
        }

        if (!botRow.Scope.MatchesRepository(parsedTarget.Repository))
        {
            return new FactoryRunResult(
                Status: "out_of_scope",
                ExitCode: 1,
                BotId: botRow.Id,
                Target: parsedTarget.Canonical,
                WorkItemId: workItemId,
                Stream: stream,
                FinalPhase: WorkState.Queued,
                StandDown: StandDownLevel.Clear,
                MemoryBackend: _memory.BackendName,
                PushedCommitSha: null,
                ResolvedThreads: [],
                PlannedOrAppliedEffects: [],
                DoctorFindings: [],
                Detail: $"Target repository '{parsedTarget.Repository}' is outside bot '{botRow.Id}' scope.");
        }

        var botConfig = botRow.ToBotConfig();
        var standDown = _ledger.FoldBotStandDown(botRow.Id, botConfig);
        var baseTarget = new WorkTarget(parsedTarget.Repository, parsedTarget.Ref);

        // Distinguish crash recovery of an unfinished pass from a fresh observation of a previously finished PR.
        ShepherdPullRequestSnapshot? preFetchedFreshSnapshot = null;
        if (string.IsNullOrWhiteSpace(opts.WorkItemId))
        {
            var latestStream = _ledger.FindLatestStreamForTarget(stream);
            if (latestStream is not null)
            {
                var latestStored = _ledger.ReadStream(latestStream);
                var latestFold = _ledger.FoldWorkItem(latestStream, botConfig, standDown, baseTarget);
                var prevApplied = BuildAppliedEffectLookup(latestStored);
                var hasPendingEffects = latestFold.Effects.Any(e => !prevApplied.ContainsKey(FactoryEventLedger.EffectIdempotencyKey(e.IdempotencyKey)));
                if (!IsPausedOrTerminal(latestFold.State.Phase) || hasPendingEffects)
                {
                    // Resume unfinished pass after crash (including when Waiting/Asking still has unapplied effects).
                    stream = latestStream;
                    workItemId = stream[5..];
                }
                else if (!opts.DryRun && parsedTarget.PullRequestNumber is { } prNum)
                {
                    // Previous pass finished: read fresh PR state and only start a new pass if watermark changed.
                    var prevSnapshot = FindLatestPayload<SnapshotOutcomePayload>(prevApplied, "snapshot")?.Snapshot;
                    var fresh = await _github.ReadSnapshotAsync(parsedTarget.Repository, prNum, cancellationToken).ConfigureAwait(false);
                    if (prevSnapshot is not null && ComputeSnapshotSignature(prevSnapshot) == ComputeSnapshotSignature(fresh))
                    {
                        return new FactoryRunResult(
                            Status: "unchanged",
                            ExitCode: 0,
                            BotId: botRow.Id,
                            Target: parsedTarget.Canonical,
                            WorkItemId: latestStream[5..],
                            Stream: latestStream,
                            FinalPhase: latestFold.State.Phase,
                            StandDown: standDown.Flag,
                            MemoryBackend: _memory.BackendName,
                            PushedCommitSha: FindLatestPayload<PushOutcomePayload>(prevApplied, "push")?.CommitSha,
                            ResolvedThreads: [],
                            PlannedOrAppliedEffects: [],
                            DoctorFindings: [],
                            Detail: $"Target {parsedTarget.Canonical} watermark is unchanged since {latestStream} ({latestFold.State.Phase}).");
                    }

                    workItemId = NextPassWorkItemId(workItemId, latestStream[5..]);
                    stream = $"work/{workItemId}";
                    preFetchedFreshSnapshot = fresh;
                }
                else
                {
                    stream = latestStream;
                    workItemId = stream[5..];
                }
            }
        }

        if (opts.DryRun)
        {
            var existing = _ledger.FoldWorkItem(stream, botConfig, standDown, baseTarget);
            var planned = WorkMachineDefinition.EffectiveAllowedEffects(existing.State.Phase, botConfig, standDown.Flag)
                .Select(e => e.ToString())
                .ToList();
            return new FactoryRunResult(
                Status: "dry_run",
                ExitCode: 0,
                BotId: botRow.Id,
                Target: parsedTarget.Canonical,
                WorkItemId: workItemId,
                Stream: stream,
                FinalPhase: existing.State.Phase,
                StandDown: standDown.Flag,
                MemoryBackend: _memory.BackendName,
                PushedCommitSha: null,
                ResolvedThreads: [],
                PlannedOrAppliedEffects: planned,
                DoctorFindings: [],
                Detail: $"Dry-run validated bot '{botRow.Id}' ({botRow.Zone}) on {parsedTarget.Canonical}; phase={existing.State.Phase}, stand_down={standDown.Flag}.");
        }

        _ = await _memory.SyncPullAsync(cancellationToken).ConfigureAwait(false);

        var budget = new AppendBudget(opts.MaxNewEvents);
        var appliedNames = new List<string>();
        var resolvedThreads = new List<string>();
        string? pushedCommitSha = null;

        // Step 0: Cache PR snapshot idempotently so TriggeredEvent carries exact PullRequestTarget & ReviewThreadTarget
        // and crash-resuming never re-fetches the initial PR snapshot.
        ShepherdPullRequestSnapshot? initialSnapshot = null;
        if (parsedTarget.PullRequestNumber is { } prNumber)
        {
            var snapshotEffectKey = $"snapshot:{stream}";
            var snapshotMarkerKey = FactoryEventLedger.EffectIdempotencyKey(snapshotEffectKey);
            var existingSnap = _ledger.TryGetByIdempotencyKey(snapshotMarkerKey);
            if (existingSnap is null)
            {
                if (!budget.CanAppend())
                {
                    return BuildInterruptedResult(botRow, parsedTarget, workItemId, stream, botConfig, standDown, baseTarget, pushedCommitSha, resolvedThreads, appliedNames);
                }

                initialSnapshot = preFetchedFreshSnapshot
                    ?? await _github.ReadSnapshotAsync(parsedTarget.Repository, prNumber, cancellationToken).ConfigureAwait(false);
                appliedNames.Add($"ReadSnapshot({snapshotEffectKey})");
                _ = _ledger.AppendEffectApplied(stream, snapshotEffectKey, Serialize(new SnapshotOutcomePayload(initialSnapshot)), _clock.GetUtcNow());
                budget.RecordAppend();
            }
            else
            {
                initialSnapshot = Deserialize<SnapshotOutcomePayload>(existingSnap.PayloadJson).Snapshot;
            }
        }

        // Step 1: Seed TriggeredEvent once with the hydrated target metadata.
        var triggerKey = $"trigger:{stream}";
        if (!_ledger.HasIdempotencyKey(triggerKey))
        {
            if (!budget.CanAppend())
            {
                return BuildInterruptedResult(botRow, parsedTarget, workItemId, stream, botConfig, standDown, baseTarget, pushedCommitSha, resolvedThreads, appliedNames);
            }

            var hydratedTarget = HydrateTarget(parsedTarget, initialSnapshot, botConfig);
            var workKind = botRow.Kind.Equals("shepherd", StringComparison.OrdinalIgnoreCase)
                ? WorkKind.Shepherd
                : WorkKind.Finding;
            var trigger = SelectTrigger(workKind, initialSnapshot);
            var triggered = new TriggeredEvent(botRow.Id, hydratedTarget, trigger, workKind);
            _ = _ledger.AppendEvent(stream, triggered, triggerKey, _clock.GetUtcNow());
            budget.RecordAppend();
        }

        // Step 2: Event-sourced fold -> pick first unapplied effect or pending follow-up -> execute idempotently.
        const int maxLoopIterations = 64;
        for (var iteration = 0; iteration < maxLoopIterations; iteration++)
        {
            var storedEvents = _ledger.ReadStream(stream);
            var folded = _ledger.FoldWorkItem(stream, botConfig, standDown, baseTarget);
            var state = folded.State;

            var appliedByKey = BuildAppliedEffectLookup(storedEvents);
            RefreshObservedOutputs(appliedByKey, ref pushedCommitSha, resolvedThreads);

            var progressed = false;
            foreach (var scheduled in folded.Effects)
            {
                var effectMarkerKey = FactoryEventLedger.EffectIdempotencyKey(scheduled.IdempotencyKey);
                var followUpKey = $"followup:{scheduled.IdempotencyKey}";

                if (!appliedByKey.TryGetValue(effectMarkerKey, out var appliedRow))
                {
                    if (!budget.CanAppend())
                    {
                        return BuildInterruptedResult(botRow, parsedTarget, workItemId, stream, botConfig, standDown, baseTarget, pushedCommitSha, resolvedThreads, appliedNames);
                    }

                    // Revalidate live lease ownership before executing any lease-protected effect on live run or resume.
                    if (RequiresActiveLease(scheduled.Effect))
                    {
                        var expectedLeaseId = state.LeaseId ?? FindLatestPayload<LeaseOutcomePayload>(appliedByKey, "lease")?.LeaseId;
                        var activeLease = _leases.FindActiveForWorkItem(workItemId);
                        var leaseStillValid = !string.IsNullOrWhiteSpace(expectedLeaseId)
                            && activeLease is not null
                            && string.Equals(activeLease.LeaseId, expectedLeaseId, StringComparison.Ordinal)
                            && _leases.RenewHeartbeat(activeLease.LeaseId, TimeSpan.FromMinutes(botRow.LeaseTtlMinutes)) is not null;
                        if (!leaseStillValid)
                        {
                            if (state.HasActiveLease && !string.IsNullOrWhiteSpace(expectedLeaseId))
                            {
                                var expiredKey = $"lease-expired:{stream}:{expectedLeaseId}";
                                _ = _ledger.AppendEvent(stream, new LeaseExpiredEvent(expectedLeaseId), expiredKey, _clock.GetUtcNow());
                                budget.RecordAppend();
                                progressed = true;
                                break;
                            }

                            return new FactoryRunResult(
                                Status: "lease_expired",
                                ExitCode: 1,
                                BotId: botRow.Id,
                                Target: parsedTarget.Canonical,
                                WorkItemId: workItemId,
                                Stream: stream,
                                FinalPhase: WorkState.Expired,
                                StandDown: state.StandDown.Flag,
                                MemoryBackend: _memory.BackendName,
                                PushedCommitSha: pushedCommitSha,
                                ResolvedThreads: resolvedThreads,
                                PlannedOrAppliedEffects: appliedNames,
                                DoctorFindings: [],
                                Detail: $"Aborted before {scheduled.Effect.Kind}: lease '{expectedLeaseId ?? "none"}' expired or lost ownership.");
                        }
                    }

                    var outcomePayload = await ExecuteEffectAsync(
                        scheduled,
                        botRow,
                        botConfig,
                        parsedTarget,
                        workItemId,
                        state,
                        appliedByKey,
                        opts,
                        cancellationToken).ConfigureAwait(false);
                    appliedNames.Add($"{scheduled.Effect.Kind}({scheduled.IdempotencyKey})");
                    _ = _ledger.AppendEffectApplied(stream, scheduled.IdempotencyKey, outcomePayload, _clock.GetUtcNow());
                    budget.RecordAppend();
                    progressed = true;
                    break;
                }

                if (!_ledger.HasIdempotencyKey(followUpKey))
                {
                    var followUp = BuildFollowUpEvent(scheduled, appliedRow.PayloadJson);
                    if (followUp is not null)
                    {
                        if (!budget.CanAppend())
                        {
                            return BuildInterruptedResult(botRow, parsedTarget, workItemId, stream, botConfig, standDown, baseTarget, pushedCommitSha, resolvedThreads, appliedNames);
                        }

                        _ = _ledger.AppendEvent(stream, followUp, followUpKey, _clock.GetUtcNow());
                        budget.RecordAppend();
                        progressed = true;
                        break;
                    }
                }
            }

            if (progressed)
            {
                continue;
            }

            // Close the collector barrier once all collectors in Held have returned.
            if (state.Phase == WorkState.Held)
            {
                var barrierKey = $"barrier:{stream}:{state.LeaseId ?? "none"}";
                if (!_ledger.HasIdempotencyKey(barrierKey))
                {
                    if (!budget.CanAppend())
                    {
                        return BuildInterruptedResult(botRow, parsedTarget, workItemId, stream, botConfig, standDown, baseTarget, pushedCommitSha, resolvedThreads, appliedNames);
                    }

                    var barrier = new BarrierClosedEvent(botConfig.CollectorModules, ValueList.Empty<string>());
                    _ = _ledger.AppendEvent(stream, barrier, barrierKey, _clock.GetUtcNow());
                    budget.RecordAppend();
                    continue;
                }
            }

            // Release lease on terminal or clean pause state.
            if (IsPausedOrTerminal(state.Phase))
            {
                EnsureLeaseReleased(workItemId);
            }

            var finalFold = _ledger.FoldWorkItem(stream, botConfig, standDown, baseTarget);
            RefreshObservedOutputs(BuildAppliedEffectLookup(_ledger.ReadStream(stream)), ref pushedCommitSha, resolvedThreads);
            return new FactoryRunResult(
                Status: finalFold.State.Phase.ToString().ToLowerInvariant(),
                ExitCode: 0,
                BotId: botRow.Id,
                Target: parsedTarget.Canonical,
                WorkItemId: workItemId,
                Stream: stream,
                FinalPhase: finalFold.State.Phase,
                StandDown: finalFold.State.StandDown.Flag,
                MemoryBackend: _memory.BackendName,
                PushedCommitSha: pushedCommitSha,
                ResolvedThreads: resolvedThreads,
                PlannedOrAppliedEffects: appliedNames,
                DoctorFindings: [],
                Detail: $"Completed pass for '{botRow.Id}' on {parsedTarget.Canonical}; final_phase={finalFold.State.Phase}.");
        }

        throw new InvalidOperationException($"FactoryHostRunner exceeded maximum step iterations on stream '{stream}'.");
    }

    private async Task<string> ExecuteEffectAsync(
        ScheduledEffect scheduled,
        BotFleetRow botRow,
        BotConfig botConfig,
        FactoryTargetSpec parsedTarget,
        string workItemId,
        WorkMachineState state,
        Dictionary<string, StoredFactoryEvent> appliedByKey,
        FactoryHostRunOptions options,
        CancellationToken cancellationToken)
    {
        switch (scheduled.Effect)
        {
            case ReadWatermarkEffect:
                return ExecuteReadWatermark(appliedByKey);

            case AcquireLeaseEffect acquire:
                return ExecuteAcquireLease(acquire, botRow, parsedTarget, workItemId, options);

            case RenewLeaseEffect renew:
                var renewed = _leases.RenewHeartbeat(renew.LeaseId, TimeSpan.FromMinutes(botRow.LeaseTtlMinutes));
                return Serialize(new LeaseOutcomePayload(renewed is not null, renew.LeaseId, renewed is null ? "lease_expired" : null));

            case ReleaseLeaseEffect release:
                _ = _leases.Release(release.LeaseId);
                return Serialize(new SimpleOutcomePayload(true, release.LeaseId));

            case ApplyLabelEffect applyLabel:
                await _github.ApplyLabelAsync(applyLabel.PullRequest, applyLabel.Label, applyLabel.Action, cancellationToken).ConfigureAwait(false);
                return Serialize(new SimpleOutcomePayload(true, $"{applyLabel.Action}:{applyLabel.Label}"));

            case RunCollectorEffect collector:
                return ExecuteRunCollector(collector, botConfig, appliedByKey);

            case ClassifyEffect classify:
                return ExecuteClassify(classify, botRow, botConfig, state, appliedByKey);

            case ProduceChangeEffect produce:
                return await ExecuteProduceChangeAsync(produce, botRow, workItemId, state, appliedByKey, cancellationToken).ConfigureAwait(false);

            case VerifyEvidenceEffect verify:
                return await ExecuteVerifyEvidenceAsync(verify, workItemId, state, appliedByKey, cancellationToken).ConfigureAwait(false);

            case PushPrBranchEffect push:
                return await ExecutePushPrBranchAsync(push, appliedByKey, cancellationToken).ConfigureAwait(false);

            case ResolveThreadEffect resolve:
                return await ExecuteResolveThreadAsync(resolve, botConfig, appliedByKey, cancellationToken).ConfigureAwait(false);

            case EmitFindingEffect emit:
                return await ExecuteEmitFindingAsync(emit, workItemId, cancellationToken).ConfigureAwait(false);

            default:
                return Serialize(new SimpleOutcomePayload(true, scheduled.Effect.Kind.ToString()));
        }
    }

    private static string ExecuteReadWatermark(Dictionary<string, StoredFactoryEvent> appliedByKey)
    {
        var snapshot = FindLatestPayload<SnapshotOutcomePayload>(appliedByKey, "snapshot")?.Snapshot;
        if (snapshot is null)
        {
            return Serialize(new WatermarkOutcomePayload(Actionable: false, SkipReason: "non_pr_target", Snapshot: null, IsLandingHeadRebase: false));
        }

        var hasCheckFailure = snapshot.FailedChecks.Count > 0;
        var hasUnresolvedThread = snapshot.UnresolvedThreads.Count > 0;
        var hasConflict = snapshot.HasConflict;

        // Rebase policy: rebase ONLY the single landing head per repo (and never when repository has a merge queue).
        var isLandingHeadRebase = snapshot.IsQueuedToLand
            && snapshot.IsLandingHead
            && !snapshot.RepositoryHasMergeQueue
            && !hasCheckFailure
            && !hasUnresolvedThread;

        var actionable = hasCheckFailure || hasUnresolvedThread || hasConflict || isLandingHeadRebase;
        var skipReason = actionable
            ? null
            : snapshot.IsQueuedToLand && !snapshot.IsLandingHead
                ? "not_landing_head"
                : snapshot.RepositoryHasMergeQueue
                    ? "repository_has_merge_queue"
                    : "no_changes";

        return Serialize(new WatermarkOutcomePayload(actionable, skipReason, snapshot, isLandingHeadRebase));
    }

    private string ExecuteAcquireLease(
        AcquireLeaseEffect acquire,
        BotFleetRow botRow,
        FactoryTargetSpec parsedTarget,
        string workItemId,
        FactoryHostRunOptions options)
    {
        var ttl = TimeSpan.FromMinutes(botRow.LeaseTtlMinutes);
        var existing = _leases.FindActiveForWorkItem(workItemId);
        if (existing is not null)
        {
            var renewed = _leases.RenewHeartbeat(existing.LeaseId, ttl) ?? existing;
            return Serialize(new LeaseOutcomePayload(true, renewed.LeaseId, null));
        }

        var acquired = _leases.TryAcquire(
            botRow.Id,
            parsedTarget.Repository,
            parsedTarget.Canonical,
            workItemId,
            ttl,
            maxPerBot: botRow.MaxConcurrentLeases,
            maxPerRepo: options.MaxPerRepoLeases,
            maxGlobal: options.MaxGlobalLeases);

        return Serialize(new LeaseOutcomePayload(
            acquired.Acquired,
            acquired.Lease?.LeaseId ?? $"denied-{acquire.WorkItemId}",
            acquired.DenialReason));
    }

    private static string ExecuteRunCollector(
        RunCollectorEffect collector,
        BotConfig botConfig,
        Dictionary<string, StoredFactoryEvent> appliedByKey)
    {
        var watermark = FindLatestPayload<WatermarkOutcomePayload>(appliedByKey, "watermark");
        var claims = new List<Claim>();
        if (watermark?.Snapshot is { } snap)
        {
            foreach (var check in snap.FailedChecks)
            {
                claims.Add(new Claim(
                    ClaimId: $"check:{check.Name}",
                    Category: "required-check",
                    Trust: snap.PullRequest.IsFork ? ClaimTrust.Untrusted : ClaimTrust.Trusted,
                    HasReceipt: !string.IsNullOrWhiteSpace(snap.HeadSha),
                    EvidenceHash: snap.HeadSha,
                    Summary: $"Required check '{check.Name}' failed ({check.Conclusion}): {check.Summary}"));
            }

            foreach (var thread in snap.UnresolvedThreads)
            {
                var allowlisted = !snap.PullRequest.IsFork
                    && !thread.IsDisputedOrDesignCall
                    && botConfig.IsAllowlistedReviewer(thread.ReviewerLogin);
                claims.Add(new Claim(
                    ClaimId: $"thread:{thread.ThreadId}",
                    Category: "review-thread",
                    Trust: allowlisted ? ClaimTrust.AllowlistedAutomatedReviewer : ClaimTrust.Untrusted,
                    HasReceipt: true,
                    EvidenceHash: thread.ThreadId,
                    Summary: $"Review thread {thread.ThreadId} by {thread.ReviewerLogin}: {thread.Body}"));
            }

            if (snap.HasConflict && !watermark.IsLandingHeadRebase)
            {
                claims.Add(new Claim(
                    ClaimId: $"conflict:{snap.PullRequest.Number.ToString(CultureInfo.InvariantCulture)}",
                    Category: "merge-conflict",
                    Trust: ClaimTrust.Trusted,
                    HasReceipt: !string.IsNullOrWhiteSpace(snap.HeadSha),
                    EvidenceHash: snap.HeadSha,
                    Summary: $"Pull request #{snap.PullRequest.Number} conflicts with base branch '{snap.BaseBranch}'."));
            }

            if (watermark.IsLandingHeadRebase)
            {
                claims.Add(new Claim(
                    ClaimId: $"rebase:{snap.PullRequest.Number.ToString(CultureInfo.InvariantCulture)}",
                    Category: "landing-head-rebase",
                    Trust: snap.PullRequest.IsFork ? ClaimTrust.Untrusted : ClaimTrust.Trusted,
                    HasReceipt: !string.IsNullOrWhiteSpace(snap.HeadSha),
                    EvidenceHash: snap.HeadSha,
                    Summary: $"Landing head PR #{snap.PullRequest.Number} queued to land; rebase onto {snap.BaseBranch}."));
            }
        }

        return Serialize(new CollectorOutcomePayload(collector.Module, claims));
    }

    private static string ExecuteClassify(
        ClassifyEffect classify,
        BotFleetRow botRow,
        BotConfig botConfig,
        WorkMachineState state,
        Dictionary<string, StoredFactoryEvent> appliedByKey)
    {
        var watermark = FindLatestPayload<WatermarkOutcomePayload>(appliedByKey, "watermark");
        var snapshot = watermark?.Snapshot;
        var hasHumanOrDisputedThread = snapshot?.UnresolvedThreads.Any(t =>
            t.IsDisputedOrDesignCall || !botConfig.IsAllowlistedReviewer(t.ReviewerLogin)) == true;
        var isFork = snapshot?.PullRequest.IsFork == true;
        var isConflictOnlyNonHead = snapshot is { HasConflict: true }
            && !(watermark?.IsLandingHeadRebase ?? false)
            && snapshot.FailedChecks.Count == 0
            && snapshot.UnresolvedThreads.Count == 0;

        var requiresHuman = isFork || hasHumanOrDisputedThread || isConflictOnlyNonHead;
        var changeRequested = !requiresHuman && classify.Claims.Count > 0;
        var category = classify.Claims.Count > 0 ? classify.Claims[0].Category : "shepherd";
        var findingId = $"{state.Target.Repository}:{botRow.Id}:{state.WorkItemId}";

        var cluster = new ClaimCluster(
            ClusterId: "cluster-1",
            FindingId: findingId,
            Category: category,
            Claims: classify.Claims,
            RequiresHumanDecision: requiresHuman,
            ChangeRequested: changeRequested);

        return Serialize(new ClassifyOutcomePayload([ToClusterWire(cluster)]));
    }

    private async Task<string> ExecuteProduceChangeAsync(
        ProduceChangeEffect produce,
        BotFleetRow botRow,
        string workItemId,
        WorkMachineState state,
        Dictionary<string, StoredFactoryEvent> appliedByKey,
        CancellationToken cancellationToken)
    {
        var watermark = FindLatestPayload<WatermarkOutcomePayload>(appliedByKey, "watermark");
        var headSha = watermark?.Snapshot?.HeadSha ?? "HEAD";
        var isRebase = watermark?.IsLandingHeadRebase == true;

        if (isRebase && watermark?.Snapshot is { } rebaseSnap)
        {
            var rebaseDiff = $"# landing-head-rebase:{rebaseSnap.PullRequest.Repository}#{rebaseSnap.PullRequest.Number}:{rebaseSnap.BaseBranch}";
            var hash = ComputeSha256Hex(rebaseDiff);
            return Serialize(new ProduceOutcomePayload(
                DiffHash: hash,
                DiffPatch: rebaseDiff,
                PendingCommitSha: hash[..12],
                TouchedPaths: [],
                ProducerQuestion: null,
                IsLandingHeadRebase: true));
        }

        var promptSummary = state.CollectedClaims.Count > 0
            ? string.Join("\n", state.CollectedClaims.Select(c => c.Summary))
            : $"Fix {produce.Target.Repository} {produce.Target.Scope}";

        var result = await _sandbox.ProduceChangeAsync(
            new SandboxProduceRequest(
                WorkItemId: workItemId,
                Target: produce.Target,
                HeadSha: headSha,
                PromptSummary: promptSummary,
                FrozenCommands: [.. produce.FrozenCommands],
                AllowedMounts: botRow.Mounts),
            cancellationToken).ConfigureAwait(false);

        return Serialize(new ProduceOutcomePayload(
            DiffHash: result.DiffHash,
            DiffPatch: result.DiffPatch,
            PendingCommitSha: result.DiffHash,
            TouchedPaths: [.. result.TouchedPaths],
            ProducerQuestion: result.ProducerQuestion,
            IsLandingHeadRebase: false));
    }

    private async Task<string> ExecuteVerifyEvidenceAsync(
        VerifyEvidenceEffect verify,
        string workItemId,
        WorkMachineState state,
        Dictionary<string, StoredFactoryEvent> appliedByKey,
        CancellationToken cancellationToken)
    {
        var produced = FindLatestPayload<ProduceOutcomePayload>(appliedByKey, "produce");
        var result = await _sandbox.VerifyEvidenceAsync(
            new SandboxVerifyRequest(
                WorkItemId: workItemId,
                Target: state.Target,
                DiffHash: verify.DiffHash,
                DiffPatch: produced?.DiffPatch ?? string.Empty,
                FrozenCommands: [.. verify.FrozenCommands],
                ExpectedTestFileHash: verify.ExpectedTestFileHash),
            cancellationToken).ConfigureAwait(false);

        return Serialize(new VerifyOutcomePayload(
            result.Passed,
            result.Receipt,
            [.. result.CommandsExecuted],
            result.ObservedTestFileHash));
    }

    private async Task<string> ExecutePushPrBranchAsync(
        PushPrBranchEffect push,
        Dictionary<string, StoredFactoryEvent> appliedByKey,
        CancellationToken cancellationToken)
    {
        var produced = FindLatestPayload<ProduceOutcomePayload>(appliedByKey, "produce");
        var watermark = FindLatestPayload<WatermarkOutcomePayload>(appliedByKey, "watermark");
        var expectedHeadSha = watermark?.Snapshot?.HeadSha ?? string.Empty;
        PushBranchResult pushed;
        if (produced?.IsLandingHeadRebase == true)
        {
            if (watermark?.Snapshot is not { IsLandingHead: true, RepositoryHasMergeQueue: false })
            {
                throw new InvalidOperationException($"Refusing to rebase non-head pull request {push.PullRequest.Repository}#{push.PullRequest.Number}.");
            }

            pushed = await _github.RebaseLandingHeadAsync(push.PullRequest, expectedHeadSha, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            pushed = await _github.PushPrBranchAsync(
                push.PullRequest,
                expectedHeadSha,
                produced?.DiffPatch ?? string.Empty,
                $"fix(shepherd): address checks and automated review findings ({push.DiffHash})",
                cancellationToken).ConfigureAwait(false);
        }

        return Serialize(new PushOutcomePayload(pushed.CommitSha, pushed.BranchName));
    }

    private async Task<string> ExecuteResolveThreadAsync(
        ResolveThreadEffect resolve,
        BotConfig botConfig,
        Dictionary<string, StoredFactoryEvent> appliedByKey,
        CancellationToken cancellationToken)
    {
        if (resolve.PullRequest.IsFork)
        {
            throw new InvalidOperationException($"Refusing to resolve review thread on fork PR {resolve.PullRequest.Repository}#{resolve.PullRequest.Number}.");
        }

        if (!botConfig.IsAllowlistedReviewer(resolve.ReviewerLogin))
        {
            throw new InvalidOperationException($"Refusing to resolve thread '{resolve.ThreadId}' authored by non-allowlisted reviewer '{resolve.ReviewerLogin}'.");
        }

        var pushed = FindLatestPayload<PushOutcomePayload>(appliedByKey, "push");
        var fixCommitSha = !string.IsNullOrWhiteSpace(pushed?.CommitSha) ? pushed.CommitSha : resolve.FixCommitSha;
        if (string.IsNullOrWhiteSpace(fixCommitSha))
        {
            throw new InvalidOperationException($"Refusing to resolve thread '{resolve.ThreadId}' without a pushed fix commit SHA.");
        }

        await _github.ResolveThreadAsync(
            resolve.PullRequest,
            resolve.ThreadId,
            fixCommitSha,
            "Automated fix verified and pushed by shepherd.",
            cancellationToken).ConfigureAwait(false);

        return Serialize(new ResolveThreadOutcomePayload(resolve.ThreadId, fixCommitSha, resolve.ReviewerLogin));
    }

    private async Task<string> ExecuteEmitFindingAsync(
        EmitFindingEffect emit,
        string workItemId,
        CancellationToken cancellationToken)
    {
        var id = await _memory.CreateFollowUpAsync(
            title: $"[{emit.Category}] {emit.FindingId}",
            description: emit.Summary,
            labels: ["factory-finding", emit.Category],
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await _memory.RecordNoteAsync(id, $"work_item={workItemId} evidence={emit.EvidenceHash}", cancellationToken).ConfigureAwait(false);
        return Serialize(new SimpleOutcomePayload(true, id));
    }

    private static WorkEvent? BuildFollowUpEvent(ScheduledEffect scheduled, string appliedPayloadJson)
    {
        switch (scheduled.Effect)
        {
            case ReadWatermarkEffect:
                {
                    var outcome = Deserialize<WatermarkOutcomePayload>(appliedPayloadJson);
                    if (outcome.Snapshot is null)
                    {
                        return new PrecheckSkippedEvent(new WorkWatermark("none", "none", "none"));
                    }

                    var snap = outcome.Snapshot;
                    var checksHash = ComputeSha256Hex(string.Join("|", snap.FailedChecks.Select(c => $"{c.Name}:{c.Conclusion}")));
                    var threadWatermark = ComputeSha256Hex(string.Join("|", snap.UnresolvedThreads.Select(t => $"{t.ThreadId}:{t.ReviewerLogin}:{t.IsDisputedOrDesignCall}")));
                    var watermark = new WorkWatermark(snap.HeadSha, checksHash, threadWatermark, snap.HasConflict, snap.IsQueuedToLand);
                    return outcome.Actionable
                        ? new PrecheckPassedEvent(watermark)
                        : new PrecheckSkippedEvent(watermark);
                }

            case AcquireLeaseEffect acquire:
                {
                    var outcome = Deserialize<LeaseOutcomePayload>(appliedPayloadJson);
                    var reservation = new CapReservation(acquire.Cap, outcome.LeaseId);
                    return outcome.Acquired
                        ? new LeaseGrantedEvent(outcome.LeaseId, reservation)
                        : new LeaseDeniedEvent(outcome.LeaseId, reservation);
                }

            case RenewLeaseEffect renew:
                {
                    var outcome = Deserialize<LeaseOutcomePayload>(appliedPayloadJson);
                    return outcome.Acquired ? null : new LeaseExpiredEvent(renew.LeaseId);
                }

            case RunCollectorEffect:
                {
                    var outcome = Deserialize<CollectorOutcomePayload>(appliedPayloadJson);
                    return new CollectorReturnedEvent(outcome.Module, new ValueList<Claim>(outcome.Claims));
                }

            case ClassifyEffect:
                {
                    var outcome = Deserialize<ClassifyOutcomePayload>(appliedPayloadJson);
                    var clusters = outcome.Clusters.Select(c => new ClaimCluster(
                        c.ClusterId,
                        c.FindingId,
                        c.Category,
                        new ValueList<Claim>(c.Claims),
                        c.IsAmbiguous,
                        c.PriorRejectionsCount,
                        c.IsSuppressed,
                        c.RequiresHumanDecision,
                        c.ChangeRequested));
                    return new ResolvedEvent(new ValueList<ClaimCluster>(clusters));
                }

            case ProduceChangeEffect:
                {
                    var outcome = Deserialize<ProduceOutcomePayload>(appliedPayloadJson);
                    return new ChangeProducedEvent(
                        outcome.DiffHash,
                        outcome.PendingCommitSha,
                        outcome.TouchedPaths.Count > 0 ? new ValueList<string>(outcome.TouchedPaths) : null,
                        outcome.ProducerQuestion);
                }

            case VerifyEvidenceEffect:
                {
                    var outcome = Deserialize<VerifyOutcomePayload>(appliedPayloadJson);
                    return new EvidenceCheckedEvent(
                        outcome.Passed,
                        outcome.Receipt,
                        new ValueList<string>(outcome.CommandsExecuted),
                        outcome.ObservedTestFileHash);
                }

            default:
                return null;
        }
    }

    private static WorkTarget HydrateTarget(
        FactoryTargetSpec parsedTarget,
        ShepherdPullRequestSnapshot? snapshot,
        BotConfig botConfig)
    {
        if (snapshot is null)
        {
            return new WorkTarget(parsedTarget.Repository, parsedTarget.Ref);
        }

        // Prioritize human/disputed/non-allowlisted threads so human escalation cannot be bypassed by a sibling bot thread.
        var prioritizedThread = snapshot.UnresolvedThreads.FirstOrDefault(t =>
                t.IsDisputedOrDesignCall || !botConfig.IsAllowlistedReviewer(t.ReviewerLogin))
            ?? (snapshot.UnresolvedThreads.Count > 0 ? snapshot.UnresolvedThreads[0] : null);

        var reviewThreadTarget = prioritizedThread is null
            ? null
            : new ReviewThreadTarget(prioritizedThread.ThreadId, prioritizedThread.ReviewerLogin, prioritizedThread.IsDisputedOrDesignCall);

        return new WorkTarget(
            Repository: snapshot.PullRequest.Repository,
            Scope: parsedTarget.Ref,
            PullRequest: snapshot.PullRequest,
            ReviewThread: reviewThreadTarget);
    }

    private static WorkTrigger SelectTrigger(WorkKind workKind, ShepherdPullRequestSnapshot? snapshot)
    {
        if (workKind != WorkKind.Shepherd || snapshot is null)
        {
            return WorkTrigger.Schedule;
        }

        if (snapshot.UnresolvedThreads.Count > 0)
        {
            return WorkTrigger.ShepherdReviewThread;
        }

        if (snapshot.FailedChecks.Count > 0)
        {
            return WorkTrigger.ShepherdCheckFailed;
        }

        if (snapshot.IsQueuedToLand)
        {
            return WorkTrigger.ShepherdQueued;
        }

        return snapshot.HasConflict ? WorkTrigger.ShepherdConflict : WorkTrigger.ShepherdCheckFailed;
    }

    private void EnsureLeaseReleased(string workItemId)
    {
        if (_leases.FindActiveForWorkItem(workItemId) is { } active)
        {
            _ = _leases.Release(active.LeaseId);
        }
    }

    private FactoryRunResult BuildInterruptedResult(
        BotFleetRow botRow,
        FactoryTargetSpec parsedTarget,
        string workItemId,
        string stream,
        BotConfig botConfig,
        BotStandDownState standDown,
        WorkTarget baseTarget,
        string? pushedCommitSha,
        List<string> resolvedThreads,
        List<string> appliedNames)
    {
        var folded = _ledger.FoldWorkItem(stream, botConfig, standDown, baseTarget);
        RefreshObservedOutputs(BuildAppliedEffectLookup(_ledger.ReadStream(stream)), ref pushedCommitSha, resolvedThreads);
        return new FactoryRunResult(
            Status: "interrupted",
            ExitCode: 0,
            BotId: botRow.Id,
            Target: parsedTarget.Canonical,
            WorkItemId: workItemId,
            Stream: stream,
            FinalPhase: folded.State.Phase,
            StandDown: folded.State.StandDown.Flag,
            MemoryBackend: _memory.BackendName,
            PushedCommitSha: pushedCommitSha,
            ResolvedThreads: resolvedThreads,
            PlannedOrAppliedEffects: appliedNames,
            DoctorFindings: [],
            Detail: $"Stopped after reaching MaxNewEvents boundary on {stream}; resume to finish.");
    }

    private static Dictionary<string, StoredFactoryEvent> BuildAppliedEffectLookup(IReadOnlyList<StoredFactoryEvent> events)
    {
        var map = new Dictionary<string, StoredFactoryEvent>(StringComparer.Ordinal);
        foreach (var ev in events)
        {
            if (ev.Kind == FactoryEventCodec.EffectAppliedKind)
            {
                map[ev.IdempotencyKey] = ev;
            }
        }

        return map;
    }

    private static T? FindLatestPayload<T>(Dictionary<string, StoredFactoryEvent> appliedByKey, string markerTag)
        where T : class
    {
        StoredFactoryEvent? latest = null;
        foreach (var ev in appliedByKey.Values)
        {
            if (!ev.PayloadJson.Contains($"\"tag\":\"{markerTag}\"", StringComparison.Ordinal))
            {
                continue;
            }

            if (latest is null || ev.Seq > latest.Seq)
            {
                latest = ev;
            }
        }

        return latest is null ? null : Deserialize<T>(latest.PayloadJson);
    }

    private static void RefreshObservedOutputs(
        Dictionary<string, StoredFactoryEvent> appliedByKey,
        ref string? pushedCommitSha,
        List<string> resolvedThreads)
    {
        if (FindLatestPayload<PushOutcomePayload>(appliedByKey, "push") is { } push)
        {
            pushedCommitSha = push.CommitSha;
        }

        foreach (var ev in appliedByKey.Values.OrderBy(e => e.Seq))
        {
            if (ev.PayloadJson.Contains("\"tag\":\"resolve_thread\"", StringComparison.Ordinal))
            {
                var resolved = Deserialize<ResolveThreadOutcomePayload>(ev.PayloadJson);
                if (!resolvedThreads.Contains(resolved.ThreadId, StringComparer.Ordinal))
                {
                    resolvedThreads.Add(resolved.ThreadId);
                }
            }
        }
    }

    private static bool IsPausedOrTerminal(WorkState phase) =>
        WorkMachineDefinition.IsTerminal(phase) || phase is WorkState.Waiting or WorkState.Asking or WorkState.Parked;

    private static bool RequiresActiveLease(WorkEffect effect) =>
        effect is RunCollectorEffect
            or ClassifyEffect
            or RequestVotesEffect
            or ProduceChangeEffect
            or VerifyEvidenceEffect
            or PushPrBranchEffect
            or ResolveThreadEffect
            or ApplyLabelEffect { Action: LabelAction.Set };

    private static string NextPassWorkItemId(string baseWorkItemId, string previousWorkItemId)
    {
        const string marker = ":pass-";
        var idx = previousWorkItemId.LastIndexOf(marker, StringComparison.Ordinal);
        if (idx >= 0
            && int.TryParse(previousWorkItemId[(idx + marker.Length)..], NumberStyles.None, CultureInfo.InvariantCulture, out var prevPass))
        {
            return $"{baseWorkItemId}{marker}{(prevPass + 1).ToString(CultureInfo.InvariantCulture)}";
        }

        return $"{baseWorkItemId}{marker}2";
    }

    private static string ComputeSnapshotSignature(ShepherdPullRequestSnapshot snap)
    {
        var checks = string.Join("|", snap.FailedChecks.OrderBy(c => c.Name, StringComparer.Ordinal).Select(c => $"{c.Name}:{c.Conclusion}"));
        var threads = string.Join("|", snap.UnresolvedThreads.OrderBy(t => t.ThreadId, StringComparer.Ordinal).Select(t => $"{t.ThreadId}:{t.ReviewerLogin}:{t.IsDisputedOrDesignCall}"));
        return ComputeSha256Hex($"{snap.HeadSha}|{snap.BaseBranch}|{snap.HasConflict}|{snap.IsQueuedToLand}|{snap.IsLandingHead}|{snap.RepositoryHasMergeQueue}|{checks}|{threads}");
    }

    private static string DefaultWorkItemId(string botId, string canonicalTarget)
    {
        var slug = new string(canonicalTarget
            .ToLowerInvariant()
            .Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-')
            .ToArray()).Trim('-');
        return $"{botId.Trim().ToLowerInvariant()}-{slug}";
    }

    private static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, JsonOptions)
        ?? throw new InvalidDataException($"Could not deserialize host effect payload as {typeof(T).Name}.");

    private static ClusterWire ToClusterWire(ClaimCluster cluster) =>
        new(
            cluster.ClusterId,
            cluster.FindingId,
            cluster.Category,
            [.. cluster.Claims],
            cluster.IsAmbiguous,
            cluster.PriorRejectionsCount,
            cluster.IsSuppressed,
            cluster.RequiresHumanDecision,
            cluster.ChangeRequested);

    private sealed class AppendBudget(int? maxNewEvents)
    {
        private int _appended;

        public bool CanAppend() => maxNewEvents is null || _appended < maxNewEvents.Value;

        public void RecordAppend() => _appended++;
    }

    private sealed record SnapshotOutcomePayload(
        ShepherdPullRequestSnapshot Snapshot,
        [property: JsonPropertyName("tag")] string Tag = "snapshot");

    private sealed record WatermarkOutcomePayload(
        bool Actionable,
        string? SkipReason,
        ShepherdPullRequestSnapshot? Snapshot,
        bool IsLandingHeadRebase,
        [property: JsonPropertyName("tag")] string Tag = "watermark");

    private sealed record LeaseOutcomePayload(
        bool Acquired,
        string LeaseId,
        string? DenialReason,
        [property: JsonPropertyName("tag")] string Tag = "lease");

    private sealed record CollectorOutcomePayload(
        string Module,
        List<Claim> Claims,
        [property: JsonPropertyName("tag")] string Tag = "collector");

    private sealed record ClusterWire(
        string ClusterId,
        string FindingId,
        string Category,
        List<Claim> Claims,
        bool IsAmbiguous,
        int PriorRejectionsCount,
        bool IsSuppressed,
        bool RequiresHumanDecision,
        bool ChangeRequested);

    private sealed record ClassifyOutcomePayload(
        List<ClusterWire> Clusters,
        [property: JsonPropertyName("tag")] string Tag = "classify");

    private sealed record ProduceOutcomePayload(
        string DiffHash,
        string DiffPatch,
        string PendingCommitSha,
        List<string> TouchedPaths,
        string? ProducerQuestion,
        bool IsLandingHeadRebase,
        [property: JsonPropertyName("tag")] string Tag = "produce");

    private sealed record VerifyOutcomePayload(
        bool Passed,
        string Receipt,
        List<string> CommandsExecuted,
        string? ObservedTestFileHash,
        [property: JsonPropertyName("tag")] string Tag = "verify");

    private sealed record PushOutcomePayload(
        string CommitSha,
        string BranchName,
        [property: JsonPropertyName("tag")] string Tag = "push");

    private sealed record ResolveThreadOutcomePayload(
        string ThreadId,
        string FixCommitSha,
        string ReviewerLogin,
        [property: JsonPropertyName("tag")] string Tag = "resolve_thread");

    private sealed record SimpleOutcomePayload(
        bool Ok,
        string Detail,
        [property: JsonPropertyName("tag")] string Tag = "simple");
}
