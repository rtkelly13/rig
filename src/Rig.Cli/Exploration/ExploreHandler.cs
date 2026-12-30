using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using DotMake.CommandLine;
using Microsoft.Data.Sqlite;
using Rig.Cli.Commands;
using Rig.Cli.Rendering;
using Rig.Core;
using Rig.Core.Exploration;
using Rig.Core.Text;

namespace Rig.Cli.Exploration;

/// <summary>Dependencies injected into <see cref="ExploreHandler"/> from the composition root.</summary>
/// <param name="DbPath">Path to <c>rig.db</c>.</param>
/// <param name="DefaultCatalogPath">Path to <c>config/exploration-sources.json</c>.</param>
/// <param name="ReadVault">Reads the Obsidian vault URL snapshot for deduplication checks.</param>
/// <param name="Clock">Clock used for due calculations and timestamps.</param>
/// <param name="SyncHttp">HTTP client used for <c>rig explore sync</c> peer calls (and fallback for discovery).</param>
/// <param name="DiscoverHttp">Optional HTTP client used for <c>rig explore discover</c> URL mining and feed probing.</param>
internal sealed record ExploreHost(
    string DbPath,
    string DefaultCatalogPath,
    Func<ExplorationVaultContext> ReadVault,
    TimeProvider Clock,
    HttpClient? SyncHttp = null,
    HttpClient? DiscoverHttp = null);

/// <summary>Executes <see cref="ExploreCommand"/> and its subcommands.</summary>
internal sealed class ExploreHandler(ExploreHost host, TextWriter output, TextWriter error)
    : ICliHandler<ExploreCommand>,
      ICliHandler<ExploreCommand.SourcesCommand>,
      ICliHandler<ExploreCommand.SeedCommand>,
      ICliHandler<ExploreCommand.CheckCommand>,
      ICliHandler<ExploreCommand.RecordCommand>,
      ICliHandler<ExploreCommand.AddCommand>,
      ICliHandler<ExploreCommand.UpdateCommand>,
      ICliHandler<ExploreCommand.EnableCommand>,
      ICliHandler<ExploreCommand.DisableCommand>,
      ICliHandler<ExploreCommand.RemoveCommand>,
      ICliHandler<ExploreCommand.UrlsCommand>,
      ICliHandler<ExploreCommand.SyncCommand>,
      ICliHandler<ExploreCommand.DiscoverCommand>
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    private readonly ExplorationStore _store = new(host.DbPath, host.Clock);

    /// <summary>Builds the <c>explore</c> command tree.</summary>
    public static Command Build(ExploreHost host, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var handler = new ExploreHandler(host, output, error);
        return DeclarativeCommand.Build<ExploreCommand>(new CliServices()
            .Handle<ExploreCommand>(handler)
            .Handle<ExploreCommand.SourcesCommand>(handler)
            .Handle<ExploreCommand.SeedCommand>(handler)
            .Handle<ExploreCommand.CheckCommand>(handler)
            .Handle<ExploreCommand.RecordCommand>(handler)
            .Handle<ExploreCommand.AddCommand>(handler)
            .Handle<ExploreCommand.UpdateCommand>(handler)
            .Handle<ExploreCommand.EnableCommand>(handler)
            .Handle<ExploreCommand.DisableCommand>(handler)
            .Handle<ExploreCommand.RemoveCommand>(handler)
            .Handle<ExploreCommand.UrlsCommand>(handler)
            .Handle<ExploreCommand.SyncCommand>(handler)
            .Handle<ExploreCommand.DiscoverCommand>(handler));
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.SourcesCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
        {
            if (command.Enabled && command.Disabled)
            {
                error.WriteLine("rig explore sources: pass at most one of --enabled and --disabled.");
                return (int)ExitCode.Error;
            }

            bool? enabled = command.Enabled ? true : command.Disabled ? false : null;
            var sources = _store.ListSources(enabled: enabled, dueOnly: command.Due);
            var now = host.Clock.GetUtcNow();
            if (command.AsJson)
            {
                var payload = sources.Select(source => SourceJsonRow.From(source, now)).ToList();
                WriteJson(payload);
                return (int)ExitCode.Clean;
            }

            if (sources.Count == 0)
            {
                output.Write("No matching exploration sources.\n");
                return (int)ExitCode.Clean;
            }

            var table = new TextTable(
                null,
                [
                    ("Id", false),
                    ("Name", false),
                    ("Kind", false),
                    ("Schedule", false),
                    ("Priority", false),
                    ("State", false),
                    ("Next Check", false),
                    ("URL", false),
                ]);
            foreach (var source in sources)
            {
                var due = ExplorationSchedule.IsSourceDue(source, now);
                var schedule = string.IsNullOrWhiteSpace(source.ScheduleCron)
                    ? source.Cadence
                    : $"{source.ScheduleCron} ({source.Timezone})";
                var state = !source.Enabled ? "paused" : due ? "due" : "scheduled";
                var next = source.NextCheckAt ?? (source.Enabled && source.Cadence != "manual" ? "now" : "-");
                var urlDisplay = source.MachineUrl is not null
                    ? $"{source.Url} [machine: {source.MachineUrl}]"
                    : source.Url;
                table.Add(source.Id, source.Name, source.Kind, schedule, source.Priority, state, next, urlDisplay);
            }

            output.Write(table.Render());
            return (int)ExitCode.Clean;
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.SeedCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
        {
            var path = string.IsNullOrWhiteSpace(command.ConfigPath) ? host.DefaultCatalogPath : command.ConfigPath;
            var catalog = ExplorationCatalog.Load(path);
            var result = _store.SeedSources(catalog);
            if (command.AsJson)
            {
                WriteJson(result);
            }
            else
            {
                output.Write(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Seeded exploration sources: {result.Added} added, {result.Skipped} skipped ({result.Total} in catalog).\n"));
            }

            return (int)ExitCode.Clean;
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.CheckCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
        {
            var result = _store.CheckUrl(command.Url, host.ReadVault());
            if (command.AsJson)
            {
                WriteJson(result);
            }
            else
            {
                var extra = result.VaultNote is not null
                    ? $" vault={result.VaultNote}"
                    : result.Starred
                        ? " starred=true"
                        : result.NextCheckAt is not null
                            ? $" next={result.NextCheckAt}"
                            : string.Empty;
                output.Write(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{result.Status} ({result.Reason}) {result.NormalizedUrl} visits={result.VisitCount} policy={result.RecheckPolicy ?? "-"}{extra}\n"));
            }

            return (int)ExitCode.Clean;
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.RecordCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
        {
            var saved = _store.RecordVisit(new RecordVisitRequest(
                RawUrl: command.Url,
                RecheckPolicy: command.Policy,
                SourceId: command.Source,
                Verdict: command.Verdict,
                NotePath: command.NotePath,
                Reason: command.Reason,
                Etag: command.Etag,
                ContentHash: command.ContentHash));
            if (command.AsJson)
            {
                WriteJson(saved);
            }
            else
            {
                output.Write(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Recorded {saved.NormalizedUrl} (visits={saved.VisitCount}, policy={saved.RecheckPolicy}, verdict={saved.Verdict ?? "-"})\n"));
            }

            return (int)ExitCode.Clean;
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.AddCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
        {
            var saved = _store.UpsertSource(new ExplorationSourceInput(
                Id: command.Id,
                Name: command.Name,
                Url: command.Url,
                Kind: command.Kind,
                Cadence: command.Cadence,
                ScheduleCron: command.Cron,
                Timezone: command.Timezone,
                Priority: command.Priority,
                MaxItems: command.MaxItems,
                Enabled: !command.Disabled,
                Topics: command.Topics,
                Notes: command.Notes,
                MachineUrl: command.MachineUrl));
            if (command.AsJson)
            {
                WriteJson(SourceJsonRow.From(saved, host.Clock.GetUtcNow()));
            }
            else
            {
                var machineSuffix = saved.MachineUrl is not null ? $" [machine: {saved.MachineUrl}]" : string.Empty;
                output.Write($"Saved source {saved.Id}: {saved.Name} ({saved.Url}{machineSuffix}) [{saved.Cadence}]\n");
            }

            return (int)ExitCode.Clean;
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.UpdateCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
        {
            var existing = _store.GetSource(command.Id);
            if (existing is null)
            {
                error.WriteLine($"rig explore update: unknown source '{command.Id}'.");
                return (int)ExitCode.Drift;
            }

            if (command.ClearMachineUrl && !string.IsNullOrWhiteSpace(command.MachineUrl))
            {
                error.WriteLine("rig explore update: pass at most one of --machine-url and --clear-machine-url.");
                return (int)ExitCode.Error;
            }

            var nextCron = command.ClearCron
                ? null
                : command.Cron ?? existing.ScheduleCron;
            var nextMachineUrl = command.ClearMachineUrl
                ? null
                : command.MachineUrl ?? existing.MachineUrl;
            var saved = _store.UpsertSource(new ExplorationSourceInput(
                Id: existing.Id,
                Name: command.Name ?? existing.Name,
                Url: command.Url ?? existing.Url,
                Kind: command.Kind ?? existing.Kind,
                Cadence: command.Cadence ?? existing.Cadence,
                ScheduleCron: nextCron,
                Timezone: command.Timezone ?? existing.Timezone,
                Priority: command.Priority ?? existing.Priority,
                MaxItems: command.MaxItems ?? existing.MaxItems,
                Enabled: existing.Enabled,
                Topics: command.Topics ?? existing.Topics,
                Notes: command.Notes ?? existing.Notes,
                ResetDue: command.ResetDue,
                MachineUrl: nextMachineUrl));
            if (command.AsJson)
            {
                WriteJson(SourceJsonRow.From(saved, host.Clock.GetUtcNow()));
            }
            else
            {
                output.Write($"Updated source {saved.Id}: {saved.Name} [{saved.ScheduleCron ?? saved.Cadence}]\n");
            }

            return (int)ExitCode.Clean;
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.EnableCommand command, CliContext context) =>
        Task.FromResult(Toggle(command.Id, enabled: true, command.AsJson));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.DisableCommand command, CliContext context) =>
        Task.FromResult(Toggle(command.Id, enabled: false, command.AsJson));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.RemoveCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
        {
            if (!_store.DeleteSource(command.Id))
            {
                error.WriteLine($"rig explore remove: unknown source '{command.Id}'.");
                return (int)ExitCode.Drift;
            }

            if (command.AsJson)
            {
                WriteJson(new RemoveJsonRow(command.Id.Trim().ToLowerInvariant(), true));
            }
            else
            {
                output.Write($"Removed source {command.Id.Trim().ToLowerInvariant()}.\n");
            }

            return (int)ExitCode.Clean;
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.UrlsCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
        {
            if (command.Limit is < 1 or > 1000)
            {
                error.WriteLine("rig explore urls: --limit must be between 1 and 1000.");
                return (int)ExitCode.Error;
            }

            var urls = _store.ListUrls(command.Query, command.Host, command.Policy, command.Limit);
            if (command.AsJson)
            {
                WriteJson(urls);
                return (int)ExitCode.Clean;
            }

            if (urls.Count == 0)
            {
                output.Write("No tracked URLs match.\n");
                return (int)ExitCode.Clean;
            }

            var table = new TextTable(
                null,
                [
                    ("URL", false),
                    ("Policy", false),
                    ("Visits", true),
                    ("Verdict", false),
                    ("Last Seen", false),
                    ("Next Check", false),
                ]);
            foreach (var item in urls)
            {
                table.Add(
                    item.NormalizedUrl,
                    item.RecheckPolicy,
                    item.VisitCount.ToString(CultureInfo.InvariantCulture),
                    item.Verdict ?? "-",
                    item.LastSeenAt,
                    item.NextCheckAt ?? "-");
            }

            output.Write(table.Render());
            return (int)ExitCode.Clean;
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.SyncCommand command, CliContext context) =>
        GuardedAsync(async () =>
        {
            if (command.ClearPeer && (!string.IsNullOrWhiteSpace(command.Peer) || command.Save))
            {
                await error.WriteLineAsync("rig explore sync: --clear-peer cannot be combined with --peer or --save.").ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            if (command.Save && string.IsNullOrWhiteSpace(command.Peer))
            {
                await error.WriteLineAsync("rig explore sync: --save requires --peer <url>.").ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            if (command.ClearPeer)
            {
                _ = _store.ClearSyncPeer();
                if (command.AsJson)
                {
                    await WriteJsonAsync(new SyncClearJsonRow(Cleared: true)).ConfigureAwait(false);
                }
                else
                {
                    await output.WriteAsync("Cleared exploration sync peer.\n").ConfigureAwait(false);
                }

                return (int)ExitCode.Clean;
            }

            var savedPeer = _store.GetSyncState().PeerUrl;
            string targetPeer;
            bool recordState;
            if (!string.IsNullOrWhiteSpace(command.Peer))
            {
                targetPeer = ExplorationVocabulary.NormalizePeerUrl(command.Peer);
                if (command.Save)
                {
                    _ = _store.SetSyncPeer(targetPeer);
                }

                recordState = command.Save || string.Equals(savedPeer, targetPeer, StringComparison.Ordinal);
            }
            else if (!string.IsNullOrWhiteSpace(savedPeer))
            {
                targetPeer = savedPeer;
                recordState = true;
            }
            else if (command.IfConfigured)
            {
                if (command.AsJson)
                {
                    await WriteJsonAsync(new SyncSkippedJsonRow(Skipped: true, Reason: "no_peer_configured")).ConfigureAwait(false);
                }
                else
                {
                    await output.WriteAsync("Exploration sync skipped: no peer configured.\n").ConfigureAwait(false);
                }

                return (int)ExitCode.Clean;
            }
            else
            {
                await error.WriteLineAsync("rig explore sync: no sync peer configured. Pass --peer <url> [--save] or configure a peer in /ops/explore.").ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            using var fallbackHttp = host.SyncHttp is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(30) } : null;
            var client = new ExplorationSyncClient(host.SyncHttp ?? fallbackHttp!, host.Clock);
            var result = await client.SyncAsync(_store, targetPeer, recordState, onlyIfPeerMatches: true, context.CancellationToken).ConfigureAwait(false);
            if (command.AsJson)
            {
                await WriteJsonAsync(result).ConfigureAwait(false);
            }
            else if (result.Status == "ok")
            {
                var local = result.LocalStats;
                var remote = result.RemoteStats ?? ExplorationSyncMergeStats.Zero;
                await output.WriteAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Synced with {result.PeerUrl}: local (+{local.SourcesAdded} ~{local.SourcesUpdated} -{local.SourcesTombstoned} sources, +{local.UrlsAdded} ~{local.UrlsUpdated} urls), peer (+{remote.SourcesAdded} ~{remote.SourcesUpdated} -{remote.SourcesTombstoned} sources, +{remote.UrlsAdded} ~{remote.UrlsUpdated} urls)\n")).ConfigureAwait(false);
            }
            else
            {
                await error.WriteLineAsync($"rig explore sync: failed to sync with {result.PeerUrl}: {result.Error}").ConfigureAwait(false);
            }

            return result.Status == "ok" ? (int)ExitCode.Clean : (int)ExitCode.Drift;
        });

    /// <inheritdoc />
    public Task<int> HandleAsync(ExploreCommand.DiscoverCommand command, CliContext context) =>
        GuardedAsync(async () =>
        {
            var hasVault = command.VaultPath is not null;
            if (hasVault && string.IsNullOrWhiteSpace(command.VaultPath))
            {
                await error.WriteLineAsync("rig explore discover: --vault must not be blank.").ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            var hasUrl = command.FromUrl is not null;
            if (hasUrl && string.IsNullOrWhiteSpace(command.FromUrl))
            {
                await error.WriteLineAsync("rig explore discover: --from-url must not be blank.").ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            var modeCount = (hasVault ? 1 : 0) + (command.FromExplored ? 1 : 0) + (hasUrl ? 1 : 0);
            if (modeCount > 1)
            {
                await error.WriteLineAsync("rig explore discover: pass at most one of --vault, --from-explored, and --from-url.").ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            if (command.ImportVisited && !hasVault)
            {
                await error.WriteLineAsync("rig explore discover: --import-visited requires --vault <path>.").ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            if (command.Limit is < 1 or > 200)
            {
                await error.WriteLineAsync("rig explore discover: --limit must be between 1 and 200.").ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            if (command.MaxPropose is < 1 or > 100)
            {
                await error.WriteLineAsync("rig explore discover: --max-propose must be between 1 and 100.").ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            if (command.MinMentions is < 1)
            {
                await error.WriteLineAsync("rig explore discover: --min-mentions must be at least 1.").ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            var options = new ExplorationDiscoveryOptions(
                MinMentions: command.MinMentions,
                Limit: command.Limit,
                IncludePlatforms: command.IncludePlatforms);

            var http = host.DiscoverHttp;
            using var fallbackHttp = http is null ? ExplorationDiscovery.CreateSafeHttpClient() : null;
            var discovery = new ExplorationDiscovery(http ?? fallbackHttp!);

            VaultVisitedImportResult? importResult = null;
            if (command.ImportVisited)
            {
                importResult = ExplorationDiscovery.ImportVaultVisitedUrls(command.VaultPath!, _store);
            }

            DiscoveryResult discovered;
            if (hasVault)
            {
                discovered = ExplorationDiscovery.DiscoverFromVault(command.VaultPath!, _store, options);
            }
            else if (hasUrl)
            {
                discovered = await discovery.DiscoverFromUrlAsync(command.FromUrl!, _store, options, context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                discovered = ExplorationDiscovery.DiscoverFromExplored(_store, options);
            }

            var probed = command.ProbeFeeds
                ? await discovery.ProbeCandidatesAsync(discovered.Candidates, context.CancellationToken).ConfigureAwait(false)
                : discovered.Candidates;
            var (candidates, excludedAfterProbe) = command.ProbeFeeds
                ? ExplorationDiscovery.FilterKnownCandidates(_store, probed)
                : (probed, 0);

            var proposedIds = command.Propose
                ? ExplorationDiscovery.ProposeCandidates(_store, candidates, command.MaxPropose)
                : [];

            var feedsDetected = candidates.Count(c => c.FeedDetected);
            var finalResult = new DiscoverCliJsonRow(
                Mode: discovered.Mode,
                Candidates: candidates,
                ProposedIds: proposedIds,
                ImportVisited: importResult,
                Stats: discovered.Stats with
                {
                    CandidatesFound = candidates.Count,
                    FeedsDetected = feedsDetected,
                    ProposedCount = proposedIds.Count,
                    ExcludedExisting = discovered.Stats.ExcludedExisting + excludedAfterProbe,
                });

            if (command.AsJson)
            {
                await WriteJsonAsync(finalResult).ConfigureAwait(false);
                return (int)ExitCode.Clean;
            }

            if (importResult is not null)
            {
                await output.WriteAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Imported vault visited URLs: {importResult.Imported} added, {importResult.Skipped} already tracked ({importResult.UrlsFound} URLs across {importResult.NotesScanned} notes).\n")).ConfigureAwait(false);
            }

            if (candidates.Count == 0)
            {
                await output.WriteAsync("No candidate exploration sources discovered.\n").ConfigureAwait(false);
            }
            else
            {
                var table = new TextTable(
                    null,
                    [
                        ("Host", false),
                        ("Name", false),
                        ("Kind", false),
                        ("Score", true),
                        ("Mentions", true),
                        ("Topics", false),
                        ("URL / Feed", false),
                    ]);
                foreach (var candidate in candidates)
                {
                    table.Add(
                        candidate.Host,
                        candidate.DisplayName,
                        candidate.Kind,
                        candidate.Score.ToString(CultureInfo.InvariantCulture),
                        candidate.Mentions.ToString(CultureInfo.InvariantCulture),
                        candidate.Topics.Count > 0 ? string.Join(",", candidate.Topics) : "-",
                        candidate.FeedUrl ?? candidate.CandidateUrl);
                }

                await output.WriteAsync(table.Render()).ConfigureAwait(false);
            }

            if (command.Propose)
            {
                var summary = proposedIds.Count > 0
                    ? $"Proposed {proposedIds.Count} paused source(s): {string.Join(", ", proposedIds)}\n"
                    : "Proposed 0 sources (all candidates already exist or were previously tombstoned).\n";
                await output.WriteAsync(summary).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        });

    private int Toggle(string id, bool enabled, bool asJson) =>
        Guarded(() =>
        {
            var updated = _store.SetSourceEnabled(id, enabled);
            if (updated is null)
            {
                error.WriteLine($"rig explore {(enabled ? "enable" : "disable")}: unknown source '{id}'.");
                return (int)ExitCode.Drift;
            }

            if (asJson)
            {
                WriteJson(SourceJsonRow.From(updated, host.Clock.GetUtcNow()));
            }
            else
            {
                output.Write($"{updated.Id}: {(enabled ? "enabled" : "disabled")}\n");
            }

            return (int)ExitCode.Clean;
        });

    private void WriteJson<T>(T value) =>
        output.Write(JsonSerializer.Serialize(value, Json) + "\n");

    private Task WriteJsonAsync<T>(T value) =>
        output.WriteAsync(JsonSerializer.Serialize(value, Json) + "\n");

    private int Guarded(Func<int> run)
    {
        try
        {
            return run();
        }
        catch (Exception failure) when (failure is ArgumentException or FileNotFoundException or JsonInputException or SqliteException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"rig explore: {failure.Message}");
            return (int)ExitCode.Error;
        }
    }

    private async Task<int> GuardedAsync(Func<Task<int>> run)
    {
        try
        {
            return await run().ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is ArgumentException or FileNotFoundException or DirectoryNotFoundException or JsonInputException or SqliteException or IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException or TimeoutException)
        {
            await error.WriteLineAsync($"rig explore: {failure.Message}").ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    private sealed record RemoveJsonRow(string Id, bool Deleted);

    private sealed record SyncClearJsonRow(bool Cleared);

    private sealed record SyncSkippedJsonRow(bool Skipped, string Reason);

    private sealed record DiscoverCliJsonRow(
        string Mode,
        IReadOnlyList<DiscoveryCandidate> Candidates,
        IReadOnlyList<string> ProposedIds,
        VaultVisitedImportResult? ImportVisited,
        DiscoveryStats Stats);

    private sealed record SourceJsonRow(
        string Id,
        string Name,
        string Url,
        string? MachineUrl,
        string Kind,
        string Cadence,
        string? ScheduleCron,
        string Timezone,
        string Priority,
        int MaxItems,
        bool Enabled,
        bool IsDue,
        string Topics,
        string Notes,
        string? LastCheckedAt,
        string? NextCheckAt,
        string UpdatedAt)
    {
        public static SourceJsonRow From(ExplorationSource source, DateTimeOffset now) =>
            new(
                source.Id,
                source.Name,
                source.Url,
                source.MachineUrl,
                source.Kind,
                source.Cadence,
                source.ScheduleCron,
                source.Timezone,
                source.Priority,
                source.MaxItems,
                source.Enabled,
                ExplorationSchedule.IsSourceDue(source, now),
                source.Topics,
                source.Notes,
                source.LastCheckedAt,
                source.NextCheckAt,
                source.UpdatedAt);
    }
}
