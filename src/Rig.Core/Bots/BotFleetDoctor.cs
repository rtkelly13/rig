using Rig.Core.Bots.Machines;

namespace Rig.Core.Bots;

/// <summary>One validation finding returned by <see cref="BotFleetDoctor"/>.</summary>
/// <param name="Code">Machine-readable finding code.</param>
/// <param name="Severity">Severity (<c>error</c> or <c>warning</c>).</param>
/// <param name="BotId">Bot id associated with the finding, or <see langword="null"/> for fleet-wide findings.</param>
/// <param name="Message">Human-readable description of the violation.</param>
public sealed record BotDoctorFinding(string Code, string Severity, string? BotId, string Message);

/// <summary>Result of validating <c>config/bots.json</c> against ADR 0031 invariants.</summary>
/// <param name="IsHealthy">Whether zero error findings were detected.</param>
/// <param name="Findings">All validation findings.</param>
/// <param name="Bots">Parsed bot rows from the configuration.</param>
public sealed record BotFleetDoctorReport(
    bool IsHealthy,
    IReadOnlyList<BotDoctorFinding> Findings,
    IReadOnlyList<BotFleetRow> Bots);

/// <summary>
/// Validates <c>config/bots.json</c> against ADR 0031 trust zones, closed effect sets, non-overlapping scopes,
/// mount/MCP isolation boundaries, policy files, and thresholds.
/// </summary>
public static class BotFleetDoctor
{
    private static readonly HashSet<string> ValidKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "shepherd",
        "finding",
        "task",
        "brief",
        "calibration",
        "refinement",
    };

    private static readonly HashSet<string> ExplicitlyForbiddenEffects = new(StringComparer.OrdinalIgnoreCase)
    {
        "merge",
        "mergepr",
        "approve",
        "approvepr",
        "markready",
        "directpush",
        "pushdefaultbranch",
        "editpolicyfile",
        "writepolicyfile",
        "resolvehumanthread",
    };

    private static readonly string[] SensitiveMountMarkers =
    [
        "labs-factory",
        ".config/labs-factory",
        "obsidian",
        "vault",
        "google drive",
        "gdrive",
        ".ssh",
        ".aws",
        ".gnupg",
        "gh/hosts",
        "github_token",
        "gh_token",
        "credential",
        "secret",
        ".pem",
        ".key",
    ];

    private static readonly string[] PrivateMcpServerMarkers =
    [
        "obsidian",
        "vault",
        "gmail",
        "mail",
        "calendar",
        "drive",
        "personal",
        "private",
        "secrets",
        "labs-factory",
        "github-admin",
    ];

    /// <summary>Loads and validates a <c>config/bots.json</c> file on disk.</summary>
    public static BotFleetDoctorReport ValidateFile(string configPath, string? repoRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        var config = BotFleetConfig.Load(configPath);
        var resolvedRoot = repoRoot ?? InferRepoRoot(configPath);
        return Validate(config, resolvedRoot);
    }

    /// <summary>Validates an in-memory <see cref="BotFleetConfig"/> and returns all findings.</summary>
    public static BotFleetDoctorReport Validate(BotFleetConfig config, string? repoRoot = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        var findings = new List<BotDoctorFinding>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var bot in config.Bots)
        {
            ValidateBotRow(bot, seenIds, repoRoot, findings);
        }

        ValidateScopeOverlaps(config.Bots, findings);

        var isHealthy = !findings.Any(f => f.Severity.Equals("error", StringComparison.OrdinalIgnoreCase));
        return new BotFleetDoctorReport(isHealthy, findings, config.Bots);
    }

    private static void ValidateBotRow(
        BotFleetRow bot,
        HashSet<string> seenIds,
        string? repoRoot,
        List<BotDoctorFinding> findings)
    {
        if (string.IsNullOrWhiteSpace(bot.Id))
        {
            findings.Add(Error("invalid_bot_id", null, "Bot entry is missing a non-empty id."));
        }
        else if (!seenIds.Add(bot.Id))
        {
            findings.Add(Error("duplicate_bot_id", bot.Id, $"Duplicate bot id '{bot.Id}'."));
        }

        if (string.IsNullOrWhiteSpace(bot.Kind) || !ValidKinds.Contains(bot.Kind))
        {
            findings.Add(Error("invalid_bot_kind", bot.Id, $"Bot '{bot.Id}' has unsupported kind '{bot.Kind}'."));
        }

        var hasValidZone = BotFleetRow.TryParseZone(bot.Zone, out var trustZone);
        if (!hasValidZone)
        {
            findings.Add(Error("invalid_zone", bot.Id, $"Bot '{bot.Id}' declares invalid zone '{bot.Zone}'. Expected public, private, or personal."));
        }

        var parsedEffects = new List<EffectKind>();
        foreach (var rawEffect in bot.Effects)
        {
            var normalized = rawEffect.Trim().Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
            if (ExplicitlyForbiddenEffects.Contains(normalized))
            {
                findings.Add(Error("forbidden_effect", bot.Id, $"Bot '{bot.Id}' declares forbidden effect '{rawEffect}' (never permitted by ADR 0031)."));
                continue;
            }

            if (!BotFleetRow.TryParseEffect(rawEffect, out var effectKind))
            {
                findings.Add(Error("unknown_effect", bot.Id, $"Bot '{bot.Id}' declares unknown effect '{rawEffect}'."));
                continue;
            }

            parsedEffects.Add(effectKind);
            if (hasValidZone && !WorkMachineDefinition.ZoneAllowedEffects(trustZone).Contains(effectKind))
            {
                findings.Add(Error(
                    "out_of_zone_effect",
                    bot.Id,
                    $"Bot '{bot.Id}' in zone '{bot.Zone}' declares effect '{effectKind}' which is outside its trust zone."));
            }
        }

        var hasProduceChange = parsedEffects.Contains(EffectKind.ProduceChange);
        ValidateMounts(bot, hasValidZone ? trustZone : null, hasProduceChange, findings);
        ValidateMcpServers(bot, hasValidZone ? trustZone : null, findings);
        ValidateScope(bot, findings);
        ValidatePolicyFile(bot, repoRoot, findings);
        ValidateThresholds(bot, findings);
    }

    private static void ValidateMounts(
        BotFleetRow bot,
        TrustZone? zone,
        bool hasProduceChange,
        List<BotDoctorFinding> findings)
    {
        foreach (var mount in bot.Mounts)
        {
            var normalized = mount.Replace('\\', '/');
            if ((zone == TrustZone.PublicOss || hasProduceChange) && MatchesAnyMarker(normalized, SensitiveMountMarkers))
            {
                findings.Add(Error(
                    "cross_zone_mount",
                    bot.Id,
                    $"Bot '{bot.Id}' mounts '{mount}', which crosses the trust-zone or credential-free sandbox boundary."));
            }
        }
    }

    private static void ValidateMcpServers(BotFleetRow bot, TrustZone? zone, List<BotDoctorFinding> findings)
    {
        if (zone != TrustZone.PublicOss)
        {
            return;
        }

        foreach (var server in bot.McpServers)
        {
            if (MatchesAnyMarker(server, PrivateMcpServerMarkers))
            {
                findings.Add(Error(
                    "cross_zone_mcp_server",
                    bot.Id,
                    $"Bot '{bot.Id}' in zone '{bot.Zone}' references private/personal MCP server '{server}'."));
            }
        }
    }

    private static void ValidateScope(BotFleetRow bot, List<BotDoctorFinding> findings)
    {
        if (bot.Scope is null || bot.Scope.Domains.Count == 0 || bot.Scope.Repos.Count == 0)
        {
            findings.Add(Error("empty_scope", bot.Id, $"Bot '{bot.Id}' must declare at least one domain and one repository scope."));
        }
    }

    private static void ValidatePolicyFile(BotFleetRow bot, string? repoRoot, List<BotDoctorFinding> findings)
    {
        if (string.IsNullOrWhiteSpace(bot.PolicyFile))
        {
            findings.Add(Error("missing_policy_file", bot.Id, $"Bot '{bot.Id}' must declare a policy_file."));
            return;
        }

        if (repoRoot is not null)
        {
            var fullPath = Path.IsPathRooted(bot.PolicyFile)
                ? bot.PolicyFile
                : Path.Join(repoRoot, bot.PolicyFile);
            if (!File.Exists(fullPath))
            {
                findings.Add(Error("missing_policy_file", bot.Id, $"Bot '{bot.Id}' policy file not found: {bot.PolicyFile}."));
            }
        }
    }

    private static void ValidateThresholds(BotFleetRow bot, List<BotDoctorFinding> findings)
    {
        if (bot.Thresholds is null)
        {
            findings.Add(Error("invalid_threshold", bot.Id, $"Bot '{bot.Id}' must declare thresholds."));
            return;
        }

        if (bot.Thresholds.NotUsefulThreshold is <= 0 or > 1)
        {
            findings.Add(Error("invalid_threshold", bot.Id, $"Bot '{bot.Id}' not_useful_threshold must be in (0, 1]."));
        }

        if (bot.Thresholds.CategoryMuteThreshold is <= 0 or > 1)
        {
            findings.Add(Error("invalid_threshold", bot.Id, $"Bot '{bot.Id}' category_mute_threshold must be in (0, 1]."));
        }

        if (bot.Thresholds.MinVerdictsForNarrowing < 1 || bot.Thresholds.MinCategoryVerdictsForMuting < 1 || bot.Thresholds.MaxVerifyRounds < 1)
        {
            findings.Add(Error("invalid_threshold", bot.Id, $"Bot '{bot.Id}' minimum verdict counts and max_verify_rounds must be >= 1."));
        }

        if (bot.MaxConcurrentLeases < 1 || bot.LeaseTtlMinutes < 1)
        {
            findings.Add(Error("invalid_lease_config", bot.Id, $"Bot '{bot.Id}' max_concurrent_leases and lease_ttl_minutes must be >= 1."));
        }
    }

    private static void ValidateScopeOverlaps(IReadOnlyList<BotFleetRow> bots, List<BotDoctorFinding> findings)
    {
        for (var i = 0; i < bots.Count; i++)
        {
            var left = bots[i];
            if (left.Scope is null)
            {
                continue;
            }

            for (var j = i + 1; j < bots.Count; j++)
            {
                var right = bots[j];
                if (right.Scope is null)
                {
                    continue;
                }

                var sharedDomains = left.Scope.Domains
                    .Where(d => right.Scope.Domains.Contains(d, StringComparer.OrdinalIgnoreCase))
                    .ToArray();
                if (sharedDomains.Length == 0)
                {
                    continue;
                }

                foreach (var leftRepo in left.Scope.Repos)
                {
                    foreach (var rightRepo in right.Scope.Repos)
                    {
                        if (BotScopeConfig.ReposOverlap(leftRepo, rightRepo))
                        {
                            findings.Add(Error(
                                "overlapping_scope",
                                left.Id,
                                $"Bots '{left.Id}' and '{right.Id}' overlap on domain(s) [{string.Join(", ", sharedDomains)}] and repo patterns '{leftRepo}' vs '{rightRepo}'."));
                        }
                    }
                }
            }
        }
    }

    private static bool MatchesAnyMarker(string value, string[] markers) =>
        markers.Any(marker => value.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static string? InferRepoRoot(string configPath)
    {
        var full = Path.GetFullPath(configPath);
        var dir = Path.GetDirectoryName(full);
        if (dir is null)
        {
            return null;
        }

        var parent = Directory.GetParent(dir);
        return Path.GetFileName(dir).Equals("config", StringComparison.OrdinalIgnoreCase) && parent is not null
            ? parent.FullName
            : dir;
    }

    private static BotDoctorFinding Error(string code, string? botId, string message) =>
        new(code, "error", botId, message);
}
