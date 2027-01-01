using Rig.Core.Bots;
using Rig.Core.Bots.Machines;
using Rig.Core.Processes;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Bots;

/// <summary>
/// Integration tests for <see cref="FactoryHostRunner"/>, Shepherd vertical slice, crash-and-resume idempotency,
/// <see cref="PodmanShepherdSandbox"/> token isolation, and <see cref="GhShepherdGitHubPort"/> guards.
/// </summary>
public sealed class FactoryHostRunnerTests : IDisposable
{
    private readonly TempDir _temp = new();

    private string DbPath => Path.Join(_temp.Path, "rig.db");

    public void Dispose() => _temp.Dispose();

    private static BotFleetConfig ShepherdFleet() => new([
        new BotFleetRow(
            Id: "shepherd",
            Kind: "shepherd",
            Zone: "public",
            Enabled: true,
            Scope: new BotScopeConfig(["pr-shepherd"], ["rtkelly-labs/*"]),
            Schedule: "*/15 * * * *",
            AllowlistedReviewerBots: ["coderabbitai", "chatgpt-codex-connector"],
            Effects:
            [
                "ReadWatermark",
                "AcquireLease",
                "RenewLease",
                "ReleaseLease",
                "RunCollector",
                "Classify",
                "ProduceChange",
                "VerifyEvidence",
                "EmitFinding",
                "ApplyLabel",
                "PushPrBranch",
                "ResolveThread",
            ],
            Thresholds: new BotThresholdsConfig(),
            PolicyFile: "docs/factory/overnight.md",
            Mounts: [],
            McpServers: [],
            MaxConcurrentLeases: 1,
            LeaseTtlMinutes: 15),
    ]);

    private static ShepherdPullRequestSnapshot CheckAndBotThreadSnapshot(
        string reviewerLogin = "coderabbitai",
        bool disputed = false,
        bool isFork = false,
        bool isDependencyBotPr = false) =>
        new(
            PullRequest: new PullRequestTarget(
                Repository: "rtkelly-labs/Diffra",
                Number: 42,
                BranchName: "feat/fix-ci",
                DefaultBranchName: "main",
                IsFork: isFork,
                IsDependencyBotPr: isDependencyBotPr),
            HeadSha: "head1111",
            BaseBranch: "main",
            HasConflict: false,
            IsQueuedToLand: false,
            IsLandingHead: false,
            RepositoryHasMergeQueue: false,
            FailedChecks: [new ShepherdCheckFailure("dotnet-test", "FAILURE", "1 test failed")],
            UnresolvedThreads:
            [
                new ShepherdReviewThread(
                    ThreadId: "PRRT_bot_1",
                    ReviewerLogin: reviewerLogin,
                    Path: "src/Diff.cs",
                    Line: 19,
                    Body: "Null guard missing",
                    IsResolved: false,
                    IsDisputedOrDesignCall: disputed),
            ]);

    [Fact]
    public async Task Shepherd_fixes_check_failure_and_resolves_allowlisted_bot_thread_citing_pushed_sha()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var ledger = new FactoryEventLedger(DbPath, clock);
        var leases = new FactoryLeaseStore(DbPath, clock);
        var github = new FakeShepherdGitHubPort(CheckAndBotThreadSnapshot(reviewerLogin: "coderabbitai", isDependencyBotPr: true))
        {
            NextPushCommitSha = "fixed9876543210",
        };
        var sandbox = new FakeShepherdSandboxPort();
        var memory = new FakeMemoryStore();

        var runner = new FactoryHostRunner(ledger, leases, github, sandbox, memory, clock);
        var result = await runner.RunAsync(ShepherdFleet(), "shepherd", "rtkelly-labs/Diffra@pr/42", cancellationToken: ct);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(WorkState.Waiting, result.FinalPhase);
        Assert.Equal("fixed9876543210", result.PushedCommitSha);
        Assert.Equal(["PRRT_bot_1"], result.ResolvedThreads);

        Assert.Equal(1, github.ReadSnapshotCalls);
        Assert.Single(sandbox.ProduceRequests);
        Assert.Single(sandbox.VerifyRequests);
        Assert.Equal(1, github.PushPrBranchCalls);

        var resolved = Assert.Single(github.ResolvedThreads);
        Assert.Equal("PRRT_bot_1", resolved.ThreadId);
        Assert.Equal("fixed9876543210", resolved.FixCommitSha);

        // Dependency-bot stop-updating label was set and cleared, and the lease was released on Waiting.
        Assert.Contains(github.LabelActions, a => a.Action == LabelAction.Set && a.Label == "stop-updating");
        Assert.Contains(github.LabelActions, a => a.Action == LabelAction.Clear && a.Label == "stop-updating");
        Assert.Empty(leases.ListActive());
    }

    [Fact]
    public async Task Crash_and_resume_after_every_event_boundary_never_repeats_any_applied_effect()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var fleet = ShepherdFleet();

        // First measure the exact number of persisted events in a clean uninterrupted run.
        var baselineDb = Path.Join(_temp.Path, "baseline.db");
        var baselineLedger = new FactoryEventLedger(baselineDb, clock);
        var baselineRunner = new FactoryHostRunner(
            baselineLedger,
            new FactoryLeaseStore(baselineDb, clock),
            new FakeShepherdGitHubPort(CheckAndBotThreadSnapshot("chatgpt-codex-connector")),
            new FakeShepherdSandboxPort(),
            new FakeMemoryStore(),
            clock);
        var baselineResult = await baselineRunner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/42", cancellationToken: ct);
        Assert.Equal(WorkState.Waiting, baselineResult.FinalPhase);
        var totalEvents = baselineLedger.ReadStream(baselineResult.Stream).Count;
        Assert.True(totalEvents >= 10, $"Expected at least 10 ledger events in full shepherd slice, got {totalEvents}.");

        // Now simulate killing the host process after EVERY SINGLE event boundary (1 .. totalEvents - 1).
        for (var killAfter = 1; killAfter < totalEvents; killAfter++)
        {
            var runDb = Path.Join(_temp.Path, $"crash-{killAfter}.db");
            var runLedger = new FactoryEventLedger(runDb, clock);
            var runLeases = new FactoryLeaseStore(runDb, clock);
            var github = new FakeShepherdGitHubPort(CheckAndBotThreadSnapshot("chatgpt-codex-connector"))
            {
                NextPushCommitSha = $"fixsha-{killAfter}",
            };
            var sandbox = new FakeShepherdSandboxPort();
            var memory = new FakeMemoryStore();

            // Run 1: stop hard after killAfter events (process crash).
            var firstHost = new FactoryHostRunner(runLedger, runLeases, github, sandbox, memory, clock);
            var interrupted = await firstHost.RunAsync(
                fleet,
                "shepherd",
                "rtkelly-labs/Diffra@pr/42",
                new FactoryHostRunOptions(MaxNewEvents: killAfter),
                ct);
            Assert.Equal("interrupted", interrupted.Status);
            Assert.Equal(killAfter, runLedger.ReadStream(interrupted.Stream).Count);

            // Run 2: brand-new host instance resumes from SQLite state.
            var resumedHost = new FactoryHostRunner(runLedger, runLeases, github, sandbox, memory, clock);
            var completed = await resumedHost.RunAsync(
                fleet,
                "shepherd",
                "rtkelly-labs/Diffra@pr/42",
                cancellationToken: ct);

            Assert.Equal(WorkState.Waiting, completed.FinalPhase);
            Assert.Equal($"fixsha-{killAfter}", completed.PushedCommitSha);
            Assert.Equal(["PRRT_bot_1"], completed.ResolvedThreads);

            // Critical idempotency assertion: EVERY side-effecting port call ran EXACTLY ONCE across crash + resume!
            Assert.Equal(1, github.ReadSnapshotCalls);
            Assert.Single(sandbox.ProduceRequests);
            Assert.Single(sandbox.VerifyRequests);
            Assert.Equal(1, github.PushPrBranchCalls);
            var threadResolution = Assert.Single(github.ResolvedThreads);
            Assert.Equal($"fixsha-{killAfter}", threadResolution.FixCommitSha);
            Assert.Empty(runLeases.ListActive());
        }
    }

    [Theory]
    [InlineData("rtkelly13", false, false)]
    [InlineData("coderabbitai", true, false)]
    [InlineData("coderabbitai", false, true)]
    public async Task Human_disputed_or_fork_threads_escalate_to_Asking_without_mutation(
        string reviewerLogin,
        bool disputed,
        bool isFork)
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var ledger = new FactoryEventLedger(DbPath, clock);
        var leases = new FactoryLeaseStore(DbPath, clock);
        var github = new FakeShepherdGitHubPort(CheckAndBotThreadSnapshot(reviewerLogin, disputed, isFork));
        var sandbox = new FakeShepherdSandboxPort();
        var memory = new FakeMemoryStore();

        var runner = new FactoryHostRunner(ledger, leases, github, sandbox, memory, clock);
        var result = await runner.RunAsync(ShepherdFleet(), "shepherd", "rtkelly-labs/Diffra@pr/42", cancellationToken: ct);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(WorkState.Asking, result.FinalPhase);
        Assert.Empty(sandbox.ProduceRequests);
        Assert.Empty(sandbox.VerifyRequests);
        Assert.Equal(0, github.PushPrBranchCalls);
        Assert.Empty(github.ResolvedThreads);
        Assert.Single(memory.Items);
        Assert.Empty(leases.ListActive());
    }

    [Fact]
    public async Task Rebase_policy_rebases_only_single_landing_head_and_skips_non_head_stacked_prs()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var fleet = ShepherdFleet();

        // Non-head stacked PR: must refuse to rebase and skip with 0 GitHub mutations.
        var stackedSnap = new ShepherdPullRequestSnapshot(
            PullRequest: new PullRequestTarget("rtkelly-labs/Diffra", 50, "stack/pr-2"),
            HeadSha: "sha-stack-2",
            BaseBranch: "main",
            HasConflict: false,
            IsQueuedToLand: true,
            IsLandingHead: false,
            RepositoryHasMergeQueue: false,
            FailedChecks: [],
            UnresolvedThreads: []);
        var stackedGithub = new FakeShepherdGitHubPort(stackedSnap);
        var stackedRunner = new FactoryHostRunner(
            new FactoryEventLedger(DbPath, clock),
            new FactoryLeaseStore(DbPath, clock),
            stackedGithub,
            new FakeShepherdSandboxPort(),
            new FakeMemoryStore(),
            clock);
        var stackedResult = await stackedRunner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/50", cancellationToken: ct);

        Assert.Equal(WorkState.Skipped, stackedResult.FinalPhase);
        Assert.Equal(0, stackedGithub.RebaseLandingHeadCalls);
        Assert.Equal(0, stackedGithub.PushPrBranchCalls);

        // Single landing head PR: rebases onto base branch and finishes in Waiting.
        var headSnap = stackedSnap with { PullRequest = new PullRequestTarget("rtkelly-labs/Diffra", 49, "stack/pr-1"), IsLandingHead = true };
        var headGithub = new FakeShepherdGitHubPort(headSnap) { NextPushCommitSha = "rebased-sha-1" };
        var headRunner = new FactoryHostRunner(
            new FactoryEventLedger(DbPath, clock),
            new FactoryLeaseStore(DbPath, clock),
            headGithub,
            new FakeShepherdSandboxPort(),
            new FakeMemoryStore(),
            clock);
        var headResult = await headRunner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/49", cancellationToken: ct);

        Assert.Equal(WorkState.Waiting, headResult.FinalPhase);
        Assert.Equal(1, headGithub.RebaseLandingHeadCalls);
        Assert.Equal("rebased-sha-1", headResult.PushedCommitSha);
    }

    [Fact]
    public async Task Runner_refuses_invalid_doctor_config_unknown_bot_out_of_scope_and_respects_stand_down()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var ledger = new FactoryEventLedger(DbPath, clock);
        var leases = new FactoryLeaseStore(DbPath, clock);
        var github = new FakeShepherdGitHubPort(CheckAndBotThreadSnapshot());
        var sandbox = new FakeShepherdSandboxPort();
        var memory = new FakeMemoryStore();
        var runner = new FactoryHostRunner(ledger, leases, github, sandbox, memory, clock);

        // Out-of-zone config -> doctor fails before any GitHub or sandbox call.
        var badFleet = new BotFleetConfig([
            ShepherdFleet().Bots[0] with { Effects = ["ReadWatermark", "StageVaultNote"] },
        ]);
        var doctorFail = await runner.RunAsync(badFleet, "shepherd", "rtkelly-labs/Diffra@pr/42", cancellationToken: ct);
        Assert.Equal("doctor_failed", doctorFail.Status);
        Assert.Equal(1, doctorFail.ExitCode);
        Assert.Equal(0, github.ReadSnapshotCalls);

        // Unknown bot -> refused.
        var unknown = await runner.RunAsync(ShepherdFleet(), "ghost", "rtkelly-labs/Diffra@pr/42", cancellationToken: ct);
        Assert.Equal("unknown_bot", unknown.Status);
        Assert.Equal(1, unknown.ExitCode);

        // Out-of-scope repo -> refused.
        var outOfScope = await runner.RunAsync(ShepherdFleet(), "shepherd", "someone-else/repo@pr/42", cancellationToken: ct);
        Assert.Equal("out_of_scope", outOfScope.Status);
        Assert.Equal(1, outOfScope.ExitCode);

        // Narrowed stand-down on bot/shepherd -> escalates to Asking without ProduceChange!
        _ = ledger.AppendEvent("bot/shepherd", new CalibrationScoredEvent(0.4, 0.9), "cal-narrow", clock.GetUtcNow());
        var narrowed = await runner.RunAsync(ShepherdFleet(), "shepherd", "rtkelly-labs/Diffra@pr/42", cancellationToken: ct);
        Assert.Equal(WorkState.Asking, narrowed.FinalPhase);
        Assert.Equal(StandDownLevel.Narrowed, narrowed.StandDown);
        Assert.Empty(sandbox.ProduceRequests);
        Assert.Equal(0, github.PushPrBranchCalls);
    }

    [Fact]
    public async Task PodmanShepherdSandbox_enforces_network_none_and_strips_all_github_tokens()
    {
        var ct = TestContext.Current.CancellationToken;
        var proc = new FakeProc()
            .Answer(new Ran(0, """{"diff_hash":"dh1","diff_patch":"+ok","touched_paths":["src/A.cs"]}""", string.Empty), "podman", "run");
        var sandbox = new PodmanShepherdSandbox(proc, "ghcr.io/rtkelly-labs/sandbox:v1");
        var target = new WorkTarget("rtkelly-labs/Diffra", "pr/42", new PullRequestTarget("rtkelly-labs/Diffra", 42, "fix/a"));

        var produced = await sandbox.ProduceChangeAsync(
            new SandboxProduceRequest("w1", target, "head1", "fix test", ["dotnet test"], []),
            ct);
        Assert.Equal("dh1", produced.DiffHash);

        proc.Answer(new Ran(0, """{"passed":true,"receipt":"ok","commands_executed":["dotnet test"],"observed_test_file_hash":null}""", string.Empty), "podman", "run");
        var verified = await sandbox.VerifyEvidenceAsync(
            new SandboxVerifyRequest("w1", target, "dh1", "+ok", ["dotnet test"], null),
            ct);
        Assert.True(verified.Passed);

        Assert.Equal(2, proc.Requests.Count);
        foreach (var req in proc.Requests)
        {
            Assert.Contains("--network=none", req.Argv);
            Assert.Contains("--read-only", req.Argv);
            Assert.Contains("--cap-drop=ALL", req.Argv);
            Assert.Contains("GITHUB_TOKEN", req.Unset);
            Assert.Contains("GH_TOKEN", req.Unset);
            Assert.Contains("GITHUB_APP_PRIVATE_KEY", req.Unset);
            Assert.Empty(req.Environment);
            Assert.DoesNotContain("GITHUB_TOKEN", req.StdinText ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("GH_TOKEN", req.StdinText ?? string.Empty, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task GhShepherdGitHubPort_reads_snapshot_pushes_resolves_and_refuses_forks_and_default_branch()
    {
        var ct = TestContext.Current.CancellationToken;
        var proc = new FakeProc()
            .Answer(
                new Ran(
                    0,
                    """
                    {
                      "headRefName": "feat/fix",
                      "headRefOid": "abc123",
                      "baseRefName": "main",
                      "isCrossRepository": false,
                      "mergeable": "MERGEABLE",
                      "autoMergeRequest": null,
                      "author": { "login": "renovate[bot]" },
                      "statusCheckRollup": [{ "name": "ci", "conclusion": "FAILURE", "detailsUrl": "https://example.test/ci" }]
                    }
                    """,
                    string.Empty),
                "gh", "pr", "view")
            .Answer(
                new Ran(
                    0,
                    """
                    {
                      "data": {
                        "repository": {
                          "mergeQueue": null,
                          "pullRequest": {
                            "reviewThreads": {
                              "nodes": [
                                {
                                  "id": "PRRT_1",
                                  "isResolved": false,
                                  "path": "src/A.cs",
                                  "line": 10,
                                  "comments": { "nodes": [{ "author": { "login": "coderabbitai" }, "body": "Fix null" }] }
                                }
                              ]
                            }
                          },
                          "pullRequests": {
                            "nodes": [
                              { "number": 42, "autoMergeRequest": { "enabledAt": "2026-12-30T01:00:00Z" } }
                            ]
                          }
                        }
                      }
                    }
                    """,
                    string.Empty),
                "gh", "api", "graphql")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "init")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "remote", "add")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "fetch")
            .Answer(new Ran(0, "abc123\n", string.Empty), "git", "rev-parse", "refs/remotes/origin/feat/fix")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "checkout")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "apply")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "commit")
            .Answer(new Ran(0, "deadbeef1234\n", string.Empty), "git", "rev-parse", "HEAD")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "push")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "rebase")
            .Answer(new Ran(0, string.Empty, string.Empty), "gh", "pr", "edit");

        var port = new GhShepherdGitHubPort(proc);
        var snap = await port.ReadSnapshotAsync("rtkelly-labs/Diffra", 42, ct);
        Assert.Equal("abc123", snap.HeadSha);
        Assert.True(snap.PullRequest.IsDependencyBotPr);
        Assert.False(snap.RepositoryHasMergeQueue);
        Assert.False(snap.IsLandingHead);
        Assert.Single(snap.FailedChecks);
        Assert.Single(snap.UnresolvedThreads);

        var pushed = await port.PushPrBranchAsync(snap.PullRequest, "abc123", "+fix", "fix commit", ct);
        Assert.Equal("deadbeef1234", pushed.CommitSha);
        Assert.Contains(proc.Requests, r => r.Argv.Contains("--force-with-lease=refs/heads/feat/fix:abc123"));

        await port.ResolveThreadAsync(snap.PullRequest, "PRRT_1", "deadbeef1234", "fixed", ct);
        await port.ApplyLabelAsync(snap.PullRequest, "stop-updating", LabelAction.Set, ct);
        var rebased = await port.RebaseLandingHeadAsync(snap.PullRequest, "abc123", ct);
        Assert.Equal("deadbeef1234", rebased.CommitSha);

        // Refuses fork PRs, default branches, mismatched origin remote, and moved head SHA!
        var forkPr = new PullRequestTarget("rtkelly-labs/Diffra", 99, "feat/fork", IsFork: true);
        var mainPr = new PullRequestTarget("rtkelly-labs/Diffra", 100, "main");
        await Assert.ThrowsAsync<InvalidOperationException>(() => port.PushPrBranchAsync(forkPr, "abc123", "+x", "msg", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => port.PushPrBranchAsync(mainPr, "abc123", "+x", "msg", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => port.ResolveThreadAsync(forkPr, "PRRT_1", "sha", "fixed", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => port.RebaseLandingHeadAsync(mainPr, "abc123", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => port.PushPrBranchAsync(snap.PullRequest, "different-sha", "+x", "msg", ct));

        var wrongRemoteProc = new FakeProc()
            .Answer(new Ran(0, "git@github.com:other/repo.git\n", string.Empty), "git", "remote", "get-url", "origin");
        var wrongRemotePort = new GhShepherdGitHubPort(wrongRemoteProc, workingDirectory: _temp.Path);
        await Assert.ThrowsAsync<InvalidOperationException>(() => wrongRemotePort.PushPrBranchAsync(snap.PullRequest, "abc123", "+x", "msg", ct));

        // Cover clear label, empty summary, landing-head ordering, merge-queue detection, and graphql failure.
        await port.ApplyLabelAsync(snap.PullRequest, "stop-updating", LabelAction.Clear, ct);
        await port.ResolveThreadAsync(snap.PullRequest, "PRRT_1", "deadbeef1234", "", ct);

        proc.Answer(
            new Ran(
                0,
                """
                {
                  "headRefName": "feat/conflict",
                  "headRefOid": "def456",
                  "baseRefName": "main",
                  "isCrossRepository": false,
                  "mergeable": "CONFLICTING",
                  "autoMergeRequest": { "enabledAt": "2026-12-30T02:00:00Z" },
                  "author": { "login": "rtkelly13" },
                  "statusCheckRollup": [{ "name": "build", "conclusion": "TIMED_OUT", "detailsUrl": null }]
                }
                """,
                string.Empty),
            "gh", "pr", "view");

        // Second queued PR behind older PR #40 -> IsLandingHead must be false!
        proc.Answer(
            new Ran(
                0,
                """
                {
                  "data": {
                    "repository": {
                      "mergeQueue": null,
                      "pullRequest": { "reviewThreads": { "nodes": [] } },
                      "pullRequests": {
                        "nodes": [
                          { "number": 40, "autoMergeRequest": { "enabledAt": "2026-12-30T01:00:00Z" } },
                          { "number": 43, "autoMergeRequest": { "enabledAt": "2026-12-30T02:00:00Z" } }
                        ]
                      }
                    }
                  }
                }
                """,
                string.Empty),
            "gh", "api", "graphql");
        var nonHeadSnap = await port.ReadSnapshotAsync("rtkelly-labs/Diffra", 43, ct);
        Assert.True(nonHeadSnap.IsQueuedToLand);
        Assert.False(nonHeadSnap.IsLandingHead);
        Assert.False(nonHeadSnap.RepositoryHasMergeQueue);

        // Native merge queue enabled -> RepositoryHasMergeQueue must be true and IsLandingHead false!
        proc.Answer(
            new Ran(
                0,
                """
                {
                  "data": {
                    "repository": {
                      "mergeQueue": { "id": "MQ_1" },
                      "pullRequest": { "reviewThreads": { "nodes": [] } },
                      "pullRequests": {
                        "nodes": [
                          { "number": 43, "autoMergeRequest": { "enabledAt": "2026-12-30T02:00:00Z" } }
                        ]
                      }
                    }
                  }
                }
                """,
                string.Empty),
            "gh", "api", "graphql");
        var mqSnap = await port.ReadSnapshotAsync("rtkelly-labs/Diffra", 43, ct);
        Assert.True(mqSnap.RepositoryHasMergeQueue);
        Assert.False(mqSnap.IsLandingHead);

        // Oldest queued PR with no merge queue -> IsLandingHead must be true!
        proc.Answer(
            new Ran(
                0,
                """
                {
                  "data": {
                    "repository": {
                      "mergeQueue": null,
                      "pullRequest": { "reviewThreads": { "nodes": [] } },
                      "pullRequests": {
                        "nodes": [
                          { "number": 43, "autoMergeRequest": { "enabledAt": "2026-12-30T01:00:00Z" } },
                          { "number": 44, "autoMergeRequest": { "enabledAt": "2026-12-30T02:00:00Z" } }
                        ]
                      }
                    }
                  }
                }
                """,
                string.Empty),
            "gh", "api", "graphql");
        var headSnap = await port.ReadSnapshotAsync("rtkelly-labs/Diffra", 43, ct);
        Assert.True(headSnap.IsLandingHead);
        Assert.False(headSnap.RepositoryHasMergeQueue);

        // GraphQL failure fails safe: IsLandingHead must be false.
        proc.Answer(new Ran(1, string.Empty, "graphql error"), "gh", "api", "graphql");
        var conflictSnap = await port.ReadSnapshotAsync("rtkelly-labs/Diffra", 43, ct);
        Assert.True(conflictSnap.HasConflict);
        Assert.True(conflictSnap.IsQueuedToLand);
        Assert.False(conflictSnap.IsLandingHead);
        Assert.Single(conflictSnap.FailedChecks);
        Assert.Empty(conflictSnap.UnresolvedThreads);
    }

    [Fact]
    public async Task Target_parsing_skip_cases_conflict_escalation_lease_denial_and_verify_failure()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var fleet = ShepherdFleet();

        // FactoryTargetSpec parsing edge cases.
        var hashTarget = FactoryTargetSpec.Parse("rtkelly-labs/Diffra#77");
        Assert.Equal("rtkelly-labs/Diffra@pr/77", hashTarget.Canonical);
        Assert.Equal(77, hashTarget.PullRequestNumber);
        var branchTarget = FactoryTargetSpec.Parse("rtkelly-labs/Diffra@main");
        Assert.Null(branchTarget.PullRequestNumber);
        Assert.Throws<ArgumentException>(() => FactoryTargetSpec.Parse("rtkelly-labs/Diffra#abc"));
        Assert.Throws<ArgumentException>(() => FactoryTargetSpec.Parse("a/b/c@main"));
        Assert.Throws<ArgumentException>(() => FactoryTargetSpec.Parse("noslash@main"));

        // Non-PR branch target skips cleanly without touching sandbox or GitHub writes.
        var branchRunner = new FactoryHostRunner(
            new FactoryEventLedger(DbPath, clock),
            new FactoryLeaseStore(DbPath, clock),
            new FakeShepherdGitHubPort(CheckAndBotThreadSnapshot()),
            new FakeShepherdSandboxPort(),
            new FakeMemoryStore(),
            clock);
        var nonPr = await branchRunner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@main", cancellationToken: ct);
        Assert.Equal(WorkState.Skipped, nonPr.FinalPhase);

        // Repository with native merge queue skips rebase cleanly.
        var mqSnap = new ShepherdPullRequestSnapshot(
            new PullRequestTarget("rtkelly-labs/Diffra", 61, "feat/mq"),
            "sha-mq",
            "main",
            HasConflict: false,
            IsQueuedToLand: true,
            IsLandingHead: true,
            RepositoryHasMergeQueue: true,
            FailedChecks: [],
            UnresolvedThreads: []);
        var mqRunner = new FactoryHostRunner(
            new FactoryEventLedger(DbPath, clock),
            new FactoryLeaseStore(DbPath, clock),
            new FakeShepherdGitHubPort(mqSnap),
            new FakeShepherdSandboxPort(),
            new FakeMemoryStore(),
            clock);
        var mqResult = await mqRunner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/61", cancellationToken: ct);
        Assert.Equal(WorkState.Skipped, mqResult.FinalPhase);

        // Conflict-only non-head PR escalates to Asking without pushing.
        var conflictSnap = mqSnap with
        {
            PullRequest = new PullRequestTarget("rtkelly-labs/Diffra", 62, "feat/conflict"),
            HasConflict = true,
            IsQueuedToLand = false,
            IsLandingHead = false,
            RepositoryHasMergeQueue = false,
        };
        var conflictGh = new FakeShepherdGitHubPort(conflictSnap);
        var conflictRunner = new FactoryHostRunner(
            new FactoryEventLedger(DbPath, clock),
            new FactoryLeaseStore(DbPath, clock),
            conflictGh,
            new FakeShepherdSandboxPort(),
            new FakeMemoryStore(),
            clock);
        var conflictResult = await conflictRunner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/62", cancellationToken: ct);
        Assert.Equal(WorkState.Asking, conflictResult.FinalPhase);
        Assert.Equal(0, conflictGh.PushPrBranchCalls);

        // Verification failure in shepherd escalates to Asking and pushes nothing.
        var failVerifyGh = new FakeShepherdGitHubPort(CheckAndBotThreadSnapshot());
        var failVerifySandbox = new FakeShepherdSandboxPort
        {
            NextVerifyResult = new SandboxVerifyResult(false, "tests-failed", [], null),
        };
        var failVerifyRunner = new FactoryHostRunner(
            new FactoryEventLedger(DbPath, clock),
            new FactoryLeaseStore(DbPath, clock),
            failVerifyGh,
            failVerifySandbox,
            new FakeMemoryStore(),
            clock);
        var failVerifyResult = await failVerifyRunner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/63", cancellationToken: ct);
        Assert.Equal(WorkState.Asking, failVerifyResult.FinalPhase);
        Assert.Equal(0, failVerifyGh.PushPrBranchCalls);

        // Lease cap held by another work item parks the item cleanly.
        var busyLeases = new FactoryLeaseStore(DbPath, clock);
        _ = busyLeases.TryAcquire("shepherd", "rtkelly-labs/Diffra", "rtkelly-labs/Diffra@pr/999", "other-item", TimeSpan.FromMinutes(10));
        var parkedRunner = new FactoryHostRunner(
            new FactoryEventLedger(DbPath, clock),
            busyLeases,
            new FakeShepherdGitHubPort(CheckAndBotThreadSnapshot()),
            new FakeShepherdSandboxPort(),
            new FakeMemoryStore(),
            clock);
        var parkedResult = await parkedRunner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/64", cancellationToken: ct);
        Assert.Equal(WorkState.Parked, parkedResult.FinalPhase);

        // Podman sandbox mounts and empty output failure.
        var podProc = new FakeProc()
            .Answer(new Ran(0, "null", string.Empty), "podman", "run");
        var podSandbox = new PodmanShepherdSandbox(podProc);
        var target = new WorkTarget("rtkelly-labs/Diffra", "pr/42", new PullRequestTarget("rtkelly-labs/Diffra", 42, "feat/x"));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            podSandbox.ProduceChangeAsync(new SandboxProduceRequest("w", target, "h", "s", [], ["/work:/work:ro", " "]), ct));
        Assert.Contains("--volume", podProc.Requests[0].Argv);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            podSandbox.VerifyEvidenceAsync(new SandboxVerifyRequest("w", target, "dh", "+x", [], null), ct));
    }

    [Fact]
    public async Task Resuming_after_lease_expiry_aborts_to_Expired_without_running_protected_mutations()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var ledger = new FactoryEventLedger(DbPath, clock);
        var leases = new FactoryLeaseStore(DbPath, clock);
        var github = new FakeShepherdGitHubPort(CheckAndBotThreadSnapshot("coderabbitai"));
        var sandbox = new FakeShepherdSandboxPort();
        var memory = new FakeMemoryStore();
        var fleet = ShepherdFleet();

        // Interrupt right after LeaseGranted (event 6: snapshot, trigger, watermark_effect, precheck_passed, lease_effect, lease_granted).
        var firstHost = new FactoryHostRunner(ledger, leases, github, sandbox, memory, clock);
        var interrupted = await firstHost.RunAsync(
            fleet,
            "shepherd",
            "rtkelly-labs/Diffra@pr/42",
            new FactoryHostRunOptions(MaxNewEvents: 6),
            ct);
        Assert.Equal("interrupted", interrupted.Status);
        Assert.Equal(WorkState.Held, interrupted.FinalPhase);

        // Advance clock past the 15-minute lease TTL so the lease expires before resume!
        clock.Advance(TimeSpan.FromMinutes(20));

        var resumedHost = new FactoryHostRunner(ledger, leases, github, sandbox, memory, clock);
        var expired = await resumedHost.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/42", cancellationToken: ct);

        Assert.Equal(WorkState.Expired, expired.FinalPhase);
        Assert.Empty(sandbox.ProduceRequests);
        Assert.Empty(sandbox.VerifyRequests);
        Assert.Equal(0, github.PushPrBranchCalls);
        Assert.Empty(github.ResolvedThreads);
    }

    [Fact]
    public async Task Subsequent_runs_create_fresh_passes_when_pr_state_changes_and_noop_when_unchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var ledger = new FactoryEventLedger(DbPath, clock);
        var leases = new FactoryLeaseStore(DbPath, clock);
        var healthySnap = new ShepherdPullRequestSnapshot(
            new PullRequestTarget("rtkelly-labs/Diffra", 88, "feat/fresh"),
            "head-v1",
            "main",
            HasConflict: false,
            IsQueuedToLand: false,
            IsLandingHead: false,
            RepositoryHasMergeQueue: false,
            FailedChecks: [],
            UnresolvedThreads: []);
        var github = new FakeShepherdGitHubPort(healthySnap) { NextPushCommitSha = "fix-pass-2" };
        var sandbox = new FakeShepherdSandboxPort();
        var memory = new FakeMemoryStore();
        var fleet = ShepherdFleet();

        var runner = new FactoryHostRunner(ledger, leases, github, sandbox, memory, clock);

        // Pass 1: PR is healthy -> Skipped.
        var pass1 = await runner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/88", cancellationToken: ct);
        Assert.Equal(WorkState.Skipped, pass1.FinalPhase);
        Assert.Equal("work/shepherd-rtkelly-labs-diffra-pr-88", pass1.Stream);

        // Re-run with unchanged PR -> unchanged no-op without mutating or opening a new stream.
        var unchanged = await runner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/88", cancellationToken: ct);
        Assert.Equal("unchanged", unchanged.Status);
        Assert.Equal(pass1.Stream, unchanged.Stream);
        Assert.Empty(sandbox.ProduceRequests);

        // PR later gets a failing check and CodeRabbit thread -> opens pass-2 and fixes it!
        github.Snapshot = healthySnap with
        {
            FailedChecks = [new ShepherdCheckFailure("ci", "FAILURE", "test failed")],
            UnresolvedThreads = [new ShepherdReviewThread("PRRT_new", "coderabbitai", "src/X.cs", 8, "Fix bug", false)],
        };
        var pass2 = await runner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/88", cancellationToken: ct);
        Assert.Equal(WorkState.Waiting, pass2.FinalPhase);
        Assert.Equal("work/shepherd-rtkelly-labs-diffra-pr-88:pass-2", pass2.Stream);
        Assert.Equal("fix-pass-2", pass2.PushedCommitSha);
        Assert.Equal(["PRRT_new"], pass2.ResolvedThreads);

        // PR later gets a human thread on new head -> opens pass-3 and escalates to Asking!
        github.Snapshot = healthySnap with
        {
            HeadSha = "fix-pass-2",
            UnresolvedThreads = [new ShepherdReviewThread("PRRT_human", "rtkelly13", "src/X.cs", 12, "Prefer record here?", false)],
        };
        var pass3 = await runner.RunAsync(fleet, "shepherd", "rtkelly-labs/Diffra@pr/88", cancellationToken: ct);
        Assert.Equal(WorkState.Asking, pass3.FinalPhase);
        Assert.Equal("work/shepherd-rtkelly-labs-diffra-pr-88:pass-3", pass3.Stream);
        Assert.Single(sandbox.ProduceRequests);
        Assert.Equal(1, github.PushPrBranchCalls);
    }
}
