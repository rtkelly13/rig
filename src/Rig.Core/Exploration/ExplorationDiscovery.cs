using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Rig.Core.Text;

namespace Rig.Core.Exploration;

/// <summary>
/// Discovers candidate exploration websites from an Obsidian vault, indexed <c>explored_urls</c>, or a blogroll HTML
/// page; probes candidate roots for RSS/Atom feeds; writes paused factory proposals respecting <c>deleted_at</c>
/// tombstones; and backfills vault frontmatter <c>source:</c> URLs into <c>explored_urls</c>.
/// </summary>
public sealed partial class ExplorationDiscovery
{
    private const int MaxPageBytes = 2 * 1024 * 1024;
    private const int MaxProbeHtmlBytes = 512 * 1024;
    private const int MaxFeedProbeBytes = 16 * 1024;
    private const int MaxSampleNotes = 3;
    private const int MaxTopicsPerCandidate = 5;
    private const int MaxProbeConcurrency = 4;

    private static readonly TimeSpan PageFetchTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FeedProbeTimeout = TimeSpan.FromSeconds(5);

    private static readonly HashSet<string> NoiseHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "git-lfs.github.com",
        "github.com",
        "gist.github.com",
        "api.github.com",
        "raw.githubusercontent.com",
        "x.com",
        "twitter.com",
        "t.co",
        "youtube.com",
        "youtu.be",
        "stackoverflow.com",
        "stackexchange.com",
        "google.com",
        "docs.google.com",
        "drive.google.com",
        "support.google.com",
        "amazon.com",
        "amazon.co.uk",
        "linkedin.com",
        "reddit.com",
        "en.wikipedia.org",
        "localhost",
        "127.0.0.1",
        "npmjs.com",
        "nuget.org",
        "hub.docker.com",
        "marketplace.visualstudio.com",
        "coursera.org",
        "humblebundle.com",
        "vimeo.com",
        "app.box.com",
        "app.diagrams.net",
        "draw.io",
        "docs.microsoft.com",
        "learn.microsoft.com",
        "docs.aws.amazon.com",
        "docs.github.com",
        "docs.gitlab.com",
        "medium.com",
        "link.medium.com",
        "app.asana.com",
        "trello.com",
        "miro.com",
    };

    private static readonly string[] NoiseHostSuffixes =
    [
        ".console.aws.amazon.com",
        ".atlassian.net",
        ".youtrack.cloud",
    ];

    private static readonly HashSet<string> SkippedVaultDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".obsidian",
        "Attachments",
        "temp",
        "node_modules",
    };

    private static readonly HashSet<string> GenericTopicSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "vault",
        "resources",
        "inbox",
        "notes",
        "archive",
        "data",
        "staging",
        "keep",
        "misc",
        "general",
    };

    private static readonly string[] CommonFeedPaths =
    [
        "/feed",
        "/rss.xml",
        "/atom.xml",
        "/index.xml",
        "/feed.xml",
    ];

    private static readonly HashSet<string> FeedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/rss+xml",
        "application/atom+xml",
    };

    private const string UrlStopChars = "<>\"'`|";
    private const string TrailingPunctuation = ")].;,>";

    private readonly HttpClient? _http;

    /// <summary>Creates a discovery engine with an optional injectable <see cref="HttpClient"/> for URL mining and feed probing.</summary>
    public ExplorationDiscovery(HttpClient? http = null)
    {
        _http = http;
    }

    /// <summary>Normalizes a host name by lowercasing and stripping any leading <c>www.</c> prefix.</summary>
    public static string NormalizeHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return string.Empty;
        }

        var lower = host.Trim().TrimEnd('.').ToLowerInvariant();
        return lower.StartsWith("www.", StringComparison.Ordinal) ? lower[4..] : lower;
    }

    /// <summary>Returns true when <paramref name="host"/> matches the built-in generic platform / noise host list.</summary>
    public static bool IsNoiseHost(string host)
    {
        var normalized = NormalizeHost(host);
        if (normalized.Length == 0)
        {
            return true;
        }

        if (NoiseHosts.Contains(normalized))
        {
            return true;
        }

        foreach (var suffix in NoiseHostSuffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Mines an Obsidian vault for frequently referenced external hosts, weighting frontmatter <c>source:</c> (+3),
    /// notes under <c>Technical Blogs/</c> or hub notes (+2), and Markdown body links (+1). Excludes active, paused,
    /// and tombstoned sources in <paramref name="store"/> as well as noise hosts (unless
    /// <see cref="ExplorationDiscoveryOptions.IncludePlatforms"/> is true).
    /// </summary>
    public static DiscoveryResult DiscoverFromVault(
        string vaultRoot,
        ExplorationStore store,
        ExplorationDiscoveryOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vaultRoot);
        ArgumentNullException.ThrowIfNull(store);
        var effective = options ?? new ExplorationDiscoveryOptions();
        var minMentions = ValidateMinMentions(effective.MinMentions ?? 2);
        var limit = ValidateLimit(effective.Limit);

        var scanRoot = ResolveVaultScanRoot(vaultRoot);
        var knownHosts = ReadKnownSourceHosts(store);
        var accumulators = new Dictionary<string, HostAccumulator>(StringComparer.Ordinal);
        var excludedExisting = new HashSet<string>(StringComparer.Ordinal);
        var excludedNoise = new HashSet<string>(StringComparer.Ordinal);
        var scannedNotes = 0;

        foreach (var filePath in EnumerateVaultMarkdown(scanRoot))
        {
            string content;
            try
            {
                content = File.ReadAllText(filePath, Encoding.UTF8);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            scannedNotes++;
            var relative = Path.GetRelativePath(scanRoot, filePath).Replace('\\', '/');
            var noteTitle = Path.GetFileNameWithoutExtension(filePath);
            var folderSegments = ExtractFolderSegments(relative);
            var inTechnicalBlogs = folderSegments.Any(segment =>
                string.Equals(segment, "Technical Blogs", StringComparison.OrdinalIgnoreCase));

            var (frontmatterSources, isFrontmatterHub, body) = ParseFrontmatter(content);
            var isHub = isFrontmatterHub || IsHubNote(noteTitle, folderSegments);
            var noteBonus = (inTechnicalBlogs || isHub) ? 2 : 0;
            var noteTopics = ExtractTopicSlugs(folderSegments);

            // Deduplicate normalized URLs within a single note so frontmatter + body never double-count the same URL.
            var noteUrlWeights = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var raw in frontmatterSources)
            {
                var normalized = TryNormalizeCleanUrl(raw);
                if (normalized is not null)
                {
                    var weight = 3 + noteBonus;
                    noteUrlWeights[normalized] = Math.Max(noteUrlWeights.GetValueOrDefault(normalized), weight);
                }
            }

            foreach (var raw in ExtractMarkdownUrls(body))
            {
                var normalized = TryNormalizeCleanUrl(raw);
                if (normalized is not null)
                {
                    var weight = 1 + noteBonus;
                    noteUrlWeights[normalized] = Math.Max(noteUrlWeights.GetValueOrDefault(normalized), weight);
                }
            }

            foreach (var (normalizedUrl, weight) in noteUrlWeights)
            {
                var host = NormalizeHost(ExplorationVocabulary.ExtractHost(normalizedUrl));
                if (host.Length == 0)
                {
                    continue;
                }

                if (knownHosts.Contains(host))
                {
                    excludedExisting.Add(host);
                    continue;
                }

                if (!effective.IncludePlatforms && IsNoiseHost(host))
                {
                    excludedNoise.Add(host);
                    continue;
                }

                if (!accumulators.TryGetValue(host, out var acc))
                {
                    acc = new HostAccumulator(host);
                    accumulators[host] = acc;
                }

                acc.AddMention(weight, noteTitle, noteTopics, inTechnicalBlogs);
            }
        }

        var candidates = accumulators.Values
            .Where(acc => acc.Mentions >= minMentions || (acc.FromTechnicalBlogs && acc.Mentions >= 1))
            .OrderByDescending(acc => acc.Score)
            .ThenByDescending(acc => acc.Mentions)
            .ThenBy(acc => acc.Host, StringComparer.Ordinal)
            .Take(limit)
            .Select(acc => acc.ToCandidate(
                origin: "vault",
                rationale: BuildVaultRationale(acc)))
            .ToList();

        return new DiscoveryResult(
            Mode: "vault",
            Candidates: candidates,
            ProposedIds: [],
            Stats: new DiscoveryStats(
                ScannedItems: scannedNotes,
                CandidatesFound: candidates.Count,
                FeedsDetected: 0,
                ProposedCount: 0,
                ExcludedExisting: excludedExisting.Count,
                ExcludedNoise: excludedNoise.Count));
    }

    /// <summary>
    /// Mines <c>explored_urls</c> (ignoring <c>verdict == "dropped"</c>) for recurring hosts not yet present in
    /// <c>exploration_sources</c> (active, paused, or tombstoned), ranked by distinct URL count and total visits.
    /// </summary>
    public static DiscoveryResult DiscoverFromExplored(
        ExplorationStore store,
        ExplorationDiscoveryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        var effective = options ?? new ExplorationDiscoveryOptions();
        var minMentions = ValidateMinMentions(effective.MinMentions ?? 1);
        var limit = ValidateLimit(effective.Limit);

        var knownHosts = ReadKnownSourceHosts(store);
        var allUrls = store.ListAllUrls();
        var groups = new Dictionary<string, ExploredHostAccumulator>(StringComparer.Ordinal);
        var excludedExisting = new HashSet<string>(StringComparer.Ordinal);
        var excludedNoise = new HashSet<string>(StringComparer.Ordinal);
        var scanned = 0;

        foreach (var item in allUrls)
        {
            scanned++;
            if (string.Equals(item.Verdict, "dropped", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var host = NormalizeHost(item.Host);
            if (host.Length == 0)
            {
                continue;
            }

            if (knownHosts.Contains(host))
            {
                excludedExisting.Add(host);
                continue;
            }

            if (!effective.IncludePlatforms && IsNoiseHost(host))
            {
                excludedNoise.Add(host);
                continue;
            }

            if (!groups.TryGetValue(host, out var acc))
            {
                acc = new ExploredHostAccumulator(host);
                groups[host] = acc;
            }

            acc.AddUrl(item);
        }

        var candidates = groups.Values
            .Where(acc => acc.DistinctUrls >= minMentions)
            .OrderByDescending(acc => acc.DistinctUrls)
            .ThenByDescending(acc => acc.TotalVisits)
            .ThenBy(acc => acc.Host, StringComparer.Ordinal)
            .Take(limit)
            .Select(acc => new DiscoveryCandidate(
                Host: acc.Host,
                DisplayName: FormatHostDisplayName(acc.Host),
                CandidateUrl: $"https://{acc.Host}",
                Kind: "blog",
                Mentions: acc.DistinctUrls,
                Score: (acc.DistinctUrls * 2) + acc.TotalVisits,
                Topics: [],
                SampleNotes: acc.SampleNotes,
                Origin: "explored",
                Rationale: string.Create(
                    CultureInfo.InvariantCulture,
                    $"{acc.DistinctUrls} explored URL(s), {acc.TotalVisits} total visit(s)")))
            .ToList();

        return new DiscoveryResult(
            Mode: "explored",
            Candidates: candidates,
            ProposedIds: [],
            Stats: new DiscoveryStats(
                ScannedItems: scanned,
                CandidatesFound: candidates.Count,
                FeedsDetected: 0,
                ProposedCount: 0,
                ExcludedExisting: excludedExisting.Count,
                ExcludedNoise: excludedNoise.Count));
    }

    /// <summary>
    /// Fetches an HTML blogroll or aggregator page (bounded to 2 MiB, 10s timeout), extracts external HTTP(S) anchor
    /// links, excludes the page's own host, noise hosts, and existing/tombstoned sources, and returns ranked hosts.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URL text validated by ExplorationVocabulary.")]
    public async Task<DiscoveryResult> DiscoverFromUrlAsync(
        string pageUrl,
        ExplorationStore store,
        ExplorationDiscoveryOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var normalizedPageUrl = ExplorationVocabulary.NormalizeHttpUrl(pageUrl);
        var effective = options ?? new ExplorationDiscoveryOptions();
        var minMentions = ValidateMinMentions(effective.MinMentions ?? 1);
        var limit = ValidateLimit(effective.Limit);

        var (html, finalUri) = await FetchBoundedHtmlAsync(normalizedPageUrl, MaxPageBytes, PageFetchTimeout, cancellationToken)
            .ConfigureAwait(false);

        var selfHosts = new HashSet<string>(StringComparer.Ordinal)
        {
            NormalizeHost(ExplorationVocabulary.ExtractHost(normalizedPageUrl)),
        };
        if (finalUri is not null && finalUri.Host.Length > 0)
        {
            selfHosts.Add(NormalizeHost(finalUri.Host));
        }

        var knownHosts = ReadKnownSourceHosts(store);
        var accumulators = new Dictionary<string, HostAccumulator>(StringComparer.Ordinal);
        var excludedExisting = new HashSet<string>(StringComparer.Ordinal);
        var excludedNoise = new HashSet<string>(StringComparer.Ordinal);
        var linksScanned = 0;

        foreach (var (href, anchorText) in ExtractHtmlAnchorLinks(html))
        {
            linksScanned++;
            var normalized = TryNormalizeCleanUrl(href);
            if (normalized is null)
            {
                continue;
            }

            var host = NormalizeHost(ExplorationVocabulary.ExtractHost(normalized));
            if (host.Length == 0 || selfHosts.Contains(host))
            {
                continue;
            }

            if (knownHosts.Contains(host))
            {
                excludedExisting.Add(host);
                continue;
            }

            if (!effective.IncludePlatforms && IsNoiseHost(host))
            {
                excludedNoise.Add(host);
                continue;
            }

            if (!accumulators.TryGetValue(host, out var acc))
            {
                acc = new HostAccumulator(host);
                accumulators[host] = acc;
            }

            var label = string.IsNullOrWhiteSpace(anchorText) ? normalized : anchorText;
            acc.AddUrlLink(normalized, label);
        }

        var candidates = accumulators.Values
            .Where(acc => acc.Mentions >= minMentions)
            .OrderByDescending(acc => acc.Score)
            .ThenByDescending(acc => acc.Mentions)
            .ThenBy(acc => acc.Host, StringComparer.Ordinal)
            .Take(limit)
            .Select(acc => acc.ToCandidate(
                origin: "url",
                rationale: string.Create(
                    CultureInfo.InvariantCulture,
                    $"Linked {acc.Mentions} time(s) from {NormalizeHost(ExplorationVocabulary.ExtractHost(normalizedPageUrl))}")))
            .ToList();

        return new DiscoveryResult(
            Mode: "url",
            Candidates: candidates,
            ProposedIds: [],
            Stats: new DiscoveryStats(
                ScannedItems: linksScanned,
                CandidatesFound: candidates.Count,
                FeedsDetected: 0,
                ProposedCount: 0,
                ExcludedExisting: excludedExisting.Count,
                ExcludedNoise: excludedNoise.Count));
    }

    /// <summary>
    /// Probes a site's root HTML for <c>&lt;link rel="alternate"&gt;</c> RSS/Atom links and <c>&lt;title&gt;</c>,
    /// falling back to common feed paths (<c>/feed</c>, <c>/rss.xml</c>, <c>/atom.xml</c>, <c>/index.xml</c>,
    /// <c>/feed.xml</c>).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URL text validated by ExplorationVocabulary.")]
    public async Task<DiscoveryFeedProbe> ProbeFeedAsync(string siteUrl, CancellationToken cancellationToken = default)
    {
        var normalized = ExplorationVocabulary.NormalizeHttpUrl(siteUrl);
        var host = NormalizeHost(ExplorationVocabulary.ExtractHost(normalized));
        var fallbackName = FormatHostDisplayName(host);
        var baseUri = new Uri(normalized, UriKind.Absolute);

        int? rootStatus = null;
        string displayName = fallbackName;
        var effectiveBase = baseUri;

        using var fallbackClient = _http is null ? CreateDefaultHttpClient() : null;
        var client = _http ?? fallbackClient!;

        try
        {
            var (status, contentType, body, finalUri) = await SendBoundedGetAsync(
                client,
                baseUri,
                MaxProbeHtmlBytes,
                FeedProbeTimeout,
                cancellationToken).ConfigureAwait(false);
            rootStatus = status;
            if (finalUri is not null)
            {
                effectiveBase = finalUri;
            }

            if (status is >= 200 and < 300)
            {
                if (IsValidFeedResponse(contentType, body))
                {
                    return new DiscoveryFeedProbe(
                        FeedUrl: (finalUri ?? baseUri).AbsoluteUri,
                        Kind: "feed",
                        DisplayName: ExtractXmlTitle(body) ?? fallbackName,
                        HttpStatus: status,
                        FeedDetected: true);
                }

                var htmlTitle = ExtractHtmlTitle(body);
                if (!string.IsNullOrWhiteSpace(htmlTitle))
                {
                    displayName = htmlTitle;
                }

                var alternate = ExtractAlternateFeedUrl(body, effectiveBase);
                if (alternate is not null)
                {
                    return new DiscoveryFeedProbe(
                        FeedUrl: alternate,
                        Kind: "feed",
                        DisplayName: displayName,
                        HttpStatus: status,
                        FeedDetected: true);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or IOException or UriFormatException)
        {
            // Fall through to common feed paths or graceful non-feed result.
        }

        var originUri = new Uri($"{effectiveBase.Scheme}://{effectiveBase.Authority}", UriKind.Absolute);
        foreach (var path in CommonFeedPaths)
        {
            var candidateUri = new Uri(originUri, path);
            try
            {
                var (status, contentType, body, finalUri) = await SendBoundedGetAsync(
                    client,
                    candidateUri,
                    MaxFeedProbeBytes,
                    FeedProbeTimeout,
                    cancellationToken).ConfigureAwait(false);

                if (status == (int)HttpStatusCode.OK && IsValidFeedResponse(contentType, body))
                {
                    return new DiscoveryFeedProbe(
                        FeedUrl: (finalUri ?? candidateUri).AbsoluteUri,
                        Kind: "feed",
                        DisplayName: displayName,
                        HttpStatus: status,
                        FeedDetected: true);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or IOException or UriFormatException)
            {
                // Ignore unreachable probe path and continue.
            }
        }

        return new DiscoveryFeedProbe(
            FeedUrl: null,
            Kind: "blog",
            DisplayName: displayName,
            HttpStatus: rootStatus,
            FeedDetected: false);
    }

    /// <summary>Probes every candidate in <paramref name="candidates"/> for RSS/Atom feeds with bounded concurrency.</summary>
    public async Task<IReadOnlyList<DiscoveryCandidate>> ProbeCandidatesAsync(
        IReadOnlyList<DiscoveryCandidate> candidates,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0)
        {
            return candidates;
        }

        var results = new DiscoveryCandidate[candidates.Count];
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = MaxProbeConcurrency,
            CancellationToken = cancellationToken,
        };

        await Parallel.ForEachAsync(
            Enumerable.Range(0, candidates.Count),
            options,
            async (index, ct) =>
            {
                var candidate = candidates[index];
                var probe = await ProbeFeedAsync(candidate.CandidateUrl, ct).ConfigureAwait(false);
                results[index] = candidate with
                {
                    DisplayName = string.IsNullOrWhiteSpace(probe.DisplayName) ? candidate.DisplayName : probe.DisplayName,
                    Kind = probe.Kind,
                    FeedUrl = probe.FeedUrl,
                    FeedDetected = probe.FeedDetected,
                    HttpStatus = probe.HttpStatus,
                };
            }).ConfigureAwait(false);

        return results;
    }

    /// <summary>
    /// Writes up to <paramref name="maxPropose"/> candidates into <paramref name="store"/> with <c>Enabled = false</c>
    /// (paused for human review), strictly skipping any candidate whose id, URL, or host already exists in
    /// <c>exploration_sources</c> (including tombstoned rows where <c>deleted_at IS NOT NULL</c>).
    /// </summary>
    public static IReadOnlyList<string> ProposeCandidates(
        ExplorationStore store,
        IReadOnlyList<DiscoveryCandidate> candidates,
        int maxPropose = 5)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(candidates);
        if (maxPropose is < 1 or > 100)
        {
            throw new ArgumentException("max_propose must be between 1 and 100.", nameof(maxPropose));
        }

        var knownHosts = ReadKnownSourceHosts(store);
        var inputs = new List<ExplorationSourceInput>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var normalizedCandidateHost = NormalizeHost(candidate.Host);
            if (normalizedCandidateHost.Length > 0 && knownHosts.Contains(normalizedCandidateHost))
            {
                continue;
            }

            var targetUrl = candidate.FeedDetected && !string.IsNullOrWhiteSpace(candidate.FeedUrl)
                ? candidate.FeedUrl
                : candidate.CandidateUrl;
            var kind = candidate.FeedDetected ? "feed" : "blog";
            var id = ExplorationVocabulary.Slugify(candidate.Host);
            if (id.Length == 0)
            {
                id = ExplorationVocabulary.Slugify(candidate.DisplayName);
            }

            inputs.Add(new ExplorationSourceInput(
                Id: id,
                Name: string.IsNullOrWhiteSpace(candidate.DisplayName) ? candidate.Host : candidate.DisplayName,
                Url: targetUrl,
                Kind: kind,
                Cadence: "weekly",
                Priority: "normal",
                Enabled: false,
                Topics: string.Join(",", candidate.Topics),
                Notes: $"Proposed by factory: {candidate.Rationale}"));
        }

        return store.ProposeSources(inputs, maxPropose);
    }

    /// <summary>
    /// Extracts frontmatter <c>source:</c> URLs from vault Markdown notes, normalizes them with
    /// <see cref="ExplorationVocabulary.NormalizeHttpUrl"/>, and backfills any URL not yet in <c>explored_urls</c>
    /// with <c>recheck_policy = "once"</c>, <c>verdict = "saved"</c>, <c>note_path = &lt;relative path&gt;</c>, and
    /// <c>reason = "imported from vault"</c> (never overwriting existing rows).
    /// </summary>
    public static VaultVisitedImportResult ImportVaultVisitedUrls(string vaultRoot, ExplorationStore store)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vaultRoot);
        ArgumentNullException.ThrowIfNull(store);

        var scanRoot = ResolveVaultScanRoot(vaultRoot);
        var entries = new List<VaultVisitedUrlEntry>();
        var seenInVault = new HashSet<string>(StringComparer.Ordinal);
        var notesScanned = 0;

        foreach (var filePath in EnumerateVaultMarkdown(scanRoot))
        {
            string content;
            try
            {
                content = File.ReadAllText(filePath, Encoding.UTF8);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            notesScanned++;
            var relative = Path.GetRelativePath(scanRoot, filePath).Replace('\\', '/');
            var (sources, _, _) = ParseFrontmatter(content);
            foreach (var raw in sources)
            {
                var cleaned = TrimTrailingUrlPunctuation(raw.Trim());
                if (cleaned.Length == 0)
                {
                    continue;
                }

                string normalized;
                try
                {
                    normalized = ExplorationVocabulary.NormalizeHttpUrl(cleaned);
                }
                catch (ArgumentException)
                {
                    continue;
                }

                if (seenInVault.Add(normalized))
                {
                    entries.Add(new VaultVisitedUrlEntry(normalized, cleaned, relative));
                }
            }
        }

        return store.ImportVisitedUrls(entries, notesScanned);
    }

    private async Task<(string Html, Uri? FinalUri)> FetchBoundedHtmlAsync(
        string url,
        int maxBytes,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var fallbackClient = _http is null ? CreateDefaultHttpClient() : null;
        var client = _http ?? fallbackClient!;
        var target = new Uri(url, UriKind.Absolute);
        var (status, _, body, finalUri) = await SendBoundedGetAsync(client, target, maxBytes, timeout, cancellationToken)
            .ConfigureAwait(false);

        if (status is < 200 or >= 300)
        {
            throw new HttpRequestException($"GET {url} returned HTTP {status}.");
        }

        return (body, finalUri);
    }

    private static async Task<(int StatusCode, string? ContentType, string Body, Uri? FinalUri)> SendBoundedGetAsync(
        HttpClient client,
        Uri uri,
        int maxBytes,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("rig-explore/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xhtml+xml"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/rss+xml"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/atom+xml"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.8));

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
            .ConfigureAwait(false);
        var contentType = response.Content.Headers.ContentType?.MediaType;
        var body = await ReadBoundedTextAsync(response.Content, maxBytes, cts.Token).ConfigureAwait(false);
        return ((int)response.StatusCode, contentType, body, response.RequestMessage?.RequestUri);
    }

    private static async Task<string> ReadBoundedTextAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream(Math.Min(maxBytes, 16384));
            var chunk = new byte[8192];
            var total = 0;
            while (total < maxBytes)
            {
                var toRead = Math.Min(chunk.Length, maxBytes - total);
                var read = await stream.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                total += read;
            }

            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
    }

    private static HttpClient CreateDefaultHttpClient() =>
        new() { Timeout = Timeout.InfiniteTimeSpan };

    private static bool IsValidFeedResponse(string? contentType, string body)
    {
        if (!string.IsNullOrWhiteSpace(contentType) && FeedMimeTypes.Contains(contentType.Trim()))
        {
            return true;
        }

        var trimmed = body.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.Length == 0)
        {
            return false;
        }

        var prefix = trimmed.Length > 1024 ? trimmed[..1024] : trimmed;
        if (prefix.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase)
            || prefix.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (prefix.Contains("<rss", StringComparison.OrdinalIgnoreCase)
            || prefix.Contains("<feed", StringComparison.OrdinalIgnoreCase)
            || prefix.Contains("<rdf:RDF", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (prefix.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
            && !prefix.Contains("<html", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string? ExtractAlternateFeedUrl(string html, Uri baseUri)
    {
        foreach (Match tag in LinkTagRegex().Matches(html))
        {
            var attrs = ParseHtmlAttributes(tag.Value);
            if (!attrs.TryGetValue("rel", out var rel)
                || !attrs.TryGetValue("type", out var type)
                || !attrs.TryGetValue("href", out var href))
            {
                continue;
            }

            var relTokens = rel.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (!relTokens.Any(token => string.Equals(token, "alternate", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var mediaType = type.Split(';', 2)[0].Trim();
            if (!FeedMimeTypes.Contains(mediaType))
            {
                continue;
            }

            var decodedHref = WebUtility.HtmlDecode(href).Trim();
            if (decodedHref.Length == 0)
            {
                continue;
            }

            if (Uri.TryCreate(baseUri, decodedHref, out var resolved)
                && (resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps)
                && !string.IsNullOrWhiteSpace(resolved.Host))
            {
                return resolved.AbsoluteUri;
            }
        }

        return null;
    }

    private static string? ExtractHtmlTitle(string html)
    {
        var match = TitleTagRegex().Match(html);
        if (!match.Success)
        {
            return null;
        }

        var decoded = WebUtility.HtmlDecode(match.Groups[1].Value);
        var collapsed = CollapseWhitespaceRegex().Replace(decoded, " ").Trim();
        return collapsed.Length > 0 ? collapsed : null;
    }

    private static string? ExtractXmlTitle(string xml)
    {
        var match = TitleTagRegex().Match(xml);
        if (!match.Success)
        {
            return null;
        }

        var raw = match.Groups[1].Value;
        raw = CdataWrapperRegex().Replace(raw, "$1");
        var decoded = WebUtility.HtmlDecode(raw);
        var collapsed = CollapseWhitespaceRegex().Replace(decoded, " ").Trim();
        return collapsed.Length > 0 ? collapsed : null;
    }

    private static Dictionary<string, string> ParseHtmlAttributes(string tag)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in HtmlAttributeRegex().Matches(tag))
        {
            var name = match.Groups["name"].Value;
            var value = match.Groups["dq"].Success
                ? match.Groups["dq"].Value
                : match.Groups["sq"].Success
                    ? match.Groups["sq"].Value
                    : match.Groups["uq"].Value;
            attrs[name] = value;
        }

        return attrs;
    }

    private static IEnumerable<(string Href, string Text)> ExtractHtmlAnchorLinks(string html)
    {
        foreach (Match match in AnchorTagRegex().Matches(html))
        {
            var openTag = match.Groups["open"].Value;
            var attrs = ParseHtmlAttributes(openTag);
            if (!attrs.TryGetValue("href", out var rawHref))
            {
                continue;
            }

            var href = WebUtility.HtmlDecode(rawHref).Trim();
            if (!href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var inner = StripHtmlTagsRegex().Replace(match.Groups["inner"].Value, " ");
            var text = CollapseWhitespaceRegex().Replace(WebUtility.HtmlDecode(inner), " ").Trim();
            yield return (href, text);
        }
    }

    private static string ResolveVaultScanRoot(string vaultRoot)
    {
        var full = Path.GetFullPath(vaultRoot);
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException($"Vault directory not found: {vaultRoot}");
        }

        var nestedVault = Path.Join(full, "Vault");
        return Directory.Exists(nestedVault) ? nestedVault : full;
    }

    private static IEnumerable<string> EnumerateVaultMarkdown(string scanRoot)
    {
        var pending = new Stack<string>();
        pending.Push(scanRoot);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current, "*.md", SearchOption.TopDirectoryOnly)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }

            IEnumerable<string> subdirs;
            try
            {
                subdirs = Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var subdir in subdirs)
            {
                var name = Path.GetFileName(subdir);
                if (!SkippedVaultDirectories.Contains(name))
                {
                    pending.Push(subdir);
                }
            }
        }
    }

    private static (List<string> Sources, bool IsHub, string Body) ParseFrontmatter(string content)
    {
        var sources = new List<string>();
        var isHub = false;
        var text = content.Length > 0 && content[0] == '\uFEFF' ? content[1..] : content;
        if (!text.StartsWith("---\n", StringComparison.Ordinal) && !text.StartsWith("---\r\n", StringComparison.Ordinal))
        {
            return (sources, false, text);
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var closingIndex = -1;
        for (var i = 1; i < lines.Length; i++)
        {
            if (lines[i].Trim() is "---" or "...")
            {
                closingIndex = i;
                break;
            }
        }

        if (closingIndex < 0)
        {
            return (sources, false, text);
        }

        var inSourceList = false;
        for (var i = 1; i < closingIndex; i++)
        {
            var line = lines[i];
            if (inSourceList)
            {
                var trimmedItem = line.TrimStart();
                if (trimmedItem.StartsWith("- ", StringComparison.Ordinal))
                {
                    var itemVal = UnquoteYamlScalar(trimmedItem[2..].Trim());
                    if (itemVal.Length > 0)
                    {
                        sources.Add(itemVal);
                    }

                    continue;
                }

                if (trimmedItem.Length == 0)
                {
                    continue;
                }

                inSourceList = false;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || char.IsWhiteSpace(line[0]))
            {
                continue;
            }

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (string.Equals(key, "source", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length == 0)
                {
                    inSourceList = true;
                }
                else if (value.StartsWith('[', StringComparison.Ordinal) && value.EndsWith(']', StringComparison.Ordinal))
                {
                    foreach (var part in value[1..^1].Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var scalar = UnquoteYamlScalar(part.Trim());
                        if (scalar.Length > 0)
                        {
                            sources.Add(scalar);
                        }
                    }
                }
                else
                {
                    var scalar = UnquoteYamlScalar(value);
                    if (scalar.Length > 0)
                    {
                        sources.Add(scalar);
                    }
                }
            }
            else if (string.Equals(key, "type", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "kind", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(UnquoteYamlScalar(value), "hub", StringComparison.OrdinalIgnoreCase))
                {
                    isHub = true;
                }
            }
        }

        var body = string.Join('\n', lines[(closingIndex + 1)..]);
        return (sources, isHub, body);
    }

    private static string UnquoteYamlScalar(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && ((trimmed[0] == '"' && trimmed[^1] == '"') || (trimmed[0] == '\'' && trimmed[^1] == '\'')))
        {
            trimmed = trimmed[1..^1].Trim();
        }

        if (trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[^1] == '>')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed;
    }

    private static IEnumerable<string> ExtractMarkdownUrls(string body)
    {
        foreach (Match match in InlineHttpUrlRegex().Matches(body))
        {
            var start = match.Index;
            var depth = 0;
            var i = start;
            while (i < body.Length)
            {
                var ch = body[i];
                if (char.IsWhiteSpace(ch) || UrlStopChars.Contains(ch, StringComparison.Ordinal) || ch == ']')
                {
                    break;
                }

                if (ch == '(')
                {
                    depth++;
                }
                else if (ch == ')')
                {
                    if (depth == 0)
                    {
                        break;
                    }

                    depth--;
                }

                i++;
            }

            var candidate = TrimTrailingUrlPunctuation(body[start..i]);
            if (candidate.Length > 0)
            {
                yield return candidate;
            }
        }
    }

    private static string TrimTrailingUrlPunctuation(string raw)
    {
        var end = raw.Length;
        while (end > 0 && TrailingPunctuation.Contains(raw[end - 1], StringComparison.Ordinal))
        {
            // Keep a balanced closing parenthesis (e.g. Wikipedia/path_(disambiguation)) if it has a matching '('.
            if (raw[end - 1] == ')')
            {
                var opens = 0;
                var closes = 0;
                for (var idx = 0; idx < end; idx++)
                {
                    if (raw[idx] == '(')
                    {
                        opens++;
                    }
                    else if (raw[idx] == ')')
                    {
                        closes++;
                    }
                }

                if (opens >= closes)
                {
                    break;
                }
            }

            end--;
        }

        return raw[..end];
    }

    private static string? TryNormalizeCleanUrl(string raw)
    {
        var cleaned = TrimTrailingUrlPunctuation(raw.Trim());
        if (cleaned.Length == 0)
        {
            return null;
        }

        var normalized = UrlNormalization.TryNormalize(cleaned);
        return normalized.Length > 0 && UrlNormalization.IsHttp(normalized) ? normalized : null;
    }

    private static string[] ExtractFolderSegments(string relativePath)
    {
        var slash = relativePath.LastIndexOf('/', StringComparison.Ordinal);
        if (slash <= 0)
        {
            return [];
        }

        return relativePath[..slash].Split('/', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool IsHubNote(string noteTitle, string[] folderSegments)
    {
        if (string.Equals(noteTitle, "hub", StringComparison.OrdinalIgnoreCase)
            || noteTitle.EndsWith(" hub", StringComparison.OrdinalIgnoreCase)
            || noteTitle.EndsWith("-hub", StringComparison.OrdinalIgnoreCase)
            || noteTitle.StartsWith("hub ", StringComparison.OrdinalIgnoreCase)
            || noteTitle.StartsWith("hub-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return folderSegments.Length > 0
            && string.Equals(noteTitle, folderSegments[^1], StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> ExtractTopicSlugs(string[] folderSegments)
    {
        var topics = new List<string>();
        foreach (var segment in folderSegments)
        {
            var slug = ExplorationVocabulary.Slugify(segment);
            if (slug.Length > 0
                && !GenericTopicSegments.Contains(slug)
                && !string.Equals(slug, "technical-blogs", StringComparison.Ordinal))
            {
                topics.Add(slug);
            }
        }

        return topics;
    }

    private static HashSet<string> ReadKnownSourceHosts(ExplorationStore store)
    {
        var hosts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in store.ListAllSourcesIncludingDeleted())
        {
            if (Uri.TryCreate(source.Url, UriKind.Absolute, out var uri) && uri.Host.Length > 0)
            {
                hosts.Add(NormalizeHost(uri.Host));
            }
        }

        return hosts;
    }

    private static string FormatHostDisplayName(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return host;
        }

        var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return host;
        }

        var primary = parts.Length >= 3 && (parts[0] is "blog" or "blogs" or "news" or "engineering" or "dev")
            ? $"{parts[1]} {parts[0]}"
            : parts[0];
        var words = primary.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);
        var formatted = string.Join(
            ' ',
            words.Select(word => word.Length == 1
                ? word.ToUpperInvariant()
                : char.ToUpperInvariant(word[0]) + word[1..]));
        return formatted.Length > 0 ? formatted : host;
    }

    private static string BuildVaultRationale(HostAccumulator acc)
    {
        var suffix = acc.FromTechnicalBlogs ? "; Technical Blogs" : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{acc.Mentions} vault mention(s) (score {acc.Score}{suffix})");
    }

    private static int ValidateMinMentions(int value) =>
        value >= 1
            ? value
            : throw new ArgumentException("min_mentions must be at least 1.", nameof(value));

    private static int ValidateLimit(int value) =>
        value is >= 1 and <= 200
            ? value
            : throw new ArgumentException("limit must be between 1 and 200.", nameof(value));

    private sealed class HostAccumulator(string host)
    {
        private readonly Dictionary<string, int> _topicCounts = new(StringComparer.Ordinal);
        private readonly List<string> _sampleNotes = [];
        private readonly HashSet<string> _sampleNoteSet = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _distinctLinks = new(StringComparer.Ordinal);

        public string Host { get; } = host;

        public int Mentions { get; private set; }

        public int Score { get; private set; }

        public bool FromTechnicalBlogs { get; private set; }

        public void AddMention(int weight, string noteTitle, IReadOnlyList<string> topics, bool fromTechnicalBlogs)
        {
            Mentions++;
            Score += weight;
            if (fromTechnicalBlogs)
            {
                FromTechnicalBlogs = true;
            }

            if (_sampleNotes.Count < MaxSampleNotes && !string.IsNullOrWhiteSpace(noteTitle) && _sampleNoteSet.Add(noteTitle))
            {
                _sampleNotes.Add(noteTitle);
            }

            foreach (var topic in topics)
            {
                _topicCounts[topic] = _topicCounts.GetValueOrDefault(topic) + 1;
            }
        }

        public void AddUrlLink(string normalizedUrl, string label)
        {
            Mentions++;
            var isNewUrl = _distinctLinks.Add(normalizedUrl);
            Score += isNewUrl ? 2 : 1;

            if (_sampleNotes.Count < MaxSampleNotes && !string.IsNullOrWhiteSpace(label) && _sampleNoteSet.Add(label))
            {
                _sampleNotes.Add(label);
            }
        }

        public DiscoveryCandidate ToCandidate(string origin, string rationale)
        {
            var topics = _topicCounts
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Take(MaxTopicsPerCandidate)
                .Select(pair => pair.Key)
                .ToList();

            return new DiscoveryCandidate(
                Host: Host,
                DisplayName: FormatHostDisplayName(Host),
                CandidateUrl: $"https://{Host}",
                Kind: "blog",
                Mentions: Mentions,
                Score: Score,
                Topics: topics,
                SampleNotes: [.. _sampleNotes],
                Origin: origin,
                Rationale: rationale);
        }
    }

    private sealed class ExploredHostAccumulator(string host)
    {
        private readonly List<string> _sampleNotes = [];
        private readonly HashSet<string> _sampleSet = new(StringComparer.OrdinalIgnoreCase);

        public string Host { get; } = host;

        public int DistinctUrls { get; private set; }

        public int TotalVisits { get; private set; }

        public IReadOnlyList<string> SampleNotes => _sampleNotes;

        public void AddUrl(ExploredUrl item)
        {
            DistinctUrls++;
            TotalVisits += Math.Max(1, item.VisitCount);
            var label = !string.IsNullOrWhiteSpace(item.NotePath) ? item.NotePath : item.NormalizedUrl;
            if (_sampleNotes.Count < MaxSampleNotes && _sampleSet.Add(label))
            {
                _sampleNotes.Add(label);
            }
        }
    }

    [GeneratedRegex(@"https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineHttpUrlRegex();

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkTagRegex();

    [GeneratedRegex(@"<title\b[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TitleTagRegex();

    [GeneratedRegex(@"<!\[CDATA\[(.*?)\]\]>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CdataWrapperRegex();

    [GeneratedRegex(@"(?<name>[a-zA-Z_:][-a-zA-Z0-9_:.]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<uq>[^\s>""']+))", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlAttributeRegex();

    [GeneratedRegex(@"(?<open><a\b[^>]*>)(?:(?<inner>(?:(?!</?a\b).){0,256})</a>)?", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex AnchorTagRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex StripHtmlTagsRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex CollapseWhitespaceRegex();
}
