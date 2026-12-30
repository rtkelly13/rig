using Rig.Core.Bots;

namespace Rig.Core.Tests.Bots;

/// <summary>Tests for <c>config/bots.json</c> and <see cref="BotFleetDoctor"/>.</summary>
public sealed class BotFleetDoctorTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Join(dir.FullName, "rig.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir.FullName;
    }

    private static BotFleetRow ValidShepherd(
        string id = "shepherd",
        string zone = "public",
        IReadOnlyList<string>? domains = null,
        IReadOnlyList<string>? repos = null,
        IReadOnlyList<string>? effects = null,
        IReadOnlyList<string>? mounts = null,
        IReadOnlyList<string>? mcpServers = null,
        string policyFile = "docs/factory/overnight.md") =>
        new(
            Id: id,
            Kind: "shepherd",
            Zone: zone,
            Enabled: false,
            Scope: new BotScopeConfig(domains ?? ["pr-shepherd"], repos ?? ["rtkelly-labs/*"]),
            Schedule: "*/15 * * * *",
            AllowlistedReviewerBots: ["coderabbitai", "chatgpt-codex-connector"],
            Effects: effects ?? ["ReadWatermark", "AcquireLease", "ProduceChange", "VerifyEvidence", "PushPrBranch", "ResolveThread", "EmitFinding", "ReleaseLease"],
            Thresholds: new BotThresholdsConfig(),
            PolicyFile: policyFile,
            Mounts: mounts ?? [],
            McpServers: mcpServers ?? [],
            MaxConcurrentLeases: 1,
            LeaseTtlMinutes: 15);

    [Fact]
    public void Checked_in_config_bots_json_passes_doctor_cleanly()
    {
        var root = RepoRoot();
        var configPath = Path.Join(root, "config", "bots.json");

        var report = BotFleetDoctor.ValidateFile(configPath, root);

        Assert.True(report.IsHealthy, string.Join('\n', report.Findings.Select(f => $"{f.Code}: {f.Message}")));
        Assert.Empty(report.Findings);
        var shepherd = Assert.Single(report.Bots);
        Assert.Equal("shepherd", shepherd.Id);
        Assert.Equal("public", shepherd.Zone);
        Assert.False(shepherd.Enabled);

        var botConfig = shepherd.ToBotConfig();
        Assert.True(botConfig.IsAllowlistedReviewer("coderabbitai"));
        Assert.True(botConfig.IsAllowlistedReviewer("coderabbitai[bot]"));
        Assert.True(botConfig.IsAllowlistedReviewer("chatgpt-codex-connector"));
        Assert.True(botConfig.IsAllowlistedReviewer("chatgpt-codex-connector[bot]"));
    }

    [Fact]
    public void Doctor_rejects_out_of_zone_and_forbidden_effects()
    {
        var publicVaultWrite = ValidShepherd(
            id: "bad-public",
            zone: "public",
            effects: ["ReadWatermark", "StageVaultNote", "MergePr", "UnknownMagic"]);
        var privateCodePush = ValidShepherd(
            id: "bad-private",
            zone: "private",
            domains: ["vault-triage"],
            repos: ["rtkelly13/vault"],
            effects: ["ReadWatermark", "PushPrBranch", "ProduceChange"]);

        var report = BotFleetDoctor.Validate(new BotFleetConfig([publicVaultWrite, privateCodePush]), RepoRoot());

        Assert.False(report.IsHealthy);
        Assert.Contains(report.Findings, f => f.Code == "out_of_zone_effect" && f.BotId == "bad-public");
        Assert.Contains(report.Findings, f => f.Code == "forbidden_effect" && f.BotId == "bad-public");
        Assert.Contains(report.Findings, f => f.Code == "unknown_effect" && f.BotId == "bad-public");
        Assert.Contains(report.Findings, f => f.Code == "out_of_zone_effect" && f.BotId == "bad-private");
    }

    [Fact]
    public void Doctor_rejects_overlapping_domain_and_repo_scopes_including_wildcards()
    {
        var wildcard = ValidShepherd(id: "shepherd-all", domains: ["pr-shepherd"], repos: ["rtkelly-labs/*"]);
        var specific = ValidShepherd(id: "shepherd-diffra", domains: ["pr-shepherd"], repos: ["rtkelly-labs/Diffra"]);

        var report = BotFleetDoctor.Validate(new BotFleetConfig([wildcard, specific]), RepoRoot());

        Assert.False(report.IsHealthy);
        Assert.Contains(report.Findings, f => f.Code == "overlapping_scope");
    }

    [Fact]
    public void Doctor_allows_disjoint_domains_on_overlapping_repos()
    {
        var shepherd = ValidShepherd(id: "shepherd", domains: ["pr-shepherd"], repos: ["rtkelly-labs/*"]);
        var security = ValidShepherd(id: "security", domains: ["security-audit"], repos: ["rtkelly-labs/Diffra"]);

        var report = BotFleetDoctor.Validate(new BotFleetConfig([shepherd, security]), RepoRoot());

        Assert.True(report.IsHealthy, string.Join('\n', report.Findings.Select(f => f.Message)));
    }

    [Fact]
    public void Doctor_rejects_trust_zone_crossing_mounts_and_mcp_servers()
    {
        var bad = ValidShepherd(
            id: "leaky-bot",
            zone: "public",
            mounts: ["~/.config/labs-factory:/secrets:ro", "~/Google Drive/My Drive/Obsidian:/vault:ro"],
            mcpServers: ["obsidian-vault", "gmail-personal"]);

        var report = BotFleetDoctor.Validate(new BotFleetConfig([bad]), RepoRoot());

        Assert.False(report.IsHealthy);
        Assert.Equal(2, report.Findings.Count(f => f.Code == "cross_zone_mount"));
        Assert.Equal(2, report.Findings.Count(f => f.Code == "cross_zone_mcp_server"));
    }

    [Fact]
    public void Doctor_rejects_invalid_zone_missing_policy_duplicate_id_and_bad_thresholds()
    {
        var bad1 = ValidShepherd(id: "dup", zone: "mars", policyFile: "docs/factory/does-not-exist.md") with
        {
            Kind = "unknown-kind",
            Scope = new BotScopeConfig([], []),
            Thresholds = new BotThresholdsConfig(NotUsefulThreshold: 0, MinVerdictsForNarrowing: 0, CategoryMuteThreshold: 2.0, MinCategoryVerdictsForMuting: 0, MaxVerifyRounds: 0),
            MaxConcurrentLeases = 0,
            LeaseTtlMinutes = 0,
        };
        var bad2 = ValidShepherd(id: "dup");

        var report = BotFleetDoctor.Validate(new BotFleetConfig([bad1, bad2]), RepoRoot());

        Assert.False(report.IsHealthy);
        Assert.Contains(report.Findings, f => f.Code == "invalid_zone");
        Assert.Contains(report.Findings, f => f.Code == "invalid_bot_kind");
        Assert.Contains(report.Findings, f => f.Code == "missing_policy_file");
        Assert.Contains(report.Findings, f => f.Code == "empty_scope");
        Assert.Contains(report.Findings, f => f.Code == "invalid_threshold");
        Assert.Contains(report.Findings, f => f.Code == "invalid_lease_config");
        Assert.Contains(report.Findings, f => f.Code == "duplicate_bot_id");
    }

    [Fact]
    public void BotScopeConfig_and_BotFleetConfig_handle_wildcards_parsing_and_error_cases()
    {
        Assert.True(BotScopeConfig.RepoPatternMatches("*", "any/repo"));
        Assert.True(BotScopeConfig.RepoPatternMatches("rtkelly-labs/Diffra", "rtkelly-labs/diffra"));
        Assert.False(BotScopeConfig.RepoPatternMatches("", "rtkelly-labs/Diffra"));
        Assert.False(BotScopeConfig.RepoPatternMatches("rtkelly-labs/Diffra", ""));

        Assert.True(BotScopeConfig.ReposOverlap("*", "a/b"));
        Assert.True(BotScopeConfig.ReposOverlap("a/b", "*"));
        Assert.True(BotScopeConfig.ReposOverlap("rtkelly-labs/*", "rtkelly-labs/*"));
        Assert.False(BotScopeConfig.ReposOverlap("rtkelly-labs/*", "other/*"));
        Assert.True(BotScopeConfig.ReposOverlap("rtkelly-labs/Diffra", "rtkelly-labs/*"));
        Assert.True(BotScopeConfig.ReposOverlap("rtkelly-labs/Diffra", "rtkelly-labs/diffra"));
        Assert.False(BotScopeConfig.ReposOverlap("", "rtkelly-labs/Diffra"));

        Assert.False(BotFleetRow.TryParseEffect(null, out _));
        Assert.False(BotFleetRow.TryParseEffect("   ", out _));
        Assert.True(BotFleetRow.TryParseZone("personal", out var personalZone));
        Assert.Equal(Rig.Core.Bots.Machines.TrustZone.PrivateVault, personalZone);

        var withBotSuffix = ValidShepherd() with
        {
            AllowlistedReviewerBots = ["coderabbitai[bot]", "  "],
            CollectorModules = ["custom-collector"],
        };
        var botCfg = withBotSuffix.ToBotConfig();
        Assert.True(botCfg.IsAllowlistedReviewer("coderabbitai"));
        Assert.True(botCfg.IsAllowlistedReviewer("coderabbitai[bot]"));
        Assert.Equal(["custom-collector"], botCfg.CollectorModules);

        Assert.Throws<InvalidDataException>(() => (ValidShepherd(zone: "bad")).ToBotConfig());
        Assert.Throws<InvalidDataException>(() => (ValidShepherd(effects: ["Bogus"])).ToBotConfig());
        Assert.Throws<FileNotFoundException>(() => BotFleetConfig.Load("/nonexistent/path/bots.json"));
        Assert.Throws<InvalidDataException>(() => BotFleetConfig.Parse("{}"));

        // Blank id, empty policy_file, personal zone with valid private effects.
        var blankIdAndPolicy = ValidShepherd(id: " ", policyFile: " ");
        var personalValid = ValidShepherd(
            id: "vault-brief",
            zone: "personal",
            domains: ["vault-brief"],
            repos: ["rtkelly13/vault"],
            effects: ["ReadWatermark", "AcquireLease", "EmitFinding", "StageVaultNote", "PublishBrief", "PostChat", "ReleaseLease"],
            mcpServers: ["obsidian-vault"]);
        var mixed = BotFleetDoctor.Validate(new BotFleetConfig([blankIdAndPolicy, personalValid]), RepoRoot());
        Assert.Contains(mixed.Findings, f => f.Code == "invalid_bot_id");
        Assert.Contains(mixed.Findings, f => f.Code == "missing_policy_file");
        Assert.DoesNotContain(mixed.Findings, f => f.BotId == "vault-brief");
    }
}
