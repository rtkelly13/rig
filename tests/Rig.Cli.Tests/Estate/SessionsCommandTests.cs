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

    private sealed class StubBridge(
        IReadOnlyList<PairedEnvironment> envs,
        IReadOnlyList<LocalSessionSnapshot> locals,
        TargetHostState target) : IOrcaSessionBridge
    {
        public Task<IReadOnlyList<PairedEnvironment>> ListEnvironmentsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(envs);

        public Task<IReadOnlyList<LocalSessionSnapshot>> ListLocalSessionsAsync(string workingDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult(locals);

        public Task<TargetHostState> ReadTargetHostAsync(string environment, CancellationToken cancellationToken = default) =>
            Task.FromResult(target);

        public Task<RemoteWorktreeCreated> CreateRemoteWorktreeAsync(
            string environment, string repoId, string name, string branch, string baseBranch, int? prNumber, string? agent, string? prompt, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteWorktreeCreated($"remote::{name}", "handle-1"));

        public Task<bool> RemoveLocalWorktreeAsync(string worktreeId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }
}
