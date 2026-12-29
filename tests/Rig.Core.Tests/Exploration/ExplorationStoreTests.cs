using Rig.Core.Exploration;
using Rig.Core.Tests.Otel;
using Rig.Core.Text;

namespace Rig.Core.Tests.Exploration;

public sealed class ExplorationStoreTests : IDisposable
{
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
