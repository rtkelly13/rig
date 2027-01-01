using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using DotMake.CommandLine;
using Microsoft.Data.Sqlite;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Core.Chrome;
using Rig.Core.Chrome.MacOS;
using Rig.Core.GitHub;
using Rig.Core.Processes;
using Rig.Core.Text;

namespace Rig.Cli.ReviewQueue;

/// <summary>Host dependencies for <c>rig triage tabs</c>, wired at the composition root.</summary>
/// <param name="OpenChrome">Opens a live Chrome session; null where Chrome automation is unavailable.</param>
/// <param name="GitHub">GitHub CLI/GraphQL adapter for resolving PR states; null skips PR lookups.</param>
/// <param name="ReadVault">Reads saved URLs and starred repos from the given Obsidian vault path (null = default vault).</param>
/// <param name="ReadVisits">Reads Chrome History visits for a profile directory and set of URLs.</param>
/// <param name="ReadBookmarks">Reads Chrome Bookmarks for a profile directory.</param>
/// <param name="LedgerPath">Default output path for optional TSV export.</param>
/// <param name="Clock">Clock for timestamps; defaults to <see cref="TimeProvider.System"/>.</param>
/// <param name="Input">Optional stdin reader for <c>triage tabs apply -</c>; defaults to <see cref="Console.In"/>.</param>
/// <param name="FeedPath">Standard atomic JSON feed path (for example <c>~/.rig/feeds/tab-triage.json</c>).</param>
/// <param name="ReadRules">Optional URL triage rules loader (<c>config/chrome-tab-triage.json</c>).</param>
/// <param name="DefaultRulesPath">Default config path written by <c>rig triage tabs rules --apply</c>.</param>
internal sealed record TabTriageHost(
    Func<ChromeSession>? OpenChrome,
    IGitHubApi? GitHub,
    Func<string?, TabVaultContext> ReadVault,
    Func<string, IEnumerable<string>, IReadOnlyDictionary<string, ChromeVisit>> ReadVisits,
    Func<string, IReadOnlyDictionary<string, string>> ReadBookmarks,
    string LedgerPath,
    TimeProvider? Clock = null,
    TextReader? Input = null,
    string? FeedPath = null,
    Func<TabTriageRules>? ReadRules = null,
    string? DefaultRulesPath = null);

/// <summary>Executes <see cref="TriageCommand.TabsCommand"/> and its subcommands.</summary>
internal sealed class TabTriageHandler(TriageHost host, TextWriter output, TextWriter error)
    : ICliHandler<TriageCommand.TabsCommand>,
      ICliHandler<TriageCommand.TabsCommand.TabsRefreshCommand>,
      ICliHandler<TriageCommand.TabsCommand.TabsVaultCommand>,
      ICliHandler<TriageCommand.TabsCommand.TabsListCommand>,
      ICliHandler<TriageCommand.TabsCommand.TabsPlanCommand>,
      ICliHandler<TriageCommand.TabsCommand.TabsApplyCommand>,
      ICliHandler<TriageCommand.TabsCommand.TabsRulesCommand>
{
    /// <inheritdoc />
    public Task<int> HandleAsync(TriageCommand.TabsCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public async Task<int> HandleAsync(TriageCommand.TabsCommand.TabsRefreshCommand command, CliContext context)
    {
        var ct = context.CancellationToken;
        if (command.IdleMinutes < 0)
        {
            await error.WriteLineAsync("--idle-minutes must be 0 or greater.".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var service = CreateService(command.Database, command.Vault);
            var snapshot = await service.RefreshAsync(
                new TabTriageOptions(command.Profile, !command.NoGitHub, command.IdleMinutes),
                ct).ConfigureAwait(false);
            if (command.Json)
            {
                await output.WriteLineAsync(JsonOutput.Format(SnapshotJson(snapshot, service), keepNonAscii: true).AsMemory(), ct).ConfigureAwait(false);
            }
            else
            {
                var s = snapshot.Summary;
                await output.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Triaged {s.OpenTabs} open tabs ({TabRank.FormatSize(s.TotalMemoryMb)}): "
                    + $"{s.AutoCloseCount} easy to close ({TabRank.FormatSize(s.AutoCloseMemoryMb)}), "
                    + $"{s.VaultCandidateCount} vault candidates, {s.ReviewCount} review, {s.ProtectedCount} protected "
                    + $"({s.IdleCount} idle, {s.DiscardedCount} discarded).").AsMemory(), ct).ConfigureAwait(false);
                if (s.AutoCloseCount > 0)
                {
                    await output.WriteLineAsync("Run `rig triage tabs plan` to inspect a structured plan, or pipe `rig triage tabs plan --json | rig triage tabs apply`.".AsMemory(), ct).ConfigureAwait(false);
                }

                if (s.VaultCandidateCount > 0)
                {
                    await output.WriteLineAsync("Run `rig triage tabs vault` to inspect Obsidian vault candidates, or open `/triage/tabs` in `rig web`.".AsMemory(), ct).ConfigureAwait(false);
                }
            }

            return (int)ExitCode.Clean;
        }
        catch (Exception ex) when (IsHandled(ex, ct))
        {
            await error.WriteLineAsync($"Tab triage refresh failed: {ex.Message}".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(TriageCommand.TabsCommand.TabsVaultCommand command, CliContext context)
    {
        var ct = context.CancellationToken;
        if (command.IdleMinutes < 0)
        {
            await error.WriteLineAsync("--idle-minutes must be 0 or greater.".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var service = CreateService(command.Database, command.Vault);
            var snapshot = command.NoRefresh
                ? service.ReadSnapshot(command.IdleMinutes)
                : await service.RefreshAsync(new TabTriageOptions(command.Profile, !command.NoGitHub, command.IdleMinutes), ct).ConfigureAwait(false);

            var profileKeys = service.ResolveProfileKeys(command.Profile);
            var candidates = snapshot.Tabs
                .Where(tab => command.QueuedOnly
                    ? tab.Disposition == TabDispositions.VaultQueued
                    : tab.Disposition == TabDispositions.VaultQueued
                        || (tab.OpenNow && tab.Bucket == TabBuckets.VaultCandidate && tab.Disposition != TabDispositions.Dropped))
                .Where(tab => string.IsNullOrWhiteSpace(command.Profile) || profileKeys.Contains(tab.Profile))
                .OrderByDescending(tab => tab.Disposition == TabDispositions.VaultQueued)
                .ThenByDescending(tab => tab.Starred)
                .ThenByDescending(tab => tab.Score)
                .ThenByDescending(tab => tab.OpenMinutes)
                .ToList();

            string? writtenPath = null;
            var writtenRows = 0;
            if (!string.IsNullOrWhiteSpace(command.ExportPath) || command.WriteDefault)
            {
                (writtenPath, writtenRows) = service.ExportVaultLedger(candidates, queuedOnly: command.QueuedOnly, outputPath: command.ExportPath);
            }

            if (command.Json)
            {
                var node = new JsonObject
                {
                    ["count"] = candidates.Count,
                    ["feed_path"] = service.FeedPath,
                    ["ledger_path"] = writtenPath,
                    ["ledger_rows"] = writtenRows,
                    ["candidates"] = new JsonArray([.. candidates.Select(tab => (JsonNode)TabJson(tab))]),
                };
                await output.WriteLineAsync(JsonOutput.Format(node, keepNonAscii: true).AsMemory(), ct).ConfigureAwait(false);
                return (int)ExitCode.Clean;
            }

            if (candidates.Count == 0)
            {
                await output.WriteLineAsync("No Obsidian vault candidates found.".AsMemory(), ct).ConfigureAwait(false);
            }
            else
            {
                foreach (var group in candidates.GroupBy(tab => tab.SuggestedFolder ?? "Resources/Inbox/", StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    await output.WriteLineAsync($"{group.Key} ({group.Count()}):".AsMemory(), ct).ConfigureAwait(false);
                    foreach (var tab in group)
                    {
                        var badges = new List<string>();
                        if (tab.Disposition == TabDispositions.VaultQueued)
                        {
                            badges.Add("queued");
                        }

                        if (tab.Starred)
                        {
                            badges.Add("starred");
                        }

                        if (tab.OpenMinutes >= 60)
                        {
                            badges.Add($"open {TabTriageClassifier.FormatDuration(tab.OpenMinutes)}");
                        }

                        var tag = badges.Count > 0 ? $" [{string.Join(", ", badges)}]" : string.Empty;
                        await output.WriteLineAsync($"  ({tab.Score}) {tab.Title}{tag}".AsMemory(), ct).ConfigureAwait(false);
                        await output.WriteLineAsync($"      {tab.Url} — {tab.Reason}".AsMemory(), ct).ConfigureAwait(false);
                    }
                }
            }

            if (writtenPath is not null)
            {
                await output.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Published {writtenRows} vault candidate(s) to {service.FeedPath} (TSV: {writtenPath})").AsMemory(), ct).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        }
        catch (Exception ex) when (IsHandled(ex, ct))
        {
            await error.WriteLineAsync($"Tab triage vault failed: {ex.Message}".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(TriageCommand.TabsCommand.TabsListCommand command, CliContext context)
    {
        var ct = context.CancellationToken;
        if (command.IdleMinutes < 0)
        {
            await error.WriteLineAsync("--idle-minutes must be 0 or greater.".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var service = CreateService(command.Database, command.Vault);
            var snapshot = command.Refresh
                ? await service.RefreshAsync(new TabTriageOptions(command.Profile, !command.NoGitHub, command.IdleMinutes), ct).ConfigureAwait(false)
                : service.ReadSnapshot(command.IdleMinutes);

            var bucket = (command.Bucket ?? "all").Trim().ToLowerInvariant();
            var profileKeys = service.ResolveProfileKeys(command.Profile);
            var filtered = snapshot.Tabs.Where(tab => MatchesBucket(tab, bucket))
                .Where(tab => !command.IdleOnly || (!(tab.Selected && !tab.Minimized) && (!tab.Loaded || tab.IdleMinutes >= command.IdleMinutes)))
                .Where(tab => string.IsNullOrWhiteSpace(command.Profile) || profileKeys.Contains(tab.Profile))
                .ToList();

            if (command.Json)
            {
                var node = new JsonObject
                {
                    ["last_refreshed_at"] = snapshot.LastRefreshedAt,
                    ["summary"] = SummaryJson(snapshot.Summary),
                    ["tabs"] = new JsonArray([.. filtered.Select(tab => (JsonNode)TabJson(tab))]),
                };
                await output.WriteLineAsync(JsonOutput.Format(node, keepNonAscii: true).AsMemory(), ct).ConfigureAwait(false);
                return (int)ExitCode.Clean;
            }

            if (filtered.Count == 0)
            {
                await output.WriteLineAsync("No matching triaged tabs. Run `rig triage tabs refresh` to snapshot Chrome.".AsMemory(), ct).ConfigureAwait(false);
                return (int)ExitCode.Clean;
            }

            foreach (var tab in filtered)
            {
                var idle = tab.Selected && !tab.Minimized
                    ? "active"
                    : tab.IdleSource == "discarded"
                        ? "discarded"
                        : $"idle {TabTriageClassifier.FormatDuration(tab.IdleMinutes)}";
                await output.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{tab.Bucket,-15}] {idle,-12} {TabRank.FormatSize(tab.MemoryMb),7} {tab.Title} — {tab.Reason}").AsMemory(), ct).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        }
        catch (Exception ex) when (IsHandled(ex, ct))
        {
            await error.WriteLineAsync($"Tab triage list failed: {ex.Message}".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(TriageCommand.TabsCommand.TabsPlanCommand command, CliContext context)
    {
        var ct = context.CancellationToken;
        if (command.IdleMinutes < 0)
        {
            await error.WriteLineAsync("--idle-minutes must be 0 or greater.".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var service = CreateService(command.Database, command.Vault);
            var document = await service.PlanAsync(
                new TabTriageOptions(command.Profile, !command.NoGitHub, command.IdleMinutes, command.IncludeStaleReview),
                proposeVault: command.ProposeVault,
                actionableOnly: command.ActionableOnly,
                cancellationToken: ct).ConfigureAwait(false);
            var json = TabTriagePlanCodec.Serialize(document);

            if (!string.IsNullOrWhiteSpace(command.OutputPath))
            {
                var full = Path.GetFullPath(command.OutputPath);
                var parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(parent))
                {
                    _ = Directory.CreateDirectory(parent);
                }

                await File.WriteAllTextAsync(full, json + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);
            }

            if (command.Json)
            {
                await output.WriteLineAsync(json.AsMemory(), ct).ConfigureAwait(false);
                return (int)ExitCode.Clean;
            }

            var closes = document.Actions.Count(a => TabPlanActions.ClosesTab(a.Action));
            var vaults = document.Actions.Count(a => TabPlanActions.QueuesForVault(a.Action));
            var reviews = document.Actions.Count(a => a.Action == TabPlanActions.Review);
            var where = string.IsNullOrWhiteSpace(command.OutputPath) ? string.Empty : $" -> {command.OutputPath}";
            await output.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"Planned {document.Actions.Count} tabs ({closes} close, {vaults} vault_queue, {reviews} review){where}").AsMemory(), ct).ConfigureAwait(false);
            foreach (var entry in document.Actions.Where(a => TabPlanActions.IsExecutable(a.Action)))
            {
                var extra = !string.IsNullOrWhiteSpace(entry.SuggestedFolder) ? $" [{entry.SuggestedFolder}]" : string.Empty;
                await output.WriteLineAsync($"  [{entry.Action,-21}] {entry.Title}{extra} — {entry.Reason}".AsMemory(), ct).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(command.OutputPath))
            {
                await output.WriteLineAsync("Pass --json or --output <path> to emit the full structured plan for editing and `rig triage tabs apply`.".AsMemory(), ct).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        }
        catch (Exception ex) when (IsHandled(ex, ct))
        {
            await error.WriteLineAsync($"Tab triage plan failed: {ex.Message}".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(TriageCommand.TabsCommand.TabsApplyCommand command, CliContext context)
    {
        var ct = context.CancellationToken;
        TabTriagePlanDocument document;
        try
        {
            string raw;
            var sourcePath = string.IsNullOrWhiteSpace(command.PlanPath) ? "-" : command.PlanPath;
            if (sourcePath == "-")
            {
                var reader = host.Tabs?.Input ?? Console.In;
                raw = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
            else
            {
                if (!File.Exists(sourcePath))
                {
                    await error.WriteLineAsync($"Plan file not found: {sourcePath}".AsMemory(), ct).ConfigureAwait(false);
                    return (int)ExitCode.Error;
                }

                raw = await File.ReadAllTextAsync(sourcePath, ct).ConfigureAwait(false);
            }

            document = TabTriagePlanCodec.Parse(raw);
        }
        catch (ArgumentException ex)
        {
            await error.WriteLineAsync($"Invalid tab triage plan: {ex.Message}".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"Could not read plan: {ex.Message}".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var service = CreateService(command.Database, command.Vault);
            var result = await service.ApplyPlanAsync(
                document,
                dryRun: command.DryRun,
                forceProtected: command.ForceProtected,
                exportPath: command.ExportPath,
                cancellationToken: ct).ConfigureAwait(false);

            if (command.Json)
            {
                await output.WriteLineAsync(TabTriagePlanCodec.SerializeResult(result).AsMemory(), ct).ConfigureAwait(false);
                return result.HasProblems ? (int)ExitCode.Drift : (int)ExitCode.Clean;
            }

            foreach (var outcome in result.Outcomes)
            {
                var label = string.IsNullOrWhiteSpace(outcome.Title) ? outcome.Target : outcome.Title;
                var folder = !string.IsNullOrWhiteSpace(outcome.SuggestedFolder) ? $" [{outcome.SuggestedFolder}]" : string.Empty;
                await output.WriteLineAsync($"  [{outcome.Status,-24}] {label}{folder} — {outcome.Detail}".AsMemory(), ct).ConfigureAwait(false);
            }

            var prefix = result.DryRun ? "Dry run: " : string.Empty;
            await output.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"{prefix}closed {result.Closed}, already_closed {result.AlreadyClosed}, vault_queued {result.VaultQueued}, updated {result.Updated}, skipped {result.Skipped}, refused {result.Refused}, failed {result.Failed}.").AsMemory(), ct).ConfigureAwait(false);
            if (result.FeedPath is not null)
            {
                var verb = result.DryRun ? "Would publish" : "Published";
                await output.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{verb} {result.LedgerRows} vault candidate(s) to {result.FeedPath}").AsMemory(), ct).ConfigureAwait(false);
            }

            return result.HasProblems ? (int)ExitCode.Drift : (int)ExitCode.Clean;
        }
        catch (Exception ex) when (IsHandled(ex, ct))
        {
            await error.WriteLineAsync($"Tab triage apply failed: {ex.Message}".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(TriageCommand.TabsCommand.TabsRulesCommand command, CliContext context)
    {
        var ct = context.CancellationToken;
        if (command.MinEvidence < 1)
        {
            await error.WriteLineAsync("--min-evidence must be 1 or greater.".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var service = CreateService(command.Database, vaultOverride: null);
            var activeRules = !string.IsNullOrWhiteSpace(command.ConfigPath) && File.Exists(command.ConfigPath)
                ? TabTriageRules.Load(command.ConfigPath)
                : host.Tabs?.ReadRules?.Invoke() ?? TabTriageRules.Packaged();

            var computeSuggestions = command.Suggest || command.Apply;
            var suggestions = computeSuggestions
                ? service.SuggestRules(command.MinEvidence, activeRules)
                : [];

            string? writtenPath = null;
            var appliedCount = 0;
            if (command.Apply && suggestions.Count > 0)
            {
                var destination = !string.IsNullOrWhiteSpace(command.ConfigPath)
                    ? command.ConfigPath
                    : host.Tabs?.DefaultRulesPath;
                if (string.IsNullOrWhiteSpace(destination))
                {
                    await error.WriteLineAsync("No rules config path configured; pass --config <path> with --apply.".AsMemory(), ct).ConfigureAwait(false);
                    return (int)ExitCode.Error;
                }

                var additions = suggestions.Select(s => new TabTriageRule(
                    s.Pattern,
                    s.ProposedDisposition,
                    Reason: $"Learned: {s.Evidence}"));
                activeRules = activeRules.Merge(additions);
                activeRules.Save(destination);
                writtenPath = destination;
                appliedCount = suggestions.Count;
            }

            if (command.Json)
            {
                var node = new JsonObject
                {
                    ["stale_idle_minutes"] = activeRules.StaleIdleMinutes,
                    ["keep_single_per_profile"] = new JsonArray([.. activeRules.KeepSinglePerProfile.Select(h => (JsonNode)h)]),
                    ["rules"] = new JsonArray([.. activeRules.Rules.Select(r => (JsonNode)new JsonObject
                    {
                        ["pattern"] = r.Pattern,
                        ["disposition"] = r.Disposition,
                        ["max_idle_minutes"] = r.MaxIdleMinutes,
                        ["reason"] = r.Reason,
                    })]),
                    ["suggestions"] = new JsonArray([.. suggestions.Select(s => (JsonNode)new JsonObject
                    {
                        ["pattern"] = s.Pattern,
                        ["proposed_disposition"] = s.ProposedDisposition,
                        ["current_disposition"] = s.CurrentDisposition,
                        ["supporting_count"] = s.SupportingCount,
                        ["evidence"] = s.Evidence,
                    })]),
                    ["applied_count"] = appliedCount,
                    ["written_path"] = writtenPath,
                };
                await output.WriteLineAsync(JsonOutput.Format(node, keepNonAscii: true).AsMemory(), ct).ConfigureAwait(false);
                return (int)ExitCode.Clean;
            }

            await output.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"Tab triage rules: {activeRules.Rules.Count} rule(s), {activeRules.KeepSinglePerProfile.Count} single-keep host(s), stale threshold {activeRules.StaleIdleMinutes}m.").AsMemory(), ct).ConfigureAwait(false);
            foreach (var suggestion in suggestions)
            {
                var change = suggestion.CurrentDisposition is null
                    ? suggestion.ProposedDisposition
                    : $"{suggestion.CurrentDisposition} -> {suggestion.ProposedDisposition}";
                await output.WriteLineAsync($"  [suggest] {suggestion.Pattern} => {change} ({suggestion.Evidence})".AsMemory(), ct).ConfigureAwait(false);
            }

            if (writtenPath is not null)
            {
                await output.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Applied {appliedCount} rule update(s) to {writtenPath}").AsMemory(), ct).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        }
        catch (Exception ex) when (IsHandled(ex, ct))
        {
            await error.WriteLineAsync($"Tab triage rules failed: {ex.Message}".AsMemory(), ct).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }
    }

    private TabTriageService CreateService(string? dbOverride, string? vaultOverride)
    {
        var db = dbOverride ?? host.Database;
        var tabs = host.Tabs ?? new TabTriageHost(
            OpenChrome: null,
            GitHub: null,
            ReadVault: _ => TabVaultContext.Empty,
            ReadVisits: (_, _) => new Dictionary<string, ChromeVisit>(StringComparer.Ordinal),
            ReadBookmarks: _ => new Dictionary<string, string>(StringComparer.Ordinal),
            LedgerPath: Path.Join(Path.GetDirectoryName(host.Queue) ?? Path.GetDirectoryName(db) ?? ".", "chrome-vault-candidates.tsv"));
        var clock = tabs.Clock ?? TimeProvider.System;
        var store = new TabTriageStore(db, clock);
        var ports = new TabTriagePorts(
            tabs.OpenChrome,
            tabs.GitHub,
            () => tabs.ReadVault(vaultOverride),
            tabs.ReadVisits,
            tabs.ReadBookmarks,
            tabs.LedgerPath,
            clock,
            tabs.FeedPath,
            tabs.ReadRules);
        return new TabTriageService(store, ports);
    }

    private static readonly Type[] HandledExceptionTypes =
    [
        typeof(IOException),
        typeof(InvalidOperationException),
        typeof(InvalidDataException),
        typeof(UnauthorizedAccessException),
        typeof(ArgumentException),
        typeof(FormatException),
        typeof(SqliteException),
        typeof(GhException),
        typeof(ChromeReadException),
        typeof(ChromeMacException),
    ];

    private static bool MatchesBucket(TriagedTab tab, string bucket) => bucket.Replace('-', '_') switch
    {
        "all" or "" => tab.OpenNow,
        "queued" or "vault_queued" => tab.Disposition == TabDispositions.VaultQueued,
        "recovered" => tab.Disposition == TabDispositions.Recovered,
        "closed" or "done" => !tab.OpenNow || tab.Disposition is TabDispositions.Closed or TabDispositions.Dropped or TabDispositions.Recovered,
        "auto_close" => tab.OpenNow && tab.Bucket == TabBuckets.AutoClose,
        "vault" or "vault_candidate" => tab.OpenNow && tab.Bucket == TabBuckets.VaultCandidate,
        "review" => tab.OpenNow && tab.Bucket == TabBuckets.Review,
        "protected" => tab.OpenNow && tab.Bucket == TabBuckets.Protected,
        var other => tab.OpenNow && tab.Bucket.Equals(other, StringComparison.OrdinalIgnoreCase),
    };

    private static bool IsHandled(Exception ex, CancellationToken ct) =>
        ex is OperationCanceledException
            ? !ct.IsCancellationRequested
            : HandledExceptionTypes.Any(type => type.IsInstanceOfType(ex));

    private static JsonObject SnapshotJson(TabTriageSnapshot snapshot, TabTriageService service) => new()
    {
        ["last_refreshed_at"] = snapshot.LastRefreshedAt,
        ["feed_path"] = service.FeedPath,
        ["ledger_path"] = service.LedgerPath,
        ["summary"] = SummaryJson(snapshot.Summary),
        ["tabs"] = new JsonArray([.. snapshot.Tabs.Select(tab => (JsonNode)TabJson(tab))]),
    };

    private static JsonObject SummaryJson(TabTriageSummary summary) => new()
    {
        ["open_tabs"] = summary.OpenTabs,
        ["auto_close_count"] = summary.AutoCloseCount,
        ["vault_candidate_count"] = summary.VaultCandidateCount,
        ["review_count"] = summary.ReviewCount,
        ["protected_count"] = summary.ProtectedCount,
        ["vault_queued_count"] = summary.VaultQueuedCount,
        ["idle_count"] = summary.IdleCount,
        ["discarded_count"] = summary.DiscardedCount,
        ["total_memory_mb"] = summary.TotalMemoryMb,
        ["auto_close_memory_mb"] = summary.AutoCloseMemoryMb,
    };

    private static JsonObject TabJson(TriagedTab tab) => new()
    {
        ["tab_key"] = tab.TabKey,
        ["profile"] = tab.Profile,
        ["window_handle"] = tab.WindowHandle,
        ["window_number"] = tab.WindowNumber,
        ["tab_index"] = tab.TabIndex,
        ["url"] = tab.Url,
        ["normalized_url"] = tab.NormalizedUrl,
        ["title"] = tab.Title,
        ["tab_group"] = tab.TabGroup,
        ["pinned"] = tab.Pinned,
        ["audible"] = tab.Audible,
        ["loaded"] = tab.Loaded,
        ["selected"] = tab.Selected,
        ["minimized"] = tab.Minimized,
        ["memory_mb"] = tab.MemoryMb,
        ["open_now"] = tab.OpenNow,
        ["category"] = tab.Category,
        ["bucket"] = tab.Bucket,
        ["disposition"] = tab.Disposition,
        ["reason"] = tab.Reason,
        ["vault_note"] = tab.VaultNote,
        ["bookmark_folder"] = tab.BookmarkFolder,
        ["starred"] = tab.Starred,
        ["suggested_folder"] = tab.SuggestedFolder,
        ["idle_minutes"] = tab.IdleMinutes,
        ["open_minutes"] = tab.OpenMinutes,
        ["idle_source"] = tab.IdleSource,
        ["score"] = tab.Score,
        ["signals"] = new JsonArray([.. tab.Signals.Select(s => (JsonNode)s)]),
    };
}
