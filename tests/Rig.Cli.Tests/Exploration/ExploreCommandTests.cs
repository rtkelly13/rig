using System.CommandLine;
using System.Net;
using System.Text;
using System.Text.Json;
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
    public async Task Add_update_and_sources_support_machine_url_and_clear_machine_url()
    {
        // Add with --machine-url (JSON + text).
        Assert.Equal(0, await Run(
            "explore", "add",
            "--id", "fowler",
            "--name", "Martin Fowler",
            "--url", "https://martinfowler.com/",
            "--machine-url", "https://martinfowler.com/feed.atom",
            "--kind", "feed",
            "--cadence", "weekly",
            "--json"));
        var added = JsonNode.Parse(_out.ToString())!;
        Assert.Equal("https://martinfowler.com", (string?)added["url"]);
        Assert.Equal("https://martinfowler.com/feed.atom", (string?)added["machine_url"]);

        // Text table shows [machine: ...] clearly.
        Assert.Equal(0, await Run("explore", "sources"));
        Assert.Contains("https://martinfowler.com [machine: https://martinfowler.com/feed.atom]", _out.ToString(), StringComparison.Ordinal);

        // JSON sources output includes machine_url.
        Assert.Equal(0, await Run("explore", "sources", "--json"));
        var list = JsonNode.Parse(_out.ToString())!.AsArray();
        Assert.Equal("https://martinfowler.com/feed.atom", (string?)list[0]!["machine_url"]);

        // Update --machine-url.
        Assert.Equal(0, await Run("explore", "update", "fowler", "--machine-url", "https://martinfowler.com/rss.xml", "--json"));
        Assert.Equal("https://martinfowler.com/rss.xml", (string?)JsonNode.Parse(_out.ToString())!["machine_url"]);

        // Conflicting --machine-url and --clear-machine-url exits 2.
        Assert.Equal(2, await Run("explore", "update", "fowler", "--machine-url", "https://martinfowler.com/feed.atom", "--clear-machine-url"));
        Assert.Contains("at most one", _err.ToString(), StringComparison.Ordinal);

        // Clear machine_url via --clear-machine-url.
        Assert.Equal(0, await Run("explore", "update", "fowler", "--clear-machine-url", "--json"));
        Assert.Null(JsonNode.Parse(_out.ToString())!["machine_url"]);

        // Text table omits [machine: ...] once cleared.
        Assert.Equal(0, await Run("explore", "sources"));
        Assert.DoesNotContain("[machine:", _out.ToString(), StringComparison.Ordinal);

        // Add in text mode prints [machine: ...].
        Assert.Equal(0, await Run("explore", "add", "--name", "Cleary", "--url", "https://blog.stephencleary.com", "--machine-url", "https://feeds.feedburner.com/NitoPrograms"));
        Assert.Contains("[machine: https://feeds.feedburner.com/NitoPrograms]", _out.ToString(), StringComparison.Ordinal);

        // Invalid --machine-url exits 2.
        Assert.Equal(2, await Run("explore", "add", "--name", "Bad", "--url", "https://example.org", "--machine-url", "not-a-url"));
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

    [Fact]
    public async Task Sync_supports_if_configured_save_clear_peer_json_and_error_reporting()
    {
        // Without a saved peer: --if-configured exits 0 cleanly (text + JSON), bare sync exits 2.
        Assert.Equal(0, await Run("explore", "sync", "--if-configured"));
        Assert.Contains("skipped", _out.ToString(), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(0, await Run("explore", "sync", "--if-configured", "--json"));
        Assert.True((bool?)JsonNode.Parse(_out.ToString())!["skipped"]);

        Assert.Equal(2, await Run("explore", "sync"));
        Assert.Contains("no sync peer configured", _err.ToString(), StringComparison.Ordinal);

        // Mutually exclusive / invalid option combinations exit 2.
        Assert.Equal(2, await Run("explore", "sync", "--save"));
        Assert.Equal(2, await Run("explore", "sync", "--clear-peer", "--peer", "http://dev-linux:8090"));

        // Configure a fake peer store and sync with --peer --save.
        var remoteStore = new ExplorationStore(Path.Join(_temp.Path, "peer.db"), _clock);
        _ = remoteStore.UpsertSource(new ExplorationSourceInput("peer-only", "Peer Only", "https://peer.example.com", "blog", "weekly"));
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        using var okHandler = new StubHttpHandler(async (req, ct) =>
        {
            var payload = JsonSerializer.Deserialize<ExplorationSyncPayload>(await req.Content!.ReadAsStringAsync(ct), jsonOptions)!;
            var stats = remoteStore.MergeSyncPayload(payload);
            var exchange = new ExplorationSyncExchange(remoteStore.ExportSyncPayload(), stats);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(exchange, jsonOptions), Encoding.UTF8, "application/json"),
            };
        });
        using var okHttp = new HttpClient(okHandler);

        Assert.Equal(0, await RunWithHttp(okHttp, "explore", "sync", "--peer", "http://dev-linux:8090/", "--save"));
        Assert.Contains("Synced with http://dev-linux:8090", _out.ToString(), StringComparison.Ordinal);
        Assert.NotNull(new ExplorationStore(DbPath, _clock).GetSource("peer-only"));

        // Subsequent bare sync uses saved peer and emits JSON.
        Assert.Equal(0, await RunWithHttp(okHttp, "explore", "sync", "--json"));
        var syncJson = JsonNode.Parse(_out.ToString())!;
        Assert.Equal("ok", (string?)syncJson["status"]);
        Assert.Equal(0, (int?)syncJson["local_stats"]!["sources_added"]);

        // Ad-hoc --peer without --save does not overwrite saved peer.
        Assert.Equal(0, await RunWithHttp(okHttp, "explore", "sync", "--peer", "http://other-peer:8090"));
        Assert.Equal("http://dev-linux:8090", new ExplorationStore(DbPath, _clock).GetSyncState().PeerUrl);

        // Unreachable peer exits 1 and prints clear error (text and JSON); invalid URL exits 2.
        using var failHandler = new StubHttpHandler((_, _) => throw new HttpRequestException("connection refused"));
        using var failHttp = new HttpClient(failHandler);
        Assert.Equal(1, await RunWithHttp(failHttp, "explore", "sync"));
        Assert.Contains("connection refused", _err.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await RunWithHttp(failHttp, "explore", "sync", "--json"));
        Assert.Equal("error", (string?)JsonNode.Parse(_out.ToString())!["status"]);
        Assert.Equal(2, await RunWithHttp(failHttp, "explore", "sync", "--peer", "not-a-url"));
        Assert.Contains("rig explore:", _err.ToString(), StringComparison.Ordinal);

        // --clear-peer clears saved peer and exits 0 (JSON & text).
        Assert.Equal(0, await Run("explore", "sync", "--clear-peer", "--json"));
        Assert.True((bool?)JsonNode.Parse(_out.ToString())!["cleared"]);
        Assert.Null(new ExplorationStore(DbPath, _clock).GetSyncState().PeerUrl);
        Assert.Equal(0, await Run("explore", "sync", "--clear-peer"));
        Assert.Contains("Cleared exploration sync peer", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Discover_mines_explored_vault_and_blogroll_probes_feeds_proposes_paused_and_imports_visited()
    {
        var store = new ExplorationStore(DbPath, _clock);
        _ = store.RecordVisit(new RecordVisitRequest("https://danluu.com/a", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://danluu.com/b", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://dropped.example.com/1", Verdict: "dropped"));

        // Default mode (no source flags) mines explored_urls.
        Assert.Equal(0, await Run("explore", "discover", "--json"));
        var exploredJson = JsonNode.Parse(_out.ToString())!;
        Assert.Equal("explored", (string?)exploredJson["mode"]);
        Assert.Single(exploredJson["candidates"]!.AsArray());
        Assert.Equal("danluu.com", (string?)exploredJson["candidates"]![0]!["host"]);

        // Text table mode.
        Assert.Equal(0, await Run("explore", "discover", "--from-explored"));
        Assert.Contains("danluu.com", _out.ToString(), StringComparison.Ordinal);

        // Vault discovery + --probe-feeds + --propose + --import-visited.
        var vaultDir = Path.Join(_temp.Path, "vault");
        Directory.CreateDirectory(Path.Join(vaultDir, "Technical Blogs"));
        await File.WriteAllTextAsync(
            Path.Join(vaultDir, "Technical Blogs", "JVNS.md"),
            """
            ---
            source: https://jvns.ca/blog/post-1/
            ---
            DNS notes.
            """,
            TestContext.Current.CancellationToken);

        using var probeHandler = new StubHttpHandler((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == "https://jvns.ca/")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<html><head><title>Julia Evans</title><link rel="alternate" type="application/atom+xml" href="/atom.xml"></head></html>""",
                        Encoding.UTF8,
                        "text/html"),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, req.RequestUri),
                });
            }

            if (url == "https://jvns.ca/atom.xml")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<?xml version="1.0"?><feed xmlns="http://www.w3.org/2005/Atom"><title>Julia Evans</title></feed>""",
                        Encoding.UTF8,
                        "application/atom+xml"),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, req.RequestUri),
                });
            }

            if (url == "https://blogroll.example.org/list")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<html><body><a href="https://rachelbythebay.com/w/">Rachel</a></body></html>""",
                        Encoding.UTF8,
                        "text/html"),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, req.RequestUri),
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using var http = new HttpClient(probeHandler);

        Assert.Equal(0, await RunWithHttp(
            http,
            "explore", "discover",
            "--vault", vaultDir,
            "--probe-feeds",
            "--propose",
            "--max-propose", "3",
            "--import-visited",
            "--json"));
        var vaultJson = JsonNode.Parse(_out.ToString())!;
        Assert.Equal("vault", (string?)vaultJson["mode"]);
        Assert.Equal("https://jvns.ca/atom.xml", (string?)vaultJson["candidates"]![0]!["feed_url"]);
        Assert.Equal(1, (int?)vaultJson["stats"]!["feeds_detected"]);
        Assert.Equal(1, (int?)vaultJson["stats"]!["proposed_count"]);
        Assert.Equal(1, (int?)vaultJson["import_visited"]!["imported"]);

        // Proposed source is persisted in paused (disabled) state with separate human url and RSS machine_url.
        var proposed = store.GetSource("jvns_ca");
        Assert.NotNull(proposed);
        Assert.False(proposed.Enabled);
        Assert.Equal("feed", proposed.Kind);
        Assert.Equal("https://jvns.ca", proposed.Url);
        Assert.Equal("https://jvns.ca/atom.xml", proposed.MachineUrl);

        // Blogroll URL mode.
        Assert.Equal(0, await RunWithHttp(http, "explore", "discover", "--from-url", "https://blogroll.example.org/list", "--json"));
        var urlJson = JsonNode.Parse(_out.ToString())!;
        Assert.Equal("url", (string?)urlJson["mode"]);
        Assert.Equal("rachelbythebay.com", (string?)urlJson["candidates"]![0]!["host"]);

        // Validation errors exit 2.
        Assert.Equal(2, await Run("explore", "discover", "--import-visited"));
        Assert.Contains("--import-visited requires --vault", _err.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, await Run("explore", "discover", "--from-url", "   "));
        Assert.Contains("--from-url must not be blank", _err.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, await Run("explore", "discover", "--vault", "   "));
        Assert.Contains("--vault must not be blank", _err.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, await Run("explore", "discover", "--vault", vaultDir, "--from-explored"));
        Assert.Equal(2, await Run("explore", "discover", "--limit", "0"));
        Assert.Equal(2, await Run("explore", "discover", "--max-propose", "0"));
        Assert.Equal(2, await Run("explore", "discover", "--min-mentions", "0"));
        Assert.Equal(2, await Run("explore", "discover", "--vault", Path.Join(_temp.Path, "does-not-exist")));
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

    private Task<int> Run(params string[] args) => RunWithHttp(null, args);

    private async Task<int> RunWithHttp(HttpClient? syncHttp, params string[] args)
    {
        _out.GetStringBuilder().Clear();
        _err.GetStringBuilder().Clear();
        var root = new RootCommand();
        root.Subcommands.Add(ExploreHandler.Build(new ExploreHost(DbPath, CatalogPath, () => _vault, _clock, syncHttp, syncHttp), _out, _err));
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

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
