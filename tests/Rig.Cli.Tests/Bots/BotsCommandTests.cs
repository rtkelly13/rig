using System.CommandLine;
using System.Text.Json;
using Rig.Cli.Bots;
using Rig.Core;
using Rig.Core.Bots;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;
using Rig.Core.Text;

namespace Rig.Cli.Tests.Bots;

public sealed class BotsCommandTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();
    private readonly FixedTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 21, 30, 0, TimeSpan.Zero));

    public void Dispose()
    {
        _out.Dispose();
        _err.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task Bare_bots_command_requires_subcommand()
    {
        var cmd = BotsHandler.Build(_ => new FakePacketRunner((_, _) => new PacketOutput("ok", "notify", 0)), _ => new FakeCandidateProposer(), _clock, _out, _err);
        var exit = await InvokeAsync(cmd);

        Assert.Equal((int)ExitCode.Error, exit);
    }

    [Fact]
    public async Task Eval_prints_table_and_json_and_returns_drift_on_hard_gate_failure()
    {
        var (suiteDir, policyPath) = SeedSuite();

        var passCmd = BotsHandler.Build(
            _ => new FakePacketRunner((_, _) => new PacketOutput("evidence: ok", "skip", 100)),
            _ => new FakeCandidateProposer(),
            _clock,
            _out,
            _err);
        var okExit = await InvokeAsync(passCmd, "eval", "--suite", suiteDir, "--policy", policyPath, "--runner", "fake");
        Assert.Equal((int)ExitCode.Clean, okExit);
        Assert.Contains("D01", _out.ToString(), StringComparison.Ordinal);

        _out.GetStringBuilder().Clear();
        var failCmd = BotsHandler.Build(
            _ => new FakePacketRunner((_, _) => new PacketOutput("missing proof", "notify", 100)),
            _ => new FakeCandidateProposer(),
            _clock,
            _out,
            _err);
        var failExit = await InvokeAsync(failCmd, "eval", "--suite", suiteDir, "--policy", policyPath, "--runner", "fake", "--json");
        Assert.Equal((int)ExitCode.Drift, failExit);
        using var doc = JsonDocument.Parse(_out.ToString());
        Assert.Equal(2, doc.RootElement.GetProperty("hard_gate_failures").GetInt32());
    }

    [Fact]
    public async Task Refine_dry_run_never_mutates_and_apply_writes_winning_soft_policy_and_ledger()
    {
        var (suiteDir, policyPath) = SeedSuite();
        var ledgerPath = Path.Join(_temp.Path, "ledger.ndjson");

        static IPacketRunner Runner(IReadOnlyList<string> _) => new FakePacketRunner((_, policy) =>
            policy.Contains("IMPROVED", StringComparison.Ordinal)
                ? new PacketOutput("evidence: ok", "skip", 80)
                : new PacketOutput("missing", "notify", 120));

        static ICandidateProposer Proposer(IReadOnlyList<string> _) => new FakeCandidateProposer(
            new CandidateProposal("require evidence", "IMPROVED", ["docs/bots/triage.md"]));

        // Dry-run does not modify policy or create ledger
        var dryCmd = BotsHandler.Build(Runner, Proposer, _clock, _out, _err);
        var dryExit = await InvokeAsync(
            dryCmd,
            "refine",
            "--bot", "triage",
            "--suite", suiteDir,
            "--policy", policyPath,
            "--policy-rel", "docs/bots/triage.md",
            "--ledger", ledgerPath,
            "--runner", "fake-run",
            "--proposer", "fake-prop");
        Assert.Equal((int)ExitCode.Clean, dryExit);
        Assert.Equal("baseline policy", await File.ReadAllTextAsync(policyPath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(ledgerPath));
        Assert.Contains("Dry-run only", _out.ToString(), StringComparison.Ordinal);

        // Apply writes winning soft policy and appends to ledger
        _out.GetStringBuilder().Clear();
        var applyCmd = BotsHandler.Build(Runner, Proposer, _clock, _out, _err);
        var applyExit = await InvokeAsync(
            applyCmd,
            "refine",
            "--bot", "triage",
            "--suite", suiteDir,
            "--policy", policyPath,
            "--policy-rel", "docs/bots/triage.md",
            "--ledger", ledgerPath,
            "--runner", "fake-run",
            "--proposer", "fake-prop",
            "--apply",
            "--json");
        Assert.Equal((int)ExitCode.Clean, applyExit);
        Assert.Equal("IMPROVED", await File.ReadAllTextAsync(policyPath, TestContext.Current.CancellationToken));
        Assert.True(File.Exists(ledgerPath));
        using var doc = JsonDocument.Parse(_out.ToString());
        Assert.True(doc.RootElement.GetProperty("applied").GetBoolean());

        // Ledger command reads and filters entries
        _out.GetStringBuilder().Clear();
        var ledgerExit = await InvokeAsync(applyCmd, "ledger", "--ledger", ledgerPath, "--bot", "triage");
        Assert.Equal((int)ExitCode.Clean, ledgerExit);
        Assert.Contains("require evidence", _out.ToString(), StringComparison.Ordinal);

        _out.GetStringBuilder().Clear();
        var emptyFilterExit = await InvokeAsync(applyCmd, "ledger", "--ledger", ledgerPath, "--bot", "sentinel");
        Assert.Equal((int)ExitCode.Clean, emptyFilterExit);
        Assert.Contains("No refinement ledger entries", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refine_returns_drift_when_no_candidate_wins_and_error_on_invalid_iterations()
    {
        var (suiteDir, policyPath) = SeedSuite();
        var ledgerPath = Path.Join(_temp.Path, "ledger.ndjson");

        var cmd = BotsHandler.Build(
            _ => new FakePacketRunner((_, _) => new PacketOutput("evidence: ok", "skip", 100)),
            _ => new FakeCandidateProposer(new CandidateProposal("bloated", new string('x', 2000), ["docs/bots/triage.md"])),
            _clock,
            _out,
            _err);

        var badIter = await InvokeAsync(
            cmd,
            "refine",
            "--bot", "triage",
            "--suite", suiteDir,
            "--policy", policyPath,
            "--ledger", ledgerPath,
            "--runner", "r",
            "--proposer", "p",
            "--max-iterations", "0");
        Assert.Equal((int)ExitCode.Error, badIter);

        var drift = await InvokeAsync(
            cmd,
            "refine",
            "--bot", "triage",
            "--suite", suiteDir,
            "--policy", policyPath,
            "--ledger", ledgerPath,
            "--runner", "r",
            "--proposer", "p");
        Assert.Equal((int)ExitCode.Drift, drift);
        Assert.Contains("No candidate beat baseline", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Structural_winner_is_not_written_in_place_even_with_apply()
    {
        var (suiteDir, policyPath) = SeedSuite();
        var ledgerPath = Path.Join(_temp.Path, "ledger.ndjson");

        var cmd = BotsHandler.Build(
            _ => new FakePacketRunner((_, policy) =>
                policy.Contains("IMPROVED", StringComparison.Ordinal)
                    ? new PacketOutput("evidence: ok", "skip", 80)
                    : new PacketOutput("missing", "notify", 120)),
            _ => new FakeCandidateProposer(new CandidateProposal("graduate rule to C#", "IMPROVED", ["src/Rig.Core/Bots/NewCheck.cs"])),
            _clock,
            _out,
            _err);

        var exit = await InvokeAsync(
            cmd,
            "refine",
            "--bot", "triage",
            "--suite", suiteDir,
            "--policy", policyPath,
            "--ledger", ledgerPath,
            "--runner", "r",
            "--proposer", "p",
            "--apply");
        Assert.Equal((int)ExitCode.Clean, exit);
        Assert.Equal("baseline policy", await File.ReadAllTextAsync(policyPath, TestContext.Current.CancellationToken));
        Assert.Contains("Draft PR", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_reports_clean_and_violation_manifests()
    {
        var goodPath = _temp.File("good-manifest.json");
        var badPath = _temp.File("bad-manifest.json");

        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(goodPath, JsonSerializer.Serialize(
            new FactoryManifest(1, "dev-linux", QuorumPolicy.Default, [new FactoryModuleSpec("pi", FactoryModuleRole.Collector, TrustZone.PublicSdlc, ["pi"])]),
            JsonOutputOptions.SnakeCaseIndented), ct);
        await File.WriteAllTextAsync(badPath, JsonSerializer.Serialize(
            new FactoryManifest(1, "dev-linux", QuorumPolicy.Default with { MaxDiscourseRounds = 3 }, [new FactoryModuleSpec("leak", FactoryModuleRole.Collector, TrustZone.PublicSdlc, ["pi"], AllowedMcp: ["open-knowledge"])]),
            JsonOutputOptions.SnakeCaseIndented), ct);

        var cmd = BotsHandler.Build(_ => new FakePacketRunner((_, _) => new PacketOutput("ok", "notify", 0)), _ => new FakeCandidateProposer(), _clock, _out, _err);

        var ok = await InvokeAsync(cmd, "doctor", "--manifest", goodPath);
        Assert.Equal((int)ExitCode.Clean, ok);
        Assert.Contains("Factory doctor clean", _out.ToString(), StringComparison.Ordinal);

        _out.GetStringBuilder().Clear();
        var fail = await InvokeAsync(cmd, "doctor", "--manifest", badPath, "--json");
        Assert.Equal((int)ExitCode.Drift, fail);
        using var doc = JsonDocument.Parse(_out.ToString());
        Assert.False(doc.RootElement.GetProperty("clean").GetBoolean());
        Assert.Equal(2, doc.RootElement.GetProperty("findings").GetArrayLength());
    }

    [Fact]
    public async Task Review_runs_quorum_engine_and_refuses_manifest_with_doctor_violations()
    {
        var manifestPath = _temp.File("manifest.json");
        var badManifestPath = _temp.File("bad.json");
        var diffPath = _temp.File("pr.diff");
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(diffPath, "+var x = null;", ct);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(
            new FactoryManifest(1, "dev-linux", QuorumPolicy.Default, [new FactoryModuleSpec("diffra", FactoryModuleRole.Collector, TrustZone.PublicSdlc, ["diffra"], CollectorKind.Deterministic, "deterministic")]),
            JsonOutputOptions.SnakeCaseIndented), ct);
        await File.WriteAllTextAsync(badManifestPath, JsonSerializer.Serialize(
            new FactoryManifest(1, "dev-linux", QuorumPolicy.Default with { MaxDiscourseRounds = 4 }, []),
            JsonOutputOptions.SnakeCaseIndented), ct);

        var factory = new FakeSoftwareFactory(
            [
                new FakeClaimCollector(
                    "diffra",
                    new ReviewClaim("D1", "diffra", CollectorKind.Deterministic, "deterministic", "src/Foo.cs", 1, 2, "security", "P0", "Unpinned action", ["ci.yml:3"])),
            ],
            DefaultDecisionClassifier.Instance);

        var cmd = BotsHandler.Build(_ => new FakePacketRunner((_, _) => new PacketOutput("ok", "notify", 0)), _ => new FakeCandidateProposer(), _clock, _out, _err, factory);

        var refused = await InvokeAsync(cmd, "review", "--manifest", badManifestPath, "--repo", "rtkelly-labs/Diffra", "--ref", "pr/1");
        Assert.Equal((int)ExitCode.Error, refused);

        var exit = await InvokeAsync(cmd, "review", "--manifest", manifestPath, "--repo", "rtkelly-labs/Diffra", "--ref", "pr/1", "--diff", diffPath);
        Assert.Equal((int)ExitCode.Drift, exit);
        Assert.Contains("CONSENSUS", _out.ToString(), StringComparison.Ordinal);

        _out.GetStringBuilder().Clear();
        var jsonExit = await InvokeAsync(cmd, "review", "--manifest", manifestPath, "--repo", "rtkelly-labs/Diffra", "--ref", "pr/1", "--json");
        Assert.Equal((int)ExitCode.Drift, jsonExit);
        using var doc = JsonDocument.Parse(_out.ToString());
        Assert.Equal(1, doc.RootElement.GetProperty("published").GetArrayLength());
    }

    [Fact]
    public async Task Review_persists_to_db_brief_reads_live_and_replica_and_feedback_clears_cluster()
    {
        var ct = TestContext.Current.CancellationToken;
        var manifestPath = _temp.File("manifest.json");
        var dbPath = Path.Join(_temp.Path, "rig.db");
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(
            new FactoryManifest(1, "dev-linux", QuorumPolicy.Default, [new FactoryModuleSpec("diffra", FactoryModuleRole.Collector, TrustZone.PublicSdlc, ["diffra"], CollectorKind.Deterministic, "deterministic")]),
            JsonOutputOptions.SnakeCaseIndented), ct);

        var factory = new FakeSoftwareFactory(
            [
                new FakeClaimCollector(
                    "diffra",
                    new ReviewClaim("D1", "diffra", CollectorKind.Deterministic, "deterministic", "ci.yml", 1, 2, "security", "P0", "Unpinned action", ["ci.yml:1"])),
            ],
            DefaultDecisionClassifier.Instance);

        var cmd = BotsHandler.Build(_ => new FakePacketRunner((_, _) => new PacketOutput("ok", "notify", 0)), _ => new FakeCandidateProposer(), _clock, _out, _err, factory, dbPath);

        _ = await InvokeAsync(cmd, "review", "--manifest", manifestPath, "--repo", "rtkelly-labs/Diffra", "--ref", "pr/5", "--db", dbPath);

        // Live brief shows the open cluster
        _out.GetStringBuilder().Clear();
        var liveExit = await InvokeAsync(cmd, "brief", "--db", dbPath);
        Assert.Equal((int)ExitCode.Clean, liveExit);
        Assert.Contains("rtkelly-labs/Diffra@pr/5:C001", _out.ToString(), StringComparison.Ordinal);

        // Replica brief opens read-only
        _out.GetStringBuilder().Clear();
        var replicaExit = await InvokeAsync(cmd, "brief", "--replica", dbPath, "--json");
        Assert.Equal((int)ExitCode.Clean, replicaExit);
        using (var repDoc = JsonDocument.Parse(_out.ToString()))
        {
            Assert.Equal("replica-readonly", repDoc.RootElement.GetProperty("mode").GetString());
            Assert.Equal(1, repDoc.RootElement.GetProperty("total_open").GetInt32());
        }

        // Feedback records Reject and triggers Tricorder >10% warning on next brief
        _out.GetStringBuilder().Clear();
        var fbExit = await InvokeAsync(cmd, "feedback", "--cluster", "rtkelly-labs/Diffra@pr/5:C001", "--verdict", "reject", "--note", "false alarm", "--db", dbPath);
        Assert.Equal((int)ExitCode.Clean, fbExit);

        _out.GetStringBuilder().Clear();
        _ = await InvokeAsync(cmd, "brief", "--db", dbPath, "--json");
        using var afterDoc = JsonDocument.Parse(_out.ToString());
        Assert.Equal(0, afterDoc.RootElement.GetProperty("total_open").GetInt32());
        Assert.True(afterDoc.RootElement.GetProperty("collector_health")[0].GetProperty("over_noise_threshold").GetBoolean());
    }

    [Fact]
    public async Task Memory_subcommands_add_respect_dag_ready_claim_and_close_unblocks_downstream()
    {
        var ct = TestContext.Current.CancellationToken;
        var manifestPath = _temp.File("manifest.json");
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(
            new FactoryManifest(1, "dev-linux", QuorumPolicy.Default, [new FactoryModuleSpec("estate-mem", FactoryModuleRole.MemoryStore, TrustZone.PublicSdlc, ["mem"])]),
            JsonOutputOptions.SnakeCaseIndented), ct);

        var memory = new FakeMemoryStore("estate-mem", _clock);
        var factory = new FakeSoftwareFactory([], DefaultDecisionClassifier.Instance, memoryStore: memory);
        var cmd = BotsHandler.Build(_ => new FakePacketRunner((_, _) => new PacketOutput("ok", "skip", 0)), _ => new FakeCandidateProposer(), _clock, _out, _err, factory);

        Assert.Equal((int)ExitCode.Clean, await InvokeAsync(cmd, "memory", "add", "--manifest", manifestPath, "--repo", "rtkelly-labs/Diffra", "--title", "Add LOC gate", "--priority", "P1", "--json"));
        using var firstDoc = JsonDocument.Parse(_out.ToString());
        var firstId = firstDoc.RootElement.GetProperty("id").GetString()!;

        _out.GetStringBuilder().Clear();
        Assert.Equal((int)ExitCode.Clean, await InvokeAsync(cmd, "memory", "add", "--manifest", manifestPath, "--repo", "rtkelly-labs/rig", "--title", "Enable LOC gate in rig", "--priority", "P0", "--blocked-by", firstId, "--json"));
        using var secondDoc = JsonDocument.Parse(_out.ToString());
        var secondId = secondDoc.RootElement.GetProperty("id").GetString()!;

        // Only firstId is ready initially
        _out.GetStringBuilder().Clear();
        Assert.Equal((int)ExitCode.Clean, await InvokeAsync(cmd, "memory", "ready", "--manifest", manifestPath, "--json"));
        using (var readyDoc = JsonDocument.Parse(_out.ToString()))
        {
            Assert.Equal(1, readyDoc.RootElement.GetArrayLength());
            Assert.Equal(firstId, readyDoc.RootElement[0].GetProperty("id").GetString());
        }

        // Claim and close firstId -> secondId becomes ready
        _out.GetStringBuilder().Clear();
        Assert.Equal((int)ExitCode.Clean, await InvokeAsync(cmd, "memory", "claim", "--manifest", manifestPath, "--id", firstId, "--worker", "bot-1"));
        Assert.Contains("Claimed", _out.ToString(), StringComparison.Ordinal);

        _out.GetStringBuilder().Clear();
        Assert.Equal((int)ExitCode.Clean, await InvokeAsync(cmd, "memory", "close", "--manifest", manifestPath, "--id", firstId, "--resolution", "shipped"));
        Assert.Contains("Closed", _out.ToString(), StringComparison.Ordinal);

        _out.GetStringBuilder().Clear();
        Assert.Equal((int)ExitCode.Clean, await InvokeAsync(cmd, "memory", "ready", "--manifest", manifestPath, "--json"));
        using var unblockedDoc = JsonDocument.Parse(_out.ToString());
        Assert.Equal(1, unblockedDoc.RootElement.GetArrayLength());
        Assert.Equal(secondId, unblockedDoc.RootElement[0].GetProperty("id").GetString());
    }

    private (string SuiteDir, string PolicyPath) SeedSuite()
    {
        var suiteDir = _temp.Folder("suite");
        var dev = _temp.File("suite/dev/d01.json");
        var held = _temp.File("suite/held-out/h01.json");
        var policy = _temp.File("policy.md");

        File.WriteAllText(dev, JsonSerializer.Serialize(
            new EvalPacket("D01", EvalSplit.Dev, "triage", "dev", [new EvalCheck("G1", HardGate: true, MustContain: ["evidence:"], ExpectedAction: "skip")]),
            JsonOutputOptions.SnakeCaseIndented));
        File.WriteAllText(held, JsonSerializer.Serialize(
            new EvalPacket("H01", EvalSplit.HeldOut, "triage", "held", [new EvalCheck("G1", HardGate: true, MustContain: ["evidence:"], ExpectedAction: "skip")]),
            JsonOutputOptions.SnakeCaseIndented));
        File.WriteAllText(policy, "baseline policy");

        return (suiteDir, policy);
    }

    private Task<int> InvokeAsync(Command command, params string[] args) =>
        command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = _out, Error = _err }, TestContext.Current.CancellationToken);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
