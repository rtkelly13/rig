using System.CommandLine;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Rig.Cli.Workspace;
using Rig.Core.Orca;
using Rig.Core.Processes;
using Rig.Core.Roots;
using Rig.Core.Storage;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Orca;
using Rig.Core.Workspace;

namespace Rig.Cli.Tests.Workspace;

/// <summary>
/// <c>rig workspace orca</c> over a temp registry and policy, a fake <c>orca</c> CLI and a fake runtime socket. Nothing here
/// reaches a real Orca: the instance is always <c>--orca-data</c> under the temp root, and the environment is empty.
/// </summary>
public sealed class WorkspaceOrcaCommandTests : IDisposable
{
    private const string RepoList = """{"result": {"repos": [{"path": "/elsewhere/app", "displayName": "app", "badgeColor": "#737373"}]}}""";

    private readonly TempDir _root = new();
    private readonly FakeProc _proc = new();
    private readonly FakeOrca _orca = new();

    public WorkspaceOrcaCommandTests()
    {
        var config = Path.Join(_root.Path, "rig", "config");
        File.WriteAllText(_root.File(Path.Join("rig", "config", ManagedProjects.FileName)), """
            {"projects": [{"name": "app", "repo": "git@github.com:o/app.git"}]}
            """);
        File.WriteAllText(Path.Join(config, ManagedProjects.ArchivedFileName), """
            {"projects": [{"name": "old", "repo": "git@github.com:o/old.git"}]}
            """);
        File.WriteAllText(Path.Join(config, "orca.json"), """
            {"agent_permissions": {"default": "own", "agents": {"claude": "auto"}},
             "repos": {"app": {"color": "#6366f1"}, "old": {}, "fresh": {}}}
            """);
    }

    public void Dispose() => _root.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string OrcaData => Path.Join(_root.Path, "orca");

    private string DbPath => Path.Join(_root.Path, "rig.db");

    private void OrcaRunning() =>
        File.WriteAllText(_root.File(Path.Join("orca", OrcaLocations.RuntimeFile)), """
            {"authToken": "t", "transports": [{"kind": "unix", "endpoint": "/never/dialled.sock"}]}
            """);

    private FakeProc Repos(string json) => _proc.Answer(new Ran(0, json, string.Empty), "orca", "repo", "list");

    private Task<(int Code, string Out, string Err)> RunAsync(params string[] args) =>
        RunOnAsync(OrcaOs.Linux, args);

    private Task<(int Code, string Out, string Err)> RunOnAsync(OrcaOs os, params string[] args) =>
        RunOnOverAsync(os, null, args);

    private Task<(int Code, string Out, string Err)> RunOverAsync(string? overlayFolder, params string[] args) =>
        RunOnOverAsync(OrcaOs.Linux, overlayFolder, args);

    private async Task<(int Code, string Out, string Err)> RunOnOverAsync(OrcaOs os, string? overlayFolder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var http = new HttpClient();
        var locations = new OrcaLocations(_ => null, Path.Join(_root.Path, "home"), os);
        var command = new WorkspaceCommand(
            new WorkspaceHost(
                Path.Join(_root.Path, "personal"),
                Path.Join(_root.Path, "rig", "config", "estate-scopes.json"),
                Path.Join(_root.Path, "home"),
                Path.Join(_root.Path, "rig", "config", ManagedProjects.FileName),
                Path.Join(_root.Path, "home", ".workspace", "config.json"),
                DbPath,
                ConfigOverlay.Resolve(overlayFolder ?? string.Empty, Path.Join(_root.Path, "no-home"), _root.Path)),
            _proc,
            TimeProvider.System,
            output,
            http,
            new OrcaHost(locations, _orca, error));
        string[] full = [.. args, "--orca-data", OrcaData];
        var code = await new RootCommand { command.Build() }.Parse(full).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, Token);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Lost_tabs_reports_what_the_backup_had_and_the_live_state_lost()
    {
        var profile = Path.Join(OrcaData, "profiles", "local-default");
        var backup = SessionDb.Write(Path.Join(profile, "profile-state.db.backup.1.db"), """{"unifiedTabs": {"w::/w": [{"id": "a", "label": "build", "aiVaultTitle": {"agent": "claude", "sessionId": "s1"}}]}}""", 1);
        _ = SessionDb.Write(Path.Join(profile, OrcaProfile.LiveDb), """{"unifiedTabs": {}}""", 2);

        var (code, output, _) = await RunAsync("workspace", "orca", "lost-tabs", "--json", "--before", backup);
        var (missing, _, error) = await RunAsync("workspace", "orca", "lost-tabs", "--before", Path.Join(OrcaData, "nope.db"));

        Assert.Equal(0, code);
        var lost = Assert.Single(JsonNode.Parse(output)!["lost"]!.AsArray());
        Assert.Equal(("build", "s1"), ((string?)lost!["title"], (string?)lost["session_id"]));
        Assert.Equal(1, missing);
        Assert.Contains("nope.db", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sync_exits_3_when_Orca_is_not_running()
    {
        var (code, output, error) = await RunAsync("workspace", "orca", "sync");

        Assert.Equal((OrcaCommand.Unavailable, string.Empty), (code, output));
        Assert.Contains("Orca is not running", error, StringComparison.Ordinal);
        Assert.Empty(_orca.Methods);
    }

    [Fact]
    public async Task A_dry_run_plans_launch_lines_registration_and_a_retired_project_as_manual()
    {
        OrcaRunning();
        _ = Repos(RepoList);
        _ = _root.Folder(Path.Join("personal", "fresh"));

        var (code, output, _) = await RunAsync("workspace", "orca", "sync", "--json");

        Assert.Equal(0, code);
        var rows = JsonNode.Parse(output)!.AsArray().Select(row => row!.AsObject()).ToList();
        var launch = Assert.Single(rows, row => (string?)row["repo"] == "agent claude");
        Assert.Equal(("update", "launch args", false, "planned"), ((string?)launch["action"], (string?)launch["field"], (bool?)launch["applied"], (string?)launch["detail"]));
        Assert.Equal("manual", (string?)Assert.Single(rows, row => (string?)row["repo"] == "old")["action"]);
        Assert.Equal("register", (string?)Assert.Single(rows, row => (string?)row["repo"] == "fresh")["action"]);
        Assert.Contains(rows, row => (string?)row["repo"] == "app" && (string?)row["new_value"] == "#6366f1");
        Assert.Equal(["settings.get"], _orca.Methods);
        Assert.Equal(OrcaData, _proc.Requests[0].Environment[OrcaLocations.UserDataVariable]);
    }

    [Fact]
    public async Task Apply_sends_the_launch_lines_and_reports_them_applied()
    {
        OrcaRunning();
        _ = Repos(RepoList);

        var (code, output, _) = await RunAsync("workspace", "orca", "sync", "--apply", "--repo", "nothing-like-it");
        Assert.Equal((0, "All Orca repositories are in sync with policy.\n"), (code, output));

        (code, output, _) = await RunAsync("workspace", "orca", "sync", "--apply", "--repo", "app");
        Assert.Equal(0, code);
        Assert.Contains("APPLIED", output, StringComparison.Ordinal);
        Assert.Contains("repo.update", _orca.Methods);
        Assert.DoesNotContain("settings.update", _orca.Methods);

        (_, output, _) = await RunAsync("workspace", "orca", "sync", "--apply", "--json");
        var launch = JsonNode.Parse(output)!.AsArray().Single(row => (string?)row!["repo"] == "agent claude")!;
        Assert.True((bool?)launch["applied"]);
        Assert.Contains("settings.update", _orca.Methods);
    }

    [Fact]
    public async Task A_repo_list_that_fails_is_an_error_row_and_exit_1()
    {
        OrcaRunning();

        var (code, output, _) = await RunAsync("workspace", "orca", "sync");

        Assert.Equal(1, code);
        Assert.Contains("DRY-RUN (pass --apply to execute)", output, StringComparison.Ordinal);
        Assert.Contains("Orca repos could not be listed", output, StringComparison.Ordinal);
        Assert.Contains("(none)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_reports_each_finding_and_fails_on_any_failure()
    {
        _ = Repos(RepoList);

        var (code, output, _) = await RunAsync("workspace", "orca", "doctor", "--json");

        var rows = JsonNode.Parse(output)!.AsArray().Select(row => row!.AsObject()).ToList();
        Assert.Contains(rows, row => (string?)row["subject"] == "agents" && (string?)row["status"] == "skip");
        Assert.All(rows, row => Assert.Equal(["subject", "check", "status", "detail", "fix"], row.Select(pair => pair.Key)));
        Assert.Equal(rows.Any(row => (string?)row["status"] == "fail") ? 1 : 0, code);

        (_, output, _) = await RunAsync("workspace", "orca", "doctor");
        Assert.StartsWith("Orca vs orca.json\nSubject", output, StringComparison.Ordinal);
        Assert.Contains("fix: ", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_warns_when_a_local_base_branch_is_behind_its_remote()
    {
        var policy = _root.File("stale.json");
        await File.WriteAllTextAsync(policy, """{"repos": {"app": {"base_ref": "origin/main"}}}""", Token);
        _ = Repos("""{"result": {"repos": [{"path": "/elsewhere/app", "displayName": "app", "worktreeBaseRef": "origin/main"}]}}""");
        _ = _proc
            .AnswerIn("/elsewhere/app", new Ran(0, "main\torigin/main\t[ahead 0, behind 2]\n", string.Empty), "git", "for-each-ref");

        var (code, output, _) = await RunAsync("workspace", "orca", "doctor", "--json", "--config", policy);

        var row = Assert.Single(JsonNode.Parse(output)!.AsArray(), entry => (string?)entry!["check"] == "local base")!;
        Assert.Equal(("repo app", "warn", "main is 2 commits behind origin/main"), ((string?)row["subject"], (string?)row["status"], (string?)row["detail"]));
        Assert.Equal(0, code);
    }

    [Fact]
    public async Task An_explicit_policy_is_read_instead_of_the_checkouts()
    {
        var policy = _root.File("elsewhere.json");
        await File.WriteAllTextAsync(policy, """{"repos": {}}""", Token);
        _ = Repos("""{"result": {"repos": []}}""");

        var (code, output, _) = await RunAsync("workspace", "orca", "doctor", "--config", policy);

        Assert.Equal(0, code);
        Assert.StartsWith("Orca vs elsewhere.json", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Automations_exits_3_when_Orca_is_not_running_and_1_on_invalid_inputs()
    {
        var dir = WriteSampleAutomations();

        var (unavailable, _, unavailableErr) = await RunAsync("workspace", "orca", "automations", "--dir", dir);
        Assert.Equal(OrcaCommand.Unavailable, unavailable);
        Assert.Contains("Orca is not running", unavailableErr, StringComparison.Ordinal);

        var (badRole, _, badRoleErr) = await RunAsync("workspace", "orca", "automations", "--dir", dir, "--role", "robot");
        Assert.Equal(1, badRole);
        Assert.Contains("--role", badRoleErr, StringComparison.Ordinal);

        var (badOs, _, badOsErr) = await RunAsync("workspace", "orca", "automations", "--dir", dir, "--os", "freebsd");
        Assert.Equal(1, badOs);
        Assert.Contains("--os", badOsErr, StringComparison.Ordinal);

        var (missingDir, _, missingErr) = await RunAsync("workspace", "orca", "automations", "--dir", Path.Join(_root.Path, "nope"));
        Assert.Equal(1, missingDir);
        Assert.Contains("not found", missingErr, StringComparison.Ordinal);

        var badFile = Path.Join(dir, "broken.md");
        await File.WriteAllTextAsync(badFile, "not frontmatter", Token);
        var (badSpec, _, badSpecErr) = await RunAsync("workspace", "orca", "automations", "--dir", dir);
        Assert.Equal(1, badSpec);
        Assert.Contains("broken.md", badSpecErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Automations_plans_applies_filters_and_handles_remote_environment()
    {
        OrcaRunning();
        var dir = WriteSampleAutomations();
        LocalMachine.SetRole(DbPath, MachineRole.Personal, TimeProvider.System);
        _ = _proc.Answer(new Ran(0, """{"ok": true, "result": {"automations": []}}""", string.Empty), "orca", "automations", "list");
        _ = _proc.Answer(new Ran(0, """{"ok": true}""", string.Empty), "orca", "automations", "create");

        var (dryCode, dryOut, _) = await RunOnAsync(OrcaOs.MacOs, "workspace", "orca", "automations", "--dir", dir);
        Assert.Equal(0, dryCode);
        Assert.Contains("DRY-RUN", dryOut, StringComparison.Ordinal);
        Assert.Contains("Mac Job", dryOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Linux Job", dryOut, StringComparison.Ordinal);

        var (applyCode, applyOut, _) = await RunOnAsync(OrcaOs.MacOs, "workspace", "orca", "automations", "--dir", dir, "--apply", "--json");
        Assert.Equal(0, applyCode);
        var created = Assert.Single(JsonNode.Parse(applyOut)!.AsArray());
        Assert.Equal(("Mac Job", "create", true), ((string?)created!["repo"], (string?)created["action"], (bool?)created["applied"]));

        var (envCode, envOut, _) = await RunOnAsync(
            OrcaOs.MacOs,
            "workspace", "orca", "automations",
            "--dir", dir,
            "--environment", "100.66.13.122",
            "--role", "factory",
            "--os", "linux",
            "--root", "/home/ryank/Work/personal",
            "--name", "Linux Job",
            "--apply",
            "--json");
        Assert.Equal(0, envCode);
        var remoteRow = Assert.Single(JsonNode.Parse(envOut)!.AsArray());
        Assert.Equal("Linux Job", (string?)remoteRow!["repo"]);
        Assert.Contains(_proc.Requests, req => req.Argv.Contains("--environment") && req.Argv.Contains("path:/home/ryank/Work/personal/rig"));

        var (noneCode, noneOut, _) = await RunOnAsync(OrcaOs.MacOs, "workspace", "orca", "automations", "--dir", dir, "--name", "No Such Job");
        Assert.Equal((0, "All Orca automations are in sync.\n"), (noneCode, noneOut));

        var (tableApplyCode, tableApplyOut, _) = await RunOnAsync(
            OrcaOs.MacOs,
            "workspace", "orca", "automations",
            "--dir", dir,
            "--role", "personal",
            "--os", "macos",
            "--root", "relative-personal",
            "--apply");
        Assert.Equal(0, tableApplyCode);
        Assert.Contains("APPLIED", tableApplyOut, StringComparison.Ordinal);

        var (rootSlashCode, _, _) = await RunOnAsync(
            OrcaOs.MacOs,
            "workspace", "orca", "automations",
            "--dir", dir,
            "--environment", "100.66.13.122",
            "--role", "factory",
            "--os", "linux",
            "--root", "/",
            "--json");
        Assert.Equal(0, rootSlashCode);

        await File.WriteAllTextAsync(Path.Join(dir, "win-job.md"), """
            ---
            name: "Win Job"
            role: personal
            os: [windows]
            provider: antigravity
            schedule: "0 9 * * *"
            repo: personal/rig
            workspace_mode: existing
            ---
            Run Windows triage.
            """, Token);
        var (winRemoteCode, _, _) = await RunOnAsync(
            OrcaOs.MacOs,
            "workspace", "orca", "automations",
            "--dir", dir,
            "--environment", "win-box",
            "--role", "personal",
            "--os", "windows",
            "--root", "C:/code/personal",
            "--apply",
            "--json");
        Assert.Equal(0, winRemoteCode);
        Assert.Contains(_proc.Requests, req => req.Argv.Contains("--environment") && req.Argv.Contains("win-box") && req.Argv.Contains("path:C:/code/personal/rig"));

        _ = WriteSampleAutomations(Path.Join(_root.Path, "rig", "config", "automations"));
        var (defaultDirCode, defaultDirOut, _) = await RunOnAsync(OrcaOs.MacOs, "workspace", "orca", "automations", "--json");
        Assert.Equal(0, defaultDirCode);
        Assert.Contains("Mac Job", defaultDirOut, StringComparison.Ordinal);

        _ = _proc.Answer(new Ran(1, string.Empty, "boom"), "orca", "automations", "list");
        var (listFailCode, listFailOut, _) = await RunOnAsync(OrcaOs.MacOs, "workspace", "orca", "automations");
        Assert.Equal(1, listFailCode);
        Assert.Contains("could not be listed", listFailOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sync_includes_automations_beside_orca_json_unless_filtered_to_one_repo()
    {
        OrcaRunning();
        _ = _root.Folder(Path.Join("personal", "fresh"));
        _ = WriteSampleAutomations(Path.Join(_root.Path, "rig", "config", "automations"));
        LocalMachine.SetRole(DbPath, MachineRole.Personal, TimeProvider.System);
        _ = Repos(RepoList);
        _ = _proc.Answer(new Ran(0, """{"ok": true, "result": {"automations": []}}""", string.Empty), "orca", "automations", "list");

        var (code, output, _) = await RunOnAsync(OrcaOs.MacOs, "workspace", "orca", "sync", "--json");
        Assert.Equal(0, code);
        var rows = JsonNode.Parse(output)!.AsArray().Select(row => row!.AsObject()).ToList();
        Assert.Contains(rows, row => (string?)row["repo"] == "Mac Job" && (string?)row["action"] == "create");

        var (repoOnlyCode, repoOnlyOut, _) = await RunOnAsync(OrcaOs.MacOs, "workspace", "orca", "sync", "--repo", "app", "--json");
        Assert.Equal(0, repoOnlyCode);
        var repoRows = JsonNode.Parse(repoOnlyOut)!.AsArray().Select(row => row!.AsObject()).ToList();
        Assert.DoesNotContain(repoRows, row => (string?)row["repo"] == "Mac Job");

        await File.WriteAllTextAsync(Path.Join(_root.Path, "rig", "config", "automations", "bad.md"), "invalid", Token);
        var (badCode, badOut, _) = await RunOnAsync(OrcaOs.MacOs, "workspace", "orca", "sync", "--json");
        Assert.Equal(1, badCode);
        Assert.Contains("bad.md", badOut, StringComparison.Ordinal);
    }

    private string WriteSampleAutomations(string? targetDir = null)
    {
        var dir = targetDir ?? Path.Join(_root.Path, "automations");
        _ = Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Join(dir, "mac-job.md"), """
            ---
            name: "Mac Job"
            role: personal
            os: [macos]
            provider: antigravity
            schedule: "0 9 * * *"
            repo: personal/rig
            workspace_mode: existing
            ---
            Run Mac triage.
            """);
        File.WriteAllText(Path.Join(dir, "linux-job.md"), """
            ---
            name: "Linux Job"
            role: factory
            os: [linux]
            provider: antigravity
            schedule: "0 2 * * *"
            repo: personal/rig
            workspace_mode: existing
            ---
            Run Linux exploration.
            """);
        return dir;
    }

    /// <summary>A running Orca's runtime: answers <c>settings.get</c>, <c>settings.update</c> and <c>repo.update</c> from its own state.</summary>
    private sealed class FakeOrca : IOrcaExchange
    {
        private JsonObject _launch = new() { ["claude"] = string.Empty };

        public List<string> Methods { get; } = [];

        public async IAsyncEnumerable<string> ExchangeAsync(OrcaTransport transport, string request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            var frame = JsonNode.Parse(request)!.AsObject();
            var method = (string)frame["method"]!;
            Methods.Add(method);
            if (method == "settings.update")
            {
                _launch = frame["params"]!["agentDefaultArgs"]!.DeepClone().AsObject();
            }

            JsonNode result = method == "repo.update" ? new JsonObject() : new JsonObject { ["settings"] = new JsonObject { ["agentDefaultArgs"] = _launch.DeepClone() } };
            yield return new JsonObject { ["id"] = frame["id"]!.DeepClone(), ["ok"] = true, ["result"] = result }.ToJsonString();
        }
    }

    [Fact]
    public async Task Sync_changes_nothing_when_the_project_list_cannot_be_read()
    {
        OrcaRunning();
        _ = Repos(RepoList);
        var own = _root.Folder("own");
        await File.WriteAllTextAsync(Path.Join(own, ManagedProjects.FileName), """{"projects": 7}""", Token);

        var (code, _, error) = await RunOverAsync(own, "workspace", "orca", "sync", "--apply");

        Assert.NotEqual(0, code);
        Assert.Contains("$.projects: expected a list", error, StringComparison.Ordinal);
        Assert.Equal(["settings.get"], _orca.Methods);
        Assert.DoesNotContain(_proc.Requests, request => !request.Argv.SequenceEqual(["orca", "repo", "list", "--json"]));
    }
}
