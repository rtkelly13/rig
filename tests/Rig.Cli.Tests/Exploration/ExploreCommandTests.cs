using System.CommandLine;
using System.Text.Json.Nodes;
using Rig.Cli.Exploration;
using Rig.Core.Exploration;
using Rig.Core.Tests;
using Rig.Core.Tests.Otel;

namespace Rig.Cli.Tests.Exploration;

public sealed class ExploreCommandTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();
    private ExplorationVaultContext _vault = ExplorationVaultContext.Empty;

    private string DbPath => Path.Join(_temp.Path, "rig.db");

    private string CatalogPath => Path.Join(_temp.Path, "exploration-sources.json");

    public void Dispose()
    {
        _out.Dispose();
        _err.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task Bare_explore_requires_a_subcommand()
    {
        Assert.Equal(2, await Run("explore"));
        Assert.Contains("Required command was not provided", _err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Seed_and_sources_list_filter_and_emit_json()
    {
        WriteCatalog();

        // Empty list prints friendly message.
        Assert.Equal(0, await Run("explore", "sources"));
        Assert.Contains("No matching exploration sources", _out.ToString(), StringComparison.Ordinal);

        // Seed text & idempotent re-seed JSON.
        Assert.Equal(0, await Run("explore", "seed"));
        Assert.Contains("2 added, 0 skipped", _out.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await Run("explore", "seed", "--config", CatalogPath, "--json"));
        var seedJson = JsonNode.Parse(_out.ToString())!;
        Assert.Equal(0, (int?)seedJson["added"]);
        Assert.Equal(2, (int?)seedJson["skipped"]);

        // Table output shows schedule & due state.
        Assert.Equal(0, await Run("explore", "sources", "--due"));
        Assert.Contains("hacker-news", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("due", _out.ToString(), StringComparison.Ordinal);

        // JSON output includes is_due and schedule fields.
        Assert.Equal(0, await Run("explore", "sources", "--enabled", "--json"));
        var list = JsonNode.Parse(_out.ToString())!.AsArray();
        Assert.Equal(2, list.Count);
        Assert.True((bool?)list[0]!["is_due"]);

        // Conflicting filters exit 2.
        Assert.Equal(2, await Run("explore", "sources", "--enabled", "--disabled"));
        Assert.Contains("at most one", _err.ToString(), StringComparison.Ordinal);

        // Missing catalog exits 2.
        Assert.Equal(2, await Run("explore", "seed", "--config", Path.Join(_temp.Path, "nope.json")));
        Assert.Contains("rig explore:", _err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Add_update_toggle_and_remove_manage_sources_and_schedules()
    {
        Assert.Equal(0, await Run(
            "explore", "add",
            "--id", "rust",
            "--name", "Rust Blog",
            "--url", "https://blog.rust-lang.org/",
            "--kind", "blog",
            "--cadence", "weekdays",
            "--cron", "0 9 * * 1-5",
            "--timezone", "Europe/London",
            "--priority", "high",
            "--max-items", "15",
            "--topics", "rust,systems",
            "--notes", "Release posts",
            "--json"));
        var added = JsonNode.Parse(_out.ToString())!;
        Assert.Equal("rust", (string?)added["id"]);
        Assert.Equal("0 9 * * 1-5", (string?)added["schedule_cron"]);
        Assert.Equal(15, (int?)added["max_items"]);

        // Add another in text mode as disabled.
        Assert.Equal(0, await Run("explore", "add", "--name", "Paused Blog", "--url", "https://example.org", "--disabled"));
        Assert.Contains("Saved source paused-blog", _out.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Run("explore", "sources", "--disabled"));
        Assert.Contains("paused", _out.ToString(), StringComparison.Ordinal);

        // Update schedule, clear cron, reset due.
        Assert.Equal(0, await Run("explore", "update", "rust", "--cadence", "hourly", "--clear-cron", "--priority", "low", "--max-items", "5", "--reset-due", "--json"));
        var updated = JsonNode.Parse(_out.ToString())!;
        Assert.Equal("hourly", (string?)updated["cadence"]);
        Assert.Null(updated["schedule_cron"]);
        Assert.Equal("low", (string?)updated["priority"]);
        Assert.Equal(5, (int?)updated["max_items"]);

        Assert.Equal(0, await Run("explore", "update", "rust", "--name", "Rust Official"));
        Assert.Contains("Updated source rust", _out.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await Run("explore", "update", "unknown-id", "--cadence", "daily"));

        // Disable, enable, remove (text + json + unknown id).
        Assert.Equal(0, await Run("explore", "disable", "rust"));
        Assert.Contains("rust: disabled", _out.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Run("explore", "enable", "rust", "--json"));
        Assert.True((bool?)JsonNode.Parse(_out.ToString())!["enabled"]);
        Assert.Equal(1, await Run("explore", "disable", "missing"));

        Assert.Equal(0, await Run("explore", "remove", "rust", "--json"));
        Assert.True((bool?)JsonNode.Parse(_out.ToString())!["deleted"]);
        Assert.Equal(0, await Run("explore", "remove", "paused-blog"));
        Assert.Contains("Removed source paused-blog", _out.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await Run("explore", "remove", "missing"));

        // Invalid cron / cadence fails with exit 2.
        Assert.Equal(2, await Run("explore", "add", "--name", "Bad", "--url", "https://example.net", "--cron", "bad"));
        Assert.Contains("rig explore:", _err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_record_and_urls_track_and_query_visited_urls()
    {
        WriteCatalog();
        Assert.Equal(0, await Run("explore", "seed"));

        // Empty urls list.
        Assert.Equal(0, await Run("explore", "urls"));
        Assert.Contains("No tracked URLs match", _out.ToString(), StringComparison.Ordinal);

        // Vault & starred check outputs.
        _vault = new ExplorationVaultContext(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["https://example.com/in-vault"] = "Resources/Note.md" },
            new HashSet<string>(StringComparer.Ordinal) { "https://github.com/org/starred" });

        Assert.Equal(0, await Run("explore", "check", "https://example.com/in-vault"));
        Assert.Contains("skip (in_vault)", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("vault=Resources/Note.md", _out.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await Run("explore", "check", "https://github.com/org/starred"));
        Assert.Contains("skip (starred)", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("starred=true", _out.ToString(), StringComparison.Ordinal);

        // Never seen JSON.
        Assert.Equal(0, await Run("explore", "check", "https://news.ycombinator.com/", "--json"));
        Assert.Equal("never_seen", (string?)JsonNode.Parse(_out.ToString())!["reason"]);

        // Record visit with all flags.
        Assert.Equal(0, await Run(
            "explore", "record", "https://news.ycombinator.com/",
            "--policy", "daily",
            "--verdict", "feed",
            "--source", "hacker-news",
            "--reason", "daily scan",
            "--note-path", "Inbox/HN.md",
            "--etag", "etag-1",
            "--content-hash", "sha-1",
            "--json"));
        var recorded = JsonNode.Parse(_out.ToString())!;
        Assert.Equal(1, (int?)recorded["visit_count"]);
        Assert.Equal("daily", (string?)recorded["recheck_policy"]);

        Assert.Equal(0, await Run("explore", "check", "https://news.ycombinator.com/"));
        Assert.Contains("skip (not_due_yet)", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("next=", _out.ToString(), StringComparison.Ordinal);

        // Record a second URL in text mode.
        Assert.Equal(0, await Run("explore", "record", "https://example.com/article", "--policy", "once", "--verdict", "kept"));
        Assert.Contains("Recorded https://example.com/article", _out.ToString(), StringComparison.Ordinal);

        // List URLs in table & JSON with filters.
        Assert.Equal(0, await Run("explore", "urls", "--host", "news.ycombinator.com", "--policy", "daily"));
        Assert.Contains("https://news.ycombinator.com", _out.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await Run("explore", "urls", "--query", "article", "--limit", "10", "--json"));
        var urls = JsonNode.Parse(_out.ToString())!.AsArray();
        Assert.Single(urls);

        // Invalid limit exits 2.
        Assert.Equal(2, await Run("explore", "urls", "--limit", "0"));
        Assert.Contains("--limit", _err.ToString(), StringComparison.Ordinal);
    }

    private void WriteCatalog()
    {
        File.WriteAllText(CatalogPath, """
            {
              "sources": [
                {
                  "id": "hacker-news",
                  "name": "Hacker News",
                  "url": "https://news.ycombinator.com/",
                  "kind": "feed",
                  "cadence": "daily",
                  "priority": "high",
                  "max_items": 15,
                  "topics": "engineering,ai"
                },
                {
                  "id": "dotnet-blog",
                  "name": ".NET Blog",
                  "url": "https://devblogs.microsoft.com/dotnet/",
                  "kind": "blog",
                  "cadence": "weekly",
                  "schedule_cron": "0 9 * * 1",
                  "timezone": "Europe/London",
                  "priority": "normal",
                  "max_items": 10
                }
              ]
            }
            """);
    }

    private async Task<int> Run(params string[] args)
    {
        _out.GetStringBuilder().Clear();
        _err.GetStringBuilder().Clear();
        var root = new RootCommand();
        root.Subcommands.Add(ExploreHandler.Build(new ExploreHost(DbPath, CatalogPath, () => _vault, _clock), _out, _err));
        var parsed = root.Parse(args);
        if (parsed.Errors.Count > 0)
        {
            foreach (var problem in parsed.Errors)
            {
                await _err.WriteLineAsync(problem.Message);
            }

            return 2;
        }

        return await parsed.InvokeAsync(new InvocationConfiguration { Output = _out, Error = _err }, TestContext.Current.CancellationToken);
    }
}
