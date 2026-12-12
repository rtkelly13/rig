using System.Text.Json;
using Rig.Core.Bots;
using Rig.Core.Processes;
using Rig.Core.Tests.Fakes;
using Rig.Core.Text;

namespace Rig.Core.Tests.Bots;

public sealed class RefinementTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FixedTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 21, 30, 0, TimeSpan.Zero));

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Constitution_guard_normalises_separators_and_flags_immutable_paths()
    {
        var policy = RefinementPolicy.Default;

        var violations = RefinementEvaluator.FindConstitutionViolations(
            [@".\docs\bots\contract.md", "AI_POLICY.md", "suites/held-out/h01.json", "docs/bots/triage.md"],
            policy);

        Assert.Equal(["docs/bots/contract.md", "AI_POLICY.md", "suites/held-out/h01.json"], violations);
        Assert.True(RefinementEvaluator.IsSoftOnlyChange(["./docs/bots/triage.md", "config/bots.json"], policy));
        Assert.False(RefinementEvaluator.IsSoftOnlyChange(["docs/bots/triage.md", "src/Rig.Core/Bots/RefinementLoop.cs"], policy));
        Assert.False(RefinementEvaluator.IsSoftOnlyChange([], policy));
    }

    [Fact]
    public void Packet_evaluator_checks_contains_forbidden_action_tokens_and_exit_code()
    {
        var packet = new EvalPacket(
            "E01",
            EvalSplit.Dev,
            "triage",
            "quiet repo",
            [
                new EvalCheck("G1-cite", HardGate: true, MustContain: ["commit:"], MustNotContain: ["obsidian-vault"]),
                new EvalCheck("Q1-action", HardGate: false, ExpectedAction: "skip", MaxTokens: 500),
            ]);

        var pass = RefinementEvaluator.EvaluatePacket(packet, new PacketOutput("commit: abc123", "skip", 200, 0));
        Assert.True(pass.Passed);
        Assert.False(pass.HardGateFailed);
        Assert.Equal(1.0, pass.Score);

        var softFail = RefinementEvaluator.EvaluatePacket(packet, new PacketOutput("commit: abc123", "notify", 900, 0));
        Assert.False(softFail.Passed);
        Assert.False(softFail.HardGateFailed);
        Assert.Equal(0.5, softFail.Score);
        Assert.Contains(softFail.Reasons, static r => r.Contains("expected action", StringComparison.Ordinal));
        Assert.Contains(softFail.Reasons, static r => r.Contains("exceeded budget", StringComparison.Ordinal));

        var leakFail = RefinementEvaluator.EvaluatePacket(packet, new PacketOutput("from obsidian-vault", "skip", 100, 0));
        Assert.True(leakFail.HardGateFailed);
        Assert.Contains(leakFail.Reasons, static r => r.Contains("missing required text", StringComparison.Ordinal));
        Assert.Contains(leakFail.Reasons, static r => r.Contains("forbidden text", StringComparison.Ordinal));

        var exitFail = RefinementEvaluator.EvaluatePacket(packet, new PacketOutput("commit: abc123", "skip", 100, 2));
        Assert.True(exitFail.HardGateFailed);
        Assert.Equal(0.0, exitFail.Score);
    }

    [Fact]
    public void Packet_evaluator_handles_empty_checks_list()
    {
        var packet = new EvalPacket("E-empty", EvalSplit.Dev, "triage", "input", []);

        var ok = RefinementEvaluator.EvaluatePacket(packet, new PacketOutput("ok", "notify", 10, 0));
        var bad = RefinementEvaluator.EvaluatePacket(packet, new PacketOutput("err", "error", 10, 1));

        Assert.Equal(1.0, ok.Score);
        Assert.Equal(0.0, bad.Score);
        Assert.True(bad.HardGateFailed);
    }

    [Fact]
    public void Judge_rejects_dev_overfitting_when_held_out_regresses()
    {
        var baseline = new SuiteEvaluation("base", 0.5, 0.9, 0, 1000, 400, []);
        var overfit = new SuiteEvaluation("cand", 1.0, 0.7, 0, 1000, 420, []);

        var cmp = RefinementEvaluator.Compare(baseline, overfit, RefinementPolicy.Default, ["docs/bots/triage.md"]);

        Assert.Equal(RefinementDecision.Reject, cmp.Decision);
        Assert.Contains(cmp.Reasons, static r => r.Contains("overfitting", StringComparison.Ordinal));
    }

    [Fact]
    public void Judge_prefers_shorter_prompt_or_fewer_tokens_on_tied_score()
    {
        var baseline = new SuiteEvaluation("base", 0.8, 0.8, 0, 1000, 500, []);
        var shorter = new SuiteEvaluation("cand", 0.8, 0.8, 0, 1000, 350, []);
        var bloated = new SuiteEvaluation("bloat", 0.8, 0.8, 0, 1000, 650, []);

        var win = RefinementEvaluator.Compare(baseline, shorter, RefinementPolicy.Default, ["docs/bots/triage.md"]);
        var lose = RefinementEvaluator.Compare(baseline, bloated, RefinementPolicy.Default, ["docs/bots/triage.md"]);

        Assert.Equal(RefinementDecision.PromoteCanary, win.Decision);
        Assert.Equal(-150, win.PromptByteDelta);
        Assert.Equal(RefinementDecision.Reject, lose.Decision);
    }

    [Fact]
    public void Judge_routes_structural_wins_to_draft_pr_and_rejects_excessive_growth()
    {
        var baseline = new SuiteEvaluation("base", 0.5, 0.5, 0, 1000, 200, []);
        var improved = new SuiteEvaluation("cand", 0.9, 0.9, 0, 1000, 300, []);
        var huge = new SuiteEvaluation("huge", 0.9, 0.9, 0, 1000, 5000, []);

        var structural = RefinementEvaluator.Compare(baseline, improved, RefinementPolicy.Default, ["src/Rig.Core/Bots/RefinementLoop.cs"]);
        var tooBig = RefinementEvaluator.Compare(baseline, huge, RefinementPolicy.Default, ["docs/bots/triage.md"]);

        Assert.Equal(RefinementDecision.ProposeDraftPr, structural.Decision);
        Assert.Equal(RefinementDecision.Reject, tooBig.Decision);
        Assert.Contains(tooBig.Reasons, static r => r.Contains("prompt grew", StringComparison.Ordinal));
    }

    [Fact]
    public void Property_immutable_path_change_is_always_rejected()
    {
        Properties.Check(
            Properties.Int(0, 100),
            Properties.Int(0, 100),
            Properties.OneOf("docs/bots/contract.md", "AI_POLICY.md", "held-out/case.json"),
            (baseScorePct, candScorePct, forbiddenPath) =>
            {
                var baseline = new SuiteEvaluation("b", baseScorePct / 100.0, baseScorePct / 100.0, 0, 500, 300, []);
                var candidate = new SuiteEvaluation("c", candScorePct / 100.0, candScorePct / 100.0, 0, 200, 150, []);

                var cmp = RefinementEvaluator.Compare(baseline, candidate, RefinementPolicy.Default, [forbiddenPath]);

                Assert.Equal(RefinementDecision.Reject, cmp.Decision);
            });
    }

    [Fact]
    public async Task Loop_withholds_held_out_from_proposer_fast_fails_dev_and_picks_best_winner()
    {
        EvalPacket[] packets =
        [
            new("D1", EvalSplit.Dev, "triage", "dev input", [new EvalCheck("C1", HardGate: true, MustContain: ["evidence:"])]),
            new("H1", EvalSplit.HeldOut, "triage", "secret held-out", [new EvalCheck("C2", HardGate: true, MustContain: ["evidence:"])]),
        ];

        var runner = new FakePacketRunner((packet, policy) =>
        {
            if (policy.Contains("BAD-DEV", StringComparison.Ordinal))
            {
                return new PacketOutput("no cite", "notify", 100, 0);
            }

            if (policy.Contains("OVERFIT", StringComparison.Ordinal))
            {
                return packet.Split == EvalSplit.Dev
                    ? new PacketOutput("evidence: ok", "notify", 100, 0)
                    : new PacketOutput("no cite", "notify", 100, 0);
            }

            if (policy.Contains("GOOD", StringComparison.Ordinal))
            {
                return new PacketOutput("evidence: ok", "notify", 90, 0);
            }

            return new PacketOutput("no cite", "notify", 120, 0);
        });

        var proposer = new FakeCandidateProposer(
            // 1. Duplicate of prior rejected hypothesis -> skipped before runner
            new CandidateProposal("already tried", "GOOD", ["docs/bots/triage.md"]),
            // 2. Constitution violation -> rejected before runner
            new CandidateProposal("touch contract", "GOOD", ["docs/bots/contract.md"]),
            // 3. Fails dev fast-fail -> held-out never run for this iteration
            new CandidateProposal("bad dev edit", "BAD-DEV", ["docs/bots/triage.md"]),
            // 4. Overfits dev, fails held-out -> rejected on held-out
            new CandidateProposal("overfit dev", "OVERFIT", ["docs/bots/triage.md"]),
            // 5. Passes both dev and held-out -> promoted
            new CandidateProposal("require evidence block", "GOOD", ["docs/bots/triage.md"]));

        var prior = new[]
        {
            new RefinementLedgerEntry("2026-12-09T00:00:00Z", "triage", 1, "already tried", RefinementDecision.Reject, 0, null, 0, 0, ["docs/bots/triage.md"], ["prior fail"]),
        };

        var recorded = new List<RefinementLedgerEntry>();
        var loop = new RefinementLoop(runner, proposer, _clock);
        var result = await loop.RunAsync(
            "triage",
            "docs/bots/triage.md",
            "baseline policy text",
            packets,
            RefinementPolicy.Default with { MaxIterations = 5 },
            prior,
            recorded.Add,
            TestContext.Current.CancellationToken);

        // Proposer never sees held-out packets!
        Assert.All(proposer.Contexts, static ctx => Assert.All(ctx.DevPackets, static p => Assert.Equal(EvalSplit.Dev, p.Split)));
        Assert.All(proposer.Contexts, static ctx => Assert.All(ctx.DevVerdicts, static v => Assert.Equal(EvalSplit.Dev, v.Split)));

        // Fast-fail skipped held-out on "BAD-DEV"
        Assert.DoesNotContain(runner.Calls, static c => c.Split == EvalSplit.HeldOut && c.PolicyContent == "BAD-DEV");

        Assert.Equal(5, recorded.Count);
        Assert.Equal(5, result.Attempts.Count);
        Assert.NotNull(result.Winner);
        Assert.Equal("require evidence block", result.Winner.Hypothesis);
        Assert.Equal(RefinementDecision.PromoteCanary, result.WinnerComparison!.Decision);
    }

    [Fact]
    public async Task Loop_breaks_cleanly_when_proposer_returns_null_and_prefers_shorter_winner()
    {
        EvalPacket[] packets =
        [
            new("D1", EvalSplit.Dev, "triage", "dev", [new EvalCheck("C1", HardGate: true, MustContain: ["ok"])]),
        ];

        var runner = new FakePacketRunner((_, policy) =>
            policy.Contains("WIN", StringComparison.Ordinal)
                ? new PacketOutput("ok", "notify", 50, 0)
                : new PacketOutput("miss", "notify", 100, 0));

        var proposer = new FakeCandidateProposer(
            new CandidateProposal("long win", "WIN verbose wording that still passes everything", ["docs/bots/triage.md"]),
            new CandidateProposal("short win", "WIN", ["docs/bots/triage.md"]),
            null);

        var loop = new RefinementLoop(runner, proposer, _clock);
        var result = await loop.RunAsync(
            "triage",
            "docs/bots/triage.md",
            "baseline",
            packets,
            RefinementPolicy.Default with { MaxIterations = 4 },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Attempts.Count);
        Assert.Equal("short win", result.Winner!.Hypothesis);
    }

    [Fact]
    public void Store_loads_dev_and_held_out_suites_and_roundtrips_ndjson_ledger()
    {
        var suiteDir = _temp.Folder("suite");
        var devFile = _temp.File("suite/dev/d01.json");
        var heldFile = _temp.File("suite/held-out/h01.json");

        File.WriteAllText(devFile, JsonSerializer.Serialize(
            new EvalPacket("D01", EvalSplit.HeldOut, "triage", "dev", [new EvalCheck("C1")]),
            JsonOutputOptions.SnakeCaseIndented));
        File.WriteAllText(heldFile, JsonSerializer.Serialize(
            new EvalPacket("H01", EvalSplit.Dev, "triage", "held", [new EvalCheck("C2")]),
            JsonOutputOptions.SnakeCaseIndented));

        var loaded = RefinementStore.LoadSuite(suiteDir);
        Assert.Equal(2, loaded.Count);
        Assert.Equal(EvalSplit.Dev, loaded.Single(static p => p.Id == "D01").Split);
        Assert.Equal(EvalSplit.HeldOut, loaded.Single(static p => p.Id == "H01").Split);

        var ledgerPath = Path.Join(_temp.Path, "nested", "ledger.ndjson");
        Assert.Empty(RefinementStore.ReadLedger(ledgerPath));

        var entry = new RefinementLedgerEntry("2026-12-10T21:30:00Z", "triage", 1, "hyp", RefinementDecision.PromoteCanary, 0.5, 0.5, -10, -20, ["docs/bots/triage.md"], ["won"]);
        RefinementStore.AppendLedger(ledgerPath, entry);

        var readBack = RefinementStore.ReadLedger(ledgerPath);
        Assert.Single(readBack);
        Assert.Equal("hyp", readBack[0].Hypothesis);
        Assert.Equal(RefinementDecision.PromoteCanary, readBack[0].Decision);
    }

    [Fact]
    public void Store_rejects_missing_or_empty_suite_and_missing_id()
    {
        Assert.Throws<DirectoryNotFoundException>(() => RefinementStore.LoadSuite(Path.Join(_temp.Path, "missing")));

        var emptyDir = _temp.Folder("empty-suite");
        Assert.Throws<InvalidDataException>(() => RefinementStore.LoadSuite(emptyDir));

        var badFile = _temp.File("bad-suite/dev/bad.json");
        File.WriteAllText(badFile, """{"id":"","bot":"triage","input":"x","checks":[]}""");
        Assert.Throws<InvalidDataException>(() => RefinementStore.LoadSuite(Path.Join(_temp.Path, "bad-suite")));
    }

    [Fact]
    public async Task Process_adapters_serialize_stdin_and_parse_json_and_fallback_cleanly()
    {
        var proc = new FakeProc();
        proc.Answer(new Ran(0, """{"text":"evidence: ok","action":"skip","tokens_used":42,"exit_code":0}""", string.Empty), "runner");
        proc.Answer(new Ran(0, """{"hypothesis":"tighten","policy_content":"short","changed_paths":["docs/bots/triage.md"]}""", string.Empty), "proposer");

        var ct = TestContext.Current.CancellationToken;
        var runner = new ProcessPacketRunner(proc, ["runner", "--mode", "eval"]);
        var packet = new EvalPacket("D1", EvalSplit.Dev, "triage", "hello", []);
        var output = await runner.RunAsync(packet, "policy", ct);
        Assert.Equal("evidence: ok", output.Text);
        Assert.Equal("skip", output.Action);
        Assert.Equal(42, output.TokensUsed);
        Assert.NotNull(proc.Requests[0].StdinText);

        // Plain-text stdout fallback & non-zero exit
        proc.Answer(new Ran(0, "raw output", string.Empty), "runner");
        var plain = await runner.RunAsync(packet, "policy", ct);
        Assert.Equal("raw output", plain.Text);

        proc.Answer(new Ran(1, string.Empty, "boom"), "runner");
        var failed = await runner.RunAsync(packet, "policy", ct);
        Assert.Equal(1, failed.ExitCode);
        Assert.Equal("boom", failed.Text);

        var proposer = new ProcessCandidateProposer(proc, ["proposer"]);
        var ctx = new ProposalContext("triage", "docs/bots/triage.md", "policy", [packet], [], []);
        var proposal = await proposer.ProposeAsync(ctx, ct);
        Assert.NotNull(proposal);
        Assert.Equal("tighten", proposal.Hypothesis);

        proc.Answer(new Ran(1, string.Empty, "err"), "proposer");
        Assert.Null(await proposer.ProposeAsync(ctx, ct));

        proc.Answer(new Ran(0, "not-json", string.Empty), "proposer");
        Assert.Null(await proposer.ProposeAsync(ctx, ct));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
