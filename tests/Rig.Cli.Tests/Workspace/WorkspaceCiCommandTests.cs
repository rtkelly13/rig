using System.CommandLine;
using Rig.Cli.Workspace;
using Rig.Core.Processes;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;
using Rig.Core.Workspace;

namespace Rig.Cli.Tests.Workspace;

/// <summary><c>rig workspace ci</c> over a temp registry and a fake <c>gh api</c>.</summary>
public sealed class WorkspaceCiCommandTests : IDisposable
{
    private readonly TempDir _root = new();
    private readonly Dictionary<string, string[]> _downloads = [];
    private readonly FakeProc _proc;

    public WorkspaceCiCommandTests()
    {
        _proc = new FakeProc { BeforeRun = Unpack };
        File.WriteAllText(_root.File(Path.Join("rig", "config", ManagedProjects.FileName)), """
            {"projects": [
              {"name": "app", "repo": "git@github.com:o/app.git"},
              {"name": "tool", "repo": "https://github.com/labs/tool"},
              {"name": "scratch", "repo": "local/scratch"}
            ]}
            """);
    }

    public void Dispose() => _root.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<(int Code, string Out)> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var http = new HttpClient();
        var command = new WorkspaceCommand(
            new WorkspaceHost(
                Path.Join(_root.Path, "personal"),
                Path.Join(_root.Path, "rig", "config", "estate-scopes.json"),
                Path.Join(_root.Path, "home"),
                Path.Join(_root.Path, "rig", "config", ManagedProjects.FileName),
                Path.Join(_root.Path, "home", ".workspace", "config.json")),
            _proc,
            TimeProvider.System,
            output,
            http);
        var code = await new RootCommand { command.Build() }.Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = output }, Token);
        return (code, output.ToString().ReplaceLineEndings("\n"));
    }

    private FakeProc Gh(string route, string json) => _proc.Answer(new Ran(0, json, string.Empty), "gh", "api", route);

    [Fact]
    public async Task Each_run_is_a_row_and_the_billable_minutes_are_totalled()
    {
        _ = Gh("repos/o/app/actions/runs?per_page=10", """
            {"workflow_runs": [{"id": 7, "name": "CI", "event": "pull_request", "head_branch": "a-very-long-branch-name-indeed",
              "conclusion": "success", "run_started_at": "2026-10-10T12:00:00Z", "updated_at": "2026-10-10T12:03:05Z"}]}
            """);
        _ = Gh("repos/o/app/actions/runs/7/jobs", """
            {"jobs": [{"id": 1, "name": "test-windows", "started_at": "2026-10-10T12:00:00Z", "completed_at": "2026-10-10T12:01:30Z"}]}
            """);

        var (code, output) = await RunAsync("workspace", "ci", "audit");

        Assert.Equal(0, code);
        Assert.Equal(
            """
            Estate CI Utilisation Audit
            Repository  Workflow  Event / Branch                     Conclusion  Wall Time  Billable Equiv.
            app         CI        pull_request (a-very-long-branch)  success         3m 5s            3m 0s

            Total Evaluated: 1 runs | Total Billable Minutes Equivalent: 3.0m


            """,
            output);
    }

    [Fact]
    public async Task Repo_and_limit_narrow_the_audit_and_a_local_project_is_skipped()
    {
        var (code, output) = await RunAsync("workspace", "ci", "audit", "-r", "LABS/TOOL", "-l", "3");

        Assert.Equal(0, code);
        Assert.Contains("Total Evaluated: 0 runs | Total Billable Minutes Equivalent: 0.0m", output, StringComparison.Ordinal);
        Assert.Equal(["gh", "api", "repos/labs/tool/actions/runs?per_page=3"], Assert.Single(_proc.Requests).Argv);
    }

    [Fact]
    public async Task Mutation_shows_each_area_s_newest_default_branch_result_worst_first()
    {
        _ = Gh("repos/o/app", """{"default_branch": "main"}""");
        _ = Gh("repos/o/app/actions/artifacts?name=mutation-report&per_page=100", """
            {"artifacts": [
              {"expired": false, "created_at": "2026-12-12T03:00:00Z", "workflow_run": {"id": 1, "head_branch": "main"}},
              {"expired": false, "created_at": "2026-12-19T03:00:00Z", "workflow_run": {"id": 2, "head_branch": "main"}},
              {"expired": false, "created_at": "2026-12-20T03:00:00Z", "workflow_run": {"id": 3, "head_branch": "a-pull-request"}},
              {"expired": true, "created_at": "2026-12-21T03:00:00Z", "workflow_run": {"id": 4, "head_branch": "main"}}]}
            """);
        _ = Gh("repos/labs/tool/actions/artifacts?name=mutation-report&per_page=100", """{"artifacts": []}""");
        _ = Download("1", ("core/text", "2000", "1500"), ("core/policy", "9000", "9000"));
        _ = Download("2", ("core/policy", "1234", "234"));

        var (code, output) = await RunAsync("workspace", "ci", "mutation");

        Assert.Equal(0, code);
        Assert.Equal(
            """
            Mutants No Test Notices
            Repository  Area         Undetected  Not Reached  Reached, Unchecked  Measured    Run
            app         core/text         20.0%        15.0%                5.0%  2026-12-12    1
            app         core/policy       12.3%         2.3%               10.0%  2026-12-19    2

            No mutation reports: tool

            """,
            output);
        Assert.Equal(["2", "1"], _proc.Requests.Where(r => r.Argv[1] == "run").Select(r => r.Argv[3]));
    }

    [Theory]
    [InlineData("""{"scope": "app/core/policy", "methodology": "another-v2", "metrics": {}}""")]
    [InlineData("not json")]
    public async Task Mutation_says_when_a_report_cannot_be_read(string payload)
    {
        _ = Gh("repos/o/app", """{"default_branch": "main"}""");
        _ = Gh("repos/o/app/actions/artifacts?name=mutation-report&per_page=100", """
            {"artifacts": [{"expired": false, "created_at": "2026-12-12T03:00:00Z", "workflow_run": {"id": 1, "head_branch": "main"}}]}
            """);
        _downloads["1"] = [payload];

        var (code, output) = await RunAsync("workspace", "ci", "mutation", "--repo", "app");

        Assert.Equal((1, "Error: app: run 1 has a report this version of rig cannot read\n"), (code, output));
    }

    [Fact]
    public async Task Mutation_reports_a_failed_read_rather_than_calling_the_repo_unmeasured()
    {
        _ = _proc.Answer(new Ran(1, string.Empty, "gh: HTTP 403\n"), "gh", "api");

        var (code, output) = await RunAsync("workspace", "ci", "mutation", "--repo", "app");

        Assert.Equal((1, "Error: app: gh: HTTP 403\n"), (code, output));
    }

    [Fact]
    public async Task Mutation_reports_a_failed_download()
    {
        _ = Gh("repos/o/app", """{"default_branch": "main"}""");
        _ = Gh("repos/o/app/actions/artifacts?name=mutation-report&per_page=100", """
            {"artifacts": [{"expired": false, "created_at": "2026-12-12T03:00:00Z", "workflow_run": {"id": 1, "head_branch": "main"}}]}
            """);

        var (code, output) = await RunAsync("workspace", "ci", "mutation", "--repo", "app");

        Assert.Equal((1, "Error: app: run 1 could not be downloaded: no fake answer\n"), (code, output));
    }

    // `gh run download` unpacks these reports into the folder it is given.
    private FakeProc Download(string run, params (string Area, string Undetected, string NotReached)[] areas)
    {
        _downloads[run] = [.. areas.Select(area => $$$"""
            {"scope": "app/{{{area.Area}}}", "methodology": "stryker-mutation-v1", "metrics": {
              "undetected": {"value": "{{{area.Undetected}}}", "unit": "basis-points"}, "notReached": {"value": "{{{area.NotReached}}}", "unit": "basis-points"} }}
            """)];
        return _proc;
    }

    private void Unpack(ProcRequest request)
    {
        if (request.Argv is not ["gh", "run", "download", var run, .., var folder] || !_downloads.TryGetValue(run, out var payloads))
        {
            return;
        }

        foreach (var (at, payload) in payloads.Index())
        {
            File.WriteAllText(Path.Join(folder, $"payload-{at}.json"), payload);
        }

        _ = _proc.Answer(new Ran(0, string.Empty, string.Empty), "gh", "run", "download", run);
    }

    [Theory]
    [InlineData("audit")]
    [InlineData("mutation")]
    public async Task An_unknown_repo_fails(string command)
    {
        var (code, output) = await RunAsync("workspace", "ci", command, "--repo", "nope");

        Assert.Equal(1, code);
        Assert.Equal("Error: repository 'nope' not found in managed projects.\n", output);
        Assert.Empty(_proc.Requests);
    }
}
