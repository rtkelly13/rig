using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Rig.Core.Chrome;

/// <summary>Canonical URL-rule dispositions for Chrome tab triage (<c>keep</c>, <c>recover</c>, <c>discard</c>).</summary>
public static class TabRuleDispositions
{
    /// <summary>Keep open (optionally bounded by <see cref="TabTriageRule.MaxIdleMinutes"/>).</summary>
    public const string Keep = "keep";

    /// <summary>Once stale, close in Chrome and ingest into <c>rig.db</c> as recoverable for later lookup.</summary>
    public const string Recover = "recover";

    /// <summary>Once stale, close in Chrome and discard without cluttering recovery history.</summary>
    public const string Discard = "discard";

    /// <summary>Normalizes and validates a configured rule disposition.</summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidDataException("Tab triage rule disposition is required.");
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            Keep => Keep,
            Recover => Recover,
            Discard => Discard,
            var other => throw new InvalidDataException($"Unsupported tab triage rule disposition '{other}'. Expected keep, recover, or discard."),
        };
    }
}

/// <summary>One configured URL/host triage rule from <c>config/chrome-tab-triage.json</c>.</summary>
/// <param name="Pattern">Lowercase host (<c>mail.google.com</c>) or host+path glob (<c>github.com/*/*/pull/*</c>).</param>
/// <param name="Disposition"><c>keep</c>, <c>recover</c>, or <c>discard</c>.</param>
/// <param name="MaxIdleMinutes">Optional idle limit for <c>keep</c> rules before the tab becomes stale.</param>
/// <param name="Reason">Optional human-readable explanation.</param>
public sealed record TabTriageRule(
    [property: JsonPropertyName("pattern")] string Pattern,
    [property: JsonPropertyName("disposition")] string Disposition,
    [property: JsonPropertyName("max_idle_minutes")] int? MaxIdleMinutes = null,
    [property: JsonPropertyName("reason")] string? Reason = null);

/// <summary>A self-improving URL rule suggestion derived from historical triage actions and tab reopens.</summary>
/// <param name="Pattern">Suggested host or host/path pattern.</param>
/// <param name="ProposedDisposition">Suggested disposition (<c>keep</c>, <c>recover</c>, or <c>discard</c>).</param>
/// <param name="CurrentDisposition">Existing configured disposition for this pattern, if any.</param>
/// <param name="SupportingCount">Number of supporting triage decisions/reopens observed.</param>
/// <param name="Evidence">Human-readable summary of the observed history.</param>
public sealed record TabTriageRuleSuggestion(
    [property: JsonPropertyName("pattern")] string Pattern,
    [property: JsonPropertyName("proposed_disposition")] string ProposedDisposition,
    [property: JsonPropertyName("current_disposition")] string? CurrentDisposition,
    [property: JsonPropertyName("supporting_count")] int SupportingCount,
    [property: JsonPropertyName("evidence")] string Evidence);

/// <summary>
/// Configurable URL triage rules loaded from <c>config/chrome-tab-triage.json</c> (with optional machine config overlay).
/// </summary>
public sealed class TabTriageRules
{
    /// <summary>The config file name under <c>config/</c> or <c>RIG_CONFIG_DIR</c>.</summary>
    public const string ConfigName = "chrome-tab-triage.json";

    private const string PackagedResource = "Rig.Core.Chrome.chrome-tab-triage.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Empty rule set (no URL overrides, 24h default staleness).</summary>
    public static TabTriageRules Empty { get; } = new(1440, [], []);

    /// <summary>Creates a rule set.</summary>
    public TabTriageRules(
        int staleIdleMinutes,
        IReadOnlyList<string> keepSinglePerProfile,
        IReadOnlyList<TabTriageRule> rules)
    {
        StaleIdleMinutes = Math.Max(0, staleIdleMinutes);
        KeepSinglePerProfile = [.. keepSinglePerProfile
            .Where(host => !string.IsNullOrWhiteSpace(host))
            .Select(NormalizePatternHost)
            .Distinct(StringComparer.Ordinal)];
        Rules = [.. rules];
    }

    /// <summary>Default idle threshold (in minutes) after which non-kept tabs are considered stale.</summary>
    public int StaleIdleMinutes { get; }

    /// <summary>Hosts for which a single tab per Chrome profile is always kept (for example Gmail, Calendar).</summary>
    public IReadOnlyList<string> KeepSinglePerProfile { get; }

    /// <summary>Configured URL/host triage rules in config order.</summary>
    public IReadOnlyList<TabTriageRule> Rules { get; }

    /// <summary>Returns the matched <see cref="KeepSinglePerProfile"/> host for <paramref name="uri"/>, or null.</summary>
    public string? MatchKeepSingleHost(Uri? uri)
    {
        if (uri is null || KeepSinglePerProfile.Count == 0)
        {
            return null;
        }

        var host = NormalizePatternHost(uri.Host);
        string? best = null;
        foreach (var configured in KeepSinglePerProfile)
        {
            if (HostMatches(host, configured) && (best is null || configured.Length > best.Length))
            {
                best = configured;
            }
        }

        return best;
    }

    /// <summary>Returns the most specific rule matching <paramref name="uri"/>, or null.</summary>
    public TabTriageRule? Match(Uri? uri)
    {
        if (uri is null || Rules.Count == 0)
        {
            return null;
        }

        var host = NormalizePatternHost(uri.Host);
        var path = uri.AbsolutePath.TrimEnd('/');
        TabTriageRule? best = null;
        var bestScore = -1;

        foreach (var rule in Rules)
        {
            var score = PatternMatchScore(rule.Pattern, host, path);
            if (score > bestScore)
            {
                best = rule;
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>Returns a new <see cref="TabTriageRules"/> with <paramref name="additions"/> merged by normalized pattern.</summary>
    public TabTriageRules Merge(IEnumerable<TabTriageRule> additions)
    {
        ArgumentNullException.ThrowIfNull(additions);
        var merged = new List<TabTriageRule>(Rules);
        var indexByPattern = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < merged.Count; i++)
        {
            indexByPattern[NormalizePattern(merged[i].Pattern)] = i;
        }

        foreach (var raw in additions)
        {
            var normalized = NormalizePattern(raw.Pattern);
            var clean = raw with
            {
                Pattern = normalized,
                Disposition = TabRuleDispositions.Normalize(raw.Disposition),
            };
            if (indexByPattern.TryGetValue(normalized, out var existingIndex))
            {
                merged[existingIndex] = clean;
            }
            else
            {
                indexByPattern[normalized] = merged.Count;
                merged.Add(clean);
            }
        }

        return new TabTriageRules(StaleIdleMinutes, KeepSinglePerProfile, merged);
    }

    /// <summary>Serializes this rule set to formatted JSON.</summary>
    public string Serialize()
    {
        var dto = new
        {
            stale_idle_minutes = StaleIdleMinutes,
            keep_single_per_profile = KeepSinglePerProfile,
            rules = Rules,
        };
        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    /// <summary>Writes this rule set atomically to <paramref name="path"/>.</summary>
    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent))
        {
            _ = Directory.CreateDirectory(parent);
        }

        File.WriteAllText(full, Serialize() + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>Parses a <c>chrome-tab-triage.json</c> document.</summary>
    public static TabTriageRules Parse(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{ConfigName} is not JSON: {error.Message}", error);
        }

        if (root is not JsonObject obj)
        {
            throw new InvalidDataException($"{ConfigName} must be a JSON object.");
        }

        var staleIdle = 1440;
        if (obj["stale_idle_minutes"] is JsonValue staleVal && staleVal.TryGetValue(out int parsedStale))
        {
            if (parsedStale < 0)
            {
                throw new InvalidDataException($"{ConfigName}: stale_idle_minutes must be >= 0.");
            }

            staleIdle = parsedStale;
        }

        var keepSingle = new List<string>();
        if (obj["keep_single_per_profile"] is JsonArray singleArr)
        {
            foreach (var item in singleArr)
            {
                if (item is not JsonValue val || !val.TryGetValue(out string? host) || string.IsNullOrWhiteSpace(host))
                {
                    throw new InvalidDataException($"{ConfigName}: keep_single_per_profile entries must be non-empty host strings.");
                }

                keepSingle.Add(NormalizePatternHost(host));
            }
        }

        var rules = new List<TabTriageRule>();
        if (obj["rules"] is JsonArray rulesArr)
        {
            foreach (var item in rulesArr)
            {
                if (item is not JsonObject ruleObj)
                {
                    throw new InvalidDataException($"{ConfigName}: each rule must be an object.");
                }

                var rawPattern = ruleObj["pattern"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(rawPattern))
                {
                    throw new InvalidDataException($"{ConfigName}: each rule requires a non-empty pattern.");
                }

                var disposition = TabRuleDispositions.Normalize(ruleObj["disposition"]?.GetValue<string>());
                int? maxIdle = null;
                if (ruleObj["max_idle_minutes"] is JsonValue maxVal && maxVal.TryGetValue(out int parsedMax))
                {
                    if (parsedMax < 0)
                    {
                        throw new InvalidDataException($"{ConfigName}: max_idle_minutes must be >= 0.");
                    }

                    maxIdle = parsedMax;
                }

                var reason = ruleObj["reason"]?.GetValue<string>();
                rules.Add(new TabTriageRule(NormalizePattern(rawPattern), disposition, maxIdle, reason));
            }
        }

        return new TabTriageRules(staleIdle, keepSingle, rules);
    }

    /// <summary>Loads rules from <paramref name="path"/>.</summary>
    public static TabTriageRules Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>Loads the embedded default rules packaged with rig.</summary>
    public static TabTriageRules Packaged()
    {
        using var stream = typeof(TabTriageRules).Assembly.GetManifestResourceStream(PackagedResource)
            ?? throw new InvalidOperationException($"{PackagedResource} is not embedded.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// Resolves rules in priority order: machine config overlay (<paramref name="configDir"/>), checkout
    /// <c>config/chrome-tab-triage.json</c>, or <see cref="Packaged"/>.
    /// </summary>
    public static TabTriageRules Default(string? checkout = null, string? configDir = null)
    {
        if (!string.IsNullOrWhiteSpace(configDir))
        {
            var overlayPath = Path.Join(configDir, ConfigName);
            if (File.Exists(overlayPath))
            {
                return Load(overlayPath);
            }
        }

        if (!string.IsNullOrWhiteSpace(checkout))
        {
            var checkoutPath = Path.Join(checkout, "config", ConfigName);
            if (File.Exists(checkoutPath))
            {
                return Load(checkoutPath);
            }
        }

        return Packaged();
    }

    internal static string NormalizePatternHost(string host)
    {
        var lower = host.Trim().ToLowerInvariant();
        return lower.StartsWith("www.", StringComparison.Ordinal) ? lower[4..] : lower;
    }

    private static string NormalizePattern(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["https://".Length..];
        }
        else if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["http://".Length..];
        }

        var slash = trimmed.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0)
        {
            return NormalizePatternHost(trimmed);
        }

        var host = NormalizePatternHost(trimmed[..slash]);
        var path = trimmed[slash..].TrimEnd('/');
        return path.Length == 0 ? host : $"{host}{path.ToLowerInvariant()}";
    }

    private static bool HostMatches(string host, string patternHost) =>
        string.Equals(host, patternHost, StringComparison.Ordinal)
        || host.EndsWith("." + patternHost, StringComparison.Ordinal);

    private static int PatternMatchScore(string pattern, string host, string path)
    {
        var slash = pattern.IndexOf('/', StringComparison.Ordinal);
        var patternHost = slash < 0 ? pattern : pattern[..slash];
        if (!HostMatches(host, patternHost))
        {
            return -1;
        }

        if (slash < 0)
        {
            // Bare host rule: score by host length so subdomains beat parent domains.
            return patternHost.Length;
        }

        var patternPath = pattern[slash..];
        var pathLower = path.ToLowerInvariant();
        if (!PathGlobMatches(patternPath, pathLower))
        {
            return -1;
        }

        // Path-qualified rules always outrank bare-host rules; literal segments outrank wildcards.
        var literalChars = patternPath.Count(ch => ch != '*');
        return 1000 + patternHost.Length + (literalChars * 10) + patternPath.Length;
    }

    private static bool PathGlobMatches(string patternPath, string actualPath)
    {
        var pSegs = patternPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var aSegs = actualPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (pSegs.Length == 0)
        {
            return true;
        }

        var trailingWildcard = pSegs[^1] == "*";
        if (trailingWildcard)
        {
            if (aSegs.Length < pSegs.Length)
            {
                return false;
            }
        }
        else if (aSegs.Length != pSegs.Length)
        {
            return false;
        }

        for (var i = 0; i < pSegs.Length; i++)
        {
            if (pSegs[i] == "*")
            {
                continue;
            }

            if (!string.Equals(pSegs[i], aSegs[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Pure learner that inspects historical tab triage decisions and reopens in <see cref="TabTriageSnapshot"/>
/// and suggests new or updated <see cref="TabTriageRule"/> entries so the automation self-improves over time.
/// </summary>
public static class TabTriageRuleLearner
{
    private static readonly HashSet<string> BroadSharedHosts = new(StringComparer.Ordinal)
    {
        "github.com",
        "google.com",
        "localhost",
        "127.0.0.1",
        "::1",
    };

    /// <summary>Computes deterministic rule suggestions from recorded tab history.</summary>
    public static IReadOnlyList<TabTriageRuleSuggestion> Suggest(
        TabTriageSnapshot snapshot,
        TabTriageRules currentRules,
        int minEvidence = 2)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(currentRules);
        var threshold = Math.Max(1, minEvidence);

        var stats = new Dictionary<string, HostStats>(StringComparer.Ordinal);
        foreach (var tab in snapshot.Tabs)
        {
            if (!Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                continue;
            }

            var host = TabTriageRules.NormalizePatternHost(uri.Host);
            if (string.IsNullOrEmpty(host) || BroadSharedHosts.Contains(host))
            {
                continue;
            }

            if (!stats.TryGetValue(host, out var entry))
            {
                entry = new HostStats();
                stats[host] = entry;
            }

            switch (tab.Disposition)
            {
                case TabDispositions.Kept:
                    entry.Kept++;
                    break;
                case TabDispositions.Recovered or TabDispositions.VaultQueued:
                    entry.Recovered++;
                    break;
                case TabDispositions.Dropped:
                    entry.Discarded++;
                    break;
            }

            if (snapshot.EventsByKey.TryGetValue(tab.TabKey, out var events))
            {
                foreach (var ev in events)
                {
                    if (ev.Action == "reopened")
                    {
                        entry.Reopened++;
                    }
                }
            }
        }

        var existingByPattern = currentRules.Rules.ToDictionary(
            rule => rule.Pattern,
            rule => rule.Disposition,
            StringComparer.Ordinal);

        var suggestions = new List<TabTriageRuleSuggestion>();
        foreach (var (host, entry) in stats.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            existingByPattern.TryGetValue(host, out var current);

            // Signal 1: user reopened a previously discarded/recovered URL on this host -> promote away from discard.
            if (entry.Reopened > 0 && current == TabRuleDispositions.Discard)
            {
                var target = entry.Kept > 0 ? TabRuleDispositions.Keep : TabRuleDispositions.Recover;
                suggestions.Add(new TabTriageRuleSuggestion(
                    Pattern: host,
                    ProposedDisposition: target,
                    CurrentDisposition: current,
                    SupportingCount: entry.Reopened + entry.Kept,
                    Evidence: $"Reopened {entry.Reopened} time(s) after discard (kept: {entry.Kept})"));
                continue;
            }

            // Signal 2: consistently kept -> suggest keep.
            if (entry.Kept >= threshold && entry.Discarded == 0 && current != TabRuleDispositions.Keep)
            {
                suggestions.Add(new TabTriageRuleSuggestion(
                    Pattern: host,
                    ProposedDisposition: TabRuleDispositions.Keep,
                    CurrentDisposition: current,
                    SupportingCount: entry.Kept,
                    Evidence: $"Kept {entry.Kept} tab(s) with 0 discards"));
                continue;
            }

            // Signal 3: consistently recovered (or vault-queued) -> suggest recover.
            if (entry.Recovered >= threshold && entry.Kept == 0 && entry.Discarded == 0 && current != TabRuleDispositions.Recover)
            {
                suggestions.Add(new TabTriageRuleSuggestion(
                    Pattern: host,
                    ProposedDisposition: TabRuleDispositions.Recover,
                    CurrentDisposition: current,
                    SupportingCount: entry.Recovered,
                    Evidence: $"Recovered {entry.Recovered} tab(s) with 0 keeps and 0 discards"));
                continue;
            }

            // Signal 4: consistently discarded and never reopened/kept/recovered -> suggest discard.
            if (entry.Discarded >= threshold && entry.Kept == 0 && entry.Recovered == 0 && entry.Reopened == 0 && current != TabRuleDispositions.Discard)
            {
                suggestions.Add(new TabTriageRuleSuggestion(
                    Pattern: host,
                    ProposedDisposition: TabRuleDispositions.Discard,
                    CurrentDisposition: current,
                    SupportingCount: entry.Discarded,
                    Evidence: $"Discarded {entry.Discarded} tab(s) with 0 keeps, 0 recovers, and 0 reopens"));
            }
        }

        return suggestions;
    }

    private sealed class HostStats
    {
        public int Kept { get; set; }
        public int Recovered { get; set; }
        public int Discarded { get; set; }
        public int Reopened { get; set; }
    }
}
