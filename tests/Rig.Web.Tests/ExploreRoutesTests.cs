using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Rig.Core.Estate;
using Rig.Core.Exploration;
using Rig.Core.ReviewQueue;
using Rig.Core.Tests;
using Rig.Core.Worktrees;
using Rig.Web.Ops;

namespace Rig.Web.Tests;

/// <summary>HTTP contract tests for <c>/api/ops/explore*</c> routes.</summary>
public sealed class ExploreRoutesTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private RigWebHost _host = null!;
    private OpsRoutes _ops = null!;
    private HttpClient _client = null!;

    private string DbPath => Path.Join(_dir.Path, "rig.db");

    private string CatalogPath => Path.Join(_dir.Path, "config", "exploration-sources.json");

    public async ValueTask InitializeAsync()
    {
        var root = Path.Join(_dir.Path, "personal");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Join(_dir.Path, "config"));
        var registry = Path.Join(_dir.Path, "config", "managed-projects.json");
        await File.WriteAllTextAsync(registry, """{"projects":[]}""", Encoding.UTF8, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(CatalogPath, """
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
                }
              ]
            }
            """, Encoding.UTF8, TestContext.Current.CancellationToken);

#pragma warning disable CA2000 // Owned and disposed by _ops.
        var trims = new TrimCache(
            _ => Task.FromResult<IReadOnlyList<Trimmable>>([]),
            (_, _) => Task.FromResult(string.Empty),
            (_, _) => Task.FromResult("removed"),
            () => "2026-06-15T00:00:00+00:00");
        var telemetry = new Telemetry(
            () => Task.FromResult(false),
            _ => Task.FromResult<IReadOnlyList<TraceView>>([]),
            _ => [],
            _ => Task.FromResult(new ExplorerStatusView("", false, "", "", false, "")),
            () => 0);
        var signals = new AgentSignals(
            () => [],
            _ => Task.FromResult<IReadOnlyList<Worktree>>([]),
            _ => null,
            () => 0);
        var triage = new TriageInbox(DbPath, new EmptyQueueSource(), Path.Join(_dir.Path, "queue.md"), signals);
        _ops = new OpsRoutes(triage, new EstateOps(root, Path.Join(_dir.Path, "decisions.json"), trims), telemetry);
#pragma warning restore CA2000

        var settings = new WebHostSettings(
            "127.0.0.1",
            0,
            false,
            Path.Join(_dir.Path, "templates"),
            Path.Join(_dir.Path, "assets"),
            DbPath,
            registry,
            _dir.Path,
            root,
            Path.Join(_dir.Path, "decisions.json"),
            Path.Join(_dir.Path, "queue.md"),
            Path.Join(_dir.Path, "traces"));
        _host = await RigWebHost.CreateAsync(settings, routes: _ops, cancellationToken: TestContext.Current.CancellationToken);
        await _host.StartAsync(TestContext.Current.CancellationToken);
        _client = new HttpClient { BaseAddress = _host.Address };
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _ops.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public async Task Explore_sources_and_urls_full_lifecycle()
    {
        // Initial empty GET.
        using var initial = await _client.GetAsync(new Uri("/api/ops/explore", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        Assert.Equal("no-store", initial.Headers.CacheControl?.ToString());
        var initialJson = JsonNode.Parse(await initial.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Empty(initialJson["sources"]!.AsArray());
        Assert.Equal(0, (int?)initialJson["stats"]!["active_sources"]);

        // Seed defaults (idempotent).
        using var seed1 = await PostAsync("/api/ops/explore/sources/seed", "{}");
        Assert.Equal(HttpStatusCode.OK, seed1.StatusCode);
        var seed1Json = JsonNode.Parse(await seed1.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(1, (int?)seed1Json["added"]);

        using var seed2 = await PostAsync("/api/ops/explore/sources/seed", "{}");
        var seed2Json = JsonNode.Parse(await seed2.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(0, (int?)seed2Json["added"]);
        Assert.Equal(1, (int?)seed2Json["skipped"]);

        // Add custom website with cron, timezone, and machine_url.
        using var added = await PostAsync("/api/ops/explore/sources", """
            {
              "name": "Rust Blog",
              "url": "https://blog.rust-lang.org/",
              "machine_url": "https://blog.rust-lang.org/feed.xml",
              "kind": "blog",
              "cadence": "weekdays",
              "schedule_cron": "0 9 * * 1-5",
              "timezone": "Europe/London",
              "priority": "high",
              "max_items": 12,
              "topics": "rust,systems",
              "notes": "Weekly check"
            }
            """);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var addedJson = JsonNode.Parse(await added.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal("rust-blog", (string?)addedJson["id"]);
        Assert.Equal("https://blog.rust-lang.org", (string?)addedJson["url"]);
        Assert.Equal("https://blog.rust-lang.org/feed.xml", (string?)addedJson["machine_url"]);
        Assert.Equal("0 9 * * 1-5", (string?)addedJson["schedule_cron"]);
        Assert.True((bool?)addedJson["is_due"]);

        // Clearing machine_url via empty string stores null; invalid machine_url returns 400.
        using var clearedMachine = await PostAsync("/api/ops/explore/sources", """
            {
              "id": "rust-blog",
              "name": "Rust Blog",
              "url": "https://blog.rust-lang.org/",
              "machine_url": "",
              "kind": "blog",
              "cadence": "weekdays"
            }
            """);
        Assert.Equal(HttpStatusCode.OK, clearedMachine.StatusCode);
        Assert.Null(JsonNode.Parse(await clearedMachine.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["machine_url"]);

        using var badMachine = await PostAsync("/api/ops/explore/sources", """
            {
              "name": "Bad Feed",
              "url": "https://example.com",
              "machine_url": "ftp://example.com/feed.xml",
              "kind": "feed",
              "cadence": "weekly"
            }
            """);
        Assert.Equal(HttpStatusCode.BadRequest, badMachine.StatusCode);

        // Toggle off and filter by enabled=false / enabled=true.
        using var toggled = await PostAsync("/api/ops/explore/sources/toggle", """{"id":"rust-blog","enabled":false}""");
        Assert.Equal(HttpStatusCode.OK, toggled.StatusCode);
        Assert.False((bool?)JsonNode.Parse(await toggled.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["enabled"]);

        using var onlyDisabled = await _client.GetAsync(new Uri("/api/ops/explore?enabled=false", UriKind.Relative), TestContext.Current.CancellationToken);
        var disabledJson = JsonNode.Parse(await onlyDisabled.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Single(disabledJson["sources"]!.AsArray());
        Assert.Equal(1, (int?)disabledJson["stats"]!["disabled_sources"]);

        using var onlyEnabled = await _client.GetAsync(new Uri("/api/ops/explore?enabled=true", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Single(JsonNode.Parse(await onlyEnabled.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["sources"]!.AsArray());

        // Record a visit through store, then verify reset-due and URL policy update via HTTP.
        var store = new ExplorationStore(DbPath);
        _ = store.RecordVisit(new RecordVisitRequest("https://news.ycombinator.com/", RecheckPolicy: "once", Verdict: "feed", Reason: "initial"));

        using var reset = await PostAsync("/api/ops/explore/sources/reset-due", """{"id":"hacker-news"}""");
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Null(JsonNode.Parse(await reset.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["next_check_at"]);

        using var policyUpdate = await PostAsync("/api/ops/explore/urls/policy", """{"normalized_url":"https://news.ycombinator.com","recheck_policy":"daily","verdict":"watchlist","reason":"check daily"}""");
        Assert.Equal(HttpStatusCode.OK, policyUpdate.StatusCode);
        var updatedUrl = JsonNode.Parse(await policyUpdate.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal("daily", (string?)updatedUrl["recheck_policy"]);
        Assert.Equal("watchlist", (string?)updatedUrl["verdict"]);
        Assert.Equal("check daily", (string?)updatedUrl["reason"]);

        using var filtered = await _client.GetAsync(new Uri("/api/ops/explore?q=ycombinator&policy=daily&limit=10", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Single(JsonNode.Parse(await filtered.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["urls"]!.AsArray());

        // Delete source.
        using var deleted = await PostAsync("/api/ops/explore/sources/delete", """{"id":"rust-blog"}""");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.True((bool?)JsonNode.Parse(await deleted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["deleted"]);
    }

    [Fact]
    public async Task Explore_routes_validate_inputs_return_404_for_missing_entities_and_enforce_write_guard()
    {
        // Bad query parameters -> 400.
        using var badEnabled = await _client.GetAsync(new Uri("/api/ops/explore?enabled=maybe", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, badEnabled.StatusCode);

        using var badLimit = await _client.GetAsync(new Uri("/api/ops/explore?limit=0", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, badLimit.StatusCode);

        // Invalid cron -> 400.
        using var badCron = await PostAsync("/api/ops/explore/sources", """{"name":"Bad","url":"https://example.com","kind":"blog","cadence":"daily","schedule_cron":"not-cron"}""");
        Assert.Equal(HttpStatusCode.BadRequest, badCron.StatusCode);

        // Blank id / unknown id -> 400 / 404.
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/sources/toggle", """{"id":"","enabled":true}""")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync("/api/ops/explore/sources/toggle", """{"id":"missing","enabled":true}""")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/sources/reset-due", """{"id":""}""")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync("/api/ops/explore/sources/reset-due", """{"id":"missing"}""")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/sources/delete", """{"id":""}""")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync("/api/ops/explore/sources/delete", """{"id":"missing"}""")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/urls/policy", """{"normalized_url":""}""")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync("/api/ops/explore/urls/policy", """{"normalized_url":"https://missing.example.com","recheck_policy":"daily"}""")).StatusCode);

        // Unknown sub-route -> 404 JSON envelope.
        using var unknown = await _client.GetAsync(new Uri("/api/ops/explore/nope", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("No explore endpoint", (string?)JsonNode.Parse(await unknown.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["error"], StringComparison.Ordinal);

        // Cross-origin write refused -> 400.
        using var content = Json("{}");
        using var crossOrigin = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/ops/explore/sources/seed", UriKind.Relative)) { Content = content };
        crossOrigin.Headers.Add("Origin", "http://evil.test");
        using var refused = await _client.SendAsync(crossOrigin, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        // Missing catalog file -> 503.
        File.Delete(CatalogPath);
        using var missingCatalog = await PostAsync("/api/ops/explore/sources/seed", "{}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, missingCatalog.StatusCode);
    }

    [Fact]
    public async Task Explore_sync_routes_configure_peer_sync_bidirectionally_and_accept_non_loopback_peer_host()
    {
        // Spin up a second RigWebHost acting as the Tailscale peer.
        using var peerDir = new TempDir();
        var peerRoot = Path.Join(peerDir.Path, "personal");
        Directory.CreateDirectory(peerRoot);
        Directory.CreateDirectory(Path.Join(peerDir.Path, "config"));
        var peerRegistry = Path.Join(peerDir.Path, "config", "managed-projects.json");
        await File.WriteAllTextAsync(peerRegistry, """{"projects":[]}""", Encoding.UTF8, TestContext.Current.CancellationToken);
        var peerDb = Path.Join(peerDir.Path, "rig.db");

#pragma warning disable CA2000
        var peerTrims = new TrimCache(
            _ => Task.FromResult<IReadOnlyList<Trimmable>>([]),
            (_, _) => Task.FromResult(string.Empty),
            (_, _) => Task.FromResult("removed"),
            () => "2026-06-15T00:00:00+00:00");
        var peerTelemetry = new Telemetry(
            () => Task.FromResult(false),
            _ => Task.FromResult<IReadOnlyList<TraceView>>([]),
            _ => [],
            _ => Task.FromResult(new ExplorerStatusView("", false, "", "", false, "")),
            () => 0);
        var peerSignals = new AgentSignals(
            () => [],
            _ => Task.FromResult<IReadOnlyList<Worktree>>([]),
            _ => null,
            () => 0);
        var peerTriage = new TriageInbox(peerDb, new EmptyQueueSource(), Path.Join(peerDir.Path, "queue.md"), peerSignals);
        using var peerOps = new OpsRoutes(peerTriage, new EstateOps(peerRoot, Path.Join(peerDir.Path, "decisions.json"), peerTrims), peerTelemetry);
#pragma warning restore CA2000

        var peerSettings = new WebHostSettings(
            "127.0.0.1, 127.0.0.1",
            0,
            false,
            Path.Join(peerDir.Path, "templates"),
            Path.Join(peerDir.Path, "assets"),
            peerDb,
            peerRegistry,
            peerDir.Path,
            peerRoot,
            Path.Join(peerDir.Path, "decisions.json"),
            Path.Join(peerDir.Path, "queue.md"),
            Path.Join(peerDir.Path, "traces"));
        await using var peerHost = await RigWebHost.CreateAsync(peerSettings, routes: peerOps, cancellationToken: TestContext.Current.CancellationToken);
        await peerHost.StartAsync(TestContext.Current.CancellationToken);

        // Seed distinct data on local and peer (including machine_url).
        var localStore = new ExplorationStore(DbPath);
        var peerStore = new ExplorationStore(peerDb);
        _ = localStore.UpsertSource(new ExplorationSourceInput("mac-src", "Mac Source", "https://mac.example.com", "blog", "daily", MachineUrl: "https://mac.example.com/atom.xml"));
        _ = localStore.RecordVisit(new RecordVisitRequest("https://mac.example.com/a", RecheckPolicy: "once", Verdict: "kept"));
        _ = peerStore.UpsertSource(new ExplorationSourceInput("linux-src", "Linux Source", "https://linux.example.com", "feed", "hourly", MachineUrl: "https://linux.example.com/rss.xml"));
        _ = peerStore.RecordVisit(new RecordVisitRequest("https://linux.example.com/b", RecheckPolicy: "weekly", Verdict: "watchlist"));

        // Running sync before configuring a peer returns 400.
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/sync/run", "{}")).StatusCode);

        // Invalid peer URL returns 400.
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/sync/peer", """{"peer_url":"ftp://bad"}""")).StatusCode);

        // Save peer URL and verify snapshot exposes sync telemetry.
        var peerBaseUrl = peerHost.Address.AbsoluteUri.TrimEnd('/');
        using var savePeer = await PostAsync("/api/ops/explore/sync/peer", $$"""{"peer_url":"{{peerBaseUrl}}/"}""");
        Assert.Equal(HttpStatusCode.OK, savePeer.StatusCode);
        Assert.Equal(peerBaseUrl, (string?)JsonNode.Parse(await savePeer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["peer_url"]);

        // Trigger outbound sync via /api/ops/explore/sync/run.
        using var run1 = await PostAsync("/api/ops/explore/sync/run", "{}");
        Assert.Equal(HttpStatusCode.OK, run1.StatusCode);
        var run1Json = JsonNode.Parse(await run1.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal("ok", (string?)run1Json["status"]);
        Assert.Equal(1, (int?)run1Json["local_stats"]!["sources_added"]);
        Assert.Equal(1, (int?)run1Json["local_stats"]!["urls_added"]);
        Assert.Equal(1, (int?)run1Json["remote_stats"]!["sources_added"]);
        Assert.Equal(1, (int?)run1Json["remote_stats"]!["urls_added"]);

        // Snapshot includes sync status and merged rows with machine_url preserved across peers.
        using var snap = await _client.GetAsync(new Uri("/api/ops/explore", UriKind.Relative), TestContext.Current.CancellationToken);
        var snapJson = JsonNode.Parse(await snap.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(2, snapJson["sources"]!.AsArray().Count);
        Assert.Equal("https://linux.example.com/rss.xml", localStore.GetSource("linux-src")!.MachineUrl);
        Assert.Equal("https://mac.example.com/atom.xml", peerStore.GetSource("mac-src")!.MachineUrl);
        Assert.Equal("ok", (string?)snapJson["sync"]!["last_status"]);
        Assert.NotNull((string?)snapJson["sync"]!["last_synced_at"]);

        // Re-running sync is idempotent (0 changes on both sides).
        using var run2 = await PostAsync("/api/ops/explore/sync/run", "{}");
        var run2Json = JsonNode.Parse(await run2.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(0, (int?)run2Json["local_stats"]!["sources_added"]);
        Assert.Equal(0, (int?)run2Json["remote_stats"]!["sources_added"]);

        // Peer wire endpoint accepts non-loopback Host (Tailscale) + charset on Content-Type, but rejects cross-origin & non-JSON.
        using var wireContent = new StringContent("""{"sources":[],"urls":[]}""", Encoding.UTF8, "application/json");
        using var wireReq = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/ops/explore/sync", UriKind.Relative)) { Content = wireContent };
        wireReq.Headers.Host = "100.66.13.122:8090";
        using var wireResp = await _client.SendAsync(wireReq, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, wireResp.StatusCode);

        using var badOriginContent = Json("""{"sources":[],"urls":[]}""");
        using var badOriginReq = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/ops/explore/sync", UriKind.Relative)) { Content = badOriginContent };
        badOriginReq.Headers.Add("Origin", "http://evil.test");
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(badOriginReq, TestContext.Current.CancellationToken)).StatusCode);

        using var badType = new StringContent("""{"sources":[],"urls":[]}""", Encoding.UTF8, "text/plain");
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync(new Uri("/api/ops/explore/sync", UriKind.Relative), badType, TestContext.Current.CancellationToken)).StatusCode);

        using var emptyBody = Json("");
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync(new Uri("/api/ops/explore/sync", UriKind.Relative), emptyBody, TestContext.Current.CancellationToken)).StatusCode);

        // Same-origin Origin header is accepted on /api/ops/explore/sync.
        using var sameOriginContent = Json("""{"sources":[],"urls":[]}""");
        using var sameOriginReq = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/ops/explore/sync", UriKind.Relative)) { Content = sameOriginContent };
        sameOriginReq.Headers.Add("Origin", _host.Address.AbsoluteUri.TrimEnd('/'));
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(sameOriginReq, TestContext.Current.CancellationToken)).StatusCode);

        // Explicit peer_url override on /sync/run works without altering saved peer.
        using var explicitRun = await PostAsync("/api/ops/explore/sync/run", $$"""{"peer_url":"{{peerBaseUrl}}"}""");
        Assert.Equal(HttpStatusCode.OK, explicitRun.StatusCode);
        Assert.Equal("ok", (string?)JsonNode.Parse(await explicitRun.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["status"]);

        // Clear peer URL.
        using var cleared = await PostAsync("/api/ops/explore/sync/peer", """{"peer_url":null}""");
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null(JsonNode.Parse(await cleared.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["peer_url"]);
    }

    [Theory]
    [InlineData("127.0.0.1", new[] { "127.0.0.1" })]
    [InlineData("127.0.0.1,100.66.13.122", new[] { "127.0.0.1", "100.66.13.122" })]
    [InlineData(" 127.0.0.1 , localhost , 127.0.0.1 , , LOCALHOST ", new[] { "127.0.0.1", "localhost" })]
    [InlineData("  ,  ", new[] { "localhost" })]
    [InlineData("", new[] { "localhost" })]
    public void ParseBindHosts_splits_trims_deduplicates_and_falls_back(string input, string[] expected)
    {
        Assert.Equal(expected, RigWebHost.ParseBindHosts(input));
    }

    [Fact]
    public async Task Explore_discover_route_supports_explored_vault_url_propose_and_validates_inputs()
    {
        // Validation errors -> 400.
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/discover", """{"mode":"invalid"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/discover", """{"mode":"vault"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/discover", """{"mode":"vault","vault_path":"/definitely/missing/vault-dir-12345"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/discover", """{"mode":"url"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/discover", """{"mode":"url","url":"not-a-url"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/discover", """{"mode":"explored","limit":0}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/discover", """{"mode":"explored","min_mentions":0}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/api/ops/explore/discover", """{"mode":"explored","max_propose":0}""")).StatusCode);

        // Mode: explored.
        var store = new ExplorationStore(DbPath);
        _ = store.RecordVisit(new RecordVisitRequest("https://danluu.com/post-1", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://danluu.com/post-2", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://dropped.example.com/1", Verdict: "dropped"));

        using var exploredResp = await PostAsync("/api/ops/explore/discover", """{"mode":"explored","limit":10}""");
        Assert.Equal(HttpStatusCode.OK, exploredResp.StatusCode);
        var exploredJson = JsonNode.Parse(await exploredResp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Single(exploredJson["candidates"]!.AsArray());
        Assert.Equal("danluu.com", (string?)exploredJson["candidates"]![0]!["host"]);
        Assert.Empty(exploredJson["proposed_ids"]!.AsArray());

        // Mode: vault + propose (paused) + respects tombstones.
        var vaultDir = Path.Join(_dir.Path, "vault");
        Directory.CreateDirectory(Path.Join(vaultDir, "Technical Blogs"));
        await File.WriteAllTextAsync(
            Path.Join(vaultDir, "Technical Blogs", "JVNS.md"),
            "---\nsource: https://jvns.ca/blog/a\n---\nGreat blog.",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(vaultDir, "Technical Blogs", "Tomb.md"),
            "---\nsource: https://tomb.example.com/a\n---\nDeleted blog.",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);
        _ = store.UpsertSource(new ExplorationSourceInput("tomb-src", "Tomb", "https://tomb.example.com", "blog", "weekly"));
        Assert.True(store.DeleteSource("tomb-src"));

        var escapedVault = vaultDir.Replace("\\", "\\\\", StringComparison.Ordinal);
        using var vaultResp = await PostAsync("/api/ops/explore/discover", $$"""{"mode":"vault","vault_path":"{{escapedVault}}","propose":true,"max_propose":5}""");
        Assert.Equal(HttpStatusCode.OK, vaultResp.StatusCode);
        var vaultJson = JsonNode.Parse(await vaultResp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Single(vaultJson["candidates"]!.AsArray());
        Assert.Equal("jvns.ca", (string?)vaultJson["candidates"]![0]!["host"]);
        Assert.Equal(["jvns_ca"], vaultJson["proposed_ids"]!.AsArray().Select(n => (string)n!).ToArray());
        Assert.False(store.GetSource("jvns_ca")!.Enabled);

        // create_only refuses to overwrite an existing active or tombstoned source ID.
        using var collisionActive = await PostAsync("/api/ops/explore/sources", """{"id":"jvns_ca","name":"Other","url":"https://other.example.com","kind":"blog","cadence":"weekly","create_only":true}""");
        Assert.Equal(HttpStatusCode.BadRequest, collisionActive.StatusCode);
        Assert.Equal("https://jvns.ca", store.GetSource("jvns_ca")!.Url);

        using var collisionTombstone = await PostAsync("/api/ops/explore/sources", """{"id":"tomb-src","name":"Resurrect Attempt","url":"https://other2.example.com","kind":"blog","cadence":"weekly","create_only":true}""");
        Assert.Equal(HttpStatusCode.BadRequest, collisionTombstone.StatusCode);
        Assert.Null(store.GetSource("tomb-src"));

        // Mode: url + probe_feeds using an injected fake HttpClient (no live network).
        using var stubDir = new TempDir();
        var stubRoot = Path.Join(stubDir.Path, "personal");
        Directory.CreateDirectory(stubRoot);
        Directory.CreateDirectory(Path.Join(stubDir.Path, "config"));
        var stubRegistry = Path.Join(stubDir.Path, "config", "managed-projects.json");
        await File.WriteAllTextAsync(stubRegistry, """{"projects":[]}""", Encoding.UTF8, TestContext.Current.CancellationToken);

        using var stubHandler = new StubHttpHandler((req, _) =>
        {
            var uri = req.RequestUri!.AbsoluteUri;
            if (uri == "https://blogroll.example.org/links")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""<html><body><a href="https://example-indie.dev/p1">Indie</a></body></html>""", Encoding.UTF8, "text/html"),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, req.RequestUri),
                });
            }

            if (uri == "https://example-indie.dev/")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""<html><head><title>Indie Dev</title><link rel="alternate" type="application/rss+xml" href="/rss.xml"></head></html>""", Encoding.UTF8, "text/html"),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, req.RequestUri),
                });
            }

            if (uri == "https://example-indie.dev/rss.xml")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""<?xml version="1.0"?><rss version="2.0"><channel><title>Indie Dev</title></channel></rss>""", Encoding.UTF8, "application/rss+xml"),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, req.RequestUri),
                });
            }

            if (uri == "https://timeout.example.org/links")
            {
                throw new TaskCanceledException("simulated timeout");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using var stubHttp = new HttpClient(stubHandler);
        var stubSettings = new WebHostSettings(
            "127.0.0.1",
            0,
            false,
            Path.Join(stubDir.Path, "templates"),
            Path.Join(stubDir.Path, "assets"),
            Path.Join(stubDir.Path, "rig.db"),
            stubRegistry,
            stubDir.Path,
            stubRoot,
            Path.Join(stubDir.Path, "decisions.json"),
            Path.Join(stubDir.Path, "queue.md"),
            Path.Join(stubDir.Path, "traces"));
        await using var stubHost = await RigWebHost.CreateAsync(
            stubSettings,
            routes: _ops,
            cancellationToken: TestContext.Current.CancellationToken,
            exploreHttp: stubHttp);
        await stubHost.StartAsync(TestContext.Current.CancellationToken);
        using var stubClient = new HttpClient { BaseAddress = stubHost.Address };
        using var urlBody = Json("""{"mode":"url","url":"https://blogroll.example.org/links","probe_feeds":true}""");
        using var urlResp = await stubClient.PostAsync(new Uri("/api/ops/explore/discover", UriKind.Relative), urlBody, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, urlResp.StatusCode);
        var urlJson = JsonNode.Parse(await urlResp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Single(urlJson["candidates"]!.AsArray());
        Assert.Equal("Indie Dev", (string?)urlJson["candidates"]![0]!["display_name"]);
        Assert.Equal("https://example-indie.dev/rss.xml", (string?)urlJson["candidates"]![0]!["feed_url"]);
        Assert.True((bool?)urlJson["candidates"]![0]!["feed_detected"]);
        Assert.Equal(1, (int?)urlJson["stats"]!["feeds_detected"]);

        // Timeout during URL discovery returns 503 JSON error envelope instead of 500.
        using var timeoutBody = Json("""{"mode":"url","url":"https://timeout.example.org/links"}""");
        using var timeoutResp = await stubClient.PostAsync(new Uri("/api/ops/explore/discover", UriKind.Relative), timeoutBody, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, timeoutResp.StatusCode);
        Assert.Contains("Timed out", (string?)JsonNode.Parse(await timeoutResp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["error"], StringComparison.OrdinalIgnoreCase);
    }

    private static ByteArrayContent Json(string body)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    private async Task<HttpResponseMessage> PostAsync(string path, string body)
    {
        using var content = Json(body);
        return await _client.PostAsync(new Uri(path, UriKind.Relative), content, TestContext.Current.CancellationToken);
    }

    private sealed class EmptyQueueSource : IQueueSource
    {
        public IReadOnlyList<string> Repositories(string registry) => [];

        public Task<IReadOnlyList<QueueItem>> FetchAsync(string repo, string kind, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<QueueItem>>([]);

        public Task<QueueItem> ObserveAsync(QueueItem item, CancellationToken cancellationToken) => Task.FromResult(item);

        public Task<IReadOnlyList<QueueActivity>> ActivityAsync(QueueItem item, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<QueueActivity>>([]);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
