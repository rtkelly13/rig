using System.Text.Json.Nodes;
using Rig.Cli.ReviewQueue;
using Rig.Core.Chrome;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;
using Rig.Core.Text;

namespace Rig.Cli.Tests.ReviewQueue;

public sealed class TabTriageCommandTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FakeQueueSource _source = new();
    private readonly FakeChromeTabActions _actions = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));
    private readonly StringWriter _output = new() { NewLine = "\n" };
    private readonly StringWriter _error = new() { NewLine = "\n" };
    private readonly List<ChromeWindow> _windows = [];

    public TabTriageCommandTests()
    {
        _windows.Add(new ChromeWindow(
            Handle: 1000,
            Title: "Chrome",
            ProfileDir: "Profile 4",
            ProfileName: "Work",
            AgeRank: 1,
            Minimized: false,
            DesktopNumber: 1,
            Tabs:
            [
                new ChromeTab(new RuntimeId([42, 1000, 1]), 1000, 0, "New Tab", "New Tab", Selected: false, Pinned: false, Loaded: true, Audible: false)
                {
                    MemoryMb = 25,
                    Url = new Uri("chrome://newtab/"),
                },
                new ChromeTab(new RuntimeId([42, 1000, 2]), 1000, 1, "Distributed Consensus Guide", "Distributed Consensus Guide", Selected: false, Pinned: false, Loaded: true, Audible: false)
                {
                    MemoryMb = 140,
                    Url = new Uri("https://martinfowler.com/articles/patterns-of-distributed-systems/"),
                },
            ]));
    }

    public void Dispose()
    {
        _output.Dispose();
        _error.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task Tabs_refresh_vault_and_list_work_end_to_end()
    {
        Assert.Equal(0, await Run("triage", "tabs", "refresh", "--no-github"));
        Assert.Contains("Triaged 2 open tabs", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 easy to close", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 vault candidates", _output.ToString(), StringComparison.Ordinal);

        var exportPath = Path.Join(_temp.Path, "vault-export.tsv");
        Assert.Equal(0, await Run("triage", "tabs", "vault", "--no-refresh", "--export", exportPath, "--json"));
        var json = JsonNode.Parse(_output.ToString())!;
        Assert.Equal(1, (int?)json["count"]);
        Assert.Equal(1, (int?)json["ledger_rows"]);
        Assert.True(File.Exists(exportPath));

        Assert.Equal(0, await Run("triage", "tabs", "list", "--bucket", "vault", "--json"));
        var list = JsonNode.Parse(_output.ToString())!;
        Assert.Single(list["tabs"]!.AsArray());
    }

    [Fact]
    public async Task Tabs_subcommand_validation_and_errors_return_expected_exit_codes()
    {
        Assert.Equal(2, await Run("triage", "tabs"));
        Assert.Contains("Required command was not provided", _error.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, await Run("triage", "tabs", "plan", "--idle-minutes", "-5"));
        Assert.Contains("--idle-minutes must be 0 or greater", _error.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, await Run("triage", "tabs", "apply", Path.Join(_temp.Path, "does-not-exist.json")));
        Assert.Contains("Plan file not found", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tabs_plan_and_apply_round_trip_through_file_and_jq_ndjson_stdin()
    {
        var planPath = Path.Join(_temp.Path, "plan.json");
        Assert.Equal(0, await Run("triage", "tabs", "plan", "--no-github", "--output", planPath, "--json"));
        Assert.True(File.Exists(planPath));
        var emitted = JsonNode.Parse(_output.ToString())!;
        Assert.Equal(1, (int?)emitted["schema_version"]);
        Assert.Equal(2, emitted["actions"]!.AsArray().Count);

        // Apply dry-run from file touches nothing.
        Assert.Equal(0, await Run("triage", "tabs", "apply", planPath, "--dry-run", "--json"));
        var dry = JsonNode.Parse(_output.ToString())!;
        Assert.True((bool)dry["dry_run"]!);
        Assert.Equal(1, (int?)dry["closed"]);
        Assert.Empty(_actions.Closed);

        // Pipe jq-style NDJSON directly into `rig triage tabs apply` (default stdin, no `-` needed).
        var ndjsonStream = """
            {"url":"chrome://newtab/","action":"close"}
            {"url":"https://martinfowler.com/articles/patterns-of-distributed-systems/","action":"vault_queue_and_close","suggested_folder":"Resources/Engineering/Distributed-Systems/","note":"Core distributed systems reference"}
            """;
        var exportPath = Path.Join(_temp.Path, "applied-ledger.tsv");
        Assert.Equal(0, await RunWithStdin(ndjsonStream, "triage", "tabs", "apply", "--export", exportPath, "--json"));
        var applied = JsonNode.Parse(_output.ToString())!;
        Assert.Equal(2, (int?)applied["closed"]);
        Assert.Equal(1, (int?)applied["vault_queued"]);
        Assert.Equal(2, _actions.Closed.Count);
        Assert.True(File.Exists(exportPath));
        var tsv = await File.ReadAllTextAsync(exportPath, TestContext.Current.CancellationToken);
        Assert.Contains("Resources/Engineering/Distributed-Systems/", tsv, StringComparison.Ordinal);
    }

    private Task<int> Run(params string[] args) => RunWithStdin(null, args);

    private async Task<int> RunWithStdin(string? stdin, params string[] args)
    {
        _output.GetStringBuilder().Clear();
        _error.GetStringBuilder().Clear();
        using var inputReader = stdin is null ? null : new StringReader(stdin);
        var session = new ChromeSession(
            () => _windows,
            _actions,
            new FakeChromeGroupActions(),
            new FakeChromeSavedGroupActions(),
            new NoChromeDesktops(),
            () => 1000,
            new FakePresence(),
            static (_, _) => new Dictionary<string, string>());
        var tabHost = new TabTriageHost(
            () => session,
            null,
            _ => TabVaultContext.Empty,
            static (_, _) => new Dictionary<string, ChromeVisit>(),
            static _ => new Dictionary<string, string>(),
            Path.Join(_temp.Path, "temp", "triage", "chrome-vault-candidates.tsv"),
            _clock,
            inputReader);
        var host = new TriageHost(
            Path.Join(_temp.Path, "rig.db"),
            Path.Join(_temp.Path, "temp", "triage", "queue.md"),
            Path.Join(_temp.Path, "managed.json"),
            tabHost);
        return await new RigApp(
            new FakeGitHub(),
            _ => Task.FromResult<RepoSlug?>(null),
            _output,
            _error,
            [() => TriageHandler.Build(host, _source, _output, _error)]).RunAsync(args, TestContext.Current.CancellationToken);
    }
}
