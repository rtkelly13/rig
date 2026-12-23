using System.Text.Json;
using Rig.Core.Bots;
using Rig.Core.Processes;
using Rig.Core.Tests.Fakes;
using Rig.Core.Text;

namespace Rig.Core.Tests.Bots;

public sealed class QuorumAndFactoryTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Quorum_correlates_cross_family_claims_suppresses_nitpicks_and_runs_anonymized_discourse_only_when_ambiguous()
    {
        var ct = TestContext.Current.CancellationToken;
        var claudeCollector = new FakeClaimCollector(
            "pi-claude",
            new ReviewClaim("C1", "pi-claude", CollectorKind.Llm, "anthropic-claude", "src/Foo.cs", 10, 15, "security", "P1", "Unchecked null dereference", ["src/Foo.cs:12"]),
            new ReviewClaim("C2", "pi-claude", CollectorKind.Llm, "anthropic-claude", "src/Bar.cs", 40, 42, "style", "P3", "Prefer var here", []),
            new ReviewClaim("C3", "pi-claude", CollectorKind.Llm, "anthropic-claude", "src/Baz.cs", 80, 90, "perf", "P1", "Boxing allocation in loop", ["src/Baz.cs:84"]));
        var novaCollector = new FakeClaimCollector(
            "pi-nova",
            new ReviewClaim("C4", "pi-nova", CollectorKind.Llm, "amazon-nova", "src/Foo.cs", 11, 16, "security", "P1", "Potential NRE on input", ["src/Foo.cs:12"]),
            new ReviewClaim("C5", "pi-nova", CollectorKind.Llm, "amazon-nova", "src/Baz.cs", 82, 89, "perf", "P2", "Loop is cold path; no issue", ["src/Baz.cs:84"]));

        var classifier = new FakeDecisionClassifier((_, _) => new ClassificationBatch(
            [
                new ClaimCorrelation("C1", "C4", ClaimRelation.SameRootCause, 0.92),
                new ClaimCorrelation("C3", "C5", ClaimRelation.Contradictory, 0.88),
            ],
            [
                new ClaimGateScore("C1", 0.95, 0.90, 0.05),
                new ClaimGateScore("C4", 0.90, 0.85, 0.05),
                new ClaimGateScore("C2", 0.15, 0.10, 0.95),
                new ClaimGateScore("C3", 0.70, 0.60, 0.10),
                new ClaimGateScore("C5", 0.70, 0.55, 0.10),
            ]));

        var voter = new FakeDiscourseVoter(_ =>
        [
            new DiscourseVote("deepseek", DiscourseVoteKind.MaintainDissent, "Depends on caller frequency", "Run BenchmarkDotNet on Baz.Loop with 10k rows"),
        ]);

        var engine = new QuorumEngine([claudeCollector, novaCollector], classifier, voter);
        var result = await engine.ReviewAsync(new ReviewTarget("rtkelly-labs/Lake.NET", "pr/42"), QuorumPolicy.Default, ct);

        Assert.Equal(5, result.TotalClaims);
        Assert.Single(result.Published);
        Assert.Equal(["amazon-nova", "anthropic-claude"], result.Published[0].DistinctFamilies);
        Assert.Equal(2, result.Published[0].WeightedSupport);

        // Nitpick C2 suppressed with 0 discourse calls
        Assert.Single(result.Suppressed);
        Assert.Equal("C2", result.Suppressed[0].Claims[0].Id);

        // Contradictory C3/C5 triggered exactly 1 anonymized discourse call and preserved explicit SPLIT dissent
        Assert.Equal(1, result.DiscourseCalls);
        Assert.Single(result.SplitDissents);
        Assert.True(result.SplitDissents[0].Contradictory);
        Assert.Single(result.SplitDissents[0].SettlingExperiments);
        Assert.Contains("BenchmarkDotNet", result.SplitDissents[0].SettlingExperiments[0], StringComparison.Ordinal);

        // Verify prompt sent to discourse stripped model/collector identities
        Assert.Single(voter.Prompts);
        Assert.All(voter.Prompts[0].Claims, static c => Assert.StartsWith("Reviewer ", c.Label, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Quorum_auto_publishes_deterministic_claims_and_upgrades_or_withdraws_ambiguous_llm_claims()
    {
        var ct = TestContext.Current.CancellationToken;
        var det = new FakeClaimCollector(
            "diffra",
            new ReviewClaim("D1", "diffra", CollectorKind.Deterministic, "deterministic", "src/A.cs", 1, 2, "security", "P0", "Unpinned GitHub Action", ["ci.yml:12"]));
        var llm = new FakeClaimCollector(
            "pi-claude",
            new ReviewClaim("L1", "pi-claude", CollectorKind.Llm, "anthropic-claude", "src/B.cs", 5, 8, "bug", "P1", "Possible race", ["src/B.cs:6"]),
            new ReviewClaim("L2", "pi-claude", CollectorKind.Llm, "anthropic-claude", "src/C.cs", 10, 12, "bug", "P2", "Maybe unused guard", ["src/C.cs:11"]));

        var classifier = new FakeDecisionClassifier((_, _) => new ClassificationBatch(
            [],
            [
                new ClaimGateScore("D1", 0.99, 0.99, 0.0),
                new ClaimGateScore("L1", 0.65, 0.65, 0.10),
                new ClaimGateScore("L2", 0.55, 0.55, 0.20),
            ]));

        var voter = new FakeDiscourseVoter(prompt =>
            prompt.File == "src/B.cs"
                ? [new DiscourseVote("amazon-nova", DiscourseVoteKind.Concur, "Confirmed race on shared dict")]
                : [new DiscourseVote("amazon-nova", DiscourseVoteKind.Withdraw, "Caller holds lock")]);

        var engine = new QuorumEngine([det, llm], classifier, voter);
        var result = await engine.ReviewAsync(new ReviewTarget("Resultful/Resultful", "main"), QuorumPolicy.Default, ct);

        Assert.Equal(2, result.Published.Count);
        Assert.Single(result.Suppressed);
        Assert.Equal("L2", result.Suppressed[0].Claims[0].Id);
        Assert.Equal(2, result.DiscourseCalls);
    }

    [Fact]
    public async Task Quorum_handles_empty_collection_and_no_discourse_voter()
    {
        var ct = TestContext.Current.CancellationToken;
        var emptyEngine = new QuorumEngine([new FakeClaimCollector("none")], DefaultDecisionClassifier.Instance);
        var empty = await emptyEngine.ReviewAsync(new ReviewTarget("rtkelly-labs/Diffra", "main"), QuorumPolicy.Default, ct);
        Assert.Equal(0, empty.TotalClaims);

        var single = new FakeClaimCollector(
            "pi-claude",
            new ReviewClaim("L1", "pi-claude", CollectorKind.Llm, "anthropic-claude", "src/X.cs", 1, 2, "bug", "P2", "Ambiguous", ["src/X.cs:1"]));
        var noVoterEngine = new QuorumEngine([single], DefaultDecisionClassifier.Instance, discourseVoter: null);
        var res = await noVoterEngine.ReviewAsync(new ReviewTarget("rtkelly-labs/Diffra", "main"), QuorumPolicy.Default, ct);
        Assert.Single(res.Suppressed);
        Assert.Equal(0, res.DiscourseCalls);
    }

    [Fact]
    public void Property_deterministic_claim_always_clears_quorum_without_discourse()
    {
        Properties.Check(
            Properties.OneOf("P0", "P1", "P2", "P3"),
            Properties.Int(1, 500),
            (sev, line) =>
            {
                var collector = new FakeClaimCollector(
                    "codeql",
                    new ReviewClaim("DET-1", "codeql", CollectorKind.Deterministic, "deterministic", "src/File.cs", line, line + 2, "security", sev, "Taint flow", ["sarif:1"]));
                var engine = new QuorumEngine([collector], DefaultDecisionClassifier.Instance);
                var result = engine.ReviewAsync(new ReviewTarget("rtkelly-labs/Lake.NET", "main"), QuorumPolicy.Default).GetAwaiter().GetResult();

                Assert.Single(result.Published);
                Assert.Equal(0, result.DiscourseCalls);
            });
    }

    [Fact]
    public void Factory_doctor_enforces_trust_zones_round_caps_and_validates_checked_in_manifest()
    {
        var repoManifestPath = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "config", "factory-modules.json"));
        var checkedIn = FactoryDoctor.LoadManifest(repoManifestPath);
        Assert.Empty(FactoryDoctor.Inspect(checkedIn));

        var bad = new FactoryManifest(
            1,
            "dev-linux",
            QuorumPolicy.Default with { MaxDiscourseRounds = 3, PublishWeightThreshold = 0 },
            [
                new FactoryModuleSpec("m1", FactoryModuleRole.Collector, TrustZone.PublicSdlc, [], AllowedMcp: ["open-knowledge"], MountedPaths: ["/home/me/obsidian-vault"]),
                new FactoryModuleSpec("m1", FactoryModuleRole.Platform, TrustZone.PrivateVault, ["orca"], PublicGitHubWrite: true),
            ]);

        var findings = FactoryDoctor.Inspect(bad);
        Assert.Contains(findings, static f => f.Rule == "anti-sycophancy-round-cap");
        Assert.Contains(findings, static f => f.Rule == "positive-quorum-threshold");
        Assert.Contains(findings, static f => f.Rule == "unique-module-id");
        Assert.Contains(findings, static f => f.Rule == "non-empty-argv");
        Assert.Contains(findings, static f => f.Rule == "zone-a-no-vault-mcp");
        Assert.Contains(findings, static f => f.Rule == "zone-a-no-private-mount");
        Assert.Contains(findings, static f => f.Rule == "zone-b-no-public-write");
    }

    [Fact]
    public async Task Process_software_factory_adapters_round_trip_json_and_fallback_cleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        var proc = new FakeProc();
        var claim = new ReviewClaim("C1", "pi-claude", CollectorKind.Llm, "anthropic-claude", "a.cs", 1, 2, "bug", "P1", "Bug", ["a.cs:1"]);
        var batch = new ClassificationBatch([], [new ClaimGateScore("C1", 0.6, 0.6, 0.1)]);
        var vote = new DiscourseVote("amazon-nova", DiscourseVoteKind.Concur, "Verified");

        proc.Answer(new Ran(0, JsonSerializer.Serialize(new[] { claim }, JsonOutputOptions.SnakeCaseCompact), string.Empty), "pi-collect");
        proc.Answer(new Ran(0, JsonSerializer.Serialize(batch, JsonOutputOptions.SnakeCaseCompact), string.Empty), "kev");
        proc.Answer(new Ran(0, JsonSerializer.Serialize(new[] { vote }, JsonOutputOptions.SnakeCaseCompact), string.Empty), "pi-vote");

        var manifest = new FactoryManifest(
            1,
            "dev-linux",
            QuorumPolicy.Default,
            [
                new FactoryModuleSpec("c", FactoryModuleRole.Collector, TrustZone.PublicSdlc, ["pi-collect"]),
                new FactoryModuleSpec("k", FactoryModuleRole.Classifier, TrustZone.PublicSdlc, ["kev"]),
                new FactoryModuleSpec("v", FactoryModuleRole.DiscourseVoter, TrustZone.PublicSdlc, ["pi-vote"]),
            ]);

        var factory = new ProcessSoftwareFactory(proc);
        var engine = new QuorumEngine(factory.CreateCollectors(manifest), factory.CreateClassifier(manifest), factory.CreateDiscourseVoter(manifest));
        var result = await engine.ReviewAsync(new ReviewTarget("rtkelly-labs/Diffra", "pr/7", "+code"), manifest.Quorum, ct);

        Assert.Single(result.Published);
        Assert.Equal(1, result.DiscourseCalls);

        // Failure / invalid JSON fallbacks return empty / default classifier cleanly
        proc.Answer(new Ran(1, string.Empty, "err"), "pi-collect");
        proc.Answer(new Ran(0, "not-json", string.Empty), "kev");
        proc.Answer(new Ran(0, "not-json", string.Empty), "pi-vote");

        Assert.Empty(await factory.CreateCollectors(manifest)[0].CollectAsync(new ReviewTarget("r", "1"), ct));
        var fallback = await factory.CreateClassifier(manifest).ClassifyAsync([claim], [], ct);
        Assert.Single(fallback.Scores);
        Assert.Empty(await factory.CreateDiscourseVoter(manifest)!.VoteAsync(new AnonymizedDiscoursePrompt("C001", "a.cs", false, []), ct));
    }
}
