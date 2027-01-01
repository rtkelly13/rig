using System.Text.Json;
using System.Text.Json.Serialization;
using Rig.Core.Bots.Machines;

namespace Rig.Core.Bots;

/// <summary>Domain and repository scope declared for one bot in <c>config/bots.json</c>.</summary>
/// <param name="Domains">Problem domains owned by the bot (for example, <c>pr-shepherd</c>).</param>
/// <param name="Repos">Repository patterns owned by the bot (exact <c>owner/name</c>, <c>owner/*</c>, or <c>*</c>).</param>
public sealed record BotScopeConfig(
    IReadOnlyList<string> Domains,
    IReadOnlyList<string> Repos)
{
    /// <summary>Whether <paramref name="repository"/> falls inside this bot's repository scope.</summary>
    public bool MatchesRepository(string repository)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        return Repos.Any(pattern => RepoPatternMatches(pattern, repository));
    }

    /// <summary>Whether a repository pattern matches a concrete <c>owner/name</c> repository.</summary>
    public static bool RepoPatternMatches(string pattern, string repository)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(repository);

        var p = pattern.Trim();
        var r = repository.Trim();
        if (p.Length == 0 || r.Length == 0)
        {
            return false;
        }

        if (p.Equals("*", StringComparison.Ordinal))
        {
            return true;
        }

        if (p.EndsWith("/*", StringComparison.Ordinal))
        {
            var ownerPrefix = p[..^1]; // includes trailing '/'
            return r.StartsWith(ownerPrefix, StringComparison.OrdinalIgnoreCase);
        }

        return p.Equals(r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether two repository patterns (including wildcards like <c>owner/*</c>) can match the same repository.</summary>
    public static bool ReposOverlap(string left, string right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        var a = left.Trim();
        var b = right.Trim();
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }

        if (a.Equals("*", StringComparison.Ordinal) || b.Equals("*", StringComparison.Ordinal))
        {
            return true;
        }

        var aWildcard = a.EndsWith("/*", StringComparison.Ordinal);
        var bWildcard = b.EndsWith("/*", StringComparison.Ordinal);
        if (aWildcard && bWildcard)
        {
            return a.Equals(b, StringComparison.OrdinalIgnoreCase);
        }

        if (aWildcard)
        {
            return RepoPatternMatches(a, b);
        }

        if (bWildcard)
        {
            return RepoPatternMatches(b, a);
        }

        return a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Precision, muting, and verification round thresholds for one bot.</summary>
public sealed record BotThresholdsConfig(
    [property: JsonPropertyName("not_useful_threshold")] double NotUsefulThreshold = 0.10,
    [property: JsonPropertyName("min_verdicts_for_narrowing")] int MinVerdictsForNarrowing = 20,
    [property: JsonPropertyName("category_mute_threshold")] double CategoryMuteThreshold = 0.25,
    [property: JsonPropertyName("min_category_verdicts_for_muting")] int MinCategoryVerdictsForMuting = 4,
    [property: JsonPropertyName("max_verify_rounds")] int MaxVerifyRounds = 2);

/// <summary>Declarative bot row loaded from <c>config/bots.json</c> (ADR 0031: a bot is data, not code).</summary>
public sealed record BotFleetRow(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("zone")] string Zone,
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("scope")] BotScopeConfig Scope,
    [property: JsonPropertyName("schedule")] string Schedule,
    [property: JsonPropertyName("allowlisted_reviewer_bots")] IReadOnlyList<string> AllowlistedReviewerBots,
    [property: JsonPropertyName("effects")] IReadOnlyList<string> Effects,
    [property: JsonPropertyName("thresholds")] BotThresholdsConfig Thresholds,
    [property: JsonPropertyName("policy_file")] string PolicyFile,
    [property: JsonPropertyName("mounts")] IReadOnlyList<string> Mounts,
    [property: JsonPropertyName("mcp_servers")] IReadOnlyList<string> McpServers,
    [property: JsonPropertyName("max_concurrent_leases")] int MaxConcurrentLeases = 1,
    [property: JsonPropertyName("lease_ttl_minutes")] int LeaseTtlMinutes = 15,
    [property: JsonPropertyName("collector_modules")] IReadOnlyList<string>? CollectorModules = null,
    [property: JsonPropertyName("stop_updating_label")] string StopUpdatingLabel = "stop-updating")
{
    /// <summary>Attempts to parse <see cref="Zone"/> into a machine <see cref="TrustZone"/>.</summary>
    public static bool TryParseZone(string? zone, out TrustZone trustZone)
    {
        switch (zone?.Trim().ToLowerInvariant())
        {
            case "public":
                trustZone = TrustZone.PublicOss;
                return true;
            case "private":
            case "personal":
                trustZone = TrustZone.PrivateVault;
                return true;
            default:
                trustZone = default;
                return false;
        }
    }

    /// <summary>Attempts to parse an effect name from config into the closed <see cref="EffectKind"/> enum.</summary>
    public static bool TryParseEffect(string? name, out EffectKind effectKind)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            effectKind = default;
            return false;
        }

        var normalized = name.Trim().Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return Enum.TryParse(normalized, ignoreCase: true, out effectKind) && Enum.IsDefined(effectKind);
    }

    /// <summary>Converts this declarative fleet row into the pure <see cref="BotConfig"/> used by <see cref="WorkMachine"/>.</summary>
    public BotConfig ToBotConfig()
    {
        if (!TryParseZone(Zone, out var trustZone))
        {
            throw new InvalidDataException($"Bot '{Id}' declares invalid zone '{Zone}'.");
        }

        var parsedEffects = new List<EffectKind>(Effects.Count);
        foreach (var raw in Effects)
        {
            if (!TryParseEffect(raw, out var kind))
            {
                throw new InvalidDataException($"Bot '{Id}' declares unknown effect '{raw}'.");
            }

            parsedEffects.Add(kind);
        }

        var reviewers = new List<string>();
        foreach (var login in AllowlistedReviewerBots)
        {
            var trimmed = login.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            reviewers.Add(trimmed);
            if (trimmed.EndsWith("[bot]", StringComparison.OrdinalIgnoreCase))
            {
                reviewers.Add(trimmed[..^5]);
            }
            else
            {
                reviewers.Add(trimmed + "[bot]");
            }
        }

        var collectors = CollectorModules is { Count: > 0 }
            ? CollectorModules
            : [Kind.Equals("shepherd", StringComparison.OrdinalIgnoreCase) ? "pr-shepherd" : "default"];

        return new BotConfig(
            BotId: Id,
            TrustZone: trustZone,
            AllowedEffects: new ValueList<EffectKind>(parsedEffects),
            CollectorModules: new ValueList<string>(collectors),
            AllowlistedReviewers: new ValueStringSet(reviewers),
            StopUpdatingLabel: StopUpdatingLabel,
            NotUsefulThreshold: Thresholds.NotUsefulThreshold,
            MinVerdictsForNarrowing: Thresholds.MinVerdictsForNarrowing,
            CategoryMuteThreshold: Thresholds.CategoryMuteThreshold,
            MinCategoryVerdictsForMuting: Thresholds.MinCategoryVerdictsForMuting,
            MaxVerifyRounds: Thresholds.MaxVerifyRounds);
    }
}

/// <summary>Root document of <c>config/bots.json</c>.</summary>
/// <param name="Bots">Declared bot rows.</param>
public sealed record BotFleetConfig([property: JsonPropertyName("bots")] IReadOnlyList<BotFleetRow> Bots)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Finds a bot row by <paramref name="botId"/> (case-insensitive), or returns <see langword="null"/>.</summary>
    public BotFleetRow? FindBot(string botId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(botId);
        return Bots.FirstOrDefault(b => b.Id.Equals(botId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Loads <see cref="BotFleetConfig"/> from a JSON file on disk.</summary>
    public static BotFleetConfig Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Bot fleet configuration file not found: {path}", path);
        }

        return Parse(File.ReadAllText(path));
    }

    /// <summary>Parses <see cref="BotFleetConfig"/> from JSON text.</summary>
    public static BotFleetConfig Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var config = JsonSerializer.Deserialize<BotFleetConfig>(json, JsonOptions);
        if (config?.Bots is null)
        {
            throw new InvalidDataException("Bot fleet configuration must contain a 'bots' array.");
        }

        return config;
    }
}
