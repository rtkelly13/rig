using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Rig.Core.Text;

namespace Rig.Core.Exploration;

/// <summary>Allowed vocabulary and normalization rules for online exploration sources and visited URLs.</summary>
public static partial class ExplorationVocabulary
{
    /// <summary>Default timezone used when a source does not specify one.</summary>
    public const string DefaultTimezone = "Europe/London";

    /// <summary>Fallback timezone used when a configured timezone cannot be resolved.</summary>
    public const string FallbackTimezone = "UTC";

    /// <summary>Default maximum items to inspect per source run.</summary>
    public const int DefaultMaxItems = 10;

    /// <summary>Upper bound on <c>max_items</c> per source.</summary>
    public const int MaxItemsLimit = 500;

    /// <summary>Allowed source kinds.</summary>
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "feed", "releases", "changelog", "blog", "docs",
    };

    /// <summary>Allowed built-in schedule presets.</summary>
    public static readonly IReadOnlySet<string> Cadences = new HashSet<string>(StringComparer.Ordinal)
    {
        "hourly", "every-6h", "daily", "weekdays", "weekly", "monthly", "manual",
    };

    /// <summary>Allowed source priority tiers.</summary>
    public static readonly IReadOnlySet<string> Priorities = new HashSet<string>(StringComparer.Ordinal)
    {
        "high", "normal", "low",
    };

    /// <summary>Allowed per-URL recheck policies.</summary>
    public static readonly IReadOnlySet<string> RecheckPolicies = new HashSet<string>(StringComparer.Ordinal)
    {
        "once", "daily", "weekly", "monthly", "always",
    };

    /// <summary>Allowed exploration verdicts.</summary>
    public static readonly IReadOnlySet<string> Verdicts = new HashSet<string>(StringComparer.Ordinal)
    {
        "kept", "watchlist", "dropped", "feed", "reference", "saved",
    };

    /// <summary>Validates and normalizes a source kind.</summary>
    /// <exception cref="ArgumentException">The kind is not in <see cref="Kinds"/>.</exception>
    public static string NormalizeKind(string? value) =>
        RequireFrom(value, Kinds, "kind");

    /// <summary>Validates and normalizes a source cadence preset.</summary>
    /// <exception cref="ArgumentException">The cadence is not in <see cref="Cadences"/>.</exception>
    public static string NormalizeCadence(string? value) =>
        RequireFrom(value, Cadences, "cadence");

    /// <summary>Validates and normalizes a source priority.</summary>
    /// <exception cref="ArgumentException">The priority is not in <see cref="Priorities"/>.</exception>
    public static string NormalizePriority(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "normal" : RequireFrom(value, Priorities, "priority");

    /// <summary>Validates and normalizes a URL recheck policy.</summary>
    /// <exception cref="ArgumentException">The policy is not in <see cref="RecheckPolicies"/>.</exception>
    public static string NormalizeRecheckPolicy(string? value) =>
        RequireFrom(value, RecheckPolicies, "recheck_policy");

    /// <summary>Validates and normalizes an optional verdict, returning null when blank.</summary>
    /// <exception cref="ArgumentException">The verdict is non-empty and not in <see cref="Verdicts"/>.</exception>
    public static string? NormalizeOptionalVerdict(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : RequireFrom(value, Verdicts, "verdict");

    /// <summary>Validates <paramref name="maxItems"/> is between 1 and <see cref="MaxItemsLimit"/>.</summary>
    /// <exception cref="ArgumentException">The value is out of range.</exception>
    public static int ValidateMaxItems(int? maxItems)
    {
        var value = maxItems ?? DefaultMaxItems;
        return value is >= 1 and <= MaxItemsLimit
            ? value
            : throw new ArgumentException($"max_items must be between 1 and {MaxItemsLimit}.", nameof(maxItems));
    }

    /// <summary>Normalizes an HTTP(S) URL using <see cref="UrlNormalization.TryNormalize"/> or throws.</summary>
    /// <exception cref="ArgumentException">The URL is empty, malformed, or not HTTP(S).</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URLs are kept as text; System.Uri validates them.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1055", Justification = "URLs are kept as text; System.Uri validates them.")]
    public static string NormalizeHttpUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            throw new ArgumentException("url is required.", nameof(rawUrl));
        }

        var normalized = UrlNormalization.TryNormalize(rawUrl.Trim());
        return normalized.Length > 0 && UrlNormalization.IsHttp(normalized)
            ? normalized
            : throw new ArgumentException($"Expected an http or https URL: {rawUrl}", nameof(rawUrl));
    }

    /// <summary>
    /// Normalizes an optional HTTP(S) machine/endpoint URL while preserving explicit non-default ports,
    /// returning null when null or whitespace.
    /// </summary>
    /// <exception cref="ArgumentException">The URL is non-empty and malformed or not HTTP(S).</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URLs are kept as text; System.Uri validates them.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1055", Justification = "URLs are kept as text; System.Uri validates them.")]
    public static string? NormalizeOptionalHttpUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return null;
        }

        var normalized = UrlNormalization.TryNormalizeWithPort(rawUrl.Trim());
        return normalized.Length > 0 && UrlNormalization.IsHttp(normalized)
            ? normalized
            : throw new ArgumentException($"Expected an http or https URL: {rawUrl}", nameof(rawUrl));
    }

    /// <summary>Validates and normalizes a sync peer base URL (HTTP/HTTPS, trimming trailing slashes).</summary>
    /// <exception cref="ArgumentException">The peer URL is empty, malformed, not HTTP(S), or contains a query/fragment/userinfo.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URLs are kept as text; System.Uri validates them.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1055", Justification = "URLs are kept as text; System.Uri validates them.")]
    public static string NormalizePeerUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            throw new ArgumentException("peer_url is required.", nameof(rawUrl));
        }

        var trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new ArgumentException($"Expected an http or https peer URL: {rawUrl}", nameof(rawUrl));
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException($"Peer URL must not include credentials, query parameters, or fragments: {rawUrl}", nameof(rawUrl));
        }

        return trimmed.TrimEnd('/');
    }

    /// <summary>Extracts the lowercase host from a normalized HTTP(S) URL.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URLs are kept as text; System.Uri parses them.")]
    public static string ExtractHost(string normalizedUrl)
    {
        ArgumentException.ThrowIfNullOrEmpty(normalizedUrl);
        return new Uri(normalizedUrl, UriKind.Absolute).Host.ToLowerInvariant();
    }

    /// <summary>Validates an explicit source id or derives a kebab-case slug from <paramref name="fallback"/>.</summary>
    /// <exception cref="ArgumentException">The id is empty or contains unsupported characters.</exception>
    public static string NormalizeId(string? id, string fallback)
    {
        var candidate = string.IsNullOrWhiteSpace(id) ? Slugify(fallback) : id.Trim().ToLowerInvariant();
        if (candidate.Length == 0 || !ValidId().IsMatch(candidate))
        {
            throw new ArgumentException($"Invalid source id '{candidate}'. Use lowercase letters, digits, hyphens, or underscores.", nameof(id));
        }

        return candidate;
    }

    /// <summary>Produces a lowercase kebab-case slug from arbitrary text.</summary>
    public static string Slugify(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(text.Length);
        var previousDash = false;
        foreach (var ch in text.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                builder.Append(ch);
                previousDash = false;
            }
            else if (!previousDash && builder.Length > 0)
            {
                builder.Append('-');
                previousDash = true;
            }
        }

        return builder.ToString().Trim('-');
    }

    private static string RequireFrom(string? value, IReadOnlySet<string> allowed, string field)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return allowed.Contains(normalized)
            ? normalized
            : throw new ArgumentException($"Invalid {field} '{value}'. Allowed: {string.Join(", ", allowed.Order(StringComparer.Ordinal))}.", field);
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidId();
}

/// <summary>A configured exploration website stored in <c>exploration_sources</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Stored normalized URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Stored normalized URL text.")]
public sealed record ExplorationSource(
    string Id,
    string Name,
    string Url,
    string Kind,
    string Cadence,
    string? ScheduleCron,
    string Timezone,
    string Priority,
    int MaxItems,
    bool Enabled,
    string Topics,
    string Notes,
    string? LastCheckedAt,
    string? NextCheckAt,
    string UpdatedAt,
    string? DeletedAt = null,
    string? MachineUrl = null)
{
    /// <summary>The URL agents should fetch: <see cref="MachineUrl"/> when provided, otherwise <see cref="Url"/>.</summary>
    [JsonIgnore]
    public string EffectiveFetchUrl => MachineUrl ?? Url;
}

/// <summary>Input fields for creating or updating an exploration source.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Raw URL text normalized on save.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Raw URL text normalized on save.")]
public sealed record ExplorationSourceInput(
    string? Id,
    string Name,
    string Url,
    string Kind,
    string Cadence,
    string? ScheduleCron = null,
    string? Timezone = null,
    string? Priority = null,
    int? MaxItems = null,
    bool Enabled = true,
    string? Topics = null,
    string? Notes = null,
    bool ResetDue = false,
    bool CreateOnly = false,
    string? MachineUrl = null);

/// <summary>A tracked visited URL stored in <c>explored_urls</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Stored URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Stored URL text.")]
public sealed record ExploredUrl(
    string NormalizedUrl,
    string RawUrl,
    string Host,
    string? SourceId,
    string RecheckPolicy,
    string? NextCheckAt,
    string FirstSeenAt,
    string LastSeenAt,
    int VisitCount,
    string? Etag,
    string? ContentHash,
    string? Verdict,
    string? NotePath,
    string? Reason,
    string? UpdatedAt = null);

/// <summary>Payload for recording a visit to a URL in <c>explored_urls</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Raw URL text normalized on save.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Raw URL text normalized on save.")]
public sealed record RecordVisitRequest(
    string RawUrl,
    string? RecheckPolicy = null,
    string? SourceId = null,
    string? Verdict = null,
    string? NotePath = null,
    string? Reason = null,
    string? Etag = null,
    string? ContentHash = null);

/// <summary>Read-only vault URL context injected by the composition root (keeps Exploration independent of Vault).</summary>
/// <param name="SavedUrls">Normalized URL to vault-relative note path.</param>
/// <param name="StarredUrls">Normalized URLs of repositories starred on GitHub.</param>
public sealed record ExplorationVaultContext(
    IReadOnlyDictionary<string, string> SavedUrls,
    IReadOnlySet<string> StarredUrls)
{
    /// <summary>An empty vault context when no vault is configured or present.</summary>
    public static ExplorationVaultContext Empty { get; } = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>Result of checking whether a URL should be visited or skipped.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Normalized URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Normalized URL text.")]
public sealed record UrlCheckResult(
    string Status,
    string Reason,
    string NormalizedUrl,
    int VisitCount,
    string? RecheckPolicy,
    string? LastSeenAt,
    string? NextCheckAt,
    string? Verdict,
    string? NotePath,
    string? VaultNote,
    bool Starred);

/// <summary>Outcome of idempotently seeding exploration sources from a catalog file.</summary>
public sealed record SeedResult(
    int Added,
    int Skipped,
    int Total,
    IReadOnlyList<string> AddedIds);

/// <summary>Aggregate summary statistics for the exploration dashboard.</summary>
public sealed record ExplorationStats(
    int ActiveSources,
    int DueSources,
    int DisabledSources,
    int TrackedUrls,
    int DueUrls,
    string? NextScheduledCheck);

/// <summary>Filtered exploration snapshot combining sources, tracked URLs, and summary stats.</summary>
public sealed record ExplorationSnapshot(
    IReadOnlyList<ExplorationSource> Sources,
    IReadOnlyList<ExploredUrl> Urls,
    ExplorationStats Stats);

/// <summary>Configured sync peer and last sync telemetry stored in <c>exploration_sync_state</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Stored peer base URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Stored peer base URL text.")]
public sealed record ExplorationSyncState(
    string? PeerUrl,
    string? LastSyncedAt,
    string? LastStatus,
    string? LastError)
{
    /// <summary>Empty state when no sync peer is configured.</summary>
    public static ExplorationSyncState Empty { get; } = new(null, null, null, null);
}

/// <summary>Full bidirectional sync payload containing all sources (including tombstones) and tracked URLs.</summary>
public sealed record ExplorationSyncPayload(
    IReadOnlyList<ExplorationSource> Sources,
    IReadOnlyList<ExploredUrl> Urls);

/// <summary>Counts of rows added, updated, or tombstoned while merging a remote sync payload.</summary>
public sealed record ExplorationSyncMergeStats(
    int SourcesAdded,
    int SourcesUpdated,
    int SourcesTombstoned,
    int UrlsAdded,
    int UrlsUpdated)
{
    /// <summary>All-zero merge counts for a converged or failed sync.</summary>
    public static ExplorationSyncMergeStats Zero { get; } = new(0, 0, 0, 0, 0);
}

/// <summary>Wire envelope returned by <c>POST /api/ops/explore/sync</c>: the server's post-merge state and merge stats.</summary>
public sealed record ExplorationSyncExchange(
    ExplorationSyncPayload Payload,
    ExplorationSyncMergeStats Stats);

/// <summary>Outcome of an outbound bidirectional peer sync run by <see cref="ExplorationSyncClient"/>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Peer base URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Peer base URL text.")]
public sealed record ExplorationSyncResult(
    string PeerUrl,
    string Status,
    string SyncedAt,
    ExplorationSyncMergeStats LocalStats,
    ExplorationSyncMergeStats? RemoteStats,
    string? Error);

/// <summary>Result of probing a candidate website for an RSS or Atom feed.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Feed URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Feed URL text.")]
public sealed record DiscoveryFeedProbe(
    string? FeedUrl,
    string Kind,
    string DisplayName,
    int? HttpStatus,
    bool FeedDetected);

/// <summary>A candidate exploration website discovered from the vault, visited URLs, or a blogroll page.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Candidate URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Candidate URL text.")]
public sealed record DiscoveryCandidate(
    string Host,
    string DisplayName,
    string CandidateUrl,
    string Kind,
    int Mentions,
    int Score,
    IReadOnlyList<string> Topics,
    IReadOnlyList<string> SampleNotes,
    string Origin,
    string Rationale,
    string? FeedUrl = null,
    bool FeedDetected = false,
    int? HttpStatus = null,
    string? SuggestedId = null);

/// <summary>A proposed source paired with its original website host so shared feed providers do not collide.</summary>
public sealed record ExplorationSourceProposal(
    ExplorationSourceInput Source,
    string? CandidateHost = null);

/// <summary>Summary counts for a source discovery run.</summary>
public sealed record DiscoveryStats(
    int ScannedItems,
    int CandidatesFound,
    int FeedsDetected,
    int ProposedCount,
    int ExcludedExisting,
    int ExcludedNoise);

/// <summary>Complete result of an exploration source discovery pass.</summary>
public sealed record DiscoveryResult(
    string Mode,
    IReadOnlyList<DiscoveryCandidate> Candidates,
    IReadOnlyList<string> ProposedIds,
    DiscoveryStats Stats);

/// <summary>Options controlling <see cref="ExplorationDiscovery"/> filtering and ranking.</summary>
public sealed record ExplorationDiscoveryOptions(
    int? MinMentions = null,
    int Limit = 20,
    bool IncludePlatforms = false);

/// <summary>A single vault note frontmatter <c>source:</c> URL prepared for backfill into <c>explored_urls</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Normalized URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Normalized URL text.")]
public sealed record VaultVisitedUrlEntry(
    string NormalizedUrl,
    string RawUrl,
    string NotePath);

/// <summary>Outcome of backfilling vault frontmatter <c>source:</c> URLs into <c>explored_urls</c>.</summary>
public sealed record VaultVisitedImportResult(
    int NotesScanned,
    int UrlsFound,
    int Imported,
    int Skipped);
