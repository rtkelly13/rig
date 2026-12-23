using System.Text.Json.Nodes;
using Rig.Cli.Estate;
using Rig.Core.Estate;
using Rig.Core.Processes;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;

namespace Rig.Cli.Tests.Estate;

public sealed class SessionsCommandTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dry_run_auto_selects_single_paired_environment_and_emits_triage_json()
    {
        var wtPath = _temp.Folder("pm-wt");
        var proc = new FakeProc()
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "status")
            .Answer(new Ran(0, "0\n", string.Empty), "git", "rev-list")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "show-ref");
        var bridge = new StubBridge(
            [new("env-1", "100.66.13.122")],
            [
                new LocalSessionSnapshot(
                    $"repo-pm::{wtPath}", "Proofmark", "ir-astra", wtPath, "rtkelly13/ir",
                    IsMainWorktree: false, IsArchived: false, Status: "inactive", Unread: true,
                    LiveTerminalCount: 0, LinkedPrNumber: 155, LinkedPrState: "open", Comment: "",
                    Agent: new LocalAgentInfo("codex", "done", "IR work", "Ready"),
                    PathExists: true, DirtyFiles: null, UnpushedCommits: null, HasRemoteBranch: false, IsCurrentWorktree: false),
            ],
            new TargetHostState(
                "100.66.13.122",
                [new("remote-pm", "Proofmark", "/home/ryank/Work/Proofmark")],
                [],
                [new("codex", true)]));
        var host = new EstateHost(_temp.Path, _temp.Path, _temp.Path);
        var output = new StringWriter();
        var error = new StringWriter();
        var command = new SessionsCommand(host, bridge, new Git(proc, _temp.Path), isMacOs: true, output, error).Build();

        var exit = await command.Parse(["--json"]).InvokeAsync(cancellationToken: Token);

        Assert.Equal(0, exit);
        Assert.Equal(string.Empty, error.ToString());
        var parsed = JsonNode.Parse(output.ToString())!.AsObject();
        Assert.Equal("100.66.13.122", parsed["target"]!.GetValue<string>());
        Assert.Equal(1, parsed["summary"]!["move"]!.GetValue<int>());
        Assert.Equal(SessionTriage.Move, parsed["sessions"]![0]!["verdict"]!.GetValue<string>());
    }

    [Fact]
    public async Task Apply_fails_with_exit_2_when_no_target_environment_is_available()
    {
        var bridge = new StubBridge([], [], new TargetHostState("none", [], [], []));
        var host = new EstateHost(_temp.Path, _temp.Path, _temp.Path);
        var output = new StringWriter();
        var error = new StringWriter();
        var command = new SessionsCommand(host, bridge, new Git(new FakeProc(), _temp.Path), isMacOs: true, output, error).Build();

        var exit = await command.Parse(["--apply"]).InvokeAsync(cancellationToken: Token);

        Assert.Equal(2, exit);
        Assert.Contains("--to", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Text_table_renders_dry_run_and_apply_modes_and_reports_unreachable_orca()
    {
        var wtPath = _temp.Folder("pm-text");
        var proc = new FakeProc()
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "status")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "show-ref")
            .Answer(new Ran(0, "0\n", string.Empty), "git", "rev-list");
        var bridge = new StubBridge(
            [new("env-1", "100.66.13.122")],
            [
                new LocalSessionSnapshot(
                    $"repo-pm::{wtPath}", "Proofmark", "ir-astra", wtPath, "rtkelly13/ir",
                    IsMainWorktree: false, IsArchived: false, Status: "inactive", Unread: true,
                    LiveTerminalCount: 0, LinkedPrNumber: 155, LinkedPrState: "open", Comment: "",
                    Agent: new LocalAgentInfo("codex", "done", "IR work", "Ready"),
                    PathExists: true, DirtyFiles: null, UnpushedCommits: null, HasRemoteBranch: false, IsCurrentWorktree: false),
            ],
            new TargetHostState("100.66.13.122", [new("remote-pm", "Proofmark", "/home/ryank/Work/Proofmark")], [], [new("codex", true)]));
        var host = new EstateHost(_temp.Path, _temp.Path, _temp.Path);

        var dryOut = new StringWriter();
        var dryErr = new StringWriter();
        var dryExit = await new SessionsCommand(host, bridge, new Git(proc, _temp.Path), isMacOs: true, dryOut, dryErr, Rig.Core.Storage.MachineRole.Personal)
            .Build().Parse(["--repo", "Proofmark"]).InvokeAsync(cancellationToken: Token);
        Assert.Equal(0, dryExit);
        Assert.Contains("source: personal", dryOut.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 move", dryOut.ToString(), StringComparison.Ordinal);

        var applyOut = new StringWriter();
        var applyErr = new StringWriter();
        var applyExit = await new SessionsCommand(host, bridge, new Git(proc, _temp.Path), isMacOs: true, applyOut, applyErr, Rig.Core.Storage.MachineRole.Personal)
            .Build().Parse(["--to", "100.66.13.122", "--apply", "--remove-local"]).InvokeAsync(cancellationToken: Token);
        Assert.Equal(0, applyExit);
        Assert.Contains("moved-and-removed", applyOut.ToString(), StringComparison.Ordinal);

        var failOut = new StringWriter();
        var failErr = new StringWriter();
        var failExit = await new SessionsCommand(host, new FailingBridge(), new Git(proc, _temp.Path), isMacOs: true, failOut, failErr)
            .Build().Parse(["--to", "100.66.13.122"]).InvokeAsync(cancellationToken: Token);
        Assert.Equal(2, failExit);
        Assert.Contains("offline", failErr.ToString(), StringComparison.Ordinal);

        var localFailOut = new StringWriter();
        var localFailErr = new StringWriter();
        var localFailExit = await new SessionsCommand(host, new FailingBridge(), new Git(proc, _temp.Path), isMacOs: true, localFailOut, localFailErr)
            .Build().Parse([]).InvokeAsync(cancellationToken: Token);
        Assert.Equal(2, localFailExit);
        Assert.Contains("Could not read local Orca sessions", localFailErr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Apply_returns_exit_1_when_an_offload_fails_and_renders_rows_without_agents()
    {
        var wtPath = _temp.Folder("pm-fail-apply");
        var proc = new FakeProc()
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "status")
            .Answer(new Ran(0, string.Empty, string.Empty), "git", "show-ref")
            .Answer(new Ran(0, "0\n", string.Empty), "git", "rev-list");
        var bridge = new StubBridge(
            [new("env-1", "100.66.13.122")],
            [
                new LocalSessionSnapshot(
                    $"repo-pm::{wtPath}", "Proofmark", "no-agent", wtPath, "rtkelly13/fail-create",
                    IsMainWorktree: false, IsArchived: false, Status: "inactive", Unread: true,
                    LiveTerminalCount: 0, LinkedPrNumber: null, LinkedPrState: null, Comment: "",
                    Agent: null,
                    PathExists: true, DirtyFiles: null, UnpushedCommits: null, HasRemoteBranch: false, IsCurrentWorktree: false),
                new LocalSessionSnapshot(
                    "repo-pm::main", "Proofmark", "main", wtPath, "main",
                    IsMainWorktree: true, IsArchived: false, Status: "inactive", Unread: false,
                    LiveTerminalCount: 0, LinkedPrNumber: null, LinkedPrState: null, Comment: "",
                    Agent: null,
                    PathExists: true, DirtyFiles: 0, UnpushedCommits: 0, HasRemoteBranch: true, IsCurrentWorktree: false),
            ],
            new TargetHostState("100.66.13.122", [new("remote-pm", "Proofmark", "/home/ryank/Work/Proofmark")], [], [new("codex", true)]))
        {
            FailCreate = true,
        };
        var host = new EstateHost(_temp.Path, _temp.Path, _temp.Path);

        var dryOut = new StringWriter();
        var dryExit = await new SessionsCommand(host, bridge, new Git(proc, _temp.Path), isMacOs: true, dryOut, new StringWriter())
            .Build().Parse(["--all"]).InvokeAsync(cancellationToken: Token);
        Assert.Equal(0, dryExit);
        Assert.Contains("no-agent", dryOut.ToString(), StringComparison.Ordinal);

        var applyOut = new StringWriter();
        var applyExit = await new SessionsCommand(host, bridge, new Git(proc, _temp.Path), isMacOs: true, applyOut, new StringWriter())
            .Build().Parse(["--apply"]).InvokeAsync(cancellationToken: Token);
        Assert.Equal(1, applyExit);
        Assert.Contains("failed", applyOut.ToString(), StringComparison.Ordinal);
    }

    private sealed class FailingBridge : IOrcaSessionBridge
    {
        public Task<IReadOnlyList<PairedEnvironment>> ListEnvironmentsAsync(CancellationToken cancellationToken = default) =>
            throw new Rig.Core.Orca.OrcaUnavailableException("offline");
        public Task<IReadOnlyList<LocalSessionSnapshot>> ListLocalSessionsAsync(string workingDirectory, CancellationToken cancellationToken = default) =>
            throw new Rig.Core.Orca.OrcaUnavailableException("offline");
        public Task<TargetHostState> ReadTargetHostAsync(string environment, CancellationToken cancellationToken = default) =>
            throw new Rig.Core.Orca.OrcaUnavailableException("offline");
        public Task<RemoteWorktreeCreated> CreateRemoteWorktreeAsync(string environment, string repoId, string name, string branch, string baseBranch, int? prNumber, string? agent, string? prompt, CancellationToken cancellationToken = default) =>
            throw new Rig.Core.Orca.OrcaUnavailableException("offline");
        public Task<bool> RemoveLocalWorktreeAsync(string worktreeId, CancellationToken cancellationToken = default) =>
            throw new Rig.Core.Orca.OrcaUnavailableException("offline");
    }

    private sealed class StubBridge(
        IReadOnlyList<PairedEnvironment> envs,
        IReadOnlyList<LocalSessionSnapshot> locals,
        TargetHostState target) : IOrcaSessionBridge
    {
        public bool FailCreate { get; init; }

        public Task<IReadOnlyList<PairedEnvironment>> ListEnvironmentsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(envs);

        public Task<IReadOnlyList<LocalSessionSnapshot>> ListLocalSessionsAsync(string workingDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult(locals);

        public Task<TargetHostState> ReadTargetHostAsync(string environment, CancellationToken cancellationToken = default) =>
            Task.FromResult(target);

        public Task<RemoteWorktreeCreated> CreateRemoteWorktreeAsync(
            string environment, string repoId, string name, string branch, string baseBranch, int? prNumber, string? agent, string? prompt, CancellationToken cancellationToken = default) =>
            FailCreate
                ? throw new Rig.Core.Orca.OrcaUnavailableException("create boom")
                : Task.FromResult(new RemoteWorktreeCreated($"remote::{name}", "handle-1"));

        public Task<bool> RemoveLocalWorktreeAsync(string worktreeId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }
}
