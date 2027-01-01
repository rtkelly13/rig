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

    [Fact]
    public async Task Tabs_cli_text_output_validation_buckets_and_error_paths()
    {
        // Validation errors across subcommands.
        Assert.Equal(2, await Run("triage", "tabs", "refresh", "--idle-minutes", "-1"));
        Assert.Equal(2, await Run("triage", "tabs", "vault", "--idle-minutes", "-1"));
        Assert.Equal(2, await Run("triage", "tabs", "list", "--idle-minutes", "-1"));

        // Refresh JSON output.
        Assert.Equal(0, await Run("triage", "tabs", "refresh", "--no-github", "--json"));
        var refreshJson = JsonNode.Parse(_output.ToString())!;
        Assert.NotNull(refreshJson["feed_path"]);

        // Vault text output with --write and --queued-only (empty).
        Assert.Equal(0, await Run("triage", "tabs", "vault", "--no-refresh", "--write"));
        Assert.Contains("Distributed Consensus Guide", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Published 1 vault candidate(s)", _output.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await Run("triage", "tabs", "vault", "--no-refresh", "--queued-only"));
        Assert.Contains("No Obsidian vault candidates found.", _output.ToString(), StringComparison.Ordinal);

        // List text output across buckets + empty filter.
        Assert.Equal(0, await Run("triage", "tabs", "list", "--bucket", "all"));
        Assert.Contains("Distributed Consensus Guide", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Run("triage", "tabs", "list", "--bucket", "auto-close"));
        Assert.Equal(0, await Run("triage", "tabs", "list", "--bucket", "review"));
        Assert.Equal(0, await Run("triage", "tabs", "list", "--bucket", "protected"));
        Assert.Equal(0, await Run("triage", "tabs", "list", "--bucket", "queued"));
        Assert.Equal(0, await Run("triage", "tabs", "list", "--bucket", "closed"));
        Assert.Contains("No matching triaged tabs", _output.ToString(), StringComparison.Ordinal);

        // Plan text output (without --output and with --propose-vault).
        Assert.Equal(0, await Run("triage", "tabs", "plan", "--no-github", "--propose-vault"));
        Assert.Contains("Planned 2 tabs", _output.ToString(), StringComparison.Ordinal);

        // Apply text output (dry-run & invalid JSON error).
        var validPlan = """[{"url":"chrome://newtab/","action":"close"},{"url":"https://martinfowler.com/articles/patterns-of-distributed-systems/","action":"vault_queue","suggested_folder":"Resources/Engineering/Distributed-Systems/"}]""";
        Assert.Equal(0, await RunWithStdin(validPlan, "triage", "tabs", "apply", "--dry-run"));
        Assert.Contains("Dry run: closed 1", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Would publish", _output.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, await RunWithStdin("{bad-json", "triage", "tabs", "apply"));
        Assert.Contains("Invalid tab triage plan", _error.ToString(), StringComparison.Ordinal);

        // Vault text output with queued badge + open >= 60m badge, and offline Chrome error paths across subcommands.
        Assert.Equal(0, await RunWithStdin(validPlan, "triage", "tabs", "apply"));
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(0, await Run("triage", "tabs", "vault", "--no-refresh", "--queued-only"));
        Assert.Contains("queued", _output.ToString(), StringComparison.Ordinal);

        Assert.Equal(1, await RunOffline("triage", "tabs", "refresh", "--no-github"));
        Assert.Contains("Tab triage refresh failed", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await RunOffline("triage", "tabs", "vault", "--no-github"));
        Assert.Contains("Tab triage vault failed", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await RunOffline("triage", "tabs", "plan", "--no-github"));
        Assert.Contains("Tab triage plan failed", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await RunOffline("triage", "tabs", "list", "--refresh", "--no-github"));
        Assert.Contains("Tab triage list failed", _error.ToString(), StringComparison.Ordinal);

        // Exercise remaining CLI option bindings (--db, --vault, --profile, --idle-only, --include-stale-review, --actionable-only, --force-protected) and bucket aliases.
        var altDb = Path.Join(_temp.Path, "alt.db");
        var altVault = Path.Join(_temp.Path, "alt-vault");
        Assert.Equal(0, await Run("triage", "tabs", "refresh", "--db", altDb, "--vault", altVault, "--profile", "Work", "--idle-minutes", "30", "--no-github"));
        Assert.Equal(0, await Run("triage", "tabs", "vault", "--db", altDb, "--vault", altVault, "--profile", "Work", "--idle-minutes", "30", "--no-github", "--no-refresh"));
        Assert.Equal(0, await Run("triage", "tabs", "list", "--db", altDb, "--vault", altVault, "--profile", "Work", "--idle-minutes", "0", "--idle-only", "--bucket", "auto_close", "--no-github"));
        Assert.Equal(0, await Run("triage", "tabs", "list", "--db", altDb, "--bucket", "vault_candidate"));
        Assert.Equal(0, await Run("triage", "tabs", "list", "--db", altDb, "--bucket", "vault_queued"));
        Assert.Equal(0, await Run("triage", "tabs", "list", "--db", altDb, "--bucket", "done"));
        Assert.Equal(0, await Run("triage", "tabs", "plan", "--db", altDb, "--vault", altVault, "--profile", "Work", "--idle-minutes", "30", "--include-stale-review", "--actionable-only", "--no-github", "--json"));
        Assert.Equal(0, await RunWithStdin(validPlan, "triage", "tabs", "apply", "--db", altDb, "--vault", altVault, "--force-protected", "--dry-run"));
        Assert.Equal(0, await Run("triage", "tabs", "refresh"));
        Assert.Equal(0, await Run("triage", "tabs", "vault", "--profile", "Work"));
        Assert.Equal(0, await Run("triage", "tabs", "plan"));
        Assert.Equal(0, await Run("triage", "tabs", "list", "--bucket", "custom"));
        var offlinePlan = Path.Join(_temp.Path, "offline-plan.json");
        await File.WriteAllTextAsync(offlinePlan, validPlan, TestContext.Current.CancellationToken);
        Assert.Equal(1, await RunOffline("triage", "tabs", "apply", offlinePlan));

        // Plan text output with --output path, and apply text output with refused/failed problems.
        var textPlanPath = Path.Join(_temp.Path, "text-plan.json");
        Assert.Equal(0, await Run("triage", "tabs", "plan", "--no-github", "--output", textPlanPath));
        Assert.Contains(textPlanPath, _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await RunWithStdin("""[{"tab_key":"missing-k","action":"keep"}]""", "triage", "tabs", "apply"));
        Assert.Contains("failed 1", _output.ToString(), StringComparison.Ordinal);

        // Cover starred vault badge, active/discarded list labels, and ChromeReadException error path in apply.
        _windows[0] = _windows[0] with
        {
            Tabs =
            [
                _windows[0].Tabs[0] with { Selected = true, Loaded = true },
                _windows[0].Tabs[1] with { Loaded = false },
            ],
        };
        Assert.Equal(0, await Run("triage", "tabs", "refresh", "--no-github"));
        Assert.Equal(0, await Run("triage", "tabs", "list", "--bucket", "all"));
        Assert.Contains("active", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("discarded", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Run("triage", "tabs", "vault", "--no-refresh"));
        Assert.Contains("starred", _output.ToString(), StringComparison.Ordinal);

        // Cover every list --bucket filter arm and apply error paths (invalid JSON & missing file).
        foreach (var bucket in new[] { "queued", "recovered", "closed", "auto_close", "vault", "review", "protected", "custom" })
        {
            Assert.Equal(0, await Run("triage", "tabs", "list", "--bucket", bucket));
        }

        // Cover `triage tabs rules` (default, --suggest --json, and --apply --config).
        var rulesConfig = Path.Join(_temp.Path, "chrome-tab-triage.json");
        Assert.Equal(0, await Run("triage", "tabs", "rules"));
        Assert.Contains("Tab triage rules:", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Run("triage", "tabs", "rules", "--suggest", "--json"));
        Assert.Contains("\"keep_single_per_profile\"", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Run("triage", "tabs", "rules", "--apply", "--config", rulesConfig, "--json"));
        Assert.Equal(2, await Run("triage", "tabs", "rules", "--min-evidence", "0"));

        Assert.Equal(2, await RunWithStdin("{bad-json", "triage", "tabs", "apply"));
        Assert.Contains("Invalid tab triage plan", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, await Run("triage", "tabs", "apply", Path.Join(_temp.Path, "does-not-exist.json")));
        Assert.Contains("Plan file not found", _error.ToString(), StringComparison.Ordinal);
    }

    private async Task<int> RunOffline(params string[] args)
    {
        _output.GetStringBuilder().Clear();
        _error.GetStringBuilder().Clear();
        var host = new TriageHost(
            Path.Join(_temp.Path, "rig-offline.db"),
            Path.Join(_temp.Path, "temp", "triage", "queue.md"),
            Path.Join(_temp.Path, "managed.json"));
        return await new RigApp(
            new FakeGitHub(),
            _ => Task.FromResult<RepoSlug?>(null),
            _output,
            _error,
            [() => TriageHandler.Build(host, _source, _output, _error)]).RunAsync(args, TestContext.Current.CancellationToken);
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
            _ => new TabVaultContext(
                new Dictionary<string, string>(StringComparer.Ordinal),
                new HashSet<string>(StringComparer.Ordinal) { "https://martinfowler.com/articles/patterns-of-distributed-systems" }),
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
