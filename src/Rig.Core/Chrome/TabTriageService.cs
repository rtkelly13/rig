using Rig.Core.GitHub;
using Rig.Core.Processes;
using Rig.Core.Text;

namespace Rig.Core.Chrome;

/// <summary>Options controlling a Chrome tab triage classification or clean run.</summary>
/// <param name="Profile">Optional Chrome profile directory or display name filter.</param>
/// <param name="GitHub">Whether to query GitHub for live PR states (merged/closed/stack/queue).</param>
/// <param name="IdleMinutes">Minimum idle minutes before recoverable tabs auto-close (default 60).</param>
/// <param name="IncludeStaleReview">When true, also auto-close non-vault review tabs idle at least <paramref name="IdleMinutes"/>.</param>
public sealed record TabTriageOptions(
    string? Profile = null,
    bool GitHub = true,
    int IdleMinutes = 60,
    bool IncludeStaleReview = false);

/// <summary>Result of executing a tab clean pass (dry-run or applied).</summary>
/// <param name="Plan">The classification and auto-close plan.</param>
/// <param name="Applied">Whether closes were executed in Chrome.</param>
/// <param name="Outcomes">Per-tab close results (empty on dry-run).</param>
public sealed record TabCleanResult(
    TabTriagePlan Plan,
    bool Applied,
    IReadOnlyList<AppliedClose> Outcomes)
{
    /// <summary>Number of tabs confirmed closed.</summary>
    public int ClosedCount => Outcomes.Count(outcome => outcome.Closed);

    /// <summary>Number of planned closes that were refused or failed.</summary>
    public int FailedCount => Outcomes.Count(outcome => !outcome.Closed);
}

/// <summary>Result of applying a user triage action (close, keep, snooze, vault_queue, drop) to one or more tabs.</summary>
/// <param name="Snapshot">Updated persisted snapshot.</param>
/// <param name="UpdatedCount">Tabs whose triage decision was updated.</param>
/// <param name="ClosedCount">Tabs closed in Chrome as part of this action.</param>
/// <param name="CloseErrors">Any per-tab Chrome close refusals or failures.</param>
/// <param name="LedgerPath">Path written when the vault candidate ledger was updated, or null.</param>
/// <param name="LedgerRowCount">Number of unique URLs in the written ledger.</param>
public sealed record TabActionResult(
    TabTriageSnapshot Snapshot,
    int UpdatedCount,
    int ClosedCount,
    IReadOnlyList<string> CloseErrors,
    string? LedgerPath,
    int LedgerRowCount);

/// <summary>External ports <see cref="TabTriageService"/> needs from its host.</summary>
/// <param name="OpenChrome">Opens a live Chrome session; null where Chrome automation is unavailable.</param>
/// <param name="GitHub">GitHub CLI/GraphQL adapter for resolving PR states; null skips GitHub lookups.</param>
/// <param name="ReadVault">Reads saved URLs and GitHub stars from the Obsidian vault.</param>
/// <param name="ReadVisits">Reads Chrome History visits for a profile directory and set of URLs.</param>
/// <param name="ReadBookmarks">Reads Chrome Bookmarks for a profile directory.</param>
/// <param name="LedgerPath">Default path for the <c>vault-triage</c>-compatible TSV capture ledger.</param>
/// <param name="Clock">Clock for timestamps; defaults to <see cref="TimeProvider.System"/>.</param>
public sealed record TabTriagePorts(
    Func<ChromeSession>? OpenChrome,
    IGitHubApi? GitHub,
    Func<TabVaultContext> ReadVault,
    Func<string, IEnumerable<string>, IReadOnlyDictionary<string, ChromeVisit>> ReadVisits,
    Func<string, IReadOnlyDictionary<string, string>> ReadBookmarks,
    string LedgerPath,
    TimeProvider? Clock = null);

/// <summary>
/// Coordinates Chrome tab triage across live Chrome windows, Chrome History/Bookmarks, GitHub PR resolution,
/// Obsidian vault deduplication, SQLite persistence, and <c>vault-triage</c> TSV ledger export.
/// </summary>
public sealed class TabTriageService(TabTriageStore store, TabTriagePorts ports)
{
    private readonly TimeProvider _clock = ports.Clock ?? TimeProvider.System;

    /// <summary>Whether live Chrome reading and closing are available on this host.</summary>
    public bool ChromeAvailable => ports.OpenChrome is not null;

    /// <summary>Default TSV export path for queued Obsidian vault links.</summary>
    public string LedgerPath => ports.LedgerPath;

    /// <summary>Reads the latest persisted snapshot without touching Chrome.</summary>
    public TabTriageSnapshot ReadSnapshot(int idleThresholdMinutes = 60) => store.ReadSnapshot(idleThresholdMinutes);

    /// <summary>
    /// Reads live Chrome windows, classifies every tab, persists the updated snapshot and observation timestamps to
    /// <c>rig.db</c>, and returns the resulting snapshot.
    /// </summary>
    public async Task<TabTriageSnapshot> RefreshAsync(TabTriageOptions? options = null, CancellationToken cancellationToken = default)
    {
        var opts = options ?? new TabTriageOptions();
        var (plan, _, _, now) = await BuildPlanAsync(opts, forApply: false, cancellationToken).ConfigureAwait(false);
        store.SaveSnapshot(plan.Tabs, now, opts.Profile);
        return store.ReadSnapshot(opts.IdleMinutes);
    }

    /// <summary>
    /// Plans (and when <paramref name="apply"/> is true, executes) the easy/recoverable auto-close pass.
    /// Dry-runs never mutate Chrome or <c>rig.db</c>.
    /// </summary>
    public async Task<TabCleanResult> CleanAsync(
        TabTriageOptions? options = null,
        bool apply = false,
        IReadOnlySet<string>? onlyTabKeys = null,
        CancellationToken cancellationToken = default)
    {
        var opts = options ?? new TabTriageOptions();
        var (plan, windows, session, now) = await BuildPlanAsync(opts, forApply: apply, cancellationToken).ConfigureAwait(false);

        var closesToRun = onlyTabKeys is { Count: > 0 }
            ? plan.AutoCloses.Where(close => onlyTabKeys.Contains(close.Item.TabKey)).ToList()
            : [.. plan.AutoCloses];

        var filteredPlan = onlyTabKeys is { Count: > 0 }
            ? new TabTriagePlan(plan.Tabs, closesToRun, plan.Summary)
            : plan;

        if (!apply)
        {
            return new TabCleanResult(filteredPlan, Applied: false, []);
        }

        // Persist the snapshot first so closed tabs have durable rows before events attach.
        store.SaveSnapshot(plan.Tabs, now, opts.Profile);

        if (closesToRun.Count == 0)
        {
            return new TabCleanResult(filteredPlan, Applied: true, []);
        }

        var outcomes = ExecuteCloses(session, windows, [filteredPlan]);
        foreach (var outcome in outcomes.Where(item => item.Closed))
        {
            if (outcome.Planned is TabTriageClose close)
            {
                _ = store.RecordAction(close.Item.TabKey, TabDispositions.Closed, close.Reason, markClosed: true);
            }
        }

        return new TabCleanResult(filteredPlan, Applied: true, outcomes);
    }

    /// <summary>
    /// Builds a read-only, versioned <see cref="TabTriagePlanDocument"/> over live Chrome tabs without mutating
    /// Chrome or <c>rig.db</c>. Designed for human review, piping, or agent editing before <see cref="ApplyPlanAsync"/>.
    /// </summary>
    public async Task<TabTriagePlanDocument> PlanAsync(
        TabTriageOptions? options = null,
        bool proposeVault = false,
        bool actionableOnly = false,
        CancellationToken cancellationToken = default)
    {
        var opts = options ?? new TabTriageOptions();
        var (plan, _, _, now) = await BuildPlanAsync(opts, forApply: false, cancellationToken).ConfigureAwait(false);
        return TabTriagePlanCodec.FromClassified(plan, now, opts.IdleMinutes, proposeVault, actionableOnly);
    }

    /// <summary>
    /// Validates and executes (or with <paramref name="dryRun"/>, previews) a structured <see cref="TabTriagePlanDocument"/>.
    /// Matches entries against live Chrome tabs by <c>tab_key</c>, <c>window_handle+runtime_id</c>, or normalized <c>url</c>,
    /// refuses protected tabs unless <paramref name="forceProtected"/> is set, batches Chrome closes safely, persists
    /// decisions to <c>rig.db</c>, and updates the <c>vault-triage</c> TSV ledger when any tab is queued for Obsidian.
    /// </summary>
    public async Task<TabPlanApplyResult> ApplyPlanAsync(
        TabTriagePlanDocument document,
        bool dryRun = false,
        bool forceProtected = false,
        string? exportPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var executable = document.Actions.Where(entry => TabPlanActions.IsExecutable(TabPlanActions.Normalize(entry.Action))).ToList();
        var skippedCount = document.Actions.Count - executable.Count;

        if (executable.Count == 0)
        {
            return new TabPlanApplyResult(dryRun, document.Actions.Count, 0, 0, 0, 0, skippedCount, 0, 0, null, 0, []);
        }

        // Snapshot live Chrome if available so matching, protection checks, and closing all see the current state.
        ChromeSession? session = null;
        IReadOnlyList<ChromeWindow> windows = [];
        IReadOnlyList<TriagedTab> liveTabs = [];
        var now = _clock.GetUtcNow();
        if (ports.OpenChrome is not null)
        {
            var built = await BuildPlanAsync(
                new TabTriageOptions(GitHub: false, IdleMinutes: document.IdleMinutes ?? 60),
                forApply: !dryRun,
                cancellationToken).ConfigureAwait(false);
            liveTabs = built.Plan.Tabs;
            windows = built.Windows;
            session = built.Session;
            now = built.Now;
            if (!dryRun)
            {
                store.SaveSnapshot(liveTabs, now);
            }
        }

        var storedSnapshot = store.ReadSnapshot(document.IdleMinutes ?? 60);
        var outcomes = new List<TabPlanApplyOutcome>(executable.Count);
        var plannedCloses = new List<(TabPlanEntry Entry, TriagedTab LiveTab)>();
        var nonCloseUpdates = new List<(TabPlanEntry Entry, TriagedTab? Tab, string Action)>();
        var vaultEntries = new List<TriagedTab>();

        var closedCount = 0;
        var alreadyClosedCount = 0;
        var vaultQueuedCount = 0;
        var updatedCount = 0;
        var refusedCount = 0;
        var failedCount = 0;

        foreach (var entry in executable)
        {
            var action = TabPlanActions.Normalize(entry.Action);
            var target = !string.IsNullOrWhiteSpace(entry.TabKey) ? entry.TabKey! : entry.Url ?? "(unknown)";
            var matchedLive = MatchPlanEntry(entry, liveTabs);
            var matchedStored = matchedLive ?? MatchPlanEntry(entry, storedSnapshot.Tabs);
            var folder = !string.IsNullOrWhiteSpace(entry.SuggestedFolder)
                ? entry.SuggestedFolder.Trim()
                : matchedStored?.SuggestedFolder;
            var noteText = !string.IsNullOrWhiteSpace(entry.Note)
                ? entry.Note.Trim()
                : entry.Reason ?? string.Empty;

            if (TabPlanActions.ClosesTab(action))
            {
                if (ports.OpenChrome is null)
                {
                    failedCount++;
                    outcomes.Add(new TabPlanApplyOutcome(target, matchedStored?.TabKey, entry.Url ?? matchedStored?.Url, entry.Title ?? matchedStored?.Title, action, "failed", "Chrome automation is unavailable on this host.", folder));
                    continue;
                }

                if (matchedLive is null)
                {
                    // Idempotent: already gone from Chrome. Still honor vault queueing if requested!
                    alreadyClosedCount++;
                    if (TabPlanActions.QueuesForVault(action))
                    {
                        vaultQueuedCount++;
                        var synthetic = BuildVaultRecord(entry, matchedStored, folder, noteText, now);
                        vaultEntries.Add(synthetic);
                        if (!dryRun && matchedStored is not null)
                        {
                            _ = store.RecordAction(matchedStored.TabKey, TabDispositions.VaultQueued, noteText, markClosed: true, suggestedFolder: folder);
                            updatedCount++;
                        }

                        outcomes.Add(new TabPlanApplyOutcome(target, matchedStored?.TabKey, synthetic.Url, synthetic.Title, action, dryRun ? "would_queue_already_closed" : "queued_already_closed", "Tab is already closed in Chrome; queued URL for Obsidian vault.", folder));
                    }
                    else
                    {
                        if (!dryRun && matchedStored is not null)
                        {
                            _ = store.RecordAction(matchedStored.TabKey, TabDispositions.Closed, noteText, markClosed: true);
                            updatedCount++;
                        }

                        outcomes.Add(new TabPlanApplyOutcome(target, matchedStored?.TabKey, entry.Url ?? matchedStored?.Url, entry.Title ?? matchedStored?.Title, action, "already_closed", "Tab is already closed in Chrome.", folder));
                    }

                    continue;
                }

                if (matchedLive.Bucket == TabBuckets.Protected && !forceProtected)
                {
                    refusedCount++;
                    outcomes.Add(new TabPlanApplyOutcome(target, matchedLive.TabKey, matchedLive.Url, matchedLive.Title, action, "refused", $"Protected tab ({matchedLive.Reason}); pass --force-protected to override.", folder));
                    continue;
                }

                if (dryRun)
                {
                    closedCount++;
                    if (TabPlanActions.QueuesForVault(action))
                    {
                        vaultQueuedCount++;
                    }

                    outcomes.Add(new TabPlanApplyOutcome(
                        target,
                        matchedLive.TabKey,
                        matchedLive.Url,
                        matchedLive.Title,
                        action,
                        TabPlanActions.QueuesForVault(action) ? "would_vault_queue_and_close" : "would_close",
                        noteText.Length > 0 ? noteText : matchedLive.Reason,
                        folder));
                }
                else
                {
                    plannedCloses.Add((entry, matchedLive));
                }

                continue;
            }

            // Non-closing decision (vault_queue, keep, snooze, drop, resume).
            if (TabPlanActions.QueuesForVault(action))
            {
                vaultQueuedCount++;
                var record = BuildVaultRecord(entry, matchedStored, folder, noteText, now);
                vaultEntries.Add(record);
                if (!dryRun && matchedStored is not null)
                {
                    if (store.RecordAction(matchedStored.TabKey, TabDispositions.VaultQueued, noteText, markClosed: false, suggestedFolder: folder))
                    {
                        updatedCount++;
                    }
                }

                outcomes.Add(new TabPlanApplyOutcome(target, matchedStored?.TabKey, record.Url, record.Title, action, dryRun ? "would_vault_queue" : "vault_queued", noteText.Length > 0 ? noteText : "Queued for Obsidian vault.", folder));
                continue;
            }

            if (matchedStored is null)
            {
                failedCount++;
                outcomes.Add(new TabPlanApplyOutcome(target, entry.TabKey, entry.Url, entry.Title, action, "not_found", "Tab not found in live Chrome or triage database.", folder));
                continue;
            }

            nonCloseUpdates.Add((entry, matchedStored, action));
            if (dryRun)
            {
                updatedCount++;
                outcomes.Add(new TabPlanApplyOutcome(target, matchedStored.TabKey, matchedStored.Url, matchedStored.Title, action, $"would_{action}", noteText.Length > 0 ? noteText : $"Would mark as {action}.", folder));
            }
        }

        if (!dryRun)
        {
            if (plannedCloses.Count > 0 && session is not null)
            {
                var closeItems = plannedCloses
                    .Select(pair => new TabTriageClose(pair.LiveTab, !string.IsNullOrWhiteSpace(pair.Entry.Note) ? pair.Entry.Note! : pair.Entry.Reason ?? "Closed by plan"))
                    .ToList();
                var miniPlan = new TabTriagePlan([], closeItems, TabTriageClassifier.Summarise([]));
                var applied = ExecuteCloses(session, windows, [miniPlan]);

                for (var index = 0; index < plannedCloses.Count; index++)
                {
                    var (entry, live) = plannedCloses[index];
                    var appliedClose = applied[index];
                    var action = TabPlanActions.Normalize(entry.Action);
                    var target = !string.IsNullOrWhiteSpace(entry.TabKey) ? entry.TabKey! : entry.Url ?? live.TabKey;
                    var folder = !string.IsNullOrWhiteSpace(entry.SuggestedFolder) ? entry.SuggestedFolder.Trim() : live.SuggestedFolder;
                    var noteText = !string.IsNullOrWhiteSpace(entry.Note) ? entry.Note.Trim() : entry.Reason ?? string.Empty;

                    if (TabPlanActions.QueuesForVault(action))
                    {
                        vaultQueuedCount++;
                        vaultEntries.Add(BuildVaultRecord(entry, live, folder, noteText, now));
                        _ = store.RecordAction(live.TabKey, TabDispositions.VaultQueued, noteText, markClosed: appliedClose.Closed, suggestedFolder: folder);
                        updatedCount++;
                    }
                    else if (appliedClose.Closed)
                    {
                        _ = store.RecordAction(live.TabKey, TabDispositions.Closed, noteText, markClosed: true);
                        updatedCount++;
                    }

                    if (appliedClose.Closed)
                    {
                        closedCount++;
                        outcomes.Add(new TabPlanApplyOutcome(
                            target,
                            live.TabKey,
                            live.Url,
                            live.Title,
                            action,
                            TabPlanActions.QueuesForVault(action) ? "vault_queued_and_closed" : "closed",
                            appliedClose.Detail,
                            folder));
                    }
                    else
                    {
                        failedCount++;
                        outcomes.Add(new TabPlanApplyOutcome(
                            target,
                            live.TabKey,
                            live.Url,
                            live.Title,
                            action,
                            "failed",
                            appliedClose.Detail,
                            folder));
                    }
                }
            }

            foreach (var (entry, stored, action) in nonCloseUpdates)
            {
                var target = !string.IsNullOrWhiteSpace(entry.TabKey) ? entry.TabKey! : entry.Url ?? stored!.TabKey;
                var folder = !string.IsNullOrWhiteSpace(entry.SuggestedFolder) ? entry.SuggestedFolder.Trim() : stored!.SuggestedFolder;
                var noteText = !string.IsNullOrWhiteSpace(entry.Note) ? entry.Note.Trim() : entry.Reason ?? string.Empty;
                if (store.RecordAction(stored!.TabKey, action, noteText, markClosed: false, suggestedFolder: folder))
                {
                    updatedCount++;
                    outcomes.Add(new TabPlanApplyOutcome(target, stored.TabKey, stored.Url, stored.Title, action, action, noteText.Length > 0 ? noteText : $"Marked as {action}.", folder));
                }
                else
                {
                    failedCount++;
                    outcomes.Add(new TabPlanApplyOutcome(target, stored.TabKey, stored.Url, stored.Title, action, "failed", "Failed to record decision.", folder));
                }
            }
        }

        string? ledgerPath = null;
        var ledgerRows = 0;
        if (!dryRun && vaultEntries.Count > 0)
        {
            var refreshed = store.ReadSnapshot();
            var combined = vaultEntries
                .Concat(refreshed.Tabs.Where(tab => tab.Disposition == TabDispositions.VaultQueued))
                .ToList();
            var destination = string.IsNullOrWhiteSpace(exportPath) ? ports.LedgerPath : exportPath;
            ledgerRows = TabTriageLedger.WriteTsv(destination, combined, now);
            ledgerPath = destination;
        }
        else if (dryRun && vaultQueuedCount > 0)
        {
            ledgerPath = string.IsNullOrWhiteSpace(exportPath) ? ports.LedgerPath : exportPath;
            ledgerRows = vaultQueuedCount;
        }

        return new TabPlanApplyResult(
            DryRun: dryRun,
            TotalActions: document.Actions.Count,
            Closed: closedCount,
            AlreadyClosed: alreadyClosedCount,
            VaultQueued: vaultQueuedCount,
            Updated: updatedCount,
            Skipped: skippedCount,
            Refused: refusedCount,
            Failed: failedCount,
            LedgerPath: ledgerPath,
            LedgerRows: ledgerRows,
            Outcomes: outcomes);
    }

    /// <summary>
    /// Applies a triage decision (<c>close</c>, <c>keep</c>, <c>snooze</c>, <c>vault_queue</c>,
    /// <c>vault_queue_and_close</c>, <c>drop</c>, <c>resume</c>) to the selected <paramref name="tabKeys"/>.
    /// </summary>
    public TabActionResult ApplyAction(IReadOnlyList<string> tabKeys, string action, string note = "")
    {
        ArgumentNullException.ThrowIfNull(tabKeys);
        ArgumentException.ThrowIfNullOrEmpty(action);

        var keys = tabKeys.Where(key => !string.IsNullOrWhiteSpace(key)).Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0)
        {
            throw new ArgumentException("Select at least one tab.", nameof(tabKeys));
        }

        var normalizedAction = action.Trim().ToLowerInvariant();
        var wantsClose = normalizedAction is "close" or "vault_queue_and_close";
        var wantsVault = normalizedAction is "vault_queue" or "vault_queue_and_close";

        var snapshot = store.ReadSnapshot();
        var byKey = snapshot.Tabs.ToDictionary(tab => tab.TabKey, StringComparer.Ordinal);
        var closeErrors = new List<string>();
        var closedKeys = new HashSet<string>(StringComparer.Ordinal);

        if (wantsClose)
        {
            if (ports.OpenChrome is null)
            {
                closeErrors.Add("Chrome automation is unavailable on this host.");
            }
            else
            {
                var session = ports.OpenChrome();
                var windows = session.ReadWindows();
                var closes = new List<TabTriageClose>();
                foreach (var key in keys)
                {
                    if (!byKey.TryGetValue(key, out var stored))
                    {
                        closeErrors.Add($"Unknown tab: {key}");
                        continue;
                    }

                    var live = FindLiveTab(windows, stored);
                    if (live is null)
                    {
                        // Tab is already gone from Chrome; mark it closed cleanly.
                        closedKeys.Add(key);
                        continue;
                    }

                    closes.Add(new TabTriageClose(stored with { LiveTab = live }, wantsVault ? "Queued for vault and closed" : "Closed via triage"));
                }

                if (closes.Count > 0)
                {
                    var miniPlan = new TabTriagePlan([], closes, TabTriageClassifier.Summarise([]));
                    var outcomes = ExecuteCloses(session, windows, [miniPlan]);
                    foreach (var outcome in outcomes)
                    {
                        var tabKey = ((TabTriageClose)outcome.Planned).Item.TabKey;
                        if (outcome.Closed)
                        {
                            closedKeys.Add(tabKey);
                        }
                        else
                        {
                            closeErrors.Add($"{((TabTriageClose)outcome.Planned).Item.Title}: {outcome.Detail}");
                        }
                    }
                }
            }
        }

        var updated = 0;
        foreach (var key in keys)
        {
            if (!byKey.ContainsKey(key))
            {
                continue;
            }

            if (normalizedAction == "close")
            {
                if (closedKeys.Contains(key) && store.RecordAction(key, TabDispositions.Closed, note, markClosed: true))
                {
                    updated++;
                }
            }
            else if (normalizedAction == "vault_queue_and_close")
            {
                if (store.RecordAction(key, TabDispositions.VaultQueued, note, markClosed: closedKeys.Contains(key)))
                {
                    updated++;
                }
            }
            else if (store.RecordAction(key, normalizedAction, note, markClosed: false))
            {
                updated++;
            }
        }

        var after = store.ReadSnapshot();
        string? ledgerPath = null;
        var ledgerRows = 0;
        if (wantsVault)
        {
            (ledgerPath, ledgerRows) = ExportVaultLedger(after.Tabs, queuedOnly: true);
        }

        return new TabActionResult(after, updated, closedKeys.Count, closeErrors, ledgerPath, ledgerRows);
    }

    /// <summary>Exports queued (or all candidate) vault tabs to a <c>vault-triage</c>-compatible TSV ledger.</summary>
    public (string Path, int RowCount) ExportVaultLedger(
        IEnumerable<TriagedTab>? tabs = null,
        bool queuedOnly = false,
        string? outputPath = null)
    {
        var source = tabs ?? store.ReadSnapshot().Tabs;
        var selected = queuedOnly
            ? source.Where(tab => tab.Disposition == TabDispositions.VaultQueued)
            : source.Where(tab => tab.Disposition == TabDispositions.VaultQueued
                || (tab.OpenNow && tab.Bucket == TabBuckets.VaultCandidate && tab.Disposition != TabDispositions.Dropped));
        var destination = string.IsNullOrWhiteSpace(outputPath) ? ports.LedgerPath : outputPath;
        var rows = TabTriageLedger.WriteTsv(destination, selected, _clock.GetUtcNow());
        return (destination, rows);
    }

    private async Task<(TabTriagePlan Plan, IReadOnlyList<ChromeWindow> Windows, ChromeSession Session, DateTimeOffset Now)> BuildPlanAsync(
        TabTriageOptions options,
        bool forApply,
        CancellationToken cancellationToken)
    {
        if (ports.OpenChrome is null)
        {
            throw new InvalidOperationException("Chrome tab automation is not available on this platform.");
        }

        var now = _clock.GetUtcNow();
        var session = ports.OpenChrome();
        var allWindows = (forApply ? session.ReadWindows : session.ReadForPlan)();
        var windows = ChromeReads.FilterProfile(allWindows, options.Profile);

        var resolution = options.GitHub && ports.GitHub is not null
            ? await PrResolver.ResolveAsync(
                ports.GitHub,
                PrPrune.PrTabs(windows).Select(item => item.Pr).Distinct(),
                cancellationToken: cancellationToken).ConfigureAwait(false)
            : Resolution.Empty;

        var visitsByProfile = new Dictionary<string, IReadOnlyDictionary<string, ChromeVisit>>(StringComparer.Ordinal);
        var bookmarksByProfile = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var group in windows.GroupBy(window => window.ProfileDir ?? string.Empty, StringComparer.Ordinal))
        {
            if (string.IsNullOrEmpty(group.Key))
            {
                continue;
            }

            var urls = group.SelectMany(window => window.Tabs)
                .Select(tab => tab.Url?.OriginalString)
                .Where(url => !string.IsNullOrWhiteSpace(url))
                .Cast<string>()
                .Distinct(StringComparer.Ordinal)
                .ToList();
            visitsByProfile[group.Key] = ports.ReadVisits(group.Key, urls);
            bookmarksByProfile[group.Key] = ports.ReadBookmarks(group.Key);
        }

        var vault = ports.ReadVault();
        var tracked = store.ReadTrackedGitHubUrls();
        var prior = store.ReadPriorStates();

        var context = new TabTriageContext(
            Now: now,
            IdleMinutesThreshold: Math.Max(0, options.IdleMinutes),
            IncludeStaleReview: options.IncludeStaleReview,
            Vault: vault,
            TrackedGitHubUrls: tracked,
            VisitsByProfile: visitsByProfile,
            BookmarksByProfile: bookmarksByProfile,
            PriorByKey: prior);

        var plan = TabTriageClassifier.Classify(windows, resolution, context);
        return (plan, windows, session, now);
    }

    private static IReadOnlyList<AppliedClose> ExecuteCloses(
        ChromeSession session,
        IReadOnlyList<ChromeWindow> windows,
        IReadOnlyList<IClosePlan> plans)
    {
        var start = session.Desktops.Current();
        var order = ChromeWindow.ScreenOrder(windows, start).Select(window => window.Handle).ToList();
        try
        {
            return ClosePlans.Apply(plans, windows, session.Actions, order);
        }
        finally
        {
            session.Desktops.ReturnTo(start);
        }
    }

    private static ChromeTab? FindLiveTab(IReadOnlyList<ChromeWindow> windows, TriagedTab stored)
    {
        var allTabs = windows.SelectMany(window => window.Tabs).ToList();
        var byRuntime = allTabs.FirstOrDefault(tab =>
            tab.WindowHandle == stored.WindowHandle
            && string.Equals(tab.RuntimeId.ToString(), stored.RuntimeIdText, StringComparison.Ordinal));
        if (byRuntime is not null)
        {
            return byRuntime;
        }

        if (!string.IsNullOrEmpty(stored.Url))
        {
            var byUrl = allTabs.FirstOrDefault(tab =>
                string.Equals(tab.Url?.OriginalString, stored.Url, StringComparison.Ordinal)
                && string.Equals(tab.Title, stored.Title, StringComparison.Ordinal));
            if (byUrl is not null)
            {
                return byUrl;
            }
        }

        return null;
    }

    private static TriagedTab? MatchPlanEntry(TabPlanEntry entry, IReadOnlyList<TriagedTab> candidates)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(entry.TabKey))
        {
            var byKey = candidates.FirstOrDefault(tab => string.Equals(tab.TabKey, entry.TabKey.Trim(), StringComparison.Ordinal));
            if (byKey is not null)
            {
                return byKey;
            }
        }

        if (entry.WindowHandle is { } handle && !string.IsNullOrWhiteSpace(entry.RuntimeId))
        {
            var byRuntime = candidates.FirstOrDefault(tab =>
                tab.WindowHandle == handle
                && string.Equals(tab.RuntimeIdText, entry.RuntimeId.Trim(), StringComparison.Ordinal));
            if (byRuntime is not null)
            {
                return byRuntime;
            }
        }

        if (!string.IsNullOrWhiteSpace(entry.Url))
        {
            var raw = entry.Url.Trim();
            var normalized = UrlNormalization.TryNormalize(raw);
            var matches = candidates.Where(tab =>
                (string.IsNullOrWhiteSpace(entry.Profile) || tab.Profile.Equals(entry.Profile, StringComparison.OrdinalIgnoreCase))
                && (string.Equals(tab.Url, raw, StringComparison.Ordinal)
                    || (normalized.Length > 0 && string.Equals(tab.NormalizedUrl, normalized, StringComparison.Ordinal)))).ToList();
            if (matches.Count > 0)
            {
                return matches[0];
            }
        }

        return null;
    }

    private static TriagedTab BuildVaultRecord(
        TabPlanEntry entry,
        TriagedTab? matched,
        string? folder,
        string noteText,
        DateTimeOffset now)
    {
        var url = !string.IsNullOrWhiteSpace(entry.Url) ? entry.Url.Trim() : matched?.Url ?? string.Empty;
        var normalized = UrlNormalization.TryNormalize(url);
        var title = !string.IsNullOrWhiteSpace(entry.Title) ? entry.Title.Trim() : matched?.Title ?? url;
        var category = !string.IsNullOrWhiteSpace(entry.Category) ? entry.Category.Trim() : matched?.Category ?? "reference";
        var reason = noteText.Length > 0 ? noteText : matched?.Reason ?? "Queued by triage plan";
        var resolvedFolder = !string.IsNullOrWhiteSpace(folder)
            ? folder
            : matched?.SuggestedFolder ?? TabTriageClassifier.SuggestVaultFolder(title, Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null, category);

        if (matched is not null)
        {
            return matched with
            {
                Url = url,
                NormalizedUrl = normalized,
                Title = title,
                Category = category,
                Reason = reason,
                SuggestedFolder = resolvedFolder,
                Disposition = TabDispositions.VaultQueued,
            };
        }

        return new TriagedTab(
            TabKey: entry.TabKey ?? $"plan|{normalized}",
            LiveTab: null,
            Profile: entry.Profile ?? "plan",
            WindowHandle: entry.WindowHandle ?? 0,
            WindowNumber: 0,
            TabIndex: 0,
            RuntimeIdText: entry.RuntimeId ?? string.Empty,
            Url: url,
            NormalizedUrl: normalized,
            Title: title,
            TabGroup: string.Empty,
            Pinned: false,
            Audible: false,
            Loaded: false,
            Selected: false,
            Minimized: false,
            MemoryMb: 0,
            FirstSeenAt: now,
            LastSeenAt: now,
            LastActiveAt: null,
            LastLoadedAt: null,
            LastVisitAt: null,
            VisitCount: 0,
            OpenNow: false,
            Category: category,
            Bucket: TabBuckets.VaultCandidate,
            Disposition: TabDispositions.VaultQueued,
            Reason: reason,
            VaultNote: null,
            BookmarkFolder: null,
            Starred: entry.Starred ?? false,
            SuggestedFolder: resolvedFolder,
            IdleMinutes: 0,
            OpenMinutes: 0,
            IdleSource: "plan",
            Score: 0,
            Signals: []);
    }
}
