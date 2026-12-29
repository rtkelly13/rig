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

        // Add custom website with cron & timezone.
        using var added = await PostAsync("/api/ops/explore/sources", """
            {
              "name": "Rust Blog",
              "url": "https://blog.rust-lang.org/",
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
        Assert.Equal("0 9 * * 1-5", (string?)addedJson["schedule_cron"]);
        Assert.True((bool?)addedJson["is_due"]);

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
}
