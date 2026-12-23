using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Cli.Rendering;
using Rig.Core;
using Rig.Core.Bots;
using Rig.Core.Processes;
using Rig.Core.Text;

namespace Rig.Cli.Bots;

/// <summary>Executes <see cref="BotsCommand"/> and its subcommands.</summary>
internal sealed class BotsHandler(
    Func<IReadOnlyList<string>, IPacketRunner> createRunner,
    Func<IReadOnlyList<string>, ICandidateProposer> createProposer,
    ISoftwareFactory factory,
    TimeProvider clock,
    TextWriter output,
    TextWriter error,
    string? defaultDbPath = null)
    : ICliHandler<BotsCommand>,
      ICliHandler<BotsCommand.EvalCommand>,
      ICliHandler<BotsCommand.RefineCommand>,
      ICliHandler<BotsCommand.LedgerCommand>,
      ICliHandler<BotsCommand.DoctorCommand>,
      ICliHandler<BotsCommand.ReviewCommand>,
      ICliHandler<BotsCommand.BriefCommand>,
      ICliHandler<BotsCommand.FeedbackCommand>,
      ICliHandler<BotsCommand.MemoryCommand>,
      ICliHandler<BotsCommand.MemoryCommand.ReadyCommand>,
      ICliHandler<BotsCommand.MemoryCommand.AddCommand>,
      ICliHandler<BotsCommand.MemoryCommand.ClaimCommand>,
      ICliHandler<BotsCommand.MemoryCommand.CloseCommand>
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Builds the <c>bots</c> command wired to <see cref="IProc"/>.</summary>
    public static Command Build(IProc proc, TimeProvider clock, TextWriter output, TextWriter error, string? defaultDbPath = null) =>
        Build(
            argv => new ProcessPacketRunner(proc, argv),
            argv => new ProcessCandidateProposer(proc, argv),
            clock,
            output,
            error,
            new ProcessSoftwareFactory(proc),
            defaultDbPath);

    /// <summary>Builds the <c>bots</c> command with injectable factories for tests.</summary>
    public static Command Build(
        Func<IReadOnlyList<string>, IPacketRunner> createRunner,
        Func<IReadOnlyList<string>, ICandidateProposer> createProposer,
        TimeProvider clock,
        TextWriter output,
        TextWriter error,
        ISoftwareFactory? factory = null,
        string? defaultDbPath = null)
    {
        var handler = new BotsHandler(createRunner, createProposer, factory ?? EmptySoftwareFactory.Instance, clock, output, error, defaultDbPath);
        return DeclarativeCommand.Build<BotsCommand>(new CliServices()
            .Handle<BotsCommand>(handler)
            .Handle<BotsCommand.EvalCommand>(handler)
            .Handle<BotsCommand.RefineCommand>(handler)
            .Handle<BotsCommand.LedgerCommand>(handler)
            .Handle<BotsCommand.DoctorCommand>(handler)
            .Handle<BotsCommand.ReviewCommand>(handler)
            .Handle<BotsCommand.BriefCommand>(handler)
            .Handle<BotsCommand.FeedbackCommand>(handler)
            .Handle<BotsCommand.MemoryCommand>(handler)
            .Handle<BotsCommand.MemoryCommand.ReadyCommand>(handler)
            .Handle<BotsCommand.MemoryCommand.AddCommand>(handler)
            .Handle<BotsCommand.MemoryCommand.ClaimCommand>(handler)
            .Handle<BotsCommand.MemoryCommand.CloseCommand>(handler));
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(BotsCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.EvalCommand command, CliContext context)
    {
        try
        {
            var packets = RefinementStore.LoadSuite(command.Suite);
            var policyContent = await File.ReadAllTextAsync(command.Policy, Encoding.UTF8, context.CancellationToken).ConfigureAwait(false);
            var runner = createRunner([command.Runner, .. command.RunnerArgs]);
            var loop = new RefinementLoop(runner, NullProposer.Instance, clock);
            var evaluation = await loop.EvaluateAsync("eval", policyContent, packets, context.CancellationToken).ConfigureAwait(false);

            if (command.Json)
            {
                await WriteJsonAsync(evaluation, context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                var table = new TextTable(
                    $"Eval: dev={evaluation.DevScore:P1} held-out={(evaluation.HeldOutScore is { } h ? h.ToString("P1", CultureInfo.InvariantCulture) : "n/a")} hard-fails={evaluation.HardGateFailures} tokens={evaluation.TotalTokens}",
                    [("Packet", false), ("Split", false), ("Status", false), ("Score", true), ("Tokens", true), ("Notes", false)]);
                foreach (var packet in evaluation.Packets)
                {
                    table.Add(
                        packet.PacketId,
                        packet.Split.ToString(),
                        packet.HardGateFailed ? "HARD-FAIL" : packet.Passed ? "PASS" : "FAIL",
                        packet.Score.ToString("P0", CultureInfo.InvariantCulture),
                        packet.TokensUsed.ToString(CultureInfo.InvariantCulture),
                        string.Join("; ", packet.Reasons));
                }

                await output.WriteAsync(table.Render().AsMemory(), context.CancellationToken).ConfigureAwait(false);
            }

            return evaluation.HardGateFailures == 0 ? (int)ExitCode.Clean : (int)ExitCode.Drift;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            await error.WriteLineAsync($"rig bots eval: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.RefineCommand command, CliContext context)
    {
        if (command.MaxIterations <= 0)
        {
            await error.WriteLineAsync("rig bots refine: --max-iterations must be positive.", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var packets = RefinementStore.LoadSuite(command.Suite);
            var baselinePolicy = await File.ReadAllTextAsync(command.Policy, Encoding.UTF8, context.CancellationToken).ConfigureAwait(false);
            var prior = RefinementStore.ReadLedger(command.Ledger);
            var runner = createRunner([command.Runner, .. command.RunnerArgs]);
            var proposer = createProposer([command.Proposer, .. command.ProposerArgs]);
            var loop = new RefinementLoop(runner, proposer, clock);
            var policy = RefinementPolicy.Default with { MaxIterations = command.MaxIterations };
            var policyRel = command.PolicyRelativePath ?? command.Policy;

            Action<RefinementLedgerEntry>? onAttempt = command.Apply
                ? entry => RefinementStore.AppendLedger(command.Ledger, entry)
                : null;

            var result = await loop.RunAsync(
                command.Bot,
                policyRel,
                baselinePolicy,
                packets,
                policy,
                prior,
                onAttempt,
                context.CancellationToken).ConfigureAwait(false);

            var applied = false;
            if (command.Apply
                && result.Winner is { } winner
                && result.WinnerComparison is { Decision: RefinementDecision.PromoteCanary })
            {
                await File.WriteAllTextAsync(command.Policy, winner.PolicyContent, Utf8NoBom, context.CancellationToken).ConfigureAwait(false);
                applied = true;
            }

            if (command.Json)
            {
                await WriteJsonAsync(new RefineOutput(result, applied, !command.Apply), context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                var table = new TextTable(
                    $"Refine {result.Bot} ({(command.Apply ? "apply" : "dry-run")}): baseline dev={result.Baseline.DevScore:P1} held-out={(result.Baseline.HeldOutScore is { } h ? h.ToString("P1", CultureInfo.InvariantCulture) : "n/a")}",
                    [("#", true), ("Decision", false), ("Dev Δ", true), ("Held-Out Δ", true), ("Bytes Δ", true), ("Hypothesis", false), ("Notes", false)]);
                foreach (var attempt in result.Attempts)
                {
                    table.Add(
                        attempt.Iteration.ToString(CultureInfo.InvariantCulture),
                        attempt.Decision.ToString(),
                        attempt.DevDelta.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture),
                        attempt.HeldOutDelta is { } hd ? hd.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture) : "n/a",
                        attempt.PromptByteDelta.ToString("+#;-#;0", CultureInfo.InvariantCulture),
                        attempt.Hypothesis,
                        string.Join("; ", attempt.Reasons));
                }

                await output.WriteAsync(table.Render().AsMemory(), context.CancellationToken).ConfigureAwait(false);
                if (result.WinnerComparison is { } win)
                {
                    var state = applied
                        ? $"Applied winning soft policy to {command.Policy}."
                        : win.Decision == RefinementDecision.ProposeDraftPr
                            ? "Winner touches structural paths: open an evidence-gated Draft PR."
                            : "Dry-run only: pass --apply to write the winning soft policy and record attempts.";
                    await output.WriteLineAsync(state, context.CancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await output.WriteLineAsync("No candidate beat baseline.", context.CancellationToken).ConfigureAwait(false);
                }
            }

            return result.Winner is not null ? (int)ExitCode.Clean : (int)ExitCode.Drift;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            await error.WriteLineAsync($"rig bots refine: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.LedgerCommand command, CliContext context)
    {
        try
        {
            var entries = RefinementStore.ReadLedger(command.Ledger);
            if (!string.IsNullOrWhiteSpace(command.Bot))
            {
                entries = [.. entries.Where(e => string.Equals(e.Bot, command.Bot, StringComparison.OrdinalIgnoreCase))];
            }

            if (command.Json)
            {
                await WriteJsonAsync(entries, context.CancellationToken).ConfigureAwait(false);
            }
            else if (entries.Count == 0)
            {
                await output.WriteLineAsync("No refinement ledger entries found.", context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                var table = new TextTable(
                    null,
                    [("Recorded", false), ("Bot", false), ("Decision", false), ("Dev Δ", true), ("Held-Out Δ", true), ("Hypothesis", false)]);
                foreach (var entry in entries)
                {
                    table.Add(
                        entry.RecordedAt,
                        entry.Bot,
                        entry.Decision.ToString(),
                        entry.DevDelta.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture),
                        entry.HeldOutDelta is { } hd ? hd.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture) : "n/a",
                        entry.Hypothesis);
                }

                await output.WriteAsync(table.Render().AsMemory(), context.CancellationToken).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            await error.WriteLineAsync($"rig bots ledger: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.DoctorCommand command, CliContext context)
    {
        try
        {
            var manifest = FactoryDoctor.LoadManifest(command.Manifest);
            var findings = FactoryDoctor.Inspect(manifest);
            if (command.Json)
            {
                await WriteJsonAsync(new DoctorOutput(findings.Count == 0, manifest.HostMode, manifest.Modules.Count, findings), context.CancellationToken).ConfigureAwait(false);
            }
            else if (findings.Count == 0)
            {
                await output.WriteLineAsync($"Factory doctor clean ({manifest.HostMode}, {manifest.Modules.Count} modules).", context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                var table = new TextTable(
                    $"Factory doctor found {findings.Count} violation(s)",
                    [("Module", false), ("Rule", false), ("Message", false)]);
                foreach (var finding in findings)
                {
                    table.Add(finding.ModuleId, finding.Rule, finding.Message);
                }

                await output.WriteAsync(table.Render().AsMemory(), context.CancellationToken).ConfigureAwait(false);
            }

            return findings.Count == 0 ? (int)ExitCode.Clean : (int)ExitCode.Drift;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            await error.WriteLineAsync($"rig bots doctor: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.ReviewCommand command, CliContext context)
    {
        try
        {
            var manifest = FactoryDoctor.LoadManifest(command.Manifest);
            var violations = FactoryDoctor.Inspect(manifest);
            if (violations.Count > 0)
            {
                await error.WriteLineAsync($"rig bots review: manifest failed doctor with {violations.Count} violation(s); run `rig bots doctor` first.", context.CancellationToken).ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            var diff = command.DiffPath is not null
                ? await File.ReadAllTextAsync(command.DiffPath, Encoding.UTF8, context.CancellationToken).ConfigureAwait(false)
                : null;
            var engine = new QuorumEngine(
                factory.CreateCollectors(manifest),
                factory.CreateClassifier(manifest),
                factory.CreateDiscourseVoter(manifest));
            var result = await engine.ReviewAsync(new ReviewTarget(command.Repo, command.Ref, diff), manifest.Quorum, context.CancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(command.DbPath))
            {
                _ = new BriefStore(command.DbPath).RecordReview(result, clock);
            }

            if (command.Json)
            {
                await WriteJsonAsync(result, context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                var table = new TextTable(
                    $"Quorum review {result.Repo}@{result.Ref}: claims={result.TotalClaims} consensus={result.Published.Count} split={result.SplitDissents.Count} suppressed={result.Suppressed.Count} discourse={result.DiscourseCalls}",
                    [("Cluster", false), ("Outcome", false), ("Sev", false), ("Weight", true), ("Families", false), ("Summary", false)]);
                foreach (var cluster in result.Published.Concat(result.SplitDissents))
                {
                    table.Add(
                        cluster.ClusterId,
                        cluster.Outcome == ClusterOutcome.SplitDissent ? "SPLIT" : "CONSENSUS",
                        cluster.MaxSeverity,
                        cluster.WeightedSupport.ToString(CultureInfo.InvariantCulture),
                        string.Join(", ", cluster.DistinctFamilies),
                        cluster.Claims[0].Claim);
                }

                await output.WriteAsync(table.Render().AsMemory(), context.CancellationToken).ConfigureAwait(false);
            }

            return result.Published.Count == 0 && result.SplitDissents.Count == 0
                ? (int)ExitCode.Clean
                : (int)ExitCode.Drift;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            await error.WriteLineAsync($"rig bots review: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.BriefCommand command, CliContext context)
    {
        if (command.MaxItems <= 0)
        {
            await error.WriteLineAsync("rig bots brief: --max must be positive.", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var useReplica = !string.IsNullOrWhiteSpace(command.ReplicaPath);
            var dbPath = useReplica ? command.ReplicaPath! : (command.DbPath ?? defaultDbPath ?? "rig.db");
            var view = new BriefStore(dbPath, readOnly: useReplica).BuildDailyBrief(command.MaxItems);

            if (command.Json)
            {
                await WriteJsonAsync(view, context.CancellationToken).ConfigureAwait(false);
            }
            else if (view.Items.Count == 0)
            {
                await output.WriteLineAsync($"Daily brief ({view.Mode}): all clear (0 open clusters).", context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                var table = new TextTable(
                    $"Daily brief ({view.Mode}): showing {view.Items.Count}/{view.TotalOpen} open cluster(s)",
                    [("Cluster", false), ("Sev", false), ("Outcome", false), ("Weight", true), ("Summary", false)]);
                foreach (var item in view.Items)
                {
                    table.Add(
                        item.ClusterId,
                        item.Severity,
                        item.Outcome == ClusterOutcome.SplitDissent ? "SPLIT" : "CONSENSUS",
                        item.Weight.ToString(CultureInfo.InvariantCulture),
                        item.Summary);
                }

                await output.WriteAsync(table.Render().AsMemory(), context.CancellationToken).ConfigureAwait(false);
                foreach (var noisy in view.CollectorHealth.Where(static h => h.OverNoiseThreshold))
                {
                    await output.WriteLineAsync($"WARN collector '{noisy.Collector}' rejection rate {noisy.RejectionRate:P0} exceeds 10% Tricorder bar.", context.CancellationToken).ConfigureAwait(false);
                }
            }

            return (int)ExitCode.Clean;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        {
            await error.WriteLineAsync($"rig bots brief: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.FeedbackCommand command, CliContext context)
    {
        if (!Enum.TryParse<FeedbackVerdict>(command.Verdict, ignoreCase: true, out var verdict))
        {
            await error.WriteLineAsync($"rig bots feedback: invalid --verdict '{command.Verdict}' (expected accept, reject, or snooze).", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var dbPath = command.DbPath ?? defaultDbPath ?? "rig.db";
            new BriefStore(dbPath).RecordFeedback(command.ClusterId, verdict, command.Note ?? string.Empty, clock);
            if (command.Json)
            {
                await WriteJsonAsync(new { status = "recorded", cluster_id = command.ClusterId, verdict = verdict.ToString() }, context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                await output.WriteLineAsync($"Recorded {verdict} for {command.ClusterId}.", context.CancellationToken).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            await error.WriteLineAsync($"rig bots feedback: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(BotsCommand.MemoryCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.MemoryCommand.ReadyCommand command, CliContext context)
    {
        if (command.Limit <= 0)
        {
            await error.WriteLineAsync("rig bots memory ready: --limit must be positive.", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var store = ResolveMemoryStore(command.Manifest, command.RepoDir);
            var items = await store.QueryAsync(new MemoryQuery(command.Repo, !command.All, command.Limit), context.CancellationToken).ConfigureAwait(false);
            if (command.Json)
            {
                await WriteJsonAsync(items, context.CancellationToken).ConfigureAwait(false);
            }
            else if (items.Count == 0)
            {
                await output.WriteLineAsync(command.All ? "Estate memory store is empty." : "No unblocked ready items in estate memory.", context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                var heading = command.All
                    ? $"Estate memory ({store.Id}): {items.Count} item(s)"
                    : $"Estate memory ready ({store.Id}): {items.Count} unblocked item(s)";
                var table = new TextTable(
                    heading,
                    [("Id", false), ("Prio", false), ("Status", false), ("Repo", false), ("Title", false)]);
                foreach (var item in items)
                {
                    table.Add(item.Id, item.Priority, item.Status.ToString(), item.Repo, item.Title);
                }

                await output.WriteAsync(table.Render().AsMemory(), context.CancellationToken).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException)
        {
            await error.WriteLineAsync($"rig bots memory ready: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.MemoryCommand.AddCommand command, CliContext context)
    {
        try
        {
            var store = ResolveMemoryStore(command.Manifest, command.RepoDir);
            var edges = new List<MemoryEdge>();
            foreach (var target in command.Blocks)
            {
                edges.Add(new MemoryEdge("blocks", target));
            }

            foreach (var blocker in command.BlockedBy)
            {
                edges.Add(new MemoryEdge("blocked-by", blocker));
            }

            foreach (var source in command.DiscoveredFrom)
            {
                edges.Add(new MemoryEdge("discovered-from", source));
            }

            var created = await store.UpsertAsync(
                new MemoryWriteRequest(command.Repo, command.Title, command.Priority, command.Tags, edges, command.Notes),
                context.CancellationToken).ConfigureAwait(false);
            if (command.Json)
            {
                await WriteJsonAsync(created, context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                await output.WriteLineAsync($"Recorded {created.Id} [{created.Priority}] ({created.Repo}): {created.Title}", context.CancellationToken).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException)
        {
            await error.WriteLineAsync($"rig bots memory add: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.MemoryCommand.ClaimCommand command, CliContext context)
    {
        try
        {
            var store = ResolveMemoryStore(command.Manifest, command.RepoDir);
            var ok = await store.ClaimAsync(command.Id, command.Worker, context.CancellationToken).ConfigureAwait(false);
            if (command.Json)
            {
                await WriteJsonAsync(new { id = command.Id, worker = command.Worker, claimed = ok }, context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                await output.WriteLineAsync(ok ? $"Claimed {command.Id} for {command.Worker}." : $"Could not claim {command.Id} (already claimed, closed, or missing).", context.CancellationToken).ConfigureAwait(false);
            }

            return ok ? (int)ExitCode.Clean : (int)ExitCode.Drift;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException)
        {
            await error.WriteLineAsync($"rig bots memory claim: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.MemoryCommand.CloseCommand command, CliContext context)
    {
        try
        {
            var store = ResolveMemoryStore(command.Manifest, command.RepoDir);
            var ok = await store.CloseAsync(command.Id, command.Resolution ?? string.Empty, context.CancellationToken).ConfigureAwait(false);
            if (command.Json)
            {
                await WriteJsonAsync(new { id = command.Id, closed = ok }, context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                await output.WriteLineAsync(ok ? $"Closed {command.Id}." : $"Could not close {command.Id} (already closed or missing).", context.CancellationToken).ConfigureAwait(false);
            }

            return ok ? (int)ExitCode.Clean : (int)ExitCode.Drift;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException)
        {
            await error.WriteLineAsync($"rig bots memory close: {ex.Message}", context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    private IMemoryStore ResolveMemoryStore(string manifestPath, string? repoDirOverride)
    {
        var manifest = FactoryDoctor.LoadManifest(manifestPath);
        var violations = FactoryDoctor.Inspect(manifest);
        if (violations.Count > 0)
        {
            throw new InvalidOperationException($"manifest failed doctor with {violations.Count} violation(s); run `rig bots doctor` first.");
        }

        if (!string.IsNullOrWhiteSpace(repoDirOverride))
        {
            manifest = manifest with
            {
                Modules =
                [
                    .. manifest.Modules.Select(m => m.Enabled && m.Role == FactoryModuleRole.MemoryStore
                        ? m with { Argv = [.. m.Argv, "--repo-dir", repoDirOverride] }
                        : m),
                ],
            };
        }

        return factory.CreateMemoryStore(manifest, TrustZone.PublicSdlc)
            ?? throw new InvalidOperationException("No enabled PublicSdlc MemoryStore module found in manifest.");
    }

    private Task WriteJsonAsync<T>(T value, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(value, JsonOutputOptions.SnakeCaseIndented) + "\n";
        return output.WriteAsync(json.AsMemory(), cancellationToken);
    }

    private sealed record RefineOutput(RefinementRunResult Result, bool Applied, bool DryRun);

    private sealed record DoctorOutput(bool Clean, string HostMode, int ModuleCount, IReadOnlyList<FactoryDoctorFinding> Findings);

    private sealed class EmptySoftwareFactory : ISoftwareFactory
    {
        public static EmptySoftwareFactory Instance { get; } = new();

        public IReadOnlyList<IClaimCollector> CreateCollectors(FactoryManifest manifest) => [];

        public IDecisionClassifier CreateClassifier(FactoryManifest manifest) => DefaultDecisionClassifier.Instance;

        public IDiscourseVoter? CreateDiscourseVoter(FactoryManifest manifest) => null;

        public IMemoryStore? CreateMemoryStore(FactoryManifest manifest, TrustZone trustZone = TrustZone.PublicSdlc) => null;
    }

    private sealed class NullProposer : ICandidateProposer
    {
        public static NullProposer Instance { get; } = new();

        public Task<CandidateProposal?> ProposeAsync(ProposalContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult<CandidateProposal?>(null);
    }
}
