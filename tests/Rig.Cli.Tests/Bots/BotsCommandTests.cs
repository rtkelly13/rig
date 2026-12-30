using System.CommandLine;
using System.Text.Json;
using Rig.Cli.Bots;
using Rig.Core.Bots;
using Rig.Core.Bots.Machines;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;

namespace Rig.Cli.Tests.Bots;

/// <summary>Tests for <c>rig bots diagram|doctor|run</c>.</summary>
public sealed class BotsCommandTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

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

    private BotsHost CreateHost(
        IShepherdGitHubPort? github = null,
        IShepherdSandboxPort? sandbox = null,
        IMemoryStore? memory = null)
    {
        var root = RepoRoot();
        return new BotsHost(
            DefaultMachinesDocPath: Path.Join(root, "docs", "factory", "machines.md"),
            DefaultBotsConfigPath: Path.Join(root, "config", "bots.json"),
            DbPath: Path.Join(_temp.Path, "rig.db"),
            DefaultMemoryRepoPath: null,
            Proc: new FakeProc(),
            Clock: new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero)),
            GitHubOverride: github,
            SandboxOverride: sandbox,
            MemoryOverride: memory,
            FindExecutable: _ => null);
    }

    private static async Task<(int Code, string Out, string Err)> RunAsync(BotsHost host, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var command = BotsHandler.Build(host, output, error);
        var code = await command.Parse(args).InvokeAsync(
            new InvocationConfiguration { Output = output, Error = error },
            TestContext.Current.CancellationToken);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Bare_bots_group_reports_missing_subcommand_and_exits_2()
    {
        var (code, _, err) = await RunAsync(CreateHost());

        Assert.Equal(2, code);
        Assert.Contains("Required command was not provided.", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagram_prints_the_generated_Mermaid_stateDiagram_v2()
    {
        var (code, stdout, stderr) = await RunAsync(CreateHost(), "diagram");

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(WorkMachineDiagram.Render() + "\n", stdout);
    }

    [Fact]
    public async Task Diagram_check_exits_0_when_docs_factory_machines_md_matches()
    {
        var (code, stdout, stderr) = await RunAsync(CreateHost(), "diagram", "--check");

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("matches", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagram_check_exits_1_with_diff_when_document_drifts()
    {
        var driftedPath = Path.Join(_temp.Path, "machines.md");
        await File.WriteAllTextAsync(
            driftedPath,
            $"# Machine\n{WorkMachineDiagram.StartMarker}\n```mermaid\nstateDiagram-v2\n    [*] --> Queued : Stale\n```\n{WorkMachineDiagram.EndMarker}\n",
            TestContext.Current.CancellationToken);

        var (code, stdout, stderr) = await RunAsync(CreateHost(), "diagram", "--check", "--path", driftedPath);

        Assert.Equal(1, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("differs", stderr, StringComparison.Ordinal);
        Assert.Contains("-     [*] --> Queued : Stale", stderr, StringComparison.Ordinal);
        Assert.Contains("+     [*] --> Queued : Triggered", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagram_check_exits_1_when_file_is_missing()
    {
        var missingPath = Path.Join(_temp.Path, "missing.md");

        var (code, _, stderr) = await RunAsync(CreateHost(), "diagram", "--check", "--path", missingPath);

        Assert.Equal(1, code);
        Assert.Contains("file not found", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_exits_0_on_checked_in_bots_json_and_supports_json_output()
    {
        var (code, stdout, stderr) = await RunAsync(CreateHost(), "doctor");
        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("OK", stdout, StringComparison.Ordinal);

        var (jsonCode, jsonOut, jsonErr) = await RunAsync(CreateHost(), "doctor", "--json");
        Assert.Equal(0, jsonCode);
        Assert.Equal(string.Empty, jsonErr);
        using var doc = JsonDocument.Parse(jsonOut);
        Assert.True(doc.RootElement.GetProperty("healthy").GetBoolean());
        Assert.Equal(1, doc.RootElement.GetProperty("bot_count").GetInt32());
    }

    [Fact]
    public async Task Doctor_exits_1_on_invalid_or_missing_config()
    {
        var badConfigPath = Path.Join(_temp.Path, "bad-bots.json");
        await File.WriteAllTextAsync(
            badConfigPath,
            """
            {
              "bots": [
                {
                  "id": "bad",
                  "kind": "shepherd",
                  "zone": "public",
                  "enabled": false,
                  "scope": { "domains": ["pr-shepherd"], "repos": ["rtkelly-labs/*"] },
                  "schedule": "*/15 * * * *",
                  "allowlisted_reviewer_bots": [],
                  "effects": ["StageVaultNote", "MergePr"],
                  "thresholds": {},
                  "policy_file": "missing.md",
                  "mounts": ["~/.config/labs-factory:/s:ro"],
                  "mcp_servers": ["obsidian-vault"]
                }
              ]
            }
            """,
            TestContext.Current.CancellationToken);

        var (code, _, stderr) = await RunAsync(CreateHost(), "doctor", "--config", badConfigPath);
        Assert.Equal(1, code);
        Assert.Contains("out_of_zone_effect", stderr, StringComparison.Ordinal);
        Assert.Contains("forbidden_effect", stderr, StringComparison.Ordinal);

        var (missingCode, _, missingErr) = await RunAsync(CreateHost(), "doctor", "--config", Path.Join(_temp.Path, "nope.json"));
        Assert.Equal(1, missingCode);
        Assert.Contains("not found", missingErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_dry_run_validates_and_plans_without_mutating_github_or_running_containers()
    {
        var snapshot = new ShepherdPullRequestSnapshot(
            new PullRequestTarget("rtkelly-labs/Diffra", 42, "feat/x"),
            "sha1",
            "main",
            false,
            false,
            false,
            false,
            [new ShepherdCheckFailure("ci", "FAILURE", "failed")],
            []);
        var github = new FakeShepherdGitHubPort(snapshot);
        var sandbox = new FakeShepherdSandboxPort();

        var (code, stdout, stderr) = await RunAsync(
            CreateHost(github, sandbox),
            "run",
            "shepherd",
            "--target",
            "rtkelly-labs/Diffra@pr/42",
            "--dry-run",
            "--json");

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(0, github.ReadSnapshotCalls);
        Assert.Empty(sandbox.ProduceRequests);
        using var doc = JsonDocument.Parse(stdout);
        Assert.Equal("dry_run", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("local-fallback", doc.RootElement.GetProperty("memory_backend").GetString());
    }

    [Fact]
    public async Task Run_executes_shepherd_pass_and_handles_invalid_target()
    {
        var snapshot = new ShepherdPullRequestSnapshot(
            new PullRequestTarget("rtkelly-labs/Diffra", 42, "feat/x"),
            "sha1",
            "main",
            false,
            false,
            false,
            false,
            [new ShepherdCheckFailure("ci", "FAILURE", "failed")],
            [new ShepherdReviewThread("PRRT_9", "coderabbitai", "src/A.cs", 4, "Fix typo", false)]);
        var github = new FakeShepherdGitHubPort(snapshot) { NextPushCommitSha = "cli-fix-sha" };
        var sandbox = new FakeShepherdSandboxPort();
        var memory = new FakeMemoryStore();

        var (code, stdout, stderr) = await RunAsync(
            CreateHost(github, sandbox, memory),
            "run",
            "shepherd",
            "--target",
            "rtkelly-labs/Diffra@pr/42");

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("final_phase=Waiting", stdout, StringComparison.Ordinal);
        Assert.Equal(1, github.PushPrBranchCalls);
        Assert.Single(github.ResolvedThreads);

        var (badCode, _, badErr) = await RunAsync(
            CreateHost(github, sandbox, memory),
            "run",
            "shepherd",
            "--target",
            "not-a-valid-target");

        Assert.Equal(2, badCode);
        Assert.Contains("Target", badErr, StringComparison.Ordinal);

        // Error branches: missing config, malformed JSON config, doctor-failed config with --json.
        var (missingRunCode, _, missingRunErr) = await RunAsync(
            CreateHost(github, sandbox, memory),
            "run",
            "shepherd",
            "--target",
            "rtkelly-labs/Diffra@pr/42",
            "--config",
            Path.Join(_temp.Path, "absent.json"));
        Assert.Equal(1, missingRunCode);
        Assert.Contains("not found", missingRunErr, StringComparison.Ordinal);

        var malformedPath = Path.Join(_temp.Path, "malformed.json");
        await File.WriteAllTextAsync(malformedPath, "{ not json", TestContext.Current.CancellationToken);

        var (badDocCode, _, badDocErr) = await RunAsync(CreateHost(), "doctor", "--config", malformedPath);
        Assert.Equal(1, badDocCode);
        Assert.Contains("invalid config", badDocErr, StringComparison.Ordinal);

        var (badRunCfgCode, _, badRunCfgErr) = await RunAsync(
            CreateHost(),
            "run",
            "shepherd",
            "--target",
            "rtkelly-labs/Diffra@pr/42",
            "--config",
            malformedPath);
        Assert.Equal(1, badRunCfgCode);
        Assert.Contains("invalid config", badRunCfgErr, StringComparison.Ordinal);

        var unhealthyPath = Path.Join(_temp.Path, "unhealthy.json");
        await File.WriteAllTextAsync(
            unhealthyPath,
            """{"bots":[{"id":"shepherd","kind":"shepherd","zone":"public","enabled":false,"scope":{"domains":["d"],"repos":["rtkelly-labs/*"]},"schedule":"*","allowlisted_reviewer_bots":[],"effects":["StageVaultNote"],"thresholds":{},"policy_file":"missing.md","mounts":[],"mcp_servers":[]}]}""",
            TestContext.Current.CancellationToken);

        var (unhealthyDocJsonCode, unhealthyDocJsonOut, _) = await RunAsync(CreateHost(), "doctor", "--config", unhealthyPath, "--json");
        Assert.Equal(1, unhealthyDocJsonCode);
        Assert.Contains("\"healthy\": false", unhealthyDocJsonOut, StringComparison.Ordinal);

        var (unhealthyRunCode, _, unhealthyRunErr) = await RunAsync(
            CreateHost(github, sandbox, memory),
            "run",
            "shepherd",
            "--target",
            "rtkelly-labs/Diffra@pr/42",
            "--config",
            unhealthyPath);
        Assert.Equal(1, unhealthyRunCode);
        Assert.Contains("doctor_failed", unhealthyRunErr, StringComparison.Ordinal);
    }
}
