using System.Globalization;
using System.Text.RegularExpressions;
using Rig.Core.GitHub;
using Rig.Core.Text;

namespace Rig.Core.Chrome;

/// <summary>Triage bucket constants shared between the classifier, SQLite store, CLI and web UI.</summary>
public static class TabBuckets
{
    /// <summary>Easy, safe or idle-recoverable tabs the CLI can auto-close.</summary>
    public const string AutoClose = "auto_close";

    /// <summary>Valuable articles, repos, docs, or posts not yet in the Obsidian vault.</summary>
    public const string VaultCandidate = "vault_candidate";

    /// <summary>Remaining open tabs for human review (active work, recent recoverable tabs, unclassified pages).</summary>
    public const string Review = "review";

    /// <summary>Calls, audible/recording media, pinned tabs, and active tabs: never auto-closed.</summary>
    public const string Protected = "protected";
}

/// <summary>User or system disposition recorded for a triaged tab.</summary>
public static class TabDispositions
{
    /// <summary>No local decision yet; awaits triage.</summary>
    public const string Open = "open";

    /// <summary>Explicitly kept by the user; suppressed from auto-close.</summary>
    public const string Kept = "kept";

    /// <summary>Deferred from active triage until resumed.</summary>
    public const string Snoozed = "snoozed";

    /// <summary>Queued for promotion into the Obsidian vault via the capture ledger.</summary>
    public const string VaultQueued = "vault_queued";

    /// <summary>Closed in Chrome and ingested into rig as recoverable for later lookup.</summary>
    public const string Recovered = "recovered";

    /// <summary>Explicitly dropped/discarded as not worth keeping or recovering.</summary>
    public const string Dropped = "dropped";

    /// <summary>Closed in Chrome.</summary>
    public const string Closed = "closed";
}

/// <summary>External vault signals passed into Chrome tab triage without coupling Chrome to Vault.</summary>
/// <param name="SavedUrls">Normalized URL to vault-relative note path.</param>
/// <param name="StarredUrls">Normalized URLs of repositories starred on GitHub.</param>
public sealed record TabVaultContext(
    IReadOnlyDictionary<string, string> SavedUrls,
    IReadOnlySet<string> StarredUrls)
{
    /// <summary>Empty vault context when no vault is configured or readable.</summary>
    public static TabVaultContext Empty { get; } = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>Prior persisted state for a tab, used to compute open length, idle duration, and preserve user decisions.</summary>
/// <param name="TabKey">Stable key for this tab.</param>
/// <param name="FirstSeenAt">When rig first observed this tab open.</param>
/// <param name="LastActiveAt">When rig last observed this tab active in a non-minimised window.</param>
/// <param name="LastLoadedAt">When rig last observed this tab loaded in memory.</param>
/// <param name="UserDecision">Latest explicit user disposition (<c>kept</c>, <c>snoozed</c>, <c>vault_queued</c>, <c>dropped</c>), if any.</param>
/// <param name="Profile">Stored Chrome profile key for runtime-identity matching.</param>
/// <param name="WindowHandle">Stored Chrome window handle for runtime-identity matching.</param>
/// <param name="RuntimeIdText">Stored Chrome tab runtime identifier for duplicate-stable matching.</param>
/// <param name="NormalizedUrl">Stored port-preserving normalized URL for verifying a runtime tab did not navigate.</param>
/// <param name="SuggestedFolder">Explicit user-selected vault destination folder, if any.</param>
/// <param name="OpenNow">Whether this prior state came from a tab that was open on the previous snapshot.</param>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Chrome tab URLs may be empty, internal, or non-URI strings preserved verbatim.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Chrome tab URLs may be empty, internal, or non-URI strings preserved verbatim.")]
public sealed record TabPriorState(
    string TabKey,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset? LastActiveAt,
    DateTimeOffset? LastLoadedAt,
    string? UserDecision,
    string? Profile = null,
    long WindowHandle = 0,
    string? RuntimeIdText = null,
    string? NormalizedUrl = null,
    string? SuggestedFolder = null,
    bool OpenNow = true);

/// <summary>All read-only inputs needed to classify Chrome tabs purely.</summary>
/// <param name="Now">Current timestamp (UTC).</param>
/// <param name="IdleMinutesThreshold">Minutes a recoverable tab must be idle before auto-closing (default 60).</param>
/// <param name="IncludeStaleReview">When true, also auto-close idle non-vault review tabs beyond the threshold.</param>
/// <param name="Vault">Saved vault URLs and GitHub stars.</param>
/// <param name="TrackedGitHubUrls">Normalized URLs of PRs/issues already tracked in <c>rig triage</c>.</param>
/// <param name="VisitsByProfile">Per profile key (or directory), normalized URL to Chrome History visit info.</param>
/// <param name="BookmarksByProfile">Per profile key (or directory), normalized URL to bookmark folder path.</param>
/// <param name="PriorByKey">Prior persisted observations keyed by <see cref="TriagedTab.TabKey"/>.</param>
/// <param name="Rules">Optional configured URL rules (<c>config/chrome-tab-triage.json</c>) for Keep/Recover/Discard.</param>
public sealed record TabTriageContext(
    DateTimeOffset Now,
    int IdleMinutesThreshold = 60,
    bool IncludeStaleReview = false,
    TabVaultContext? Vault = null,
    IReadOnlySet<string>? TrackedGitHubUrls = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, ChromeVisit>>? VisitsByProfile = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? BookmarksByProfile = null,
    IReadOnlyDictionary<string, TabPriorState>? PriorByKey = null,
    TabTriageRules? Rules = null);

/// <summary>One triaged Chrome tab with classification, open/idle age, recoverability, and vault signals.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Chrome tab URLs may be empty, internal, or non-URI strings preserved verbatim.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Chrome tab URLs may be empty, internal, or non-URI strings preserved verbatim.")]
public sealed record TriagedTab(
    string TabKey,
    ChromeTab? LiveTab,
    string Profile,
    long WindowHandle,
    int WindowNumber,
    int TabIndex,
    string RuntimeIdText,
    string Url,
    string NormalizedUrl,
    string Title,
    string TabGroup,
    bool Pinned,
    bool Audible,
    bool Loaded,
    bool Selected,
    bool Minimized,
    double MemoryMb,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset? LastActiveAt,
    DateTimeOffset? LastLoadedAt,
    DateTimeOffset? LastVisitAt,
    int VisitCount,
    bool OpenNow,
    string Category,
    string Bucket,
    string Disposition,
    string Reason,
    string? VaultNote,
    string? BookmarkFolder,
    bool Starred,
    string? SuggestedFolder,
    int IdleMinutes,
    int OpenMinutes,
    string IdleSource,
    int Score,
    IReadOnlyList<string> Signals) : IPlacedTab
{
    /// <inheritdoc/>
    ChromeTab IPlacedTab.Tab => LiveTab ?? throw new InvalidOperationException($"Tab {TabKey} is not live.");

    /// <inheritdoc/>
    long IPlacedTab.WindowAge => WindowNumber;

    /// <inheritdoc/>
    string IPlacedTab.Label => string.IsNullOrEmpty(Url) ? Title : Url;

    /// <summary>Whether the tab is considered idle (discarded or idle at least the configured threshold).</summary>
    public bool IsDiscarded => !Loaded;
}

/// <summary>A planned auto-close from tab triage, executable through <see cref="ClosePlans.Apply"/>.</summary>
/// <param name="Item">The triaged tab (must have a live <see cref="ChromeTab"/>).</param>
/// <param name="Reason">Why it is safe to close.</param>
/// <param name="Keeper">The surviving tab when closing a duplicate or superseded chain member.</param>
public sealed record TabTriageClose(TriagedTab Item, string Reason, ChromeTab? Keeper = null) : IPlannedTabClose
{
    IPlacedTab IPlannedTabClose.Item => Item;
}

/// <summary>Summary counts and memory totals for a tab triage snapshot.</summary>
public sealed record TabTriageSummary(
    int OpenTabs,
    int AutoCloseCount,
    int VaultCandidateCount,
    int ReviewCount,
    int ProtectedCount,
    int VaultQueuedCount,
    int IdleCount,
    int DiscardedCount,
    double TotalMemoryMb,
    double AutoCloseMemoryMb);

/// <summary>The full deterministic result of classifying open Chrome tabs.</summary>
public sealed record TabTriagePlan(
    IReadOnlyList<TriagedTab> Tabs,
    IReadOnlyList<TabTriageClose> AutoCloses,
    TabTriageSummary Summary) : IClosePlan
{
    IReadOnlyList<IPlannedTabClose> IClosePlan.Closes => AutoCloses;

    /// <summary>Ranked Obsidian vault candidates, highest score first.</summary>
    public IReadOnlyList<TriagedTab> VaultCandidates =>
    [
        .. Tabs
            .Where(tab => tab.Bucket == TabBuckets.VaultCandidate)
            .OrderByDescending(tab => tab.Starred)
            .ThenByDescending(tab => tab.Score)
            .ThenByDescending(tab => tab.OpenMinutes)
            .ThenBy(tab => tab.Title, StringComparer.OrdinalIgnoreCase),
    ];
}

/// <summary>
/// Pure Chrome tab triage classifier: combines existing PR/site close plans, idle/open-length detection,
/// recoverability rules (search, dashboards, Chrome bookmarks, Obsidian vault, rig triage queue), and Obsidian vault
/// candidate scoring with taxonomy folder suggestions.
/// </summary>
public static partial class TabTriageClassifier
{
    private static readonly HashSet<string> EphemeralHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "accounts.google.com",
        "login.microsoftonline.com",
        "login.live.com",
        "auth0.com",
        "sso.amazonaws.com",
    };

    private static readonly HashSet<string> SearchHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "duckduckgo.com",
        "bing.com",
        "kagi.com",
        "perplexity.ai",
        "search.brave.com",
    };

    private static readonly HashSet<string> DashboardHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "mail.google.com",
        "calendar.google.com",
        "drive.google.com",
        "app.slack.com",
        "app.asana.com",
        "vercel.com",
        "linear.app",
        "miro.com",
        "claude.ai",
        "chatgpt.com",
        "chat.openai.com",
    };

    private static readonly HashSet<string> ArticleHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "medium.com",
        "dev.to",
        "hashnode.dev",
        "martinfowler.com",
        "simonwillison.net",
        "jvns.ca",
        "paulgraham.com",
        "stratechery.com",
        "blog.pragmaticengineer.com",
        "newsletter.pragmaticengineer.com",
        "increment.com",
        "highscalability.com",
        "overreacted.io",
        "kentcdodds.com",
        "joshwcomeau.com",
        "danluu.com",
        "rachelbythebay.com",
        "mitchellh.com",
        "antirez.com",
        "blog.cloudflare.com",
        "engineering.fb.com",
        "netflixtechblog.com",
        "stripe.com",
        "anthropic.com",
        "openai.com",
        "deepmind.google",
    };

    private static readonly HashSet<string> DocsHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "developer.mozilla.org",
        "learn.microsoft.com",
        "arxiv.org",
        "dl.acm.org",
        "datatracker.ietf.org",
        "w3.org",
        "docs.github.com",
        "docs.python.org",
        "doc.rust-lang.org",
        "go.dev",
        "kubernetes.io",
        "react.dev",
        "typescriptlang.org",
        "tailwindcss.com",
        "sqlite.org",
        "duckdb.org",
        "postgresql.org",
    };

    private static readonly HashSet<string> DesignHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "dribbble.com",
        "mobbin.com",
        "awwwards.com",
        "figma.com",
        "component.gallery",
        "designsystems.com",
        "refactoringui.com",
        "fonts.google.com",
        "fontshare.com",
        "typewolf.com",
    };

    private static readonly HashSet<string> GitHubNonVaultSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "pull", "pulls", "issues", "commit", "commits", "actions", "settings", "compare", "releases",
    };

    private static readonly HashSet<string> GitHubNonRepoRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "settings", "notifications", "marketplace", "explore", "topics",
        "trending", "collections", "events", "sponsors", "orgs", "organizations", "features",
        "pricing", "enterprise", "login", "signup", "search", "issues", "pulls", "codespaces",
    };

    private static readonly HashSet<string> GitHubDashboardPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/notifications", "/pulls", "/issues", "/dashboard", "/feed",
    };

    private static readonly HashSet<string> ClaudeShellPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/new", "/recents", "/chats",
    };

    private static readonly HashSet<string> GenericShellPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/home", "/dashboard", "/inbox",
    };

    private static readonly HashSet<string> GmailShellFragments = new(StringComparer.OrdinalIgnoreCase)
    {
        "#inbox", "#sent", "#starred",
    };

    private static readonly HashSet<string> DiscussionHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "news.ycombinator.com",
        "lobste.rs",
    };

    /// <summary>Classifies every open tab across <paramref name="windows"/> into a deterministic <see cref="TabTriagePlan"/>.</summary>
    public static TabTriagePlan Classify(
        IReadOnlyList<ChromeWindow> windows,
        Resolution prResolution,
        TabTriageContext context)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(prResolution);
        ArgumentNullException.ThrowIfNull(context);

        var vault = context.Vault ?? TabVaultContext.Empty;
        var trackedUrls = context.TrackedGitHubUrls ?? new HashSet<string>(StringComparer.Ordinal);
        var priorByKey = context.PriorByKey ?? new Dictionary<string, TabPriorState>(StringComparer.Ordinal);
        var threshold = Math.Max(0, context.IdleMinutesThreshold);

        // Reuse existing pure PR and site duplicate planners as the foundation for immediate easy closes.
        var prPlan = PrPrune.Plan(windows, prResolution);
        var dedupePlan = Dedupe.Plan(windows);
        var immediateCloses = new Dictionary<RuntimeId, (string Category, string Reason, ChromeTab? Keeper)>();
        foreach (var close in prPlan.Closes)
        {
            immediateCloses.TryAdd(close.Item.Tab.RuntimeId, (PrCategory(close.Kind), $"GitHub PR: {close.Reason}", close.Keeper));
        }

        foreach (var close in dedupePlan.Closes)
        {
            immediateCloses.TryAdd(close.Item.Tab.RuntimeId, ("duplicate", $"Duplicate page: {close.Reason}", close.Keeper));
        }

        var numbered = PrPrune.NumberedWindows(windows).ToList();
        var chromeReportsLoaded = windows.SelectMany(window => window.Tabs).Any(tab => tab.Loaded);

        // Pass 1: match surviving live tabs by stable runtime identity (profile + window handle + runtime ID + same URL)
        // so closing duplicate #1 never shifts its prior state/decision onto surviving duplicate #2.
        var priorByRuntime = new Dictionary<(string Profile, long WindowHandle, string RuntimeId), TabPriorState>();
        foreach (var state in priorByKey.Values)
        {
            if (state.OpenNow
                && !string.IsNullOrEmpty(state.Profile)
                && state.WindowHandle != 0
                && !string.IsNullOrEmpty(state.RuntimeIdText))
            {
                priorByRuntime.TryAdd((state.Profile, state.WindowHandle, state.RuntimeIdText), state);
            }
        }

        var reservedPriorByTab = new Dictionary<(long WindowHandle, RuntimeId RuntimeId), TabPriorState>();
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (window, _) in numbered)
        {
            var profile = window.ProfileKey;
            foreach (var tab in window.Tabs)
            {
                var rawUrl = tab.Url?.OriginalString ?? string.Empty;
                var normalizedUrl = UrlNormalization.TryNormalizeWithPort(rawUrl);
                var runtimeKey = (profile, window.Handle, tab.RuntimeId.ToString());
                if (priorByRuntime.TryGetValue(runtimeKey, out var matchedPrior)
                    && (string.IsNullOrEmpty(matchedPrior.NormalizedUrl)
                        || string.Equals(matchedPrior.NormalizedUrl, normalizedUrl, StringComparison.Ordinal))
                    && usedKeys.Add(matchedPrior.TabKey))
                {
                    reservedPriorByTab[(window.Handle, tab.RuntimeId)] = matchedPrior;
                }
            }
        }

        var keyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var claimedKeepSingle = new HashSet<(string Profile, string Host)>();
        var triaged = new List<TriagedTab>();
        var autoCloses = new List<TabTriageClose>();

        foreach (var (window, windowNumber) in numbered)
        {
            var profile = window.ProfileKey;
            var visits = LookupProfileMap(context.VisitsByProfile, window);
            var bookmarks = LookupProfileMap(context.BookmarksByProfile, window);

            foreach (var tab in window.Tabs)
            {
                var rawUrl = tab.Url?.OriginalString ?? string.Empty;
                var normalizedUrl = UrlNormalization.TryNormalizeWithPort(rawUrl);
                var vaultNormalizedUrl = UrlNormalization.TryNormalize(rawUrl);
                var baseKey = BuildBaseKey(profile, normalizedUrl, rawUrl, tab.Title);

                TabPriorState? prior;
                string tabKey;
                if (reservedPriorByTab.TryGetValue((window.Handle, tab.RuntimeId), out var runtimePrior))
                {
                    prior = runtimePrior;
                    tabKey = runtimePrior.TabKey;
                }
                else
                {
                    do
                    {
                        var occurrence = keyCounts.GetValueOrDefault(baseKey) + 1;
                        keyCounts[baseKey] = occurrence;
                        tabKey = occurrence == 1 ? baseKey : $"{baseKey}#{occurrence.ToString(CultureInfo.InvariantCulture)}";
                    }
                    while (!usedKeys.Add(tabKey));

                    priorByKey.TryGetValue(tabKey, out prior);
                }

                var isDefaultPort = !Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsedRaw) || parsedRaw.IsDefaultPort;
                var visit = LookupUrlMap(visits, normalizedUrl, vaultNormalizedUrl, isDefaultPort);
                var bookmarkFolder = LookupUrlMap(bookmarks, normalizedUrl, vaultNormalizedUrl, isDefaultPort);
                var vaultNote = LookupVaultNote(vault.SavedUrls, vaultNormalizedUrl);
                var starred = IsStarred(vault.StarredUrls, vaultNormalizedUrl);
                var trackedInTriage = IsTrackedGitHubUrl(trackedUrls, vaultNormalizedUrl);

                var (firstSeenAt, lastActiveAt, lastLoadedAt, openMinutes, idleMinutes, idleSource, isIdle) =
                    ComputeTiming(tab, window, prior, visit, context.Now, threshold, chromeReportsLoaded);

                var signals = new List<string>();
                if (chromeReportsLoaded && !tab.Loaded)
                {
                    signals.Add("discarded by Chrome");
                }

                if (idleMinutes >= threshold && !(tab.Selected && !window.Minimized))
                {
                    signals.Add($"idle {FormatDuration(idleMinutes)} ({idleSource})");
                }
                else if (openMinutes >= 60)
                {
                    signals.Add($"open {FormatDuration(openMinutes)}");
                }

                if (vaultNote is not null)
                {
                    signals.Add($"in vault: {vaultNote}");
                }

                if (bookmarkFolder is not null)
                {
                    signals.Add($"bookmarked: {bookmarkFolder}");
                }

                if (starred)
                {
                    signals.Add("starred on GitHub");
                }

                if (trackedInTriage)
                {
                    signals.Add("tracked in rig triage");
                }

                var userDecision = prior?.UserDecision;
                var keepSingleHost = Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsedForRule)
                    && parsedForRule.Scheme is "http" or "https"
                    ? context.Rules?.MatchKeepSingleHost(parsedForRule)
                    : null;
                var isClaimedKeepSingle = keepSingleHost is not null && claimedKeepSingle.Add((profile, keepSingleHost));
                var matchedRule = Uri.TryCreate(rawUrl, UriKind.Absolute, out var ruleUri) && ruleUri.Scheme is "http" or "https"
                    ? context.Rules?.Match(ruleUri)
                    : null;

                var (bucket, category, disposition, reason, suggestedFolder, score, keeper) = ClassifyOne(
                    tab,
                    window,
                    rawUrl,
                    normalizedUrl,
                    immediateCloses.GetValueOrDefault(tab.RuntimeId),
                    vaultNote,
                    bookmarkFolder,
                    starred,
                    trackedInTriage,
                    openMinutes,
                    idleMinutes,
                    isIdle,
                    chromeReportsLoaded,
                    threshold,
                    context.IncludeStaleReview,
                    userDecision,
                    isClaimedKeepSingle ? keepSingleHost : null,
                    matchedRule,
                    signals);

                var effectiveFolder = !string.IsNullOrWhiteSpace(prior?.SuggestedFolder)
                    ? prior.SuggestedFolder
                    : suggestedFolder;

                var item = new TriagedTab(
                    TabKey: tabKey,
                    LiveTab: tab,
                    Profile: profile,
                    WindowHandle: window.Handle,
                    WindowNumber: windowNumber,
                    TabIndex: tab.Index,
                    RuntimeIdText: tab.RuntimeId.ToString(),
                    Url: rawUrl,
                    NormalizedUrl: normalizedUrl,
                    Title: tab.Title,
                    TabGroup: tab.Group?.Title ?? string.Empty,
                    Pinned: tab.Pinned,
                    Audible: tab.Audible,
                    Loaded: tab.Loaded,
                    Selected: tab.Selected,
                    Minimized: window.Minimized,
                    MemoryMb: tab.MemoryMb ?? 0,
                    FirstSeenAt: firstSeenAt,
                    LastSeenAt: context.Now,
                    LastActiveAt: lastActiveAt,
                    LastLoadedAt: lastLoadedAt,
                    LastVisitAt: visit?.LastVisitAt,
                    VisitCount: visit?.VisitCount ?? 0,
                    OpenNow: true,
                    Category: category,
                    Bucket: bucket,
                    Disposition: disposition,
                    Reason: reason,
                    VaultNote: vaultNote,
                    BookmarkFolder: bookmarkFolder,
                    Starred: starred,
                    SuggestedFolder: effectiveFolder,
                    IdleMinutes: idleMinutes,
                    OpenMinutes: openMinutes,
                    IdleSource: idleSource,
                    Score: score,
                    Signals: signals);

                triaged.Add(item);
                if (bucket == TabBuckets.AutoClose)
                {
                    autoCloses.Add(new TabTriageClose(item, reason, keeper));
                }
            }
        }

        var summary = Summarise(triaged, threshold);
        return new TabTriagePlan(triaged, autoCloses, summary);
    }

    private static readonly HashSet<string> RecoverableCategories = new(StringComparer.Ordinal)
    {
        "in-vault", "bookmarked", "tracked-triage", "search", "dashboard", "github-view",
    };

    /// <summary>
    /// Re-evaluates stored recoverable tab buckets (<see cref="TabBuckets.AutoClose"/> vs <see cref="TabBuckets.Review"/>)
    /// against <paramref name="idleThresholdMinutes"/> without mutating the database.
    /// </summary>
    public static IReadOnlyList<TriagedTab> ReevaluateForThreshold(IReadOnlyList<TriagedTab> tabs, int idleThresholdMinutes)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        var threshold = Math.Max(0, idleThresholdMinutes);
        var open = tabs.Where(tab => tab.OpenNow).ToList();
        var chromeReportsLoaded = open.Any(tab => tab.Loaded);
        var updated = new List<TriagedTab>(tabs.Count);

        foreach (var tab in tabs)
        {
            if (!tab.OpenNow
                || tab.Disposition is TabDispositions.Kept or TabDispositions.Snoozed
                || tab.Bucket is not (TabBuckets.AutoClose or TabBuckets.Review)
                || !RecoverableCategories.Contains(tab.Category))
            {
                updated.Add(tab);
                continue;
            }

            var activeNow = tab.Selected && !tab.Minimized;
            var discarded = chromeReportsLoaded && !tab.Loaded;
            var isIdle = !activeNow && (discarded || tab.IdleMinutes >= threshold);
            var baseReason = StripTrailingNote(tab.Reason);
            if (isIdle)
            {
                var timingNote = discarded ? "discarded by Chrome" : $"idle {FormatDuration(tab.IdleMinutes)}";
                updated.Add(tab with
                {
                    Bucket = TabBuckets.AutoClose,
                    Reason = $"{baseReason} ({timingNote})",
                    Score = -6,
                });
            }
            else
            {
                var waitNote = threshold > 0 ? $"recoverable once idle {FormatDuration(threshold)}" : "recoverable";
                updated.Add(tab with
                {
                    Bucket = TabBuckets.Review,
                    Reason = $"{baseReason} ({waitNote})",
                    Score = -2,
                });
            }
        }

        return updated;
    }

    private static string StripTrailingNote(string reason)
    {
        var open = reason.LastIndexOf(" (", StringComparison.Ordinal);
        if (open <= 0 || reason[^1] != ')')
        {
            return reason;
        }

        var suffix = reason[(open + 2)..^1];
        return suffix.StartsWith("idle ", StringComparison.Ordinal)
            || suffix.StartsWith("recoverable", StringComparison.Ordinal)
            || suffix == "discarded by Chrome"
            ? reason[..open]
            : reason;
    }

    /// <summary>Computes aggregate counts and memory totals over <paramref name="tabs"/>.</summary>
    public static TabTriageSummary Summarise(IEnumerable<TriagedTab> tabs, int idleThresholdMinutes = 60)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        var open = tabs.Where(tab => tab.OpenNow).ToList();
        var chromeReportsLoaded = open.Any(tab => tab.Loaded);
        return new TabTriageSummary(
            OpenTabs: open.Count,
            AutoCloseCount: open.Count(tab => tab.Bucket == TabBuckets.AutoClose),
            VaultCandidateCount: open.Count(tab => tab.Bucket == TabBuckets.VaultCandidate),
            ReviewCount: open.Count(tab => tab.Bucket == TabBuckets.Review),
            ProtectedCount: open.Count(tab => tab.Bucket == TabBuckets.Protected),
            VaultQueuedCount: open.Count(tab => tab.Disposition == TabDispositions.VaultQueued),
            IdleCount: open.Count(tab => !(tab.Selected && !tab.Minimized) && ((chromeReportsLoaded && !tab.Loaded) || tab.IdleMinutes >= idleThresholdMinutes)),
            DiscardedCount: chromeReportsLoaded ? open.Count(tab => !tab.Loaded) : 0,
            TotalMemoryMb: Math.Round(open.Sum(tab => tab.MemoryMb), 1),
            AutoCloseMemoryMb: Math.Round(open.Where(tab => tab.Bucket == TabBuckets.AutoClose).Sum(tab => tab.MemoryMb), 1));
    }

    /// <summary>Formats minutes as a compact human duration (for example <c>45m</c>, <c>2h 15m</c>, <c>3d 4h</c>).</summary>
    public static string FormatDuration(int minutes)
    {
        if (minutes <= 0)
        {
            return "<1m";
        }

        if (minutes < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{minutes}m");
        }

        var hours = minutes / 60;
        var remMinutes = minutes % 60;
        if (hours < 24)
        {
            return remMinutes == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{hours}h")
                : string.Create(CultureInfo.InvariantCulture, $"{hours}h {remMinutes}m");
        }

        var days = hours / 24;
        var remHours = hours % 24;
        return remHours == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{days}d")
            : string.Create(CultureInfo.InvariantCulture, $"{days}d {remHours}h");
    }

    /// <summary>Suggests an Obsidian vault destination folder following the <c>vault-triage</c> taxonomy.</summary>
    public static string SuggestVaultFolder(string title, Uri? uri, string category)
    {
        var haystack = $"{title} {uri?.Host ?? string.Empty} {uri?.AbsolutePath ?? string.Empty}".ToLowerInvariant();
        if (category == "design-reference" || ContainsAny(haystack, "design system", "typography", "figma", "dribbble", "mobbin", "ux", "color palette", "colour palette"))
        {
            return "Resources/Design/";
        }

        if (ContainsAny(haystack, "mcp", "model context protocol", "agentic", "coding agent", "claude code", "codex", "agent memory", "subagent", "skills", "agents", "agent-", " agent"))
        {
            return "Resources/Engineering/AI/Agents/";
        }

        if (ContainsAny(haystack, "llm", "transformer", "arxiv", "anthropic", "openai", "gemini", "deepmind", "prompt", "vector embedding", "embeddings", "inference", "fine-tun"))
        {
            return "Resources/Engineering/AI/";
        }

        if (ContainsAny(haystack, "sqlite", "postgres", "duckdb", "database", "mvcc", "b-tree", "lsm", "clickhouse", "storage engine"))
        {
            return "Resources/Engineering/Databases/";
        }

        if (ContainsAny(haystack, "distributed", "consensus", "raft", "kafka", "queue", "replication", "sharding", "kubernetes"))
        {
            return "Resources/Engineering/Distributed-Systems/";
        }

        if (ContainsAny(haystack, "dotnet", ".net", "csharp", "c#", "fsharp", "f#", "nuget", "aspnet", "msbuild", "roslyn"))
        {
            return "Resources/Engineering/DotNet/";
        }

        if (ContainsAny(haystack, "react", "typescript", "tailwind", "playwright", "css", "frontend", "browser", "webgpu", "vite"))
        {
            return "Resources/Engineering/Frontend/";
        }

        if (ContainsAny(haystack, "architecture", "system design", "oauth", "authorization", "zero trust", "c4 model"))
        {
            return "Resources/Engineering/Architecture/";
        }

        if (ContainsAny(haystack, "refactor", "testing", "ci/cd", "code review", "observability", "opentelemetry", "git worktree"))
        {
            return "Resources/Engineering/Engineering-Process/";
        }

        if (ContainsAny(haystack, "cli", "terminal", "neovim", "tmux", "ghostty", "ripgrep", "brew", "devtools"))
        {
            return "Resources/Tools/";
        }

        if (ContainsAny(haystack, "management", "leadership", "engineering manager", "1:1", "feedback"))
        {
            return "Resources/Leadership/";
        }

        if (ContainsAny(haystack, "staff engineer", "principal engineer", "career", "promotion"))
        {
            return "Resources/Career/";
        }

        return "Resources/Inbox/";
    }

    private static (string Bucket, string Category, string Disposition, string Reason, string? SuggestedFolder, int Score, ChromeTab? Keeper) ClassifyOne(
        ChromeTab tab,
        ChromeWindow window,
        string rawUrl,
        string normalizedUrl,
        (string Category, string Reason, ChromeTab? Keeper) immediateClose,
        string? vaultNote,
        string? bookmarkFolder,
        bool starred,
        bool trackedInTriage,
        int openMinutes,
        int idleMinutes,
        bool isIdle,
        bool chromeReportsLoaded,
        int threshold,
        bool includeStaleReview,
        string? userDecision,
        string? keepSingleHost,
        TabTriageRule? matchedRule,
        List<string> signals)
    {
        var disposition = userDecision ?? TabDispositions.Open;
        var hasHttpUrl = Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
        var isLocalDev = hasHttpUrl && IsLocalHost(uri!.Host);

        // 1. Absolute protection: calls, live audio/video, pinned, or currently active tab in a visible window.
        var protection = ProtectionReason(tab, window, uri);
        if (protection is not null)
        {
            var metadataOnly = tab.EvidenceUnknown && protection == "Tab metadata unavailable (protected for safety)";
            // Explicit user keep/snooze overrides the metadata-unavailable finished-PR auto-close bypass.
            if (metadataOnly && userDecision is TabDispositions.Kept or TabDispositions.Snoozed)
            {
                var note = userDecision == TabDispositions.Kept ? "Kept by user" : "Snoozed by user";
                return (TabBuckets.Review, "user-override", userDecision, note, null, 20, null);
            }

            // Merged/closed PRs planned without native evidence are already vetted by PrPrune.
            if (immediateClose.Category is "pr-merged" or "pr-closed"
                && tab.EvidenceUnknown
                && !tab.Selected
                && userDecision is not (TabDispositions.Kept or TabDispositions.Snoozed))
            {
                return (TabBuckets.AutoClose, immediateClose.Category, disposition, immediateClose.Reason, null, -10, immediateClose.Keeper);
            }

            return (TabBuckets.Protected, "protected", disposition, protection, null, 100, null);
        }

        // 2. Explicit user keep/snooze overrides auto-close.
        if (userDecision is TabDispositions.Kept or TabDispositions.Snoozed)
        {
            var note = userDecision == TabDispositions.Kept ? "Kept by user" : "Snoozed by user";
            return (TabBuckets.Review, "user-override", userDecision, note, null, 20, null);
        }

        // 2b. Configured single-tab-per-profile keeps (for example a single Gmail or Calendar tab).
        if (keepSingleHost is not null)
        {
            signals.Add($"rule: keep single ({keepSingleHost})");
            return (TabBuckets.Protected, "rule-keep-single", disposition, $"Configured single keep ({keepSingleHost})", null, 95, null);
        }

        // 3. Immediate easy closes: merged/closed/superseded PRs, exact duplicates, blank/new-tab/auth/404 pages.
        if (immediateClose.Category is not null)
        {
            return (TabBuckets.AutoClose, immediateClose.Category, disposition, immediateClose.Reason, null, -10, immediateClose.Keeper);
        }

        if (IsBlankOrInternal(rawUrl, tab.Title))
        {
            return (TabBuckets.AutoClose, "blank-internal", disposition, "Blank or browser-internal tab", null, -9, null);
        }

        if (IsTempScratchFile(rawUrl))
        {
            return (TabBuckets.AutoClose, "temp-scratch", disposition, "Temporary scratchpad file under /tmp", null, -8, null);
        }

        if (IsEphemeralAuthOrError(uri, tab.Title))
        {
            return (TabBuckets.AutoClose, "ephemeral", disposition, "Sign-in, redirect, or error page", null, -8, null);
        }

        // 3b. Configured URL triage rules (Keep / Recover / Discard) with staleness awareness.
        var ruleKeepExpired = false;
        if (matchedRule is not null)
        {
            var ruleReason = string.IsNullOrWhiteSpace(matchedRule.Reason)
                ? $"Rule {matchedRule.Disposition} ({matchedRule.Pattern})"
                : matchedRule.Reason;
            switch (matchedRule.Disposition)
            {
                case TabRuleDispositions.Keep:
                    if (matchedRule.MaxIdleMinutes is null || idleMinutes < matchedRule.MaxIdleMinutes.Value)
                    {
                        signals.Add($"rule: keep ({matchedRule.Pattern})");
                        return (TabBuckets.Review, "rule-keep", disposition, ruleReason, null, 15, null);
                    }

                    ruleKeepExpired = true;
                    signals.Add($"keep rule expired ({FormatDuration(idleMinutes)} >= {FormatDuration(matchedRule.MaxIdleMinutes.Value)})");
                    break;

                case TabRuleDispositions.Recover:
                    signals.Add($"rule: recover ({matchedRule.Pattern})");
                    if (isIdle)
                    {
                        var timing = chromeReportsLoaded && !tab.Loaded ? "discarded by Chrome" : $"idle {FormatDuration(idleMinutes)}";
                        return (TabBuckets.AutoClose, "rule-recover", disposition, $"{ruleReason} ({timing})", null, -6, null);
                    }

                    return (TabBuckets.Review, "rule-recover", disposition, $"{ruleReason} (recoverable once idle {FormatDuration(threshold)})", null, -2, null);

                case TabRuleDispositions.Discard:
                    signals.Add($"rule: discard ({matchedRule.Pattern})");
                    if (isIdle)
                    {
                        var timing = chromeReportsLoaded && !tab.Loaded ? "discarded by Chrome" : $"idle {FormatDuration(idleMinutes)}";
                        return (TabBuckets.AutoClose, "rule-discard", disposition, $"{ruleReason} ({timing})", null, -7, null);
                    }

                    return (TabBuckets.Review, "rule-discard", disposition, $"{ruleReason} (discard once idle {FormatDuration(threshold)})", null, -3, null);
            }
        }

        // 4. Recoverable tabs: auto-close once idle >= threshold (or discarded), otherwise surface as recoverable review.
        var recoverable = IdentifyRecoverable(tab.Title, uri, vaultNote, bookmarkFolder, trackedInTriage);
        if (recoverable is not null)
        {
            if (isIdle)
            {
                var timingNote = chromeReportsLoaded && !tab.Loaded
                    ? "discarded by Chrome"
                    : $"idle {FormatDuration(idleMinutes)}";
                return (TabBuckets.AutoClose, recoverable.Value.Category, disposition, $"{recoverable.Value.Reason} ({timingNote})", null, -6, null);
            }

            var waitNote = threshold > 0
                ? $"recoverable once idle {FormatDuration(threshold)}"
                : "recoverable";
            return (TabBuckets.Review, recoverable.Value.Category, disposition, $"{recoverable.Value.Reason} ({waitNote})", null, -2, null);
        }

        // 5. Vault candidates: articles, docs, repos, X posts, design refs, starred repos not already in the vault.
        if (vaultNote is null && !isLocalDev && userDecision != TabDispositions.Dropped)
        {
            var vaultEval = EvaluateVaultCandidate(tab.Title, uri, normalizedUrl, starred, openMinutes, signals);
            if (vaultEval is not null)
            {
                var folder = SuggestVaultFolder(tab.Title, uri, vaultEval.Value.Category);
                return (TabBuckets.VaultCandidate, vaultEval.Value.Category, disposition, vaultEval.Value.Reason, folder, vaultEval.Value.Score, null);
            }
        }

        // 6. Optional stale-review cleanup when explicitly enabled by the user (includes expired keep-rule localhost tabs).
        if (includeStaleReview && isIdle && (!isLocalDev || ruleKeepExpired) && userDecision != TabDispositions.VaultQueued)
        {
            var timing = chromeReportsLoaded && !tab.Loaded ? "discarded by Chrome" : $"idle {FormatDuration(idleMinutes)}";
            return (TabBuckets.AutoClose, "stale-idle", disposition, $"Idle tab ({timing})", null, -4, null);
        }

        // 7. Everything else stays in Review with truthful context.
        var reviewCategory = isLocalDev ? "local-dev" : PrPrune.RefFromTitle(tab.Title) is not null ? "open-pr" : "general";
        var reviewReason = isLocalDev
            ? "Local development server"
            : isIdle
                ? $"Idle {FormatDuration(idleMinutes)} — review to close or save"
                : openMinutes >= 60
                    ? $"Open {FormatDuration(openMinutes)} — review"
                    : "Active or recently opened tab";
        return (TabBuckets.Review, reviewCategory, disposition, reviewReason, null, 0, null);
    }

    private static (string Category, string Reason)? IdentifyRecoverable(
        string title,
        Uri? uri,
        string? vaultNote,
        string? bookmarkFolder,
        bool trackedInTriage)
    {
        if (vaultNote is not null)
        {
            return ("in-vault", $"Already in Obsidian vault ({vaultNote})");
        }

        if (bookmarkFolder is not null)
        {
            return ("bookmarked", $"Bookmarked in Chrome ({bookmarkFolder})");
        }

        if (trackedInTriage)
        {
            return ("tracked-triage", "Already tracked in rig triage");
        }

        if (IsSearchPage(title, uri))
        {
            return ("search", "Search results page (recoverable)");
        }

        if (IsGenericDashboard(title, uri))
        {
            return ("dashboard", "App home, settings, or dashboard (easy to reopen)");
        }

        if (IsRecoverableGitHubView(uri))
        {
            return ("github-view", "GitHub commit/codespace/install view (recoverable in GitHub)");
        }

        return null;
    }

    private static (string Category, string Reason, int Score)? EvaluateVaultCandidate(
        string title,
        Uri? uri,
        string normalizedUrl,
        bool starred,
        int openMinutes,
        List<string> signals)
    {
        if (uri is null)
        {
            return null;
        }

        var host = NormalizeHost(uri.Host);
        var path = uri.AbsolutePath.TrimEnd('/');
        if (host == "github.com")
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            // Never suggest PRs, issues, commits, settings, codespaces, or the user's own obsidian-vault repo as vault candidates.
            if (segments.Length >= 2 && segments[1].Equals("obsidian-vault", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (segments.Length >= 3 && GitHubNonVaultSections.Contains(segments[2]))
            {
                return null;
            }
        }

        var score = 0;
        string? category = null;
        string? primary = null;

        if (starred)
        {
            score += 4;
            category = "github-repo";
            primary = "Starred on GitHub — not yet in Obsidian vault";
        }

        if (ClassifyVaultUrl(host, path, normalizedUrl) is { } matched)
        {
            score += matched.Bonus;
            category ??= matched.Category;
            primary ??= matched.Primary;
            signals.Add(matched.Signal);
        }

        if (category is null || score < 2)
        {
            return null;
        }

        if (openMinutes >= 60)
        {
            score += 1;
        }

        if (openMinutes >= 1440)
        {
            score += 1;
        }

        if (title.Length > 0 && ContainsAny(title.ToLowerInvariant(), "guide", "architecture", "deep dive", "handbook", "rfc", "postmortem", "patterns"))
        {
            score += 1;
            signals.Add("reference title");
        }

        return (category, primary!, score);
    }

    private static (int Bonus, string Category, string Primary, string Signal)? ClassifyVaultUrl(
        string host,
        string path,
        string normalizedUrl)
    {
        if (host == "github.com")
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            // Repo root (`owner/repo`) or README/blob docs; skip PRs, issues, actions, settings, notifications, search.
            if (segments.Length == 2 && !IsGitHubNonRepoRoot(segments[0]))
            {
                return (2, "github-repo", $"GitHub repository ({segments[0]}/{segments[1]})", "github repo");
            }

            if (segments.Length >= 4 && segments[2] is "blob" or "tree" && path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                return (2, "reference-docs", "GitHub markdown guide", "markdown doc");
            }

            return null;
        }

        if (host is "x.com" or "twitter.com")
        {
            return XStatusPath().IsMatch(path) || normalizedUrl.StartsWith("https://x.com/i/status/", StringComparison.Ordinal)
                ? (2, "social-post", "X post / thread candidate for vault-capture", "x post")
                : null;
        }

        if (host.EndsWith(".substack.com", StringComparison.Ordinal) && path.StartsWith("/p/", StringComparison.Ordinal))
        {
            return (3, "article", "Substack essay", "newsletter essay");
        }

        if (DesignHosts.Contains(host))
        {
            return (2, "design-reference", $"Design reference ({host})", "design reference");
        }

        if (DocsHosts.Contains(host) || host.StartsWith("docs.", StringComparison.Ordinal) || host.EndsWith(".readthedocs.io", StringComparison.Ordinal) || host.EndsWith(".github.io", StringComparison.Ordinal))
        {
            return (2, "reference-docs", $"Technical documentation ({host})", "docs");
        }

        if (DiscussionHosts.Contains(host) && (path.StartsWith("/item", StringComparison.Ordinal) || path.StartsWith("/s/", StringComparison.Ordinal)))
        {
            return (2, "discussion", $"Engineering discussion ({host})", "discussion");
        }

        if (ArticleHosts.Contains(host) && path.Length > 1)
        {
            return (3, "article", $"Engineering article ({host})", "article");
        }

        if (host is "youtube.com" or "youtu.be" && (path.StartsWith("/watch", StringComparison.Ordinal) || host == "youtu.be"))
        {
            return (2, "video", "Video / talk", "video");
        }

        if (ArticlePath().IsMatch(path) && path.Length > 8)
        {
            return (2, "article", $"Article or post ({host})", "article path");
        }

        if (DocsPath().IsMatch(path))
        {
            return (2, "reference-docs", $"Guide or reference ({host})", "guide path");
        }

        if (host == "nuget.org" && path.StartsWith("/packages/", StringComparison.OrdinalIgnoreCase))
        {
            return (2, "reference-docs", "NuGet package reference", "nuget package");
        }

        return null;
    }

    private static (
        DateTimeOffset FirstSeenAt,
        DateTimeOffset? LastActiveAt,
        DateTimeOffset? LastLoadedAt,
        int OpenMinutes,
        int IdleMinutes,
        string IdleSource,
        bool IsIdle) ComputeTiming(
        ChromeTab tab,
        ChromeWindow window,
        TabPriorState? prior,
        ChromeVisit? visit,
        DateTimeOffset now,
        int threshold,
        bool chromeReportsLoaded)
    {
        var firstSeenAt = prior?.FirstSeenAt ?? now;
        var activeNow = tab.Selected && !window.Minimized;
        var discarded = chromeReportsLoaded && !tab.Loaded;
        var lastActiveAt = activeNow ? now : prior?.LastActiveAt;
        var lastLoadedAt = tab.Loaded ? now : prior?.LastLoadedAt;

        var observedOpenMinutes = (int)Math.Max(0, (now - firstSeenAt).TotalMinutes);
        var historyAgeMinutes = visit is not null ? (int)Math.Max(0, (now - visit.LastVisitAt).TotalMinutes) : (int?)null;
        var openMinutes = Math.Max(observedOpenMinutes, historyAgeMinutes ?? 0);

        int idleMinutes;
        string idleSource;
        if (activeNow)
        {
            idleMinutes = 0;
            idleSource = "active";
        }
        else if (lastActiveAt is not null)
        {
            var latestActivity = visit is not null && visit.LastVisitAt > lastActiveAt.Value
                ? visit.LastVisitAt
                : lastActiveAt.Value;
            idleMinutes = (int)Math.Max(0, (now - latestActivity).TotalMinutes);
            idleSource = discarded
                ? "discarded"
                : latestActivity > lastActiveAt.Value ? "chrome_history" : "observed";
        }
        else if (discarded)
        {
            idleMinutes = Math.Max(openMinutes, threshold);
            idleSource = "discarded";
        }
        else if (historyAgeMinutes is not null && historyAgeMinutes.Value >= observedOpenMinutes)
        {
            idleMinutes = historyAgeMinutes.Value;
            idleSource = "chrome_history";
        }
        else if (observedOpenMinutes > 0)
        {
            idleMinutes = observedOpenMinutes;
            idleSource = "observed";
        }
        else
        {
            idleMinutes = 0;
            idleSource = "just_seen";
        }

        var isIdle = !activeNow && (discarded || idleMinutes >= threshold);
        return (firstSeenAt, lastActiveAt, lastLoadedAt, openMinutes, idleMinutes, idleSource, isIdle);
    }

    internal static string? ProtectionReason(ChromeTab tab, ChromeWindow window, Uri? uri)
    {
        if (SiteRules.IsCall(tab.Title) || (uri is not null && SiteRules.IsCallRoom(uri)))
        {
            return "Active or open video call";
        }

        if (tab.Audible)
        {
            return "Playing or recording live media";
        }

        if (tab.Pinned)
        {
            return "Pinned tab";
        }

        if (tab.Selected && !window.Minimized)
        {
            return "Active tab in visible window";
        }

        if (tab.EvidenceUnknown)
        {
            return "Tab metadata unavailable (protected for safety)";
        }

        return null;
    }

    private static bool IsBlankOrInternal(string rawUrl, string title)
    {
        if (rawUrl.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase)
            || rawUrl.StartsWith("chrome://newtab", StringComparison.OrdinalIgnoreCase)
            || rawUrl.StartsWith("chrome://new-tab-page", StringComparison.OrdinalIgnoreCase)
            || rawUrl.StartsWith("chrome://whats-new", StringComparison.OrdinalIgnoreCase)
            || rawUrl.StartsWith("edge://newtab", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var stripped = UnicodeText.Strip(title);
        return stripped.Length == 0 || stripped.Equals("New Tab", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTempScratchFile(string rawUrl) =>
        rawUrl.StartsWith("file:///private/tmp/", StringComparison.OrdinalIgnoreCase)
        || rawUrl.StartsWith("file:///tmp/", StringComparison.OrdinalIgnoreCase);

    private static bool IsEphemeralAuthOrError(Uri? uri, string title)
    {
        if (uri is not null)
        {
            var host = NormalizeHost(uri.Host);
            if (EphemeralHosts.Contains(host)
                || host.EndsWith(".auth0.com", StringComparison.Ordinal)
                || host.StartsWith("accounts.", StringComparison.Ordinal))
            {
                return true;
            }

            if (uri.AbsolutePath.Contains("/oauth", StringComparison.OrdinalIgnoreCase)
                && (uri.AbsolutePath.Contains("authorize", StringComparison.OrdinalIgnoreCase)
                    || uri.AbsolutePath.Contains("device", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return EphemeralTitle().IsMatch(UnicodeText.Strip(title));
    }

    private static bool IsSearchPage(string title, Uri? uri)
    {
        var stripped = UnicodeText.Strip(title);
        if (stripped.EndsWith(" - Google Search", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (uri is null)
        {
            return false;
        }

        var host = NormalizeHost(uri.Host);
        var path = uri.AbsolutePath;
        if (host.StartsWith("google.", StringComparison.Ordinal) && path.StartsWith("/search", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (SearchHosts.Contains(host) && (path.StartsWith("/search", StringComparison.OrdinalIgnoreCase) || uri.Query.Contains("q=", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return host switch
        {
            "github.com" => path.Equals("/search", StringComparison.OrdinalIgnoreCase),
            "npmjs.com" => path.Equals("/search", StringComparison.OrdinalIgnoreCase),
            "nuget.org" => path.Equals("/packages", StringComparison.OrdinalIgnoreCase) && uri.Query.Contains("q=", StringComparison.OrdinalIgnoreCase),
            "stackoverflow.com" => path.Equals("/search", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static bool IsGenericDashboard(string title, Uri? uri)
    {
        var stripped = UnicodeText.Strip(title);
        if (DashboardTitle().IsMatch(stripped))
        {
            return true;
        }

        if (uri is null)
        {
            return false;
        }

        var host = NormalizeHost(uri.Host);
        var path = uri.AbsolutePath.TrimEnd('/');
        if (host == "github.com")
        {
            return path.Length == 0
                || GitHubDashboardPaths.Contains(path)
                || path.StartsWith("/settings/billing", StringComparison.OrdinalIgnoreCase)
                || GitHubListPath().IsMatch(path);
        }

        if (path.EndsWith("/billing", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/settings/billing", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/settings/account", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/onboarding", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/pricing", StringComparison.OrdinalIgnoreCase)
            || (host == "play.google.com" && path.Contains("/subscriptions", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (host is "grok.com" or "anthropic.com" or "developer.mend.io")
        {
            return path.Length == 0 || host == "developer.mend.io";
        }

        if (DashboardHosts.Contains(host))
        {
            // Keep deep document/thread pages in review; only home/inbox/new-chat shells are generic dashboards.
            return host switch
            {
                "claude.ai" => path.Length == 0 || ClaudeShellPaths.Contains(path),
                "chatgpt.com" or "chat.openai.com" => path.Length == 0 || path.StartsWith("/settings", StringComparison.OrdinalIgnoreCase),
                "mail.google.com" => !uri.Fragment.Contains('/', StringComparison.Ordinal) || GmailShellFragments.Contains(uri.Fragment),
                "drive.google.com" => path.Length == 0 || path.StartsWith("/drive", StringComparison.OrdinalIgnoreCase),
                "calendar.google.com" => true,
                _ => path.Length == 0 || GenericShellPaths.Contains(path),
            };
        }

        return host.EndsWith(".console.aws.amazon.com", StringComparison.Ordinal)
            && (path.Length == 0 || path.StartsWith("/console/home", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRecoverableGitHubView(Uri? uri)
    {
        if (uri is null || NormalizeHost(uri.Host) != "github.com")
        {
            return false;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        return path.StartsWith("/codespaces/", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/settings/installations/", StringComparison.OrdinalIgnoreCase)
            || GitHubCommitPath().IsMatch(path);
    }

    private static bool IsTrackedGitHubUrl(IReadOnlySet<string> trackedUrls, string normalizedUrl)
    {
        if (normalizedUrl.Length == 0 || trackedUrls.Count == 0)
        {
            return false;
        }

        if (trackedUrls.Contains(normalizedUrl))
        {
            return true;
        }

        // Match GitHub PR/issue subpages (e.g. /pull/513/changes or /pull/513/files) against the tracked root URL.
        if (Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var uri) && NormalizeHost(uri.Host) == "github.com")
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 4 && segments[2] is "pull" or "issues")
            {
                var root = $"https://github.com/{segments[0].ToLowerInvariant()}/{segments[1].ToLowerInvariant()}/{segments[2]}/{segments[3]}";
                return trackedUrls.Contains(root);
            }
        }

        return false;
    }

    private static bool IsLocalHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("127.0.0.1", StringComparison.Ordinal)
        || host.Equals("::1", StringComparison.Ordinal)
        || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);

    private static bool IsGitHubNonRepoRoot(string firstSegment) =>
        GitHubNonRepoRoots.Contains(firstSegment);

    private static string NormalizeHost(string host)
    {
        var lower = host.ToLowerInvariant();
        return lower.StartsWith("www.", StringComparison.Ordinal) ? lower[4..] : lower;
    }

    private static string? LookupVaultNote(IReadOnlyDictionary<string, string> savedUrls, string normalizedUrl)
    {
        if (normalizedUrl.Length == 0)
        {
            return null;
        }

        if (savedUrls.TryGetValue(normalizedUrl, out var exact))
        {
            return exact;
        }

        // Also match a GitHub repo root if the tab is on a subpage? No: only exact page matches count as "already saved".
        return null;
    }

    private static bool IsStarred(IReadOnlySet<string> starredUrls, string normalizedUrl)
    {
        if (normalizedUrl.Length == 0 || starredUrls.Count == 0)
        {
            return false;
        }

        if (starredUrls.Contains(normalizedUrl))
        {
            return true;
        }

        // If on a GitHub repo root or markdown doc, check its repo root too (never PRs/issues/commits).
        if (Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var uri)
            && NormalizeHost(uri.Host) == "github.com")
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 2
                || (segments.Length >= 4 && segments[2] is "blob" or "tree" && uri.AbsolutePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
            {
                var repoRoot = $"https://github.com/{segments[0].ToLowerInvariant()}/{segments[1].ToLowerInvariant()}";
                return starredUrls.Contains(repoRoot);
            }
        }

        return false;
    }

    private static TValue? LookupUrlMap<TValue>(
        IReadOnlyDictionary<string, TValue>? map,
        string portAwareUrl,
        string portlessUrl,
        bool isDefaultPort)
    {
        if (map is null || portAwareUrl.Length == 0)
        {
            return default;
        }

        if (map.TryGetValue(portAwareUrl, out var exact))
        {
            return exact;
        }

        // Fall back to portless keys only when the tab itself uses a default port so :8443 never matches :9443.
        return isDefaultPort && portlessUrl.Length > 0 && map.TryGetValue(portlessUrl, out var fallback)
            ? fallback
            : default;
    }

    private static IReadOnlyDictionary<string, TValue>? LookupProfileMap<TValue>(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, TValue>>? map,
        ChromeWindow window)
    {
        if (map is null)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(window.ProfileDir) && map.TryGetValue(window.ProfileDir, out var byDir))
        {
            return byDir;
        }

        return map.TryGetValue(window.ProfileKey, out var byKey) ? byKey : null;
    }

    private static string BuildBaseKey(string profile, string normalizedUrl, string rawUrl, string title)
    {
        if (normalizedUrl.Length > 0)
        {
            return $"{profile}|{normalizedUrl}";
        }

        if (rawUrl.Length > 0)
        {
            return $"{profile}|{rawUrl}";
        }

        return $"{profile}|title:{UnicodeText.Strip(title)}";
    }

    private static readonly Dictionary<CloseKind, string> PrCategoryByKind = new()
    {
        [CloseKind.Merged] = "pr-merged",
        [CloseKind.Closed] = "pr-closed",
        [CloseKind.Duplicate] = "pr-duplicate",
        [CloseKind.Stack] = "pr-superseded",
        [CloseKind.Queue] = "pr-queued",
    };

    private static string PrCategory(CloseKind kind) =>
        PrCategoryByKind.GetValueOrDefault(kind, "pr-close");

    private static bool ContainsAny(string haystack, params string[] needles) =>
        needles.Any(needle => haystack.Contains(needle, StringComparison.Ordinal));

    [GeneratedRegex(@"^(?:Sign in|Log in|Log In|Login|Page not found|404\b|Redirecting|Verify Session|Two-factor authentication|OAuth application authorized|Authorize Application|Sign in to your account|Sign in to GitHub|Sign in - Google Accounts|Amazon Web Services Sign-In)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EphemeralTitle();

    [GeneratedRegex(@"^(?:GitHub|Google|Gmail|Google Drive|(?:Home|My Drive) - Google Drive|Vercel|Slack|Kibana|Asana|Miro|Claude|Claude Code|New (?:chat|task) - Claude|(?:My )?Dashboard|Console home \| .+)$", RegexOptions.CultureInvariant)]
    private static partial Regex DashboardTitle();

    [GeneratedRegex(@"^/[^/]+/[^/]+/(?:pulls|issues|actions|releases|branches|commits(?:/.*)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GitHubListPath();

    [GeneratedRegex(@"^/[^/]+/[^/]+/commit/[0-9a-f]{7,40}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GitHubCommitPath();

    [GeneratedRegex(@"^/[^/]+/status/\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XStatusPath();

    [GeneratedRegex(@"/(?:blog|posts|post|articles|article|essays|essay|engineering|writing|notes|p)/\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArticlePath();

    [GeneratedRegex(@"/(?:docs|documentation|guide|guides|reference|rfc|manual|handbook)(?:/|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DocsPath();
}
