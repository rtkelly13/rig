using System.Text.Json.Nodes;
using Rig.Core.Estate;
using Rig.Core.Processes;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Estate;

public sealed class SessionTriageTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static TargetHostState Target(
        string env = "100.66.13.122",
        IReadOnlyList<RemoteOrcaRepo>? repos = null,
        IReadOnlyList<RemoteOrcaWorktree>? worktrees = null,
        IReadOnlyList<InstalledOrcaAgent>? agents = null) =>
        new(
            env,
            repos ?? [new("repo-pm", "Proofmark", "/home/ryank/Work/rtkelly-labs/Proofmark"), new("repo-rig", "rig", "/home/ryank/Work/personal/rig")],
            worktrees ?? [new("rig", "rtkelly13/already-there", "already-there")],
            agents ?? [new("claude", true), new("codex", false), new("antigravity", false)]);

    private static LocalSessionSnapshot Session(
        string repo = "Proofmark",
        string displayName = "ir-astra",
        string branch = "rtkelly13/ir-design-astra",
        string status = "inactive",
        bool unread = true,
        bool isMain = false,
        bool isArchived = false,
        bool isCurrent = false,
        int liveTerminals = 0,
        int? prNumber = 156,
        string? prState = "open",
        string comment = "",
        LocalAgentInfo? agent = null,
        bool pathExists = true,
        int? dirtyFiles = 0,
        int? unpushed = 0,
        bool hasRemoteBranch = true,
        string path = "/work/Proofmark/ir-astra") =>
        new(
            WorktreeId: $"id::{path}",
            Repo: repo,
            DisplayName: displayName,
            Path: path,
            Branch: branch,
            IsMainWorktree: isMain,
            IsArchived: isArchived,
            Status: status,
            Unread: unread,
            LiveTerminalCount: liveTerminals,
            LinkedPrNumber: prNumber,
            LinkedPrState: prState,
            Comment: comment,
            Agent: agent ?? new LocalAgentInfo("codex", "done", "Design bidirectional IR", "Waiting for follow-up."),
            PathExists: pathExists,
            DirtyFiles: dirtyFiles,
            UnpushedCommits: unpushed,
            HasRemoteBranch: hasRemoteBranch,
            IsCurrentWorktree: isCurrent);

    [Fact]
    public void Judge_classifies_clean_pushed_portable_session_as_move_with_matching_agent_and_handoff()
    {
        var decision = SessionTriage.Judge(Session(), Target(), new SessionTriagePolicy());

        Assert.Equal(SessionTriage.Move, decision.Verdict);
        Assert.Equal("100.66.13.122", decision.TargetEnvironment);
        Assert.Equal("repo-pm", decision.TargetRepoId);
        Assert.Equal("codex", decision.RecommendedAgent);
        Assert.NotNull(decision.HandoffPrompt);
        Assert.Contains("rtkelly13/ir-design-astra", decision.HandoffPrompt, StringComparison.Ordinal);
        Assert.Contains("#156", decision.HandoffPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Judge_classifies_clean_unpushed_session_as_push_then_move()
    {
        var decision = SessionTriage.Judge(Session(unpushed: 2, hasRemoteBranch: false), Target(), new SessionTriagePolicy());

        Assert.Equal(SessionTriage.PushThenMove, decision.Verdict);
        Assert.True(decision.Actionable);
        Assert.Contains("2 local commit(s)", decision.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("merged")]
    [InlineData("closed")]
    public void Judge_marks_clean_finished_pr_sessions_as_remove(string prState)
    {
        var decision = SessionTriage.Judge(Session(prNumber: 524, prState: prState, dirtyFiles: 0), Target(), new SessionTriagePolicy());

        Assert.Equal(SessionTriage.Remove, decision.Verdict);
        Assert.Contains(prState, decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Judge_keeps_merged_pr_when_working_tree_is_dirty()
    {
        var decision = SessionTriage.Judge(Session(prNumber: 524, prState: "merged", dirtyFiles: 3), Target(), new SessionTriagePolicy());

        Assert.Equal(SessionTriage.Keep, decision.Verdict);
        Assert.Contains("dirty", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Judge_marks_branch_already_on_target_as_already_remote()
    {
        var decision = SessionTriage.Judge(
            Session(repo: "rig", branch: "rtkelly13/already-there"),
            Target(),
            new SessionTriagePolicy());

        Assert.Equal(SessionTriage.AlreadyRemote, decision.Verdict);
    }

    [Fact]
    public void Judge_keeps_current_main_dirty_working_detached_host_bound_and_missing_repo_sessions()
    {
        var target = Target();
        var policy = new SessionTriagePolicy();

        Assert.Equal("current-worktree", SessionTriage.Judge(Session(isCurrent: true), target, policy).Reason);
        Assert.Equal("main-worktree", SessionTriage.Judge(Session(isMain: true), target, policy).Reason);
        Assert.StartsWith("working", SessionTriage.Judge(Session(status: "working"), target, policy).Reason, StringComparison.Ordinal);
        Assert.StartsWith("host-bound", SessionTriage.Judge(Session(repo: "rig", displayName: "Fix disk space triage", branch: "rtkelly13/fix-disk-space-triage"), target, policy).Reason, StringComparison.Ordinal);
        Assert.Equal("detached-head", SessionTriage.Judge(Session(branch: ""), target, policy).Reason);
        Assert.StartsWith("dirty", SessionTriage.Judge(Session(dirtyFiles: 2), target, policy).Reason, StringComparison.Ordinal);
        Assert.StartsWith("missing-remote-repo", SessionTriage.Judge(Session(repo: "foundations"), target, policy).Reason, StringComparison.Ordinal);
        Assert.StartsWith("no-target", SessionTriage.Judge(Session(), target: null, policy).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Judge_allows_working_session_when_include_working_is_set()
    {
        var decision = SessionTriage.Judge(
            Session(status: "working", agent: new LocalAgentInfo("antigravity", "working", "Orchestrator", "Running tests")),
            Target(),
            new SessionTriagePolicy(IncludeWorking: true));

        Assert.Equal(SessionTriage.Move, decision.Verdict);
        Assert.Equal("antigravity", decision.RecommendedAgent);
    }

    [Fact]
    public void Plan_hides_idle_no_activity_by_default_and_orders_verdicts_deterministically()
    {
        LocalSessionSnapshot[] sessions =
        [
            Session(displayName: "idle", unread: false, prNumber: null, prState: null) with { Agent = null },
            Session(displayName: "merged-one", prNumber: 10, prState: "merged"),
            Session(displayName: "push-one", unpushed: 1),
            Session(displayName: "move-one", unpushed: 0),
        ];

        var filtered = SessionTriage.Plan(sessions, Target(), new SessionTriagePolicy(IncludeAll: false));
        Assert.Equal(["move-one", "push-one", "merged-one"], filtered.Select(d => d.Session.DisplayName));
        Assert.Equal([SessionTriage.Move, SessionTriage.PushThenMove, SessionTriage.Remove], filtered.Select(d => d.Verdict));

        var all = SessionTriage.Plan(sessions, Target(), new SessionTriagePolicy(IncludeAll: true));
        Assert.Equal(4, all.Count);
    }

    [Fact]
    public void Plan_prioritizes_factory_work_first_on_personal_machines()
    {
        LocalSessionSnapshot[] sessions =
        [
            Session(repo: "Proofmark", displayName: "alpha-task", branch: "rtkelly13/alpha"),
            Session(repo: "rig", displayName: "telescopefish", branch: "rtkelly13/factory-work-machine"),
        ];

        var planned = SessionTriage.Plan(sessions, Target(), new SessionTriagePolicy(SourceRole: Rig.Core.Storage.MachineRole.Personal));

        Assert.Equal("telescopefish", planned[0].Session.DisplayName);
        Assert.True(planned[0].FactoryWork);
        Assert.Contains("factory/bot work", planned[0].Reason, StringComparison.Ordinal);
        Assert.False(planned[1].FactoryWork);
    }

    [Fact]
    public void PickRemoteAgent_falls_back_to_default_agent_when_local_agent_is_missing()
    {
        InstalledOrcaAgent[] remote = [new("codex", false), new("claude", true)];

        Assert.Equal("codex", SessionTriage.PickRemoteAgent("codex", remote));
        Assert.Equal("claude", SessionTriage.PickRemoteAgent("unknown-agent", remote));
        Assert.Null(SessionTriage.PickRemoteAgent(null, remote));
    }

    [Fact]
    public async Task OrcaSessionCli_retries_truncated_worktree_ps_and_parses_remote_host_state()
    {
        var cwd = _temp.Folder("wt-current");
        var other = _temp.Folder("wt-other");
        var firstPs = $$"""
            {
              "ok": true,
              "result": {
                "truncated": true,
                "totalCount": 2,
                "worktrees": [
                  { "workspaceKind": "git", "worktreeId": "r1::{{JsonEscape(cwd)}}", "repo": "rig", "displayName": "current", "path": "{{JsonEscape(cwd)}}", "branch": "refs/heads/main", "isMainWorktree": false, "status": "working", "unread": false, "liveTerminalCount": 0, "agents": [] }
                ]
              }
            }
            """;
        var fullPs = $$"""
            {
              "ok": true,
              "result": {
                "truncated": false,
                "totalCount": 2,
                "worktrees": [
                  { "workspaceKind": "git", "worktreeId": "r1::{{JsonEscape(cwd)}}", "repo": "rig", "displayName": "current", "path": "{{JsonEscape(cwd)}}", "branch": "refs/heads/main", "isMainWorktree": false, "status": "working", "unread": false, "liveTerminalCount": 0, "agents": [] },
                  { "workspaceKind": "git", "worktreeId": "r2::{{JsonEscape(other)}}", "repo": "Proofmark", "displayName": "ir-astra", "path": "{{JsonEscape(other)}}", "branch": "refs/heads/rtkelly13/ir", "isMainWorktree": false, "status": "inactive", "unread": true, "liveTerminalCount": 0, "linkedPR": { "number": 155, "state": "open" }, "agents": [ { "agentType": "codex", "state": "done", "conversationName": "IR work", "lastAssistantMessage": "Ready" } ] }
                ]
              }
            }
            """;
        var proc = new FakeProc()
            .Answer(new Ran(0, firstPs, string.Empty), "orca", "worktree", "ps", "--limit", "500")
            .Answer(new Ran(0, fullPs, string.Empty), "orca", "worktree", "ps", "--limit", "2")
            .Answer(new Ran(0, """{"ok": true, "result": {"environments": [{"id": "e1", "name": "100.66.13.122"}]}}""", string.Empty), "orca", "environment", "list")
            .Answer(new Ran(0, """{"ok": true, "result": {"repos": [{"id": "rp1", "displayName": "Proofmark", "path": "/home/ryank/Work/Proofmark"}]}}""", string.Empty), "orca", "repo", "list")
            .Answer(new Ran(0, """{"ok": true, "result": {"worktrees": [{"repo": "Proofmark", "branch": "refs/heads/main", "displayName": "main"}]}}""", string.Empty), "orca", "worktree", "ps", "--environment")
            .Answer(new Ran(0, """{"ok": true, "result": {"agents": [{"id": "claude", "default": true}, {"id": "codex", "default": false}]}}""", string.Empty), "orca", "agent", "installed");

        var cli = new OrcaSessionCli(proc, "orca");
        var envs = await cli.ListEnvironmentsAsync(Token);
        var locals = await cli.ListLocalSessionsAsync(cwd, Token);
        var remote = await cli.ReadTargetHostAsync("100.66.13.122", Token);

        Assert.Equal("100.66.13.122", Assert.Single(envs).Name);
        Assert.Equal(2, locals.Count);
        Assert.True(locals[0].IsCurrentWorktree);
        Assert.Equal("rtkelly13/ir", locals[1].Branch);
        Assert.Equal(155, locals[1].LinkedPrNumber);
        Assert.Equal("codex", locals[1].Agent?.AgentType);
        Assert.Equal("rp1", Assert.Single(remote.Repos).Id);
        Assert.Equal("main", Assert.Single(remote.Worktrees).Branch);
        Assert.Equal(2, remote.Agents.Count);
    }

    [Fact]
    public async Task ApplyAsync_pushes_creates_remote_and_removes_local_only_when_clean_and_requested()
    {
        var cleanPath = _temp.Folder("clean-wt");
        var dirtyPath = _temp.Folder("dirty-wt");
        var proc = new FakeProc()
            .AnswerIn(cleanPath, new Ran(0, string.Empty, string.Empty), "git", "status")
            .AnswerIn(cleanPath, new Ran(0, "1\n", string.Empty), "git", "rev-list")
            .AnswerIn(cleanPath, new Ran(1, string.Empty, string.Empty), "git", "show-ref")
            .AnswerIn(cleanPath, new Ran(0, string.Empty, string.Empty), "git", "push")
            .AnswerIn(dirtyPath, new Ran(0, " M file.cs\n", string.Empty), "git", "status")
            .AnswerIn(dirtyPath, new Ran(0, "0\n", string.Empty), "git", "rev-list")
            .AnswerIn(dirtyPath, new Ran(0, string.Empty, string.Empty), "git", "show-ref");

        var bridge = new FakeSessionBridge();
        var offload = new SessionOffload(bridge, new Git(proc, _temp.Path));
        SessionDecision[] plan =
        [
            new(Session(displayName: "clean-one", path: cleanPath, unpushed: 1, hasRemoteBranch: false), SessionTriage.PushThenMove, "push", "100.66.13.122", "repo-pm", "codex", "Resume work"),
            new(Session(displayName: "dirty-now", path: dirtyPath), SessionTriage.Move, "ready", "100.66.13.122", "repo-pm", "codex", "Resume work"),
        ];

        var applied = await offload.ApplyAsync(plan, removeLocal: true, Token);

        Assert.Equal("moved-and-removed", applied[0].Outcome);
        Assert.Equal("remote::clean-one", applied[0].RemoteWorktreeId);
        Assert.Equal(["clean-one"], bridge.CreatedNames);
        Assert.Equal([$"id::{cleanPath}"], bridge.RemovedLocalIds);

        Assert.Equal("skipped", applied[1].Outcome);
        Assert.Contains("became dirty", applied[1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Judge_and_Apply_fail_closed_when_git_inspection_fails_or_path_vanishes()
    {
        var missingPath = Path.Join(_temp.Path, "gone-wt");
        var statusFailPath = _temp.Folder("status-fail");
        var revFailPath = _temp.Folder("rev-fail");
        var proc = new FakeProc()
            .AnswerIn(statusFailPath, new Ran(128, string.Empty, "not a git repo"), "git", "status")
            .AnswerIn(statusFailPath, new Ran(0, string.Empty, string.Empty), "git", "show-ref")
            .AnswerIn(statusFailPath, new Ran(0, "0\n", string.Empty), "git", "rev-list")
            .AnswerIn(revFailPath, new Ran(0, string.Empty, string.Empty), "git", "status")
            .AnswerIn(revFailPath, new Ran(0, string.Empty, string.Empty), "git", "show-ref")
            .AnswerIn(revFailPath, new Ran(128, string.Empty, "bad rev"), "git", "rev-list");

        Assert.StartsWith("git-status-failed", SessionTriage.Judge(Session(dirtyFiles: null), Target(), new SessionTriagePolicy()).Reason, StringComparison.Ordinal);
        Assert.StartsWith("git-rev-list-failed", SessionTriage.Judge(Session(dirtyFiles: 0, unpushed: null, hasRemoteBranch: true), Target(), new SessionTriagePolicy()).Reason, StringComparison.Ordinal);

        var bridge = new FakeSessionBridge();
        var offload = new SessionOffload(bridge, new Git(proc, _temp.Path));
        SessionDecision[] plan =
        [
            new(Session(displayName: "gone", path: missingPath), SessionTriage.Move, "ready", "100.66.13.122", "repo-pm", "codex", "p"),
            new(Session(displayName: "bad-status", path: statusFailPath), SessionTriage.Move, "ready", "100.66.13.122", "repo-pm", "codex", "p"),
            new(Session(displayName: "bad-rev", path: revFailPath), SessionTriage.Move, "ready", "100.66.13.122", "repo-pm", "codex", "p"),
        ];

        var applied = await offload.ApplyAsync(plan, removeLocal: true, Token);

        Assert.Equal("skipped", applied[0].Outcome);
        Assert.Equal("failed", applied[1].Outcome);
        Assert.Contains("git status failed", applied[1].Detail, StringComparison.Ordinal);
        Assert.Equal("failed", applied[2].Outcome);
        Assert.Contains("git rev-list failed", applied[2].Detail, StringComparison.Ordinal);
        Assert.Empty(bridge.CreatedNames);
        Assert.Empty(bridge.RemovedLocalIds);
    }

    [Fact]
    public async Task EnrichGitStateAsync_counts_commits_ahead_of_destination_origin_branch()
    {
        var wtPath = _temp.Folder("behind-origin");
        var proc = new FakeProc()
            .AnswerIn(wtPath, new Ran(0, string.Empty, string.Empty), "git", "status")
            .AnswerIn(wtPath, new Ran(0, string.Empty, string.Empty), "git", "show-ref", "--verify", "--quiet", "refs/remotes/origin/rtkelly13/feat")
            .AnswerIn(wtPath, new Ran(0, "3\n", string.Empty), "git", "rev-list", "--count", "refs/remotes/origin/rtkelly13/feat..HEAD");

        var offload = new SessionOffload(new FakeSessionBridge(), new Git(proc, _temp.Path));
        LocalSessionSnapshot[] input =
        [
            Session(repo: "Proofmark", branch: "rtkelly13/feat", path: wtPath, dirtyFiles: null, unpushed: null, hasRemoteBranch: false),
            Session(repo: "rig", branch: "rtkelly13/skip-me", path: wtPath),
        ];

        var enriched = await offload.EnrichGitStateAsync(input, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Proofmark" }, new SessionTriagePolicy(), Token);

        var only = Assert.Single(enriched);
        Assert.True(only.HasRemoteBranch);
        Assert.Equal(3, only.UnpushedCommits);
        Assert.Equal(SessionTriage.PushThenMove, SessionTriage.Judge(only, Target(), new SessionTriagePolicy()).Verdict);
    }

    [Fact]
    public async Task ApplyAsync_reports_push_create_working_and_remove_local_outcomes()
    {
        var pushFail = _temp.Folder("push-fail");
        var createFail = _temp.Folder("create-fail");
        var workingPath = _temp.Folder("working-wt");
        var removeFail = _temp.Folder("remove-fail");
        var proc = new FakeProc();
        foreach (var path in new[] { pushFail, createFail, workingPath, removeFail })
        {
            _ = proc
                .AnswerIn(path, new Ran(0, string.Empty, string.Empty), "git", "status")
                .AnswerIn(path, new Ran(0, string.Empty, string.Empty), "git", "show-ref")
                .AnswerIn(path, new Ran(0, "0\n", string.Empty), "git", "rev-list");
        }

        _ = proc.AnswerIn(pushFail, new Ran(1, string.Empty, "rejected"), "git", "push");

        var bridge = new FakeSessionBridge { FailCreateFor = "create-fail", FailRemoveFor = $"id::{removeFail}" };
        var offload = new SessionOffload(bridge, new Git(proc, _temp.Path));
        SessionDecision[] plan =
        [
            new(Session(displayName: "push-fail", path: pushFail, unpushed: 1), SessionTriage.PushThenMove, "push", "100.66.13.122", "repo-pm", "codex", "p"),
            new(Session(displayName: "create-fail", path: createFail), SessionTriage.Move, "ready", "100.66.13.122", "repo-pm", "codex", "p"),
            new(Session(displayName: "working-wt", path: workingPath, status: "working"), SessionTriage.Move, "ready", "100.66.13.122", "repo-pm", "codex", "p"),
            new(Session(displayName: "remove-fail", path: removeFail), SessionTriage.Move, "ready", "100.66.13.122", "repo-pm", "codex", "p"),
            new(Session(displayName: "kept-item", path: workingPath), SessionTriage.Keep, "dirty"),
        ];

        var applied = await offload.ApplyAsync(plan, removeLocal: true, Token);

        Assert.Equal("failed", applied[0].Outcome);
        Assert.Contains("git push failed", applied[0].Detail, StringComparison.Ordinal);
        Assert.Equal("failed", applied[1].Outcome);
        Assert.Equal("moved", applied[2].Outcome);
        Assert.Contains("working", applied[2].Detail, StringComparison.Ordinal);
        Assert.Equal("moved", applied[3].Outcome);
        Assert.Contains("local removal failed", applied[3].Detail, StringComparison.Ordinal);
        Assert.Null(applied[4].Outcome);
    }

    [Fact]
    public async Task OrcaSessionCli_creates_removes_resolves_executable_and_rejects_bad_json()
    {
        Assert.Equal("/custom/orca", OrcaSessionCli.ResolveExecutable(k => k == "ORCA_CLI_COMMAND" ? "/custom/orca" : null));

        var proc = new FakeProc()
            .Answer(new Ran(0, """{"ok": true, "result": {"worktree": {"id": "r1::/remote/wt"}, "launch": {"outcome": {"handle": "term_1"}}}}""", string.Empty), "orca", "worktree", "create")
            .Answer(new Ran(0, """{"ok": true, "result": {"removed": true}}""", string.Empty), "orca", "worktree", "rm");
        var cli = new OrcaSessionCli(proc, "orca");

        var created = await cli.CreateRemoteWorktreeAsync("100.66.13.122", "r1", "wt", "feat", "origin/feat", 42, "codex", "Go", Token);
        Assert.Equal("r1::/remote/wt", created.WorktreeId);
        Assert.Equal("term_1", created.AgentHandle);
        Assert.True(await cli.RemoveLocalWorktreeAsync("r1::/local/wt", Token));

        var badJson = new OrcaSessionCli(new FakeProc().Answer(new Ran(0, "{bad", string.Empty), "orca"), "orca");
        _ = await Assert.ThrowsAsync<Rig.Core.Orca.OrcaUnavailableException>(() => badJson.ListEnvironmentsAsync(Token));

        var notOk = new OrcaSessionCli(new FakeProc().Answer(new Ran(1, """{"ok": false, "error": {"message": "offline"}}""", string.Empty), "orca"), "orca");
        _ = await Assert.ThrowsAsync<Rig.Core.Orca.OrcaUnavailableException>(() => notOk.ListEnvironmentsAsync(Token));

        var empty = new OrcaSessionCli(new FakeProc().Answer(new Ran(1, string.Empty, "boom"), "orca"), "orca");
        _ = await Assert.ThrowsAsync<Rig.Core.Orca.OrcaUnavailableException>(() => empty.ListEnvironmentsAsync(Token));
    }

    [Fact]
    public async Task VerdictRank_ShortBranch_Judge_Enrich_and_Apply_cover_remaining_edge_cases()
    {
        Assert.Equal([0, 1, 2, 3, 4, 5],
            new[] { SessionTriage.Move, SessionTriage.PushThenMove, SessionTriage.AlreadyRemote, SessionTriage.Remove, SessionTriage.Keep, "unknown" }
                .Select(SessionTriage.VerdictRank).ToArray());
        Assert.Equal(string.Empty, SessionTriage.ShortBranch(null));
        Assert.Equal(string.Empty, SessionTriage.ShortBranch("   "));
        Assert.Equal("feat/a", SessionTriage.ShortBranch("refs/heads/feat/a"));
        Assert.Equal("feat/b", SessionTriage.ShortBranch("feat/b"));

        Assert.Equal("archived", SessionTriage.Judge(Session(isArchived: true), Target(), new SessionTriagePolicy()).Reason);
        var missingDecision = SessionTriage.Judge(Session(pathExists: false), Target(), new SessionTriagePolicy());
        Assert.Equal(SessionTriage.Remove, missingDecision.Verdict);
        Assert.Contains("missing", missingDecision.Reason, StringComparison.Ordinal);
        Assert.True((missingDecision with { Outcome = "failed" }).Failed);
        Assert.False((missingDecision with { Outcome = "moved" }).Failed);

        var wtPath = _temp.Folder("apply-keep-local");
        var wtNoHandle = _temp.Folder("apply-no-handle");
        var proc = new FakeProc();
        foreach (var path in new[] { wtPath, wtNoHandle })
        {
            _ = proc
                .AnswerIn(path, new Ran(0, string.Empty, string.Empty), "git", "status")
                .AnswerIn(path, new Ran(0, string.Empty, string.Empty), "git", "show-ref")
                .AnswerIn(path, new Ran(0, "0\n", string.Empty), "git", "rev-list");
        }

        var offload = new SessionOffload(new FakeSessionBridge { ReturnNullHandleFor = "no-handle", RemoveReturnsFalseFor = $"id::{wtNoHandle}" }, new Git(proc, _temp.Path));
        LocalSessionSnapshot[] raw =
        [
            Session(displayName: "main", isMain: true, path: wtPath, dirtyFiles: null),
            Session(displayName: "arch", isArchived: true, path: wtPath, dirtyFiles: null),
            Session(displayName: "gone", pathExists: false, path: Path.Join(_temp.Path, "nope"), dirtyFiles: null),
            Session(displayName: "idle", unread: false, prNumber: null, prState: null, liveTerminals: 0, path: wtPath, dirtyFiles: null) with { Agent = null },
            Session(displayName: "closed-pr", unread: false, prNumber: 9, prState: "closed", path: wtPath, dirtyFiles: null) with { Agent = null },
        ];

        var enriched = await offload.EnrichGitStateAsync(raw, repoFilter: null, new SessionTriagePolicy(), Token);
        Assert.Equal(5, enriched.Count);
        Assert.Null(enriched[0].DirtyFiles);
        Assert.Null(enriched[3].DirtyFiles);
        Assert.Equal(0, enriched[4].DirtyFiles);

        SessionDecision[] plan =
        [
            new(Session(displayName: "keep-local", path: wtPath), SessionTriage.Move, "ready", "100.66.13.122", "repo-pm", "codex", "p"),
            new(Session(displayName: "no-handle", path: wtNoHandle), SessionTriage.Move, "ready", "100.66.13.122", "repo-pm", "codex", "p"),
        ];

        var keptLocal = await offload.ApplyAsync(plan, removeLocal: false, Token);
        Assert.Equal("moved", keptLocal[0].Outcome);
        Assert.Contains("agent ", keptLocal[0].Detail, StringComparison.Ordinal);
        Assert.Equal("worktree created", keptLocal[1].Detail);

        var removing = await offload.ApplyAsync([plan[1]], removeLocal: true, Token);
        Assert.Equal("moved", removing[0].Outcome);
        Assert.Contains("in progress", removing[0].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void OrcaSessionCli_parses_edge_cases_and_resolves_default_executable()
    {
        var resolved = OrcaSessionCli.ResolveExecutable(_ => null);
        Assert.False(string.IsNullOrWhiteSpace(resolved));

        var psJson = JsonNode.Parse("""
        {
          "ok": true,
          "result": {
            "truncated": false,
            "totalCount": 3,
            "worktrees": [
              { "workspaceKind": "folder", "worktreeId": "f1", "repo": "notes", "path": "/tmp/notes" },
              {
                "workspaceKind": "git",
                "worktreeId": "g1",
                "repo": "Proofmark",
                "displayName": "multi-agent",
                "path": "",
                "branch": "refs/heads/feat/x",
                "agents": [
                  { "agentType": "codex", "state": "done", "taskTitle": "Old" },
                  { "agentType": "claude", "state": "working", "displayName": "Live", "lastAssistantMessage": "Working" }
                ]
              },
              {
                "workspaceKind": "git",
                "worktreeId": "g2",
                "repo": "Proofmark",
                "displayName": "bad-agents",
                "path": "",
                "agents": [ "not-an-object" ]
              }
            ]
          }
        }
        """)!.AsObject();

        var (_, _, sessions) = OrcaSessionCli.ParseLocalSessions(psJson, string.Empty);
        Assert.Equal(2, sessions.Count);
        Assert.Equal("claude", sessions[0].Agent?.AgentType);
        Assert.Equal("Live", sessions[0].Agent?.Title);
        Assert.Null(sessions[1].Agent);

        var missingResult = JsonNode.Parse("""{"ok": true}""")!.AsObject();
        _ = Assert.Throws<Rig.Core.Orca.OrcaUnavailableException>(() => OrcaSessionCli.ParseEnvironments(missingResult));
    }

    private static string JsonEscape(string path) => JsonValue.Create(path)!.ToJsonString().Trim('"');

    private sealed class FakeSessionBridge : IOrcaSessionBridge
    {
        public List<string> CreatedNames { get; } = [];
        public List<string> RemovedLocalIds { get; } = [];
        public string? FailCreateFor { get; init; }
        public string? FailRemoveFor { get; init; }
        public string? ReturnNullHandleFor { get; init; }
        public string? RemoveReturnsFalseFor { get; init; }

        public Task<IReadOnlyList<PairedEnvironment>> ListEnvironmentsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PairedEnvironment>>([]);

        public Task<IReadOnlyList<LocalSessionSnapshot>> ListLocalSessionsAsync(string workingDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LocalSessionSnapshot>>([]);

        public Task<TargetHostState> ReadTargetHostAsync(string environment, CancellationToken cancellationToken = default) =>
            Task.FromResult(Target(environment));

        public Task<RemoteWorktreeCreated> CreateRemoteWorktreeAsync(
            string environment, string repoId, string name, string branch, string baseBranch, int? prNumber, string? agent, string? prompt, CancellationToken cancellationToken = default)
        {
            if (name == FailCreateFor)
            {
                throw new Rig.Core.Orca.OrcaUnavailableException("remote failed");
            }

            CreatedNames.Add(name);
            return Task.FromResult(new RemoteWorktreeCreated($"remote::{name}", name == ReturnNullHandleFor ? null : "orca_session_id:abc"));
        }

        public Task<bool> RemoveLocalWorktreeAsync(string worktreeId, CancellationToken cancellationToken = default)
        {
            if (worktreeId == FailRemoveFor)
            {
                throw new Rig.Core.Orca.OrcaUnavailableException("nested worktree");
            }

            RemovedLocalIds.Add(worktreeId);
            return Task.FromResult(worktreeId != RemoveReturnsFalseFor);
        }
    }
}
