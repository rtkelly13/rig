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
/// <param name="LedgerPath">Path written when the TSV ledger was updated, or null.</param>
/// <param name="LedgerRowCount">Number of unique URLs in the written feed/ledger.</param>
/// <param name="FeedPath">Standard JSON feed path (<c>~/.rig/feeds/tab-triage.json</c>) when published, or null.</param>
public sealed record TabActionResult(
    TabTriageSnapshot Snapshot,
    int UpdatedCount,
    int ClosedCount,
    IReadOnlyList<string> CloseErrors,
    string? LedgerPath,
    int LedgerRowCount,
    string? FeedPath = null);

/// <summary>External ports <see cref="TabTriageService"/> needs from its host.</summary>
/// <param name="OpenChrome">Opens a live Chrome session; null where Chrome automation is unavailable.</param>
/// <param name="GitHub">GitHub CLI/GraphQL adapter for resolving PR states; null skips GitHub lookups.</param>
/// <param name="ReadVault">Reads saved URLs and GitHub stars from the Obsidian vault.</param>
/// <param name="ReadVisits">Reads Chrome History visits for a profile directory and set of URLs.</param>
/// <param name="ReadBookmarks">Reads Chrome Bookmarks for a profile directory.</param>
/// <param name="LedgerPath">Default path for optional TSV ledger export.</param>
/// <param name="Clock">Clock for timestamps; defaults to <see cref="TimeProvider.System"/>.</param>
/// <param name="FeedPath">Standard atomic JSON feed path (for example <c>~/.rig/feeds/tab-triage.json</c>); defaults beside <paramref name="LedgerPath"/>.</param>
/// <param name="ReadRules">Optional URL triage rules loader (<c>config/chrome-tab-triage.json</c>); null disables rule overrides.</param>
public sealed record TabTriagePorts(
    Func<ChromeSession>? OpenChrome,
    IGitHubApi? GitHub,
    Func<TabVaultContext> ReadVault,
    Func<string, IEnumerable<string>, IReadOnlyDictionary<string, ChromeVisit>> ReadVisits,
    Func<string, IReadOnlyDictionary<string, string>> ReadBookmarks,
    string LedgerPath,
    TimeProvider? Clock = null,
    string? FeedPath = null,
    Func<TabTriageRules>? ReadRules = null);

/// <summary>
/// Coordinates Chrome tab triage across live Chrome windows, Chrome History/Bookmarks, GitHub PR resolution,
/// Obsidian vault deduplication, SQLite persistence, and the atomic JSON feed (<c>~/.rig/feeds/tab-triage.json</c>).
/// </summary>
public sealed class TabTriageService(TabTriageStore store, TabTriagePorts ports)
{
    private readonly TimeProvider _clock = ports.Clock ?? TimeProvider.System;

    /// <summary>Whether live Chrome reading and closing are available on this host.</summary>
    public bool ChromeAvailable => ports.OpenChrome is not null;

    /// <summary>Standard atomic JSON feed path (<c>~/.rig/feeds/tab-triage.json</c>).</summary>
    public string FeedPath => !string.IsNullOrWhiteSpace(ports.FeedPath)
        ? ports.FeedPath
        : Path.Join(Path.GetDirectoryName(Path.GetFullPath(ports.LedgerPath)) ?? ".", TabTriageFeed.FileName);

    /// <summary>Default TSV export path for optional <c>vault-triage</c> ledger output.</summary>
    public string LedgerPath => ports.LedgerPath;

    /// <summary>Reads the latest persisted snapshot without touching Chrome.</summary>
    public TabTriageSnapshot ReadSnapshot(int idleThresholdMinutes = 60) => store.ReadSnapshot(idleThresholdMinutes);

    /// <summary>Reads the active URL triage rules (or <see cref="TabTriageRules.Empty"/> when not configured).</summary>
    public TabTriageRules ReadRules() => ports.ReadRules?.Invoke() ?? TabTriageRules.Empty;

    /// <summary>Computes self-improving URL rule suggestions from persisted triage history and reopens.</summary>
    public IReadOnlyList<TabTriageRuleSuggestion> SuggestRules(int minEvidence = 2, TabTriageRules? currentRules = null) =>
        TabTriageRuleLearner.Suggest(store.ReadSnapshot(), currentRules ?? ReadRules(), minEvidence);

    /// <summary>Resolves a profile filter (key, directory, or display name) to all matching stored profile keys.</summary>
    public IReadOnlySet<string> ResolveProfileKeys(string? profileFilter) => store.ResolveProfileKeys(profileFilter);

    /// <summary>
    /// Reads live Chrome windows, classifies every tab, persists the updated snapshot and observation timestamps to
    /// <c>rig.db</c>, and returns the resulting snapshot.
    /// </summary>
    public async Task<TabTriageSnapshot> RefreshAsync(TabTriageOptions? options = null, CancellationToken cancellationToken = default)
    {
        var opts = options ?? new TabTriageOptions();
        var (plan, windows, _, now, allAliases) = await BuildPlanAsync(opts, forApply: false, cancellationToken).ConfigureAwait(false);
        var scopedProfiles = windows.Select(w => w.ProfileKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        store.SaveSnapshot(plan.Tabs, now, opts.Profile, allAliases, scopedProfiles);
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
        var (plan, windows, session, now, allAliases) = await BuildPlanAsync(opts, forApply: apply, cancellationToken).ConfigureAwait(false);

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
        var scopedProfiles = windows.Select(w => w.ProfileKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        store.SaveSnapshot(plan.Tabs, now, opts.Profile, allAliases, scopedProfiles);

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
        var (plan, _, _, now, _) = await BuildPlanAsync(opts, forApply: false, cancellationToken).ConfigureAwait(false);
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
        IReadOnlyList<(string ProfileKey, string? ProfileDir, string? ProfileName)> liveAliases = [];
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
            liveAliases = built.AllAliases;
            now = built.Now;
            if (!dryRun)
            {
                store.SaveSnapshot(liveTabs, now, profileAliases: built.AllAliases);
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

        // Pre-resolve every executable entry and detect conflicting actions on the same resolved target
        // (for example `"Profile 4"` + `"Work"` alias resolving to the same tab with conflicting actions).
        var resolvedEntries = new List<(TabPlanEntry Entry, string Action, string Target, TriagedTab? Live, TriagedTab? Stored, string? Conflict, string? Folder, string NoteText)>(executable.Count);
        var resolvedActionByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        var conflictingKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in executable)
        {
            var action = TabPlanActions.Normalize(entry.Action);
            var target = !string.IsNullOrWhiteSpace(entry.TabKey) ? entry.TabKey! : entry.Url ?? "(unknown)";
            var profileKeys = ResolveEntryProfiles(entry.Profile, liveAliases);
            var (matchedLive, liveConflict) = MatchPlanEntry(entry, liveTabs, profileKeys);
            var (matchedStored, _) = matchedLive is not null
                ? (matchedLive, (string?)null)
                : MatchPlanEntry(entry, storedSnapshot.Tabs, profileKeys);
            var folder = !string.IsNullOrWhiteSpace(entry.SuggestedFolder)
                ? entry.SuggestedFolder.Trim()
                : matchedStored?.SuggestedFolder;
            var noteText = !string.IsNullOrWhiteSpace(entry.Note)
                ? entry.Note.Trim()
                : entry.Reason ?? string.Empty;

            if (liveConflict is null && (matchedLive?.TabKey ?? matchedStored?.TabKey) is { Length: > 0 } resolvedKey)
            {
                if (resolvedActionByKey.TryGetValue(resolvedKey, out var priorAction) && priorAction != action)
                {
                    conflictingKeys.Add(resolvedKey);
                }
                else
                {
                    resolvedActionByKey[resolvedKey] = action;
                }
            }

            resolvedEntries.Add((entry, action, target, matchedLive, matchedStored, liveConflict, folder, noteText));
        }

        foreach (var (entry, action, target, matchedLive, matchedStored, liveConflict, folder, noteText) in resolvedEntries)
        {
            if (liveConflict is not null)
            {
                refusedCount++;
                outcomes.Add(new TabPlanApplyOutcome(target, entry.TabKey, entry.Url, entry.Title, action, "refused", liveConflict, folder));
                continue;
            }

            if ((matchedLive?.TabKey ?? matchedStored?.TabKey) is { Length: > 0 } resolvedKey && conflictingKeys.Contains(resolvedKey))
            {
                refusedCount++;
                outcomes.Add(new TabPlanApplyOutcome(target, resolvedKey, entry.Url ?? matchedStored?.Url, entry.Title ?? matchedStored?.Title, action, "refused", $"Conflicting actions resolve to the same tab '{resolvedKey}'.", folder));
                continue;
            }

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
                    // Idempotent: already gone from Chrome. Still honor vault queueing if requested and URL is valid!
                    if (TabPlanActions.QueuesForVault(action))
                    {
                        var synthetic = BuildVaultRecord(entry, matchedStored, folder, noteText, now);
                        if (!UrlNormalization.IsHttp(synthetic.Url))
                        {
                            failedCount++;
                            outcomes.Add(new TabPlanApplyOutcome(target, matchedStored?.TabKey, synthetic.Url, synthetic.Title, action, "failed", "No valid HTTP(S) URL available to queue for Obsidian vault.", folder));
                            continue;
                        }

                        alreadyClosedCount++;
                        vaultQueuedCount++;
                        vaultEntries.Add(synthetic with { OpenNow = false });
                        if (!dryRun)
                        {
                            if (matchedStored is not null)
                            {
                                _ = store.RecordAction(matchedStored.TabKey, TabDispositions.VaultQueued, noteText, markClosed: true, suggestedFolder: folder);
                            }
                            else
                            {
                                store.UpsertQueuedCandidate(synthetic, noteText);
                            }

                            updatedCount++;
                        }

                        outcomes.Add(new TabPlanApplyOutcome(target, matchedStored?.TabKey ?? synthetic.TabKey, synthetic.Url, synthetic.Title, action, dryRun ? "would_queue_already_closed" : "queued_already_closed", "Tab is already closed in Chrome; queued URL for Obsidian vault.", folder));
                    }
                    else
                    {
                        alreadyClosedCount++;
                        if (!dryRun && matchedStored is not null)
                        {
                            var alreadyDisposition = action switch
                            {
                                TabPlanActions.Recover => TabDispositions.Recovered,
                                TabPlanActions.Discard => TabDispositions.Dropped,
                                _ => TabDispositions.Closed,
                            };
                            _ = store.RecordAction(matchedStored.TabKey, alreadyDisposition, noteText, markClosed: true);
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

                if (TabPlanActions.QueuesForVault(action))
                {
                    var preview = BuildVaultRecord(entry, matchedLive, folder, noteText, now);
                    if (!UrlNormalization.IsHttp(preview.Url))
                    {
                        failedCount++;
                        outcomes.Add(new TabPlanApplyOutcome(target, matchedLive.TabKey, preview.Url, preview.Title, action, "failed", "No valid HTTP(S) URL available to queue for Obsidian vault.", folder));
                        continue;
                    }
                }

                if (dryRun)
                {
                    closedCount++;
                    if (TabPlanActions.QueuesForVault(action))
                    {
                        vaultQueuedCount++;
                    }

                    var dryStatus = action switch
                    {
                        TabPlanActions.VaultQueueAndClose => "would_vault_queue_and_close",
                        TabPlanActions.Recover => "would_recover",
                        TabPlanActions.Discard => "would_discard",
                        _ => "would_close",
                    };
                    outcomes.Add(new TabPlanApplyOutcome(
                        target,
                        matchedLive.TabKey,
                        matchedLive.Url,
                        matchedLive.Title,
                        action,
                        dryStatus,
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
                var record = BuildVaultRecord(entry, matchedStored, folder, noteText, now);
                if (!UrlNormalization.IsHttp(record.Url))
                {
                    failedCount++;
                    outcomes.Add(new TabPlanApplyOutcome(target, matchedStored?.TabKey, record.Url, record.Title, action, "failed", "No valid HTTP(S) URL available to queue for Obsidian vault.", folder));
                    continue;
                }

                vaultQueuedCount++;
                vaultEntries.Add(record);
                if (!dryRun)
                {
                    if (matchedStored is not null)
                    {
                        if (store.RecordAction(matchedStored.TabKey, TabDispositions.VaultQueued, noteText, markClosed: false, suggestedFolder: folder))
                        {
                            updatedCount++;
                        }
                    }
                    else
                    {
                        store.UpsertQueuedCandidate(record, noteText);
                        updatedCount++;
                    }
                }

                outcomes.Add(new TabPlanApplyOutcome(target, matchedStored?.TabKey ?? record.TabKey, record.Url, record.Title, action, dryRun ? "would_vault_queue" : "vault_queued", noteText.Length > 0 ? noteText : "Queued for Obsidian vault.", folder));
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
                var closeItems = new List<TabTriageClose>(plannedCloses.Count);
                var byClose = new Dictionary<TabTriageClose, (TabPlanEntry Entry, TriagedTab LiveTab)>(ReferenceEqualityComparer.Instance);
                foreach (var pair in plannedCloses)
                {
                    var closeItem = new TabTriageClose(pair.LiveTab, !string.IsNullOrWhiteSpace(pair.Entry.Note) ? pair.Entry.Note! : pair.Entry.Reason ?? "Closed by plan");
                    closeItems.Add(closeItem);
                    byClose[closeItem] = pair;
                }

                var miniPlan = new TabTriagePlan([], closeItems, TabTriageClassifier.Summarise([]));
                var applied = ExecuteCloses(session, windows, [miniPlan]);

                foreach (var appliedClose in applied)
                {
                    if (appliedClose.Planned is not TabTriageClose plannedClose || !byClose.TryGetValue(plannedClose, out var pair))
                    {
                        continue;
                    }

                    var (entry, live) = pair;
                    var action = TabPlanActions.Normalize(entry.Action);
                    var target = !string.IsNullOrWhiteSpace(entry.TabKey) ? entry.TabKey! : entry.Url ?? live.TabKey;
                    var folder = !string.IsNullOrWhiteSpace(entry.SuggestedFolder) ? entry.SuggestedFolder.Trim() : live.SuggestedFolder;
                    var noteText = !string.IsNullOrWhiteSpace(entry.Note) ? entry.Note.Trim() : entry.Reason ?? string.Empty;

                    if (TabPlanActions.QueuesForVault(action))
                    {
                        vaultQueuedCount++;
                        vaultEntries.Add(BuildVaultRecord(entry, live, folder, noteText, now) with { OpenNow = !appliedClose.Closed });
                        _ = store.RecordAction(live.TabKey, TabDispositions.VaultQueued, noteText, markClosed: appliedClose.Closed, suggestedFolder: folder);
                        updatedCount++;
                    }
                    else if (appliedClose.Closed)
                    {
                        var closedDisposition = action switch
                        {
                            TabPlanActions.Recover => TabDispositions.Recovered,
                            TabPlanActions.Discard => TabDispositions.Dropped,
                            _ => TabDispositions.Closed,
                        };
                        _ = store.RecordAction(live.TabKey, closedDisposition, noteText, markClosed: true);
                        updatedCount++;
                    }

                    if (appliedClose.Closed)
                    {
                        closedCount++;
                        var appliedStatus = action switch
                        {
                            TabPlanActions.VaultQueueAndClose => "vault_queued_and_closed",
                            TabPlanActions.Recover => "recovered",
                            TabPlanActions.Discard => "discarded",
                            _ => "closed",
                        };
                        outcomes.Add(new TabPlanApplyOutcome(
                            target,
                            live.TabKey,
                            live.Url,
                            live.Title,
                            action,
                            appliedStatus,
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
        string? feedPath = null;
        var ledgerRows = 0;
        if (!dryRun && vaultEntries.Count > 0)
        {
            var refreshed = store.ReadSnapshot();
            var combined = vaultEntries
                .Concat(refreshed.Tabs.Where(tab => tab.Disposition == TabDispositions.VaultQueued))
                .ToList();
            feedPath = FeedPath;
            _ = TabTriageFeed.Write(feedPath, combined, now);
            var destination = string.IsNullOrWhiteSpace(exportPath) ? ports.LedgerPath : exportPath;
            ledgerRows = TabTriageLedger.WriteTsv(destination, combined, now);
            ledgerPath = destination;
        }
        else if (dryRun && vaultQueuedCount > 0)
        {
            feedPath = FeedPath;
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
            Outcomes: outcomes,
            FeedPath: feedPath);
    }

    /// <summary>
    /// Applies a triage decision (<c>close</c>, <c>keep</c>, <c>snooze</c>, <c>vault_queue</c>,
    /// <c>vault_queue_and_close</c>, <c>drop</c>, <c>resume</c>) to the selected <paramref name="tabKeys"/>.
    /// </summary>
    public TabActionResult ApplyAction(
        IReadOnlyList<string> tabKeys,
        string action,
        string note = "",
        bool forceProtected = false,
        int idleThresholdMinutes = 60)
    {
        ArgumentNullException.ThrowIfNull(tabKeys);
        ArgumentException.ThrowIfNullOrEmpty(action);

        var keys = tabKeys.Where(key => !string.IsNullOrWhiteSpace(key)).Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0)
        {
            throw new ArgumentException("Select at least one tab.", nameof(tabKeys));
        }

        var normalizedAction = action.Trim().ToLowerInvariant();
        var wantsClose = normalizedAction is "close" or "recover" or "discard" or "vault_queue_and_close";
        var wantsVault = normalizedAction is "vault_queue" or "vault_queue_and_close";

        var snapshot = store.ReadSnapshot(idleThresholdMinutes);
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

                    var liveMatch = FindLiveTab(windows, stored);
                    if (liveMatch is null)
                    {
                        if (HasNavigatedRuntime(windows, stored))
                        {
                            closeErrors.Add($"{stored.Title}: tab navigated to a different URL since the last snapshot; refresh first");
                        }
                        else
                        {
                            // Tab is already gone from Chrome; mark it closed cleanly.
                            closedKeys.Add(key);
                        }

                        continue;
                    }

                    var (liveWindow, liveTab) = liveMatch.Value;
                    var rawUrl = liveTab.Url?.OriginalString ?? string.Empty;
                    var protection = TabTriageClassifier.ProtectionReason(
                        liveTab,
                        liveWindow,
                        Uri.TryCreate(rawUrl, UriKind.Absolute, out var liveUri) ? liveUri : null);
                    if (protection is not null && !forceProtected)
                    {
                        closeErrors.Add($"{stored.Title}: protected tab ({protection})");
                        continue;
                    }

                    closes.Add(new TabTriageClose(stored with { LiveTab = liveTab }, wantsVault ? "Queued for vault and closed" : "Closed via triage"));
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

        var after = store.ReadSnapshot(idleThresholdMinutes);
        string? ledgerPath = null;
        string? feedPath = null;
        var ledgerRows = 0;
        if (wantsVault)
        {
            var allQueued = after.Tabs.Where(tab => tab.Disposition == TabDispositions.VaultQueued).ToList();
            var now = _clock.GetUtcNow();
            feedPath = FeedPath;
            _ = TabTriageFeed.Write(feedPath, allQueued, now);
            ledgerRows = TabTriageLedger.WriteTsv(ports.LedgerPath, allQueued, now);
            ledgerPath = ports.LedgerPath;
        }

        return new TabActionResult(after, updated, closedKeys.Count, closeErrors, ledgerPath, ledgerRows, feedPath);
    }

    /// <summary>
    /// Writes queued (or all candidate) vault tabs atomically to <see cref="FeedPath"/>
    /// (<c>~/.rig/feeds/tab-triage.json</c>) and the TSV ledger, returning the TSV path and row count.
    /// </summary>
    public (string Path, int RowCount) ExportVaultLedger(
        IEnumerable<TriagedTab>? tabs = null,
        bool queuedOnly = false,
        string? outputPath = null)
    {
        var allStored = store.ReadSnapshot().Tabs;
        var source = tabs ?? allStored;
        static IEnumerable<TriagedTab> Filter(IEnumerable<TriagedTab> items, bool onlyQueued) => onlyQueued
            ? items.Where(tab => tab.Disposition == TabDispositions.VaultQueued)
            : items.Where(tab => tab.Disposition == TabDispositions.VaultQueued
                || (tab.OpenNow && tab.Bucket == TabBuckets.VaultCandidate && tab.Disposition != TabDispositions.Dropped));

        var selected = Filter(source, queuedOnly).ToList();
        var globalFeedItems = tabs is not null && allStored.Count > 0
            ? Filter(allStored, queuedOnly).Concat(selected).ToList()
            : selected;
        var now = _clock.GetUtcNow();
        _ = TabTriageFeed.Write(FeedPath, globalFeedItems, now);
        var destination = string.IsNullOrWhiteSpace(outputPath) ? ports.LedgerPath : outputPath;
        var rows = TabTriageLedger.WriteTsv(destination, selected, now);
        return (destination, rows);
    }

    private HashSet<string>? ResolveEntryProfiles(
        string? profileFilter,
        IReadOnlyList<(string ProfileKey, string? ProfileDir, string? ProfileName)> liveAliases)
    {
        if (string.IsNullOrWhiteSpace(profileFilter))
        {
            return null;
        }

        var wanted = profileFilter.Trim();
        var keys = new HashSet<string>(store.ResolveProfileKeys(wanted), StringComparer.OrdinalIgnoreCase);
        foreach (var (profileKey, profileDir, profileName) in liveAliases)
        {
            if (string.Equals(profileKey, wanted, StringComparison.OrdinalIgnoreCase)
                || string.Equals(profileDir, wanted, StringComparison.OrdinalIgnoreCase)
                || string.Equals(profileName, wanted, StringComparison.OrdinalIgnoreCase))
            {
                keys.Add(profileKey);
            }
        }

        return keys;
    }

    private async Task<(TabTriagePlan Plan, IReadOnlyList<ChromeWindow> Windows, ChromeSession Session, DateTimeOffset Now, IReadOnlyList<(string ProfileKey, string? ProfileDir, string? ProfileName)> AllAliases)> BuildPlanAsync(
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
        var allAliases = allWindows
            .Select(window => (window.ProfileKey, window.ProfileDir, window.ProfileName))
            .Distinct()
            .ToList();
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
            PriorByKey: prior,
            Rules: ports.ReadRules?.Invoke());

        var plan = TabTriageClassifier.Classify(windows, resolution, context);
        return (plan, windows, session, now, allAliases);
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

    private static (ChromeWindow Window, ChromeTab Tab)? FindLiveTab(IReadOnlyList<ChromeWindow> windows, TriagedTab stored)
    {
        foreach (var window in windows)
        {
            if (window.Handle != stored.WindowHandle)
            {
                continue;
            }

            var byRuntime = window.Tabs.FirstOrDefault(tab =>
                string.Equals(tab.RuntimeId.ToString(), stored.RuntimeIdText, StringComparison.Ordinal));
            if (byRuntime is not null)
            {
                return UrlMatchesStored(byRuntime.Url?.OriginalString ?? string.Empty, stored)
                    ? (window, byRuntime)
                    : null;
            }
        }

        if (!string.IsNullOrEmpty(stored.Url))
        {
            foreach (var window in windows)
            {
                if (!string.IsNullOrEmpty(stored.Profile)
                    && !string.Equals(window.ProfileKey, stored.Profile, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var byUrl = window.Tabs.FirstOrDefault(tab =>
                    string.Equals(tab.Url?.OriginalString, stored.Url, StringComparison.Ordinal)
                    && string.Equals(tab.Title, stored.Title, StringComparison.Ordinal));
                if (byUrl is not null)
                {
                    return (window, byUrl);
                }
            }
        }

        return null;
    }

    private static bool HasNavigatedRuntime(IReadOnlyList<ChromeWindow> windows, TriagedTab stored)
    {
        if (stored.WindowHandle == 0 || string.IsNullOrEmpty(stored.RuntimeIdText))
        {
            return false;
        }

        foreach (var window in windows)
        {
            if (window.Handle != stored.WindowHandle)
            {
                continue;
            }

            var byRuntime = window.Tabs.FirstOrDefault(tab =>
                string.Equals(tab.RuntimeId.ToString(), stored.RuntimeIdText, StringComparison.Ordinal));
            if (byRuntime is not null && !UrlMatchesStored(byRuntime.Url?.OriginalString ?? string.Empty, stored))
            {
                return true;
            }
        }

        return false;
    }

    private static bool UrlMatchesStored(string liveRawUrl, TriagedTab stored)
    {
        if (string.IsNullOrEmpty(stored.Url) && string.IsNullOrEmpty(stored.NormalizedUrl))
        {
            return true;
        }

        if (string.Equals(liveRawUrl, stored.Url, StringComparison.Ordinal))
        {
            return true;
        }

        var liveNorm = UrlNormalization.TryNormalizeWithPort(liveRawUrl);
        return liveNorm.Length > 0 && string.Equals(liveNorm, stored.NormalizedUrl, StringComparison.Ordinal);
    }

    private static (TriagedTab? Match, string? Conflict) MatchPlanEntry(
        TabPlanEntry entry,
        IReadOnlyList<TriagedTab> candidates,
        HashSet<string>? profileKeys)
    {
        if (candidates.Count == 0)
        {
            return (null, null);
        }

        var hasTabKey = !string.IsNullOrWhiteSpace(entry.TabKey);
        var hasRuntime = entry.WindowHandle is not null && !string.IsNullOrWhiteSpace(entry.RuntimeId);
        var hasUrl = !string.IsNullOrWhiteSpace(entry.Url);
        var hasProfile = !string.IsNullOrWhiteSpace(entry.Profile);

        var expectedRawUrl = hasUrl ? entry.Url!.Trim() : string.Empty;
        var expectedNormUrl = hasUrl ? UrlNormalization.TryNormalizeWithPort(expectedRawUrl) : string.Empty;

        bool ProfileMatches(TriagedTab tab) =>
            !hasProfile
            || string.Equals(tab.Profile, entry.Profile!.Trim(), StringComparison.OrdinalIgnoreCase)
            || (profileKeys is not null && profileKeys.Contains(tab.Profile));

        bool UrlMatches(TriagedTab tab) =>
            !hasUrl
            || string.Equals(tab.Url, expectedRawUrl, StringComparison.Ordinal)
            || (expectedNormUrl.Length > 0 && string.Equals(tab.NormalizedUrl, expectedNormUrl, StringComparison.Ordinal));

        bool RuntimeMatches(TriagedTab tab) =>
            !hasRuntime
            || (tab.WindowHandle == entry.WindowHandle!.Value
                && string.Equals(tab.RuntimeIdText, entry.RuntimeId!.Trim(), StringComparison.Ordinal));

        // 1. Exact TabKey match, verified against all other supplied identity constraints.
        if (hasTabKey)
        {
            var key = entry.TabKey!.Trim();
            var byKey = candidates.FirstOrDefault(tab => string.Equals(tab.TabKey, key, StringComparison.Ordinal));
            if (byKey is not null)
            {
                if (!ProfileMatches(byKey))
                {
                    return (null, $"Stale plan entry: tab '{key}' belongs to profile '{byKey.Profile}', expected '{entry.Profile}'.");
                }

                if (!UrlMatches(byKey))
                {
                    return (null, $"Stale plan entry: tab '{key}' navigated to '{byKey.Url}'.");
                }

                if (!RuntimeMatches(byKey))
                {
                    return (null, $"Stale plan entry: tab '{key}' now maps to a different Chrome tab runtime.");
                }

                return (byKey, null);
            }
        }

        // 2. Runtime identity match, verified against URL and profile so a navigated tab is refused, never closed.
        if (hasRuntime)
        {
            var byRuntime = candidates.FirstOrDefault(RuntimeMatches);
            if (byRuntime is not null)
            {
                if (!ProfileMatches(byRuntime))
                {
                    return (null, $"Stale plan entry: runtime tab belongs to profile '{byRuntime.Profile}', expected '{entry.Profile}'.");
                }

                if (!UrlMatches(byRuntime))
                {
                    return (null, $"Stale plan entry: tab navigated from '{expectedRawUrl}' to '{byRuntime.Url}'.");
                }

                return (byRuntime, null);
            }
        }

        // 3. URL match (only when no stronger TabKey/RuntimeId identity was supplied).
        if (hasUrl && !hasTabKey && !hasRuntime)
        {
            var match = candidates.FirstOrDefault(tab => ProfileMatches(tab) && UrlMatches(tab));
            if (match is not null)
            {
                return (match, null);
            }
        }

        return (null, null);
    }

    private static TriagedTab BuildVaultRecord(
        TabPlanEntry entry,
        TriagedTab? matched,
        string? folder,
        string noteText,
        DateTimeOffset now)
    {
        var url = !string.IsNullOrWhiteSpace(entry.Url) ? entry.Url.Trim() : matched?.Url ?? string.Empty;
        var normalized = UrlNormalization.TryNormalizeWithPort(url);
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

        var profile = string.IsNullOrWhiteSpace(entry.Profile) ? "plan" : entry.Profile.Trim();
        return new TriagedTab(
            TabKey: !string.IsNullOrWhiteSpace(entry.TabKey) ? entry.TabKey.Trim() : $"{profile}|{normalized}",
            LiveTab: null,
            Profile: profile,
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
