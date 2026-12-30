using System.Net;
using System.Text;
using System.Text.Json;
using Rig.Core.Exploration;
using Rig.Core.Tests.Otel;
using Rig.Core.Text;

namespace Rig.Core.Tests.Exploration;

public sealed class ExplorationStoreTests : IDisposable
{
    private static readonly JsonSerializerOptions SnakeJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly TempDir _temp = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));

    private string DbPath => Path.Join(_temp.Path, "rig.db");

    private ExplorationStore Store => new(DbPath, _clock);

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Checked_in_catalog_loads_and_seeds_idempotently_without_clobbering_user_edits()
    {
        var repoRoot = FindRepoRoot();
        var catalog = ExplorationCatalog.Load(Path.Join(repoRoot, "config", "exploration-sources.json"));
        Assert.Equal(9, catalog.Count);

        var first = Store.SeedSources(catalog);
        Assert.Equal(9, first.Added);
        Assert.Equal(0, first.Skipped);
        Assert.Equal(9, first.Total);

        // User edits a seeded source, disables another, and adds a custom source.
        _ = Store.SetSourceEnabled("hacker-news", enabled: false);
        _ = Store.UpsertSource(new ExplorationSourceInput(
            Id: "dotnet-blog",
            Name: ".NET Blog (Custom)",
            Url: "https://devblogs.microsoft.com/dotnet/",
            Kind: "blog",
            Cadence: "weekdays",
            ScheduleCron: "0 9 * * 1-5",
            Timezone: "Europe/London",
            Priority: "high",
            MaxItems: 20,
            Enabled: true,
            Topics: "dotnet,aot",
            Notes: "User override"));

        // Re-seeding preserves every user edit and deactivation.
        var second = Store.SeedSources(catalog);
        Assert.Equal(0, second.Added);
        Assert.Equal(9, second.Skipped);

        var hn = Store.GetSource("hacker-news");
        Assert.NotNull(hn);
        Assert.False(hn.Enabled);

        var dotnet = Store.GetSource("dotnet-blog");
        Assert.NotNull(dotnet);
        Assert.Equal(".NET Blog (Custom)", dotnet.Name);
        Assert.Equal("0 9 * * 1-5", dotnet.ScheduleCron);
        Assert.Equal(20, dotnet.MaxItems);
    }

    [Fact]
    public void Catalog_load_errors_on_missing_file_and_invalid_json()
    {
        Assert.Throws<FileNotFoundException>(() => ExplorationCatalog.Load(Path.Join(_temp.Path, "missing.json")));
        var bad = Path.Join(_temp.Path, "bad.json");
        File.WriteAllText(bad, "null");
        Assert.Throws<JsonInputException>(() => ExplorationCatalog.Load(bad));

        Assert.Throws<ArgumentException>(() => Store.SeedSources([new ExplorationSourceInput("x", " ", "https://example.com", "blog", "daily")]));
    }

    [Fact]
    public void Source_crud_validates_urls_uniqueness_schedules_and_reset_due()
    {
        var created = Store.UpsertSource(new ExplorationSourceInput(
            Id: null,
            Name: "Rust Blog",
            Url: "https://www.blog.rust-lang.org/?utm_source=test",
            Kind: "blog",
            Cadence: "weekly",
            ScheduleCron: "0 8 * * 1",
            Timezone: "Europe/London",
            Priority: "high",
            MaxItems: 12,
            Enabled: true,
            Topics: "rust,compilers",
            Notes: "Official blog"));

        Assert.Equal("rust-blog", created.Id);
        Assert.Equal("https://blog.rust-lang.org", created.Url);
        Assert.Equal("0 8 * * 1", created.ScheduleCron);
        Assert.Null(created.NextCheckAt);

        // Duplicate normalized URL under a different id is refused cleanly.
        var dup = Assert.Throws<ArgumentException>(() => Store.UpsertSource(new ExplorationSourceInput(
            Id: "rust-dup",
            Name: "Duplicate",
            Url: "https://blog.rust-lang.org/",
            Kind: "blog",
            Cadence: "daily")));
        Assert.Contains("rust-blog", dup.Message, StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => Store.UpsertSource(new ExplorationSourceInput(
            Id: "blank",
            Name: " ",
            Url: "https://example.com",
            Kind: "blog",
            Cadence: "daily")));

        // Record a visit to the source URL -> sets last_checked_at and next_check_at.
        _ = Store.RecordVisit(new RecordVisitRequest("https://blog.rust-lang.org/", RecheckPolicy: "weekly", Verdict: "feed"));
        var checkedSource = Store.GetSource("rust-blog")!;
        Assert.NotNull(checkedSource.LastCheckedAt);
        Assert.NotNull(checkedSource.NextCheckAt);
        Assert.Empty(Store.ListSources(dueOnly: true));

        // Updating schedule recalculates next_check_at from last_checked_at.
        var updated = Store.UpsertSource(new ExplorationSourceInput(
            Id: "rust-blog",
            Name: "Rust Blog",
            Url: "https://blog.rust-lang.org",
            Kind: "blog",
            Cadence: "hourly",
            ScheduleCron: null,
            Timezone: "UTC",
            Priority: "normal",
            MaxItems: 8,
            Enabled: true));
        Assert.Equal(ExplorationSchedule.FormatUtc(_clock.GetUtcNow().AddHours(1)), updated.NextCheckAt);

        // ResetDue clears next_check_at immediately.
        var reset = Store.ResetSourceDue("rust-blog");
        Assert.NotNull(reset);
        Assert.Null(reset.NextCheckAt);
        Assert.Single(Store.ListSources(dueOnly: true));

        // Upsert with ResetDue = true also clears next_check_at.
        _ = Store.RecordVisit(new RecordVisitRequest("https://blog.rust-lang.org/", SourceId: "rust-blog"));
        var viaUpsert = Store.UpsertSource(new ExplorationSourceInput(
            Id: "rust-blog", Name: "Rust Blog", Url: "https://blog.rust-lang.org", Kind: "blog", Cadence: "daily", ResetDue: true));
        Assert.Null(viaUpsert.NextCheckAt);

        // Toggle & delete & missing id handling.
        Assert.Null(Store.SetSourceEnabled("missing", false));
        Assert.Null(Store.ResetSourceDue("missing"));
        Assert.False(Store.DeleteSource("missing"));
        Assert.False(Store.SetSourceEnabled("rust-blog", false)!.Enabled);
        Assert.Single(Store.ListSources(enabled: false));
        Assert.Empty(Store.ListSources(enabled: true));
        Assert.True(Store.DeleteSource("rust-blog"));
        Assert.Null(Store.GetSource("rust-blog"));
    }

    [Fact]
    public void Record_check_policy_update_and_snapshot_track_visited_urls_and_stats()
    {
        _ = Store.UpsertSource(new ExplorationSourceInput("hn", "Hacker News", "https://news.ycombinator.com/", "feed", "daily", Priority: "high"));
        _ = Store.UpsertSource(new ExplorationSourceInput("paused", "Paused", "https://example.org/", "blog", "weekly", Enabled: false));

        // Before recording: never_seen, or in_vault / starred when present in vault context.
        var before = Store.CheckUrl("https://news.ycombinator.com/?utm_source=x");
        Assert.Equal("due", before.Status);
        Assert.Equal("never_seen", before.Reason);
        Assert.Equal("https://news.ycombinator.com", before.NormalizedUrl);

        var vault = new ExplorationVaultContext(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["https://example.com/article"] = "Resources/Article.md" },
            new HashSet<string>(StringComparer.Ordinal) { "https://github.com/org/repo" });
        Assert.Equal("in_vault", Store.CheckUrl("https://www.example.com/article/", vault).Reason);
        Assert.Equal("starred", Store.CheckUrl("https://github.com/org/repo", vault).Reason);

        // Record first visit with tracking params.
        var firstVisit = Store.RecordVisit(new RecordVisitRequest(
            RawUrl: "https://news.ycombinator.com/?utm_campaign=test",
            RecheckPolicy: "daily",
            Verdict: "feed",
            Reason: "front page",
            Etag: "\"v1\"",
            ContentHash: "abc123"));
        Assert.Equal(1, firstVisit.VisitCount);
        Assert.Equal("hn", firstVisit.SourceId);
        Assert.Equal("news.ycombinator.com", firstVisit.Host);
        Assert.Equal("not_due_yet", Store.CheckUrl("https://news.ycombinator.com").Reason);

        // Advance clock by 25 hours -> recheck_due!
        _clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal("recheck_due", Store.CheckUrl("https://news.ycombinator.com").Reason);

        // Second visit increments visit_count and preserves first_seen_at & existing metadata when omitted.
        var secondVisit = Store.RecordVisit(new RecordVisitRequest("https://news.ycombinator.com/"));
        Assert.Equal(2, secondVisit.VisitCount);
        Assert.Equal(firstVisit.FirstSeenAt, secondVisit.FirstSeenAt);
        Assert.NotEqual(firstVisit.LastSeenAt, secondVisit.LastSeenAt);
        Assert.Equal("daily", secondVisit.RecheckPolicy);
        Assert.Equal("feed", secondVisit.Verdict);
        Assert.Equal("\"v1\"", secondVisit.Etag);

        // Record a settled once-only article.
        var article = Store.RecordVisit(new RecordVisitRequest(
            "https://example.com/deep_dive%201",
            RecheckPolicy: "once",
            Verdict: "kept",
            NotePath: "Resources/DeepDive.md",
            Reason: "great writeup"));
        Assert.Equal("already_visited_once", Store.CheckUrl(article.RawUrl).Reason);

        // Inline policy update changes policy, recomputes next_check_at, and updates/clears verdict & reason.
        var promoted = Store.UpdateUrlPolicy(article.RawUrl, recheckPolicy: "always", verdict: "reference", updateVerdict: true, reason: "living doc", updateReason: true);
        Assert.NotNull(promoted);
        Assert.Equal("always", promoted.RecheckPolicy);
        Assert.Equal("reference", promoted.Verdict);
        Assert.Equal("living doc", promoted.Reason);
        Assert.Equal("recheck_due", Store.CheckUrl(article.RawUrl).Reason);

        var cleared = Store.UpdateUrlPolicy(article.NormalizedUrl, recheckPolicy: "once", verdict: "", updateVerdict: true, reason: "", updateReason: true);
        Assert.NotNull(cleared);
        Assert.Null(cleared.Verdict);
        Assert.Null(cleared.Reason);
        Assert.Null(cleared.NextCheckAt);
        Assert.Null(Store.UpdateUrlPolicy("https://missing.example.com/nope", "daily"));

        // Search and filter tracked URLs.
        Assert.Single(Store.ListUrls(query: "deep_dive"));
        Assert.Single(Store.ListUrls(host: "news.ycombinator.com"));
        Assert.Single(Store.ListUrls(policy: "daily"));

        // Snapshot computes summary stats accurately.
        var snap = Store.GetSnapshot(enabled: true);
        Assert.Single(snap.Sources);
        Assert.Equal(1, snap.Stats.ActiveSources);
        Assert.Equal(0, snap.Stats.DueSources);
        Assert.Equal(1, snap.Stats.DisabledSources);
        Assert.Equal(2, snap.Stats.TrackedUrls);
        Assert.NotNull(snap.Stats.NextScheduledCheck);

        // Advance past next_check_at so next_scheduled_check falls back to earliest past-due.
        _clock.Advance(TimeSpan.FromDays(2));
        var pastDueSnap = Store.GetSnapshot();
        Assert.Equal(1, pastDueSnap.Stats.DueSources);
        Assert.Equal(1, pastDueSnap.Stats.DueUrls);
        Assert.NotNull(pastDueSnap.Stats.NextScheduledCheck);
    }

    [Fact]
    public void Tombstones_hide_deleted_sources_free_url_for_reuse_and_allow_resurrection()
    {
        var created = Store.UpsertSource(new ExplorationSourceInput("rust", "Rust Blog", "https://blog.rust-lang.org/", "blog", "weekly"));
        _ = Store.RecordVisit(new RecordVisitRequest("https://blog.rust-lang.org/", RecheckPolicy: "weekly"));
        Assert.NotNull(Store.GetSource("rust")!.LastCheckedAt);

        // Delete tombstones the source; deleting a second time returns false.
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(Store.DeleteSource("rust"));
        Assert.False(Store.DeleteSource("rust"));
        Assert.Null(Store.GetSource("rust"));
        Assert.Empty(Store.ListSources());
        Assert.Null(Store.SetSourceEnabled("rust", false));
        Assert.Null(Store.ResetSourceDue("rust"));

        // Export still includes the tombstone so peer sync can propagate the deletion.
        var exported = Store.ExportSyncPayload();
        var tombstoned = Assert.Single(exported.Sources);
        Assert.Equal("rust", tombstoned.Id);
        Assert.NotNull(tombstoned.DeletedAt);

        // Another source id can now claim the tombstoned URL cleanly.
        var replacement = Store.UpsertSource(new ExplorationSourceInput("rust-v2", "Rust Blog V2", "https://blog.rust-lang.org/", "blog", "daily"));
        Assert.Equal("rust-v2", replacement.Id);

        // Delete replacement, then resurrect original id via UpsertSource -> starts fresh with deleted_at = null.
        Assert.True(Store.DeleteSource("rust-v2"));
        _clock.Advance(TimeSpan.FromMinutes(5));
        var resurrected = Store.UpsertSource(new ExplorationSourceInput("rust", "Rust Blog Revived", "https://blog.rust-lang.org/", "blog", "daily"));
        Assert.Null(resurrected.DeletedAt);
        Assert.Null(resurrected.LastCheckedAt);
        Assert.Equal("Rust Blog Revived", resurrected.Name);

        // SeedSources resurrects a tombstoned default while skipping active defaults.
        Assert.True(Store.DeleteSource("rust"));
        var seeded = Store.SeedSources([new ExplorationSourceInput("rust", "Rust Seeded", "https://blog.rust-lang.org/", "blog", "weekly")]);
        Assert.Equal(1, seeded.Added);
        Assert.Equal("Rust Seeded", Store.GetSource("rust")!.Name);
        Assert.Equal(created.Id, resurrected.Id);
    }

    [Fact]
    public void Sync_state_validates_peer_url_tracks_telemetry_and_clears()
    {
        Assert.Equal(ExplorationSyncState.Empty, Store.GetSyncState());

        Assert.Throws<ArgumentException>(() => Store.SetSyncPeer(""));
        Assert.Throws<ArgumentException>(() => Store.SetSyncPeer("ftp://dev-linux:8090"));
        Assert.Throws<ArgumentException>(() => Store.SetSyncPeer("http://user:pass@dev-linux:8090"));
        Assert.Throws<ArgumentException>(() => Store.SetSyncPeer("http://dev-linux:8090?a=1"));
        Assert.Throws<ArgumentException>(() => Store.SetSyncPeer("http://dev-linux:8090#frag"));

        var saved = Store.SetSyncPeer("  https://dev-linux.tailnet.ts.net/// ");
        Assert.Equal("https://dev-linux.tailnet.ts.net", saved.PeerUrl);
        Assert.Null(saved.LastSyncedAt);
        Assert.Null(saved.LastStatus);

        var ok = Store.RecordSyncResult("https://dev-linux.tailnet.ts.net/", "ok", null);
        Assert.Equal("ok", ok.LastStatus);
        Assert.NotNull(ok.LastSyncedAt);
        Assert.Null(ok.LastError);

        // Subsequent failure against same peer preserves last_synced_at while recording error.
        _clock.Advance(TimeSpan.FromMinutes(15));
        var err = Store.RecordSyncResult("https://dev-linux.tailnet.ts.net", "error", "connection refused");
        Assert.Equal("error", err.LastStatus);
        Assert.Equal(ok.LastSyncedAt, err.LastSyncedAt);
        Assert.Equal("connection refused", err.LastError);

        // Changing to a different peer resets stale telemetry.
        var switched = Store.SetSyncPeer("http://100.66.13.122:8090/");
        Assert.Equal("http://100.66.13.122:8090", switched.PeerUrl);
        Assert.Null(switched.LastSyncedAt);
        Assert.Null(switched.LastStatus);
        Assert.Null(switched.LastError);

        Assert.Throws<ArgumentException>(() => Store.RecordSyncResult("http://100.66.13.122:8090", " ", null));
        Assert.Equal(ExplorationSyncState.Empty, Store.ClearSyncPeer());
        Assert.Equal(ExplorationSyncState.Empty, Store.GetSyncState());
    }

    [Fact]
    public void Merge_is_commutative_idempotent_and_handles_tombstones_collisions_swaps_and_url_metadata()
    {
        var clockA = new ManualClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var clockB = new ManualClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var storeA = new ExplorationStore(Path.Join(_temp.Path, "peer-a.db"), clockA);
        var storeB = new ExplorationStore(Path.Join(_temp.Path, "peer-b.db"), clockB);

        // Shared initial state at T0.
        _ = storeA.UpsertSource(new ExplorationSourceInput("hn", "Hacker News", "https://news.ycombinator.com", "feed", "daily"));
        _ = storeA.UpsertSource(new ExplorationSourceInput("swap-a", "Swap A", "https://swap-one.example.com", "blog", "weekly"));
        _ = storeA.UpsertSource(new ExplorationSourceInput("swap-b", "Swap B", "https://swap-two.example.com", "blog", "weekly"));
        _ = storeA.UpsertSource(new ExplorationSourceInput("to-delete", "Delete Me", "https://delete.example.com", "docs", "monthly"));
        _ = storeA.RecordVisit(new RecordVisitRequest("https://example.com/post", RecheckPolicy: "once", SourceId: "hn", Verdict: "kept", NotePath: "Resources/Post.md", Reason: "solid", Etag: "e1", ContentHash: "h1"));
        _ = storeA.RecordVisit(new RecordVisitRequest("https://example.com/policy-test", RecheckPolicy: "daily", Verdict: "watchlist", Reason: "watch"));
        _ = storeB.MergeSyncPayload(storeA.ExportSyncPayload());

        // Divergent edits on A and B:
        // 1) A visits hn at T+10m (advances last_checked_at), while B changes hn cadence to hourly at T+20m.
        clockA.Advance(TimeSpan.FromMinutes(10));
        _ = storeA.RecordVisit(new RecordVisitRequest("https://news.ycombinator.com", RecheckPolicy: "daily"));
        clockB.Advance(TimeSpan.FromMinutes(20));
        _ = storeB.UpsertSource(new ExplorationSourceInput("hn", "HN Renamed", "https://news.ycombinator.com", "feed", "hourly"));

        // 2) B deletes 'to-delete' at T+20m.
        Assert.True(storeB.DeleteSource("to-delete"));

        // 3) A and B independently create DIFFERENT source IDs claiming the same URL (B is newer -> B wins, A tombstoned).
        _ = storeA.UpsertSource(new ExplorationSourceInput("collide-a", "Collide A", "https://collide.example.com", "blog", "weekly"));
        _ = storeB.UpsertSource(new ExplorationSourceInput("collide-b", "Collide B", "https://collide.example.com", "blog", "daily"));

        // 4) B swaps URLs of swap-a and swap-b (testing two-phase update with partial unique index).
        _ = storeB.UpsertSource(new ExplorationSourceInput("swap-a", "Swap A", "https://temp-swap.example.com", "blog", "weekly"));
        _ = storeB.UpsertSource(new ExplorationSourceInput("swap-b", "Swap B", "https://swap-one.example.com", "blog", "weekly"));
        _ = storeB.UpsertSource(new ExplorationSourceInput("swap-a", "Swap A", "https://swap-two.example.com", "blog", "weekly"));

        // 5) B visits post without metadata at T+20m -> should preserve A's verdict/note_path/etag/content_hash.
        _ = storeB.RecordVisit(new RecordVisitRequest("https://example.com/post"));

        // 6) B explicitly clears verdict & reason and switches policy-test to once at T+25m -> explicit clear wins.
        clockB.Advance(TimeSpan.FromMinutes(5));
        _ = storeB.UpdateUrlPolicy("https://example.com/policy-test", recheckPolicy: "once", verdict: "", updateVerdict: true, reason: "", updateReason: true);

        // Snapshot both before syncing so we can verify both merge directions converge identically.
        var payloadA = storeA.ExportSyncPayload();
        var payloadB = storeB.ExportSyncPayload();

        var statsA = storeA.MergeSyncPayload(payloadB);
        var statsB = storeB.MergeSyncPayload(payloadA);
        Assert.True(statsA.SourcesAdded + statsA.SourcesUpdated + statsA.SourcesTombstoned > 0);
        Assert.True(statsB.SourcesAdded + statsB.SourcesUpdated + statsB.SourcesTombstoned > 0);

        // Both peers must converge to the exact same payload (commutativity).
        var convergedA = storeA.ExportSyncPayload();
        var convergedB = storeB.ExportSyncPayload();
        Assert.Equal(convergedA.Sources, convergedB.Sources);
        Assert.Equal(convergedA.Urls, convergedB.Urls);

        // Re-running merge in either direction is a 0-change no-op (idempotency).
        Assert.Equal(ExplorationSyncMergeStats.Zero, storeA.MergeSyncPayload(convergedB));
        Assert.Equal(ExplorationSyncMergeStats.Zero, storeB.MergeSyncPayload(convergedA));

        // Verify semantic merge outcomes:
        var hn = storeA.GetSource("hn")!;
        Assert.Equal("HN Renamed", hn.Name);
        Assert.Equal("hourly", hn.Cadence);
        Assert.NotNull(hn.LastCheckedAt);
        Assert.Equal(ExplorationSchedule.FormatUtc(clockA.GetUtcNow().AddHours(1)), hn.NextCheckAt);

        Assert.Null(storeA.GetSource("to-delete"));
        Assert.Null(storeA.GetSource("collide-a"));
        Assert.NotNull(storeA.GetSource("collide-b"));
        Assert.Equal("https://swap-two.example.com", storeA.GetSource("swap-a")!.Url);
        Assert.Equal("https://swap-one.example.com", storeA.GetSource("swap-b")!.Url);

        var post = Assert.Single(storeA.ListUrls(query: "example.com/post"));
        Assert.Equal(2, post.VisitCount);
        Assert.Equal("kept", post.Verdict);
        Assert.Equal("Resources/Post.md", post.NotePath);
        Assert.Equal("e1", post.Etag);
        Assert.Equal("h1", post.ContentHash);

        var policyTest = Assert.Single(storeA.ListUrls(query: "policy-test"));
        Assert.Equal("once", policyTest.RecheckPolicy);
        Assert.Null(policyTest.NextCheckAt);
        Assert.Null(policyTest.Verdict);
        Assert.Null(policyTest.Reason);
    }

    [Fact]
    public async Task Sync_client_exchanges_payloads_and_records_success_and_failure_telemetry()
    {
        var remoteStore = new ExplorationStore(Path.Join(_temp.Path, "remote.db"), _clock);
        _ = Store.UpsertSource(new ExplorationSourceInput("local-src", "Local Source", "https://local.example.com", "blog", "daily"));
        _ = remoteStore.UpsertSource(new ExplorationSourceInput("remote-src", "Remote Source", "https://remote.example.com", "feed", "hourly"));

        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        using var handler = new StubSyncHandler(async (req, ct) =>
        {
            Assert.Equal("https://peer.ts.net/api/ops/explore/sync", req.RequestUri!.AbsoluteUri);
            var incoming = JsonSerializer.Deserialize<ExplorationSyncPayload>(await req.Content!.ReadAsStringAsync(ct), jsonOptions)!;
            var remoteStats = remoteStore.MergeSyncPayload(incoming);
            var exchange = new ExplorationSyncExchange(remoteStore.ExportSyncPayload(), remoteStats);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(exchange, jsonOptions), Encoding.UTF8, "application/json"),
            };
        });
        using var http = new HttpClient(handler);
        var client = new ExplorationSyncClient(http, _clock);

        var result = await client.SyncAsync(Store, "https://peer.ts.net/", TestContext.Current.CancellationToken);
        Assert.Equal("ok", result.Status);
        Assert.Equal("https://peer.ts.net", result.PeerUrl);
        Assert.Equal(1, result.LocalStats.SourcesAdded);
        Assert.Equal(1, result.RemoteStats!.SourcesAdded);
        Assert.NotNull(Store.GetSource("remote-src"));
        Assert.NotNull(remoteStore.GetSource("local-src"));
        Assert.Equal("ok", Store.GetSyncState().LastStatus);

        // Non-2xx JSON error envelope records failure telemetry cleanly.
        using var errorHandler = new StubSyncHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("""{"error":"database locked"}""", Encoding.UTF8, "application/json"),
        }));
        using var errHttp = new HttpClient(errorHandler);
        var failed = await new ExplorationSyncClient(errHttp, _clock).SyncAsync(Store, "https://peer.ts.net", TestContext.Current.CancellationToken);
        Assert.Equal("error", failed.Status);
        Assert.Equal("database locked", failed.Error);
        Assert.Equal("error", Store.GetSyncState().LastStatus);
        Assert.Equal("database locked", Store.GetSyncState().LastError);

        // Network exception with recordState: false leaves stored state untouched.
        using var throwHandler = new StubSyncHandler((_, _) => throw new HttpRequestException("host unreachable"));
        using var throwHttp = new HttpClient(throwHandler);
        var adHoc = await new ExplorationSyncClient(throwHttp, _clock).SyncAsync(Store, "https://other.ts.net", recordState: false, TestContext.Current.CancellationToken);
        Assert.Equal("error", adHoc.Status);
        Assert.Equal("host unreachable", adHoc.Error);
        Assert.Equal("https://peer.ts.net", Store.GetSyncState().PeerUrl);

        // Plain-text HTTP error, empty JSON payload, timeout, and caller cancellation.
        using var plainErrHandler = new StubSyncHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent("bad gateway", Encoding.UTF8, "text/plain"),
        }));
        using var plainErrHttp = new HttpClient(plainErrHandler);
        var plainErr = await new ExplorationSyncClient(plainErrHttp, _clock).SyncAsync(Store, "https://peer.ts.net", recordState: false, TestContext.Current.CancellationToken);
        Assert.Equal("error", plainErr.Status);
        Assert.Contains("502", plainErr.Error, StringComparison.Ordinal);

        using var emptyPayloadHandler = new StubSyncHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"payload":null,"stats":{"sources_added":0,"sources_updated":0,"sources_tombstoned":0,"urls_added":0,"urls_updated":0}}""", Encoding.UTF8, "application/json"),
        }));
        using var emptyPayloadHttp = new HttpClient(emptyPayloadHandler);
        var emptyPayload = await new ExplorationSyncClient(emptyPayloadHttp, _clock).SyncAsync(Store, "https://peer.ts.net", recordState: false, TestContext.Current.CancellationToken);
        Assert.Equal("error", emptyPayload.Status);
        Assert.Contains("empty sync payload", emptyPayload.Error, StringComparison.Ordinal);

        using var timeoutHandler = new StubSyncHandler((_, _) => throw new TaskCanceledException("timeout"));
        using var timeoutHttp = new HttpClient(timeoutHandler);
        var timedOut = await new ExplorationSyncClient(timeoutHttp, _clock).SyncAsync(Store, "https://peer.ts.net", recordState: false, TestContext.Current.CancellationToken);
        Assert.Equal("error", timedOut.Status);
        Assert.Contains("timed out", timedOut.Error, StringComparison.Ordinal);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        using var cancelHandler = new StubSyncHandler((_, ct) => Task.FromCanceled<HttpResponseMessage>(ct));
        using var cancelHttp = new HttpClient(cancelHandler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ExplorationSyncClient(cancelHttp, _clock).SyncAsync(Store, "https://peer.ts.net", cts.Token));
    }

    [Fact]
    public void Merge_handles_equal_timestamps_reset_due_schedule_advance_and_url_recheck_recompute()
    {
        var clockA = new ManualClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var clockB = new ManualClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var storeA = new ExplorationStore(Path.Join(_temp.Path, "tie-a.db"), clockA);
        var storeB = new ExplorationStore(Path.Join(_temp.Path, "tie-b.db"), clockB);

        // Equal updated_at edits on both sides must converge deterministically in both directions.
        _ = storeA.UpsertSource(new ExplorationSourceInput("tie", "Alpha Name", "https://tie.example.com", "blog", "daily"));
        _ = storeB.UpsertSource(new ExplorationSourceInput("tie", "Beta Name", "https://tie.example.com", "blog", "weekly"));

        // Explicit ResetSourceDue on B (later updated_at, same schedule) clears next_check_at.
        _ = storeA.UpsertSource(new ExplorationSourceInput("reset-me", "Reset Me", "https://reset.example.com", "blog", "daily"));
        _ = storeA.RecordVisit(new RecordVisitRequest("https://reset.example.com", SourceId: "reset-me"));
        _ = storeB.MergeSyncPayload(storeA.ExportSyncPayload());
        clockB.Advance(TimeSpan.FromMinutes(5));
        _ = storeB.ResetSourceDue("reset-me");

        // Same schedule, A checks later (last_checked_at advances) while B edited notes later -> preserves A's newer next_check_at.
        _ = storeA.UpsertSource(new ExplorationSourceInput("checked-later", "Checked", "https://checked.example.com", "blog", "daily"));
        _ = storeB.MergeSyncPayload(storeA.ExportSyncPayload());
        clockA.Advance(TimeSpan.FromMinutes(10));
        _ = storeA.RecordVisit(new RecordVisitRequest("https://checked.example.com", SourceId: "checked-later"));
        clockB.Advance(TimeSpan.FromMinutes(20));
        _ = storeB.UpsertSource(new ExplorationSourceInput("checked-later", "Checked", "https://checked.example.com", "blog", "daily", Notes: "new note"));

        // URL visited later on A while B updated policy to weekly earlier -> next_check_at recomputed from newer last_seen_at.
        _ = storeA.RecordVisit(new RecordVisitRequest("https://recompute.example.com/1", RecheckPolicy: "daily"));
        _ = storeB.MergeSyncPayload(storeA.ExportSyncPayload());
        clockA.Advance(TimeSpan.FromMinutes(30));
        _ = storeA.RecordVisit(new RecordVisitRequest("https://recompute.example.com/1"));
        clockB.Advance(TimeSpan.FromMinutes(40));
        _ = storeB.UpdateUrlPolicy("https://recompute.example.com/1", recheckPolicy: "weekly");

        var snapA = storeA.ExportSyncPayload();
        var snapB = storeB.ExportSyncPayload();
        _ = storeA.MergeSyncPayload(snapB);
        _ = storeB.MergeSyncPayload(snapA);

        Assert.Equal(storeA.ExportSyncPayload().Sources, storeB.ExportSyncPayload().Sources);
        Assert.Equal(storeA.ExportSyncPayload().Urls, storeB.ExportSyncPayload().Urls);
        Assert.Null(storeA.GetSource("reset-me")!.NextCheckAt);
        Assert.NotNull(storeA.GetSource("checked-later")!.NextCheckAt);
        Assert.Equal("weekly", Assert.Single(storeA.ListUrls(query: "recompute.example.com")).RecheckPolicy);

        // Validation rejects a sync source with a blank name.
        Assert.Throws<ArgumentException>(() => storeA.MergeSyncPayload(new ExplorationSyncPayload(
            [new ExplorationSource("bad", " ", "https://bad.example.com", "blog", "daily", null, "UTC", "normal", 10, true, "", "", null, null, "2026-06-15T10:00:00Z")],
            [])));
    }

    [Fact]
    public async Task Equal_timestamp_metadata_resurrection_schedule_and_inflight_peer_clear_behave_safely()
    {
        var clockA = new ManualClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var clockB = new ManualClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var storeA = new ExplorationStore(Path.Join(_temp.Path, "edge-a.db"), clockA);
        var storeB = new ExplorationStore(Path.Join(_temp.Path, "edge-b.db"), clockB);

        // 1) Equal timestamps differing only in notes/topics/priority/kind/timezone/max_items and URL etag/content_hash must converge identically.
        _ = storeA.UpsertSource(new ExplorationSourceInput("meta", "Same Name", "https://meta.example.com", "blog", "daily", Timezone: "UTC", Priority: "low", MaxItems: 5, Topics: "a", Notes: "note-a"));
        _ = storeB.UpsertSource(new ExplorationSourceInput("meta", "Same Name", "https://meta.example.com", "blog", "daily", Timezone: "UTC", Priority: "low", MaxItems: 5, Topics: "a", Notes: "note-b"));
        _ = storeA.RecordVisit(new RecordVisitRequest("https://meta.example.com/item", RecheckPolicy: "once", Etag: "etag-a", ContentHash: "hash-a"));
        _ = storeB.RecordVisit(new RecordVisitRequest("https://meta.example.com/item", RecheckPolicy: "once", Etag: "etag-b", ContentHash: "hash-b"));

        var snapA = storeA.ExportSyncPayload();
        var snapB = storeB.ExportSyncPayload();
        _ = storeA.MergeSyncPayload(snapB);
        _ = storeB.MergeSyncPayload(snapA);
        Assert.Equal(storeA.ExportSyncPayload().Sources, storeB.ExportSyncPayload().Sources);
        Assert.Equal(storeA.ExportSyncPayload().Urls, storeB.ExportSyncPayload().Urls);

        // 2) Resurrecting a deleted source preserves fresh scheduling (last_checked_at = null, next_check_at = null) even when merging against an older checked tombstone.
        _ = storeA.UpsertSource(new ExplorationSourceInput("phoenix", "Phoenix", "https://phoenix.example.com", "blog", "weekly"));
        _ = storeA.RecordVisit(new RecordVisitRequest("https://phoenix.example.com", SourceId: "phoenix"));
        Assert.NotNull(storeA.GetSource("phoenix")!.NextCheckAt);
        clockA.Advance(TimeSpan.FromMinutes(5));
        clockB.Advance(TimeSpan.FromMinutes(5));
        Assert.True(storeA.DeleteSource("phoenix"));
        _ = storeB.MergeSyncPayload(storeA.ExportSyncPayload());

        clockA.Advance(TimeSpan.FromMinutes(5));
        _ = storeA.UpsertSource(new ExplorationSourceInput("phoenix", "Phoenix Reborn", "https://phoenix.example.com", "blog", "weekly"));
        Assert.Null(storeA.GetSource("phoenix")!.NextCheckAt);
        _ = storeA.MergeSyncPayload(storeB.ExportSyncPayload());
        _ = storeB.MergeSyncPayload(storeA.ExportSyncPayload());
        Assert.Null(storeA.GetSource("phoenix")!.LastCheckedAt);
        Assert.Null(storeA.GetSource("phoenix")!.NextCheckAt);
        Assert.Null(storeB.GetSource("phoenix")!.LastCheckedAt);
        Assert.Null(storeB.GetSource("phoenix")!.NextCheckAt);

        // 3) Clearing or switching the saved peer while a sync is in flight must not be undone when the HTTP call finishes.
        _ = storeA.SetSyncPeer("https://old-peer.ts.net");
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        using var clearMidFlightHandler = new StubSyncHandler((_, _) =>
        {
            _ = storeA.ClearSyncPeer();
            var exchange = new ExplorationSyncExchange(new ExplorationSyncPayload([], []), ExplorationSyncMergeStats.Zero);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(exchange, jsonOptions), Encoding.UTF8, "application/json"),
            });
        });
        using var clearHttp = new HttpClient(clearMidFlightHandler);
        var clearRes = await new ExplorationSyncClient(clearHttp, clockA).SyncAsync(storeA, "https://old-peer.ts.net", recordState: true, onlyIfPeerMatches: true, TestContext.Current.CancellationToken);
        Assert.Equal("ok", clearRes.Status);
        Assert.Equal(ExplorationSyncState.Empty, storeA.GetSyncState());

        _ = storeA.SetSyncPeer("https://old-peer.ts.net");
        using var switchMidFlightHandler = new StubSyncHandler((_, _) =>
        {
            _ = storeA.SetSyncPeer("https://new-peer.ts.net");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });
        using var switchHttp = new HttpClient(switchMidFlightHandler);
        var switchRes = await new ExplorationSyncClient(switchHttp, clockA).SyncAsync(storeA, "https://old-peer.ts.net", recordState: true, onlyIfPeerMatches: true, TestContext.Current.CancellationToken);
        Assert.Equal("error", switchRes.Status);
        Assert.Equal("https://new-peer.ts.net", storeA.GetSyncState().PeerUrl);
        Assert.Null(storeA.GetSyncState().LastStatus);

        // 4) Schedule change to manual clears next_check_at; blank sync URL metadata falls back cleanly; non-ISO timestamps fall back to ordinal comparison.
        _ = storeA.UpsertSource(new ExplorationSourceInput("manual-switch", "Manual Switch", "https://manual.example.com", "blog", "daily"));
        _ = storeA.RecordVisit(new RecordVisitRequest("https://manual.example.com", SourceId: "manual-switch"));
        _ = storeB.MergeSyncPayload(storeA.ExportSyncPayload());
        clockB.Advance(TimeSpan.FromMinutes(10));
        _ = storeB.UpsertSource(new ExplorationSourceInput("manual-switch", "Manual Switch", "https://manual.example.com", "blog", "manual"));
        _ = storeA.MergeSyncPayload(storeB.ExportSyncPayload());
        Assert.Null(storeA.GetSource("manual-switch")!.NextCheckAt);

        var mergedFallback = storeA.MergeSyncPayload(new ExplorationSyncPayload(
            [],
            [
                new ExploredUrl("https://fallback.example.com/a", "", "", null, "once", null, "", "", 0, null, null, null, null, null, null),
                new ExploredUrl("https://fallback.example.com/b", "https://fallback.example.com/b", "fallback.example.com", null, "once", null, "not-iso-1", "not-iso-1", 1, null, null, null, null, null, "not-iso-1"),
            ]));
        Assert.Equal(2, mergedFallback.UrlsAdded);
        var mergedOrdinal = storeA.MergeSyncPayload(new ExplorationSyncPayload(
            [],
            [new ExploredUrl("https://fallback.example.com/b", "https://fallback.example.com/b", "fallback.example.com", null, "daily", null, "not-iso-0", "not-iso-2", 2, null, null, null, null, null, "not-iso-2")]));
        Assert.Equal(1, mergedOrdinal.UrlsUpdated);
    }

    [Fact]
    public void Machine_url_upserts_validates_clears_matches_visits_and_syncs_bidirectionally()
    {
        // Set & normalize machine_url on UpsertSource (preserves www., non-default ports, and functional query params).
        var created = Store.UpsertSource(new ExplorationSourceInput(
            Id: "fowler",
            Name: "Martin Fowler",
            Url: "https://www.martinfowler.com/",
            Kind: "feed",
            Cadence: "weekly",
            MachineUrl: "https://MartinFowler.com/feed.atom/#top"));
        Assert.Equal("https://martinfowler.com", created.Url);
        Assert.Equal("https://martinfowler.com/feed.atom", created.MachineUrl);
        Assert.Equal("https://martinfowler.com/feed.atom", created.EffectiveFetchUrl);

        // Invalid machine_url is rejected.
        Assert.Throws<ArgumentException>(() => Store.UpsertSource(new ExplorationSourceInput(
            Id: "bad-machine",
            Name: "Bad Machine",
            Url: "https://example.com",
            Kind: "feed",
            Cadence: "weekly",
            MachineUrl: "ftp://example.com/feed.xml")));
        Assert.Throws<ArgumentException>(() => Store.UpsertSource(new ExplorationSourceInput(
            Id: "bad-machine-2",
            Name: "Bad Machine 2",
            Url: "https://example.com",
            Kind: "feed",
            Cadence: "weekly",
            MachineUrl: "not-a-url")));

        // Recording a visit against machine_url (even without --source) matches the source and updates schedule.
        var visit = Store.RecordVisit(new RecordVisitRequest("https://martinfowler.com/feed.atom", RecheckPolicy: "weekly", Verdict: "feed"));
        Assert.Equal("fowler", visit.SourceId);
        var checkedSource = Store.GetSource("fowler")!;
        Assert.NotNull(checkedSource.LastCheckedAt);
        Assert.NotNull(checkedSource.NextCheckAt);

        // Non-default port and functional query parameters (including s, t, source) on machine_url are preserved
        // intact for fetching and matched when recording a visit against the endpoint URL.
        var portSource = Store.UpsertSource(new ExplorationSourceInput(
            Id: "custom-port",
            Name: "Custom Port Feed",
            Url: "https://feeds.example.com/",
            Kind: "feed",
            Cadence: "daily",
            MachineUrl: "https://www.feeds.example.com:8443/rss/?s=compiler&t=atom&source=rss#frag"));
        Assert.Equal("https://feeds.example.com", portSource.Url);
        Assert.Equal("https://www.feeds.example.com:8443/rss?s=compiler&t=atom&source=rss", portSource.MachineUrl);
        Assert.Equal("https://www.feeds.example.com:8443/rss?s=compiler&t=atom&source=rss", portSource.EffectiveFetchUrl);

        var portVisit = Store.RecordVisit(new RecordVisitRequest("https://www.feeds.example.com:8443/rss?s=compiler&t=atom&source=rss", RecheckPolicy: "daily", Verdict: "feed"));
        Assert.Equal("custom-port", portVisit.SourceId);
        Assert.NotNull(Store.GetSource("custom-port")!.LastCheckedAt);
        Assert.NotNull(Store.GetSource("custom-port")!.NextCheckAt);

        // CreateOnly rejects a candidate whose machine_url matches an existing source's url or machine_url.
        Assert.Throws<ArgumentException>(() => Store.UpsertSource(new ExplorationSourceInput(
            Id: "dup-feed-id",
            Name: "Dup Feed",
            Url: "https://another-home.example.com",
            Kind: "feed",
            Cadence: "weekly",
            CreateOnly: true,
            MachineUrl: "https://martinfowler.com/feed.atom")));

        // Updating machine_url to whitespace clears it to null and EffectiveFetchUrl falls back to Url.
        var cleared = Store.UpsertSource(new ExplorationSourceInput(
            Id: "fowler",
            Name: "Martin Fowler",
            Url: "https://martinfowler.com",
            Kind: "blog",
            Cadence: "weekly",
            MachineUrl: "   "));
        Assert.Null(cleared.MachineUrl);
        Assert.Equal("https://martinfowler.com", cleared.EffectiveFetchUrl);

        // Bidirectional peer sync propagates setting, clearing, equal-timestamp tie-breaks, and legacy payloads omitting machine_url.
        var clockA = new ManualClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var clockB = new ManualClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var storeA = new ExplorationStore(Path.Join(_temp.Path, "machine-a.db"), clockA);
        var storeB = new ExplorationStore(Path.Join(_temp.Path, "machine-b.db"), clockB);

        _ = storeA.UpsertSource(new ExplorationSourceInput("cleary", "Stephen Cleary", "https://blog.stephencleary.com", "feed", "weekly", MachineUrl: "https://feeds.feedburner.com/NitoPrograms"));
        _ = storeA.UpsertSource(new ExplorationSourceInput("tie-m", "Tie Machine", "https://tie-m.example.com", "feed", "weekly", MachineUrl: "https://tie-m.example.com/a.xml"));
        _ = storeB.UpsertSource(new ExplorationSourceInput("tie-m", "Tie Machine", "https://tie-m.example.com", "feed", "weekly", MachineUrl: "https://tie-m.example.com/b.xml"));

        var snapA = storeA.ExportSyncPayload();
        var snapB = storeB.ExportSyncPayload();
        _ = storeA.MergeSyncPayload(snapB);
        _ = storeB.MergeSyncPayload(snapA);

        Assert.Equal("https://feeds.feedburner.com/NitoPrograms", storeB.GetSource("cleary")!.MachineUrl);
        Assert.Equal(storeA.ExportSyncPayload().Sources, storeB.ExportSyncPayload().Sources);

        // A newer update from a legacy peer omitting machine_url preserves the local configured machine_url.
        var newerLegacyOverPopulatedJson = """
            {
              "sources": [
                {
                  "id": "cleary",
                  "name": "Stephen Cleary",
                  "url": "https://blog.stephencleary.com",
                  "kind": "feed",
                  "cadence": "weekly",
                  "schedule_cron": null,
                  "timezone": "Europe/London",
                  "priority": "normal",
                  "max_items": 10,
                  "enabled": false,
                  "topics": "",
                  "notes": "Paused on legacy peer",
                  "last_checked_at": null,
                  "next_check_at": null,
                  "updated_at": "2026-06-15T10:05:00+00:00",
                  "deleted_at": null
                }
              ],
              "urls": []
            }
            """;
        var legacyUpdatePayload = JsonSerializer.Deserialize<ExplorationSyncPayload>(newerLegacyOverPopulatedJson, SnakeJson)!;
        _ = storeA.MergeSyncPayload(legacyUpdatePayload);
        var clearyAfterLegacy = storeA.GetSource("cleary")!;
        Assert.False(clearyAfterLegacy.Enabled);
        Assert.Equal("Paused on legacy peer", clearyAfterLegacy.Notes);
        Assert.Equal("https://feeds.feedburner.com/NitoPrograms", clearyAfterLegacy.MachineUrl);

        // Peer B (upgraded) explicitly clears machine_url at a newer timestamp -> explicit null propagates to peer A.
        clockB.Advance(TimeSpan.FromMinutes(10));
        _ = storeB.UpsertSource(new ExplorationSourceInput("cleary", "Stephen Cleary", "https://blog.stephencleary.com", "blog", "weekly", MachineUrl: null));
        var explicitClearWire = JsonSerializer.Serialize(storeB.ExportSyncPayload(), SnakeJson);
        _ = storeA.MergeSyncPayload(JsonSerializer.Deserialize<ExplorationSyncPayload>(explicitClearWire, SnakeJson)!);
        Assert.Null(storeA.GetSource("cleary")!.MachineUrl);

        // Backward compatibility: JSON payload from an older peer inserting a new source without machine_url merges cleanly.
        var legacyJson = """
            {
              "sources": [
                {
                  "id": "legacy-peer",
                  "name": "Legacy Peer Source",
                  "url": "https://legacy-peer.example.com",
                  "kind": "blog",
                  "cadence": "weekly",
                  "schedule_cron": null,
                  "timezone": "Europe/London",
                  "priority": "normal",
                  "max_items": 10,
                  "enabled": true,
                  "topics": "",
                  "notes": "",
                  "last_checked_at": null,
                  "next_check_at": null,
                  "updated_at": "2026-06-15T10:00:00+00:00",
                  "deleted_at": null
                }
              ],
              "urls": []
            }
            """;
        var legacyPayload = JsonSerializer.Deserialize<ExplorationSyncPayload>(legacyJson, SnakeJson)!;
        var legacyStats = storeA.MergeSyncPayload(legacyPayload);
        Assert.Equal(1, legacyStats.SourcesAdded);
        var legacyMerged = storeA.GetSource("legacy-peer")!;
        Assert.Null(legacyMerged.MachineUrl);
        Assert.Equal("https://legacy-peer.example.com", legacyMerged.EffectiveFetchUrl);
    }

    private sealed class StubSyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Join(dir.FullName, "rig.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate repo root.");
    }
}
