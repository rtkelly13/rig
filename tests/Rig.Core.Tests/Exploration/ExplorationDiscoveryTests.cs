using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Rig.Core.Exploration;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Exploration;

public sealed class ExplorationDiscoveryTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));

    private string DbPath => Path.Join(_temp.Path, "rig.db");

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("github.com", true)]
    [InlineData("www.github.com", true)]
    [InlineData("gist.github.com", true)]
    [InlineData("raw.githubusercontent.com", true)]
    [InlineData("x.com", true)]
    [InlineData("twitter.com", true)]
    [InlineData("youtube.com", true)]
    [InlineData("www.youtube.com", true)]
    [InlineData("stackoverflow.com", true)]
    [InlineData("learn.microsoft.com", true)]
    [InlineData("medium.com", true)]
    [InlineData("eu-west-1.console.aws.amazon.com", true)]
    [InlineData("acme.atlassian.net", true)]
    [InlineData("team.youtrack.cloud", true)]
    [InlineData("localhost", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("jvns.ca", false)]
    [InlineData("danluu.com", false)]
    [InlineData("blog.rust-lang.org", false)]
    [InlineData("martinfowler.com", false)]
    public void IsNoiseHost_filters_generic_platforms_and_suffix_rules(string host, bool expectedNoise)
    {
        Assert.Equal(expectedNoise, ExplorationDiscovery.IsNoiseHost(host));
    }

    [Fact]
    public void DiscoverFromVault_weights_signals_infers_topics_skips_ignored_dirs_and_respects_tombstones()
    {
        var vaultRoot = Path.Join(_temp.Path, "obsidian");
        var innerVault = Path.Join(vaultRoot, "Vault");
        Directory.CreateDirectory(innerVault);

        // Ignored directories must never contribute candidates.
        WriteNote(innerVault, ".git/ignored.md", "https://ignored-git.example.com/a https://ignored-git.example.com/b");
        WriteNote(innerVault, ".obsidian/ignored.md", "https://ignored-obs.example.com/a https://ignored-obs.example.com/b");
        WriteNote(innerVault, "Attachments/ignored.md", "https://ignored-att.example.com/a https://ignored-att.example.com/b");
        WriteNote(innerVault, "temp/ignored.md", "https://ignored-tmp.example.com/a https://ignored-tmp.example.com/b");
        WriteNote(innerVault, "node_modules/ignored.md", "https://ignored-nm.example.com/a https://ignored-nm.example.com/b");

        // Technical Blogs/ note: 1 mention passes default MinMentions=2, weight = +3 (source) +2 (Technical Blogs) = 5.
        WriteNote(innerVault, "Resources/Technical Blogs/Julia Evans.md", """
            ---
            source: https://jvns.ca/blog/2026/01/dns/
            ---
            Great networking explainer (see https://jvns.ca/blog/2026/01/dns/).
            """);

        // Two frontmatter source: notes + trailing punctuation in body -> martinfowler.com (mentions=2, score=6).
        WriteNote(innerVault, "Resources/Engineering/Architecture/Patterns.md", """
            ---
            source: "https://www.martinfowler.com/articles/microservices.html."
            ---
            Also read https://github.com/org/repo and https://eu-west-1.console.aws.amazon.com/s3.
            """);
        WriteNote(innerVault, "Resources/Engineering/Architecture/Refactoring.md", """
            ---
            source: https://martinfowler.com/bliki/Refactoring.html
            ---
            Notes on refactoring.
            """);

        // Hub note (+2 weight bonus) referencing danluu.com twice in body -> score = (1+2)*2 = 6, mentions=2.
        WriteNote(innerVault, "Resources/Systems/Systems Hub.md", """
            ---
            type: hub
            ---
            - [Post 1](https://danluu.com/post-1/),
            - See <https://danluu.com/post-2>;
            - Single mention [OneOff](https://oneoff.example.org/x).
            - Active source https://active.example.com/1 https://active.example.com/2
            - Paused source https://paused.example.com/1 https://paused.example.com/2
            - Tombstoned source https://tombstoned.example.com/1 https://tombstoned.example.com/2
            """);

        var store = new ExplorationStore(DbPath, _clock);
        _ = store.UpsertSource(new ExplorationSourceInput("active-src", "Active", "https://active.example.com", "blog", "weekly", Enabled: true));
        _ = store.UpsertSource(new ExplorationSourceInput("paused-src", "Paused", "https://paused.example.com", "blog", "weekly", Enabled: false));
        _ = store.UpsertSource(new ExplorationSourceInput("tomb-src", "Tomb", "https://www.tombstoned.example.com/feed", "feed", "weekly"));
        Assert.True(store.DeleteSource("tomb-src"));

        var result = ExplorationDiscovery.DiscoverFromVault(vaultRoot, store);

        Assert.Equal("vault", result.Mode);
        Assert.Equal(4, result.Stats.ScannedItems);
        Assert.Equal(3, result.Stats.ExcludedExisting);
        Assert.Equal(2, result.Stats.ExcludedNoise);

        Assert.Equal(["danluu.com", "martinfowler.com", "jvns.ca"], result.Candidates.Select(c => c.Host).ToArray());

        var fowler = result.Candidates.Single(c => c.Host == "martinfowler.com");
        Assert.Equal(2, fowler.Mentions);
        Assert.Equal(6, fowler.Score);
        Assert.Equal(["architecture", "engineering"], fowler.Topics);
        Assert.Equal(["Patterns", "Refactoring"], fowler.SampleNotes);
        Assert.Equal("https://martinfowler.com", fowler.CandidateUrl);

        var jvns = result.Candidates.Single(c => c.Host == "jvns.ca");
        Assert.Equal(1, jvns.Mentions);
        Assert.Equal(5, jvns.Score);
        Assert.Contains("Technical Blogs", jvns.Rationale, StringComparison.Ordinal);

        // IncludePlatforms = true surfaces github.com if minMentions=1.
        var withPlatforms = ExplorationDiscovery.DiscoverFromVault(
            vaultRoot,
            store,
            new ExplorationDiscoveryOptions(MinMentions: 1, Limit: 20, IncludePlatforms: true));
        Assert.Contains(withPlatforms.Candidates, c => c.Host == "github.com");
        Assert.Contains(withPlatforms.Candidates, c => c.Host == "oneoff.example.org");
    }

    [Fact]
    public void DiscoverFromExplored_ignores_dropped_excludes_tombstones_and_ranks_by_urls_and_visits()
    {
        var store = new ExplorationStore(DbPath, _clock);
        _ = store.UpsertSource(new ExplorationSourceInput("known", "Known", "https://known.example.com", "blog", "daily"));
        _ = store.UpsertSource(new ExplorationSourceInput("deleted", "Deleted", "https://deleted.example.com", "blog", "daily"));
        Assert.True(store.DeleteSource("deleted"));

        // alpha: 2 distinct URLs, 2 visits total.
        _ = store.RecordVisit(new RecordVisitRequest("https://www.alpha.example.com/a", Verdict: "kept", NotePath: "Resources/AlphaA.md"));
        _ = store.RecordVisit(new RecordVisitRequest("https://alpha.example.com/b", Verdict: "watchlist"));

        // beta: 2 distinct URLs, 4 visits total -> ranks ahead of alpha.
        _ = store.RecordVisit(new RecordVisitRequest("https://beta.example.com/1", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://beta.example.com/1", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://beta.example.com/2", Verdict: "reference"));
        _ = store.RecordVisit(new RecordVisitRequest("https://beta.example.com/2", Verdict: "reference"));

        // gamma: 3 distinct URLs, 3 visits total -> ranks #1 by distinct URL count.
        _ = store.RecordVisit(new RecordVisitRequest("https://gamma.example.com/1", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://gamma.example.com/2", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://gamma.example.com/3", Verdict: "kept"));

        // Dropped, noise, existing, and tombstoned URLs must all be excluded.
        _ = store.RecordVisit(new RecordVisitRequest("https://dropped.example.com/1", Verdict: "dropped"));
        _ = store.RecordVisit(new RecordVisitRequest("https://github.com/rtkelly13/rig", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://known.example.com/post", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://deleted.example.com/post", Verdict: "kept"));

        var result = ExplorationDiscovery.DiscoverFromExplored(store);

        Assert.Equal("explored", result.Mode);
        Assert.Equal(["gamma.example.com", "beta.example.com", "alpha.example.com"], result.Candidates.Select(c => c.Host).ToArray());
        Assert.Equal(3, result.Candidates[0].Mentions);
        Assert.Equal(2, result.Candidates[1].Mentions);
        Assert.Equal(2, result.Stats.ExcludedExisting);
        Assert.Equal(1, result.Stats.ExcludedNoise);
    }

    [Fact]
    public async Task DiscoverFromUrlAsync_extracts_external_links_excludes_self_noise_and_existing_and_bounds_body()
    {
        var store = new ExplorationStore(DbPath, _clock);
        _ = store.UpsertSource(new ExplorationSourceInput("existing", "Existing", "https://existing.example.com", "blog", "weekly"));
        _ = store.UpsertSource(new ExplorationSourceInput("rejected", "Rejected", "https://rejected.example.com", "blog", "weekly"));
        Assert.True(store.DeleteSource("rejected"));

        var html = """
            <html><body>
              <a href="https://blogroll.example.org/about">Self link</a>
              <a href="/relative">Relative link</a>
              <a href="https://github.com/foo/bar">GitHub noise</a>
              <a href="https://existing.example.com/post">Existing</a>
              <a href="https://rejected.example.com/post">Rejected</a>
              <a href="https://rachelbythebay.com/w/2026/01/">Rachel 1</a>
              <a href="https://rachelbythebay.com/w/2026/02/">Rachel 2</a>
              <a href="https://www.scattered-thoughts.net/writing/a?utm_source=blogroll">Jamie Brandon</a>
            </body></html>
            """;

        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri == "https://blogroll.example.org/links")
            {
                return Task.FromResult(HtmlResponse(html, req.RequestUri));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using var http = new HttpClient(handler);
        var discovery = new ExplorationDiscovery(http);

        var result = await discovery.DiscoverFromUrlAsync(
            "https://blogroll.example.org/links",
            store,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("url", result.Mode);
        Assert.Equal(["rachelbythebay.com", "scattered-thoughts.net"], result.Candidates.Select(c => c.Host).ToArray());
        Assert.Equal(2, result.Candidates[0].Mentions);
        Assert.Equal(1, result.Candidates[1].Mentions);
        Assert.Equal(2, result.Stats.ExcludedExisting);
        Assert.Equal(1, result.Stats.ExcludedNoise);
    }

    [Fact]
    public async Task ProbeFeedAsync_detects_html_alternate_link_and_falls_back_to_common_paths()
    {
        using var handler = new StubHttpHandler((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            return Task.FromResult(url switch
            {
                // Relative alternate Atom feed + HTML title.
                "https://alternate.example.com/" => HtmlResponse(
                    """
                    <html>
                      <head>
                        <title>  Alternate &amp; Engineering Blog  </title>
                        <link rel="alternate" type="application/atom+xml; charset=utf-8" href="/blog/atom.xml" />
                      </head>
                    </html>
                    """,
                    new Uri("https://alternate.example.com/")),
                "https://alternate.example.com/blog/atom.xml" => XmlResponse(
                    """<?xml version="1.0"?><feed xmlns="http://www.w3.org/2005/Atom"><title>Alternate</title></feed>""",
                    "application/atom+xml",
                    new Uri("https://alternate.example.com/blog/atom.xml")),

                // Advertised alternate returns 404 -> falls back to /rss.xml.
                "https://deadalt.example.com/" => HtmlResponse(
                    """<html><head><title>Dead Alt</title><link rel="alternate" type="application/rss+xml" href="/broken.xml" /></head></html>""",
                    new Uri("https://deadalt.example.com/")),
                "https://deadalt.example.com/rss.xml" => XmlResponse(
                    """<?xml version="1.0"?><!-- comment --><rss version="2.0"><channel><title>Dead Alt</title></channel></rss>""",
                    "application/rss+xml",
                    new Uri("https://deadalt.example.com/rss.xml")),

                // No alternate link in HTML, /feed returns HTML soft-404 (rejected), /rss.xml returns RSS XML.
                "https://fallback.example.com/" => HtmlResponse(
                    "<html><head><title>Fallback Site</title></head><body>Hi</body></html>",
                    new Uri("https://fallback.example.com/")),
                "https://fallback.example.com/feed" => HtmlResponse(
                    "<!DOCTYPE html><html><body>Not really a feed</body></html>",
                    new Uri("https://fallback.example.com/feed")),
                "https://fallback.example.com/rss.xml" => XmlResponse(
                    """<?xml version="1.0"?><rss version="2.0"><channel><title>Fallback</title></channel></rss>""",
                    "application/rss+xml",
                    new Uri("https://fallback.example.com/rss.xml")),

                // Non-feed XML (e.g. sitemap) on /feed must NOT be treated as a feed; probing continues to /atom.xml.
                "https://sitemap.example.com/" => HtmlResponse(
                    "<html><head><title>Sitemap Site</title></head><body>Hi</body></html>",
                    new Uri("https://sitemap.example.com/")),
                "https://sitemap.example.com/feed" => XmlResponse(
                    """<?xml version="1.0" encoding="UTF-8"?><urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9"></urlset>""",
                    "application/xml",
                    new Uri("https://sitemap.example.com/feed")),
                "https://sitemap.example.com/atom.xml" => XmlResponse(
                    """<?xml version="1.0"?><feed xmlns="http://www.w3.org/2005/Atom"><title>Atom Feed</title></feed>""",
                    "text/xml",
                    new Uri("https://sitemap.example.com/atom.xml")),

                // Plain blog with no feeds anywhere.
                "https://nofeed.example.com/" => HtmlResponse(
                    "<html><head><title>Plain Blog</title></head><body>No RSS</body></html>",
                    new Uri("https://nofeed.example.com/")),

                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        });
        using var http = new HttpClient(handler);
        var discovery = new ExplorationDiscovery(http);

        var altProbe = await discovery.ProbeFeedAsync("https://alternate.example.com", TestContext.Current.CancellationToken);
        Assert.True(altProbe.FeedDetected);
        Assert.Equal("feed", altProbe.Kind);
        Assert.Equal("https://alternate.example.com/blog/atom.xml", altProbe.FeedUrl);
        Assert.Equal("Alternate & Engineering Blog", altProbe.DisplayName);
        Assert.Equal(200, altProbe.HttpStatus);

        var deadAltProbe = await discovery.ProbeFeedAsync("https://deadalt.example.com", TestContext.Current.CancellationToken);
        Assert.True(deadAltProbe.FeedDetected);
        Assert.Equal("https://deadalt.example.com/rss.xml", deadAltProbe.FeedUrl);

        var fallbackProbe = await discovery.ProbeFeedAsync("https://fallback.example.com", TestContext.Current.CancellationToken);
        Assert.True(fallbackProbe.FeedDetected);
        Assert.Equal("feed", fallbackProbe.Kind);
        Assert.Equal("https://fallback.example.com/rss.xml", fallbackProbe.FeedUrl);
        Assert.Equal("Fallback Site", fallbackProbe.DisplayName);

        var sitemapProbe = await discovery.ProbeFeedAsync("https://sitemap.example.com", TestContext.Current.CancellationToken);
        Assert.True(sitemapProbe.FeedDetected);
        Assert.Equal("feed", sitemapProbe.Kind);
        Assert.Equal("https://sitemap.example.com/atom.xml", sitemapProbe.FeedUrl);
        Assert.Equal("Sitemap Site", sitemapProbe.DisplayName);

        var plainProbe = await discovery.ProbeFeedAsync("https://nofeed.example.com", TestContext.Current.CancellationToken);
        Assert.False(plainProbe.FeedDetected);
        Assert.Equal("blog", plainProbe.Kind);
        Assert.Null(plainProbe.FeedUrl);
        Assert.Equal("Plain Blog", plainProbe.DisplayName);
    }

    [Fact]
    public void ProposeCandidates_inserts_paused_sources_and_never_reproposes_tombstones()
    {
        var store = new ExplorationStore(DbPath, _clock);
        _ = store.UpsertSource(new ExplorationSourceInput("existing-blog", "Existing Blog", "https://existing.example.com", "blog", "weekly"));
        _ = store.UpsertSource(new ExplorationSourceInput("rejected-blog", "Rejected Blog", "https://rejected.example.com/rss.xml", "feed", "weekly"));
        Assert.True(store.DeleteSource("rejected-blog"));

        var candidates = new List<DiscoveryCandidate>
        {
            new("existing.example.com", "Existing", "https://existing.example.com", "blog", 5, 10, ["eng"], [], "vault", "5 mentions"),
            new("rejected.example.com", "Rejected", "https://rejected.example.com", "feed", 4, 9, ["eng"], [], "vault", "4 mentions", FeedUrl: "https://feeds.feedburner.com/rejected", FeedDetected: true),
            new("new-feed.example.com", "New Feed Blog", "https://new-feed.example.com", "feed", 3, 8, ["systems", "rust"], ["Note 1"], "vault", "3 vault mentions", FeedUrl: "https://new-feed.example.com/atom.xml", FeedDetected: true),
            new("new-blog.example.com", "New Plain Blog", "https://new-blog.example.com", "blog", 2, 4, ["ai"], ["Note 2"], "vault", "2 vault mentions"),
            new("overflow.example.com", "Overflow Blog", "https://overflow.example.com", "blog", 2, 2, [], [], "vault", "2 vault mentions"),
        };

        var proposed = ExplorationDiscovery.ProposeCandidates(store, candidates, maxPropose: 2);

        Assert.Equal(["new-feed_example_com", "new-blog_example_com"], proposed);

        var feedSrc = store.GetSource("new-feed_example_com");
        Assert.NotNull(feedSrc);
        Assert.False(feedSrc.Enabled);
        Assert.Equal("feed", feedSrc.Kind);
        Assert.Equal("https://new-feed.example.com", feedSrc.Url);
        Assert.Equal("https://new-feed.example.com/atom.xml", feedSrc.MachineUrl);
        Assert.Equal("https://new-feed.example.com/atom.xml", feedSrc.EffectiveFetchUrl);
        Assert.Equal("weekly", feedSrc.Cadence);
        Assert.Equal("normal", feedSrc.Priority);
        Assert.Equal("systems,rust", feedSrc.Topics);
        Assert.StartsWith("Proposed by factory:", feedSrc.Notes, StringComparison.Ordinal);

        var blogSrc = store.GetSource("new-blog_example_com");
        Assert.NotNull(blogSrc);
        Assert.False(blogSrc.Enabled);
        Assert.Equal("blog", blogSrc.Kind);
        Assert.Equal("https://new-blog.example.com", blogSrc.Url);
        Assert.Null(blogSrc.MachineUrl);
        Assert.Equal("https://new-blog.example.com", blogSrc.EffectiveFetchUrl);

        // Tombstoned host was NOT resurrected.
        Assert.Null(store.GetSource("rejected-blog"));
        Assert.Null(store.GetSource("rejected_example_com"));

        // Re-running propose skips already proposed paused sources too, and only adds overflow.
        var secondPass = ExplorationDiscovery.ProposeCandidates(store, candidates, maxPropose: 5);
        Assert.Equal(["overflow_example_com"], secondPass);
    }

    [Fact]
    public void ImportVaultVisitedUrls_backfills_frontmatter_sources_without_overwriting_existing_rows()
    {
        var vaultRoot = Path.Join(_temp.Path, "vault-import");
        Directory.CreateDirectory(vaultRoot);

        WriteNote(vaultRoot, "Resources/DotNet/Existing.md", """
            ---
            source: https://existing.example.com/article?utm_source=rss
            ---
            Already tracked in rig.db.
            """);
        WriteNote(vaultRoot, "Resources/DotNet/Fresh.md", """
            ---
            source: "https://fresh.example.com/post/"
            ---
            New vault note.
            """);
        WriteNote(vaultRoot, "Resources/DotNet/NoSource.md", "Just plain markdown https://body-only.example.com/page");

        var store = new ExplorationStore(DbPath, _clock);
        _ = store.RecordVisit(new RecordVisitRequest(
            RawUrl: "https://existing.example.com/article",
            RecheckPolicy: "weekly",
            Verdict: "kept",
            Reason: "curated manually"));

        var result = ExplorationDiscovery.ImportVaultVisitedUrls(vaultRoot, store);

        Assert.Equal(3, result.NotesScanned);
        Assert.Equal(2, result.UrlsFound);
        Assert.Equal(1, result.Imported);
        Assert.Equal(1, result.Skipped);

        // Existing row must remain completely untouched.
        var existing = store.ListUrls(host: "existing.example.com").Single();
        Assert.Equal("weekly", existing.RecheckPolicy);
        Assert.Equal("kept", existing.Verdict);
        Assert.Equal("curated manually", existing.Reason);

        // Fresh row was inserted with once / saved / note_path / imported from vault.
        var fresh = store.ListUrls(host: "fresh.example.com").Single();
        Assert.Equal("https://fresh.example.com/post", fresh.NormalizedUrl);
        Assert.Equal("once", fresh.RecheckPolicy);
        Assert.Equal("saved", fresh.Verdict);
        Assert.Equal("Resources/DotNet/Fresh.md", fresh.NotePath);
        Assert.Equal("imported from vault", fresh.Reason);

        // Imported "saved" verdict must merge cleanly in peer sync.
        var peerStore = new ExplorationStore(Path.Join(_temp.Path, "peer.db"), _clock);
        var stats = peerStore.MergeSyncPayload(store.ExportSyncPayload());
        Assert.Equal(2, stats.UrlsAdded);
        Assert.Equal("saved", peerStore.ListUrls(host: "fresh.example.com").Single().Verdict);
    }

    [Fact]
    public void DiscoverFromVault_and_ImportVaultVisitedUrls_handle_yaml_lists_angle_brackets_balanced_parens_and_edge_cases()
    {
        Assert.Equal(string.Empty, ExplorationDiscovery.NormalizeHost("   "));
        Assert.True(ExplorationDiscovery.IsNoiseHost(""));

        var vaultRoot = Path.Join(_temp.Path, "vault-edges");
        Directory.CreateDirectory(vaultRoot);

        // Root-level file (no folder segments), unclosed frontmatter falls back to body parsing, balanced parens preserved.
        WriteNote(vaultRoot, "RootNote.md", """
            ---
            source: https://unclosed.example.com/a
            See (https://parens.example.com/wiki/Topic_(v2)) and https://parens.example.com/wiki/Other_(v3).
            """);

        // Folder-matching hub note (Engineering/Engineering.md) with multi-line YAML source list, blank line, angle brackets, and invalid source.
        WriteNote(vaultRoot, "Engineering/Engineering.md", """
            ---
            source:
              - <https://yaml-list.example.com/1>
              - https://yaml-list.example.com/2

            other: value
            ---
            Notes with invalid url source.
            """);

        // Inline YAML array source + non-HTTP source (skipped on import).
        WriteNote(vaultRoot, "Engineering/InlineList.md", """
            ---
            source: [https://inline-arr.example.com/a, "https://inline-arr.example.com/b", not-a-url]
            ---
            Body text.
            """);

        var store = new ExplorationStore(DbPath, _clock);
        var discovered = ExplorationDiscovery.DiscoverFromVault(vaultRoot, store);

        Assert.Contains(discovered.Candidates, c => c.Host == "parens.example.com" && c.Mentions == 2);
        Assert.Contains(discovered.Candidates, c => c.Host == "yaml-list.example.com" && c.Mentions == 2 && c.Score == 10);
        Assert.Contains(discovered.Candidates, c => c.Host == "inline-arr.example.com" && c.Mentions == 2);

        var imported = ExplorationDiscovery.ImportVaultVisitedUrls(vaultRoot, store);
        Assert.Equal(3, imported.NotesScanned);
        Assert.Equal(4, imported.Imported);
        Assert.Contains(store.ListUrls(host: "yaml-list.example.com"), u => u.NormalizedUrl == "https://yaml-list.example.com/1");
        Assert.Contains(store.ListUrls(host: "inline-arr.example.com"), u => u.NormalizedUrl == "https://inline-arr.example.com/a");

        // Invalid maxPropose throws ArgumentException.
        Assert.Throws<ArgumentException>(() => ExplorationDiscovery.ProposeCandidates(store, [], maxPropose: 0));
    }

    [Fact]
    public async Task ProbeFeedAsync_and_DiscoverFromUrlAsync_handle_direct_xml_feeds_errors_empty_bodies_and_cancellation()
    {
        using var handler = new StubHttpHandler((req, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var url = req.RequestUri!.AbsoluteUri;
            return url switch
            {
                "https://direct-feed.example.com/" => Task.FromResult(XmlResponse(
                    """<?xml version="1.0"?><rss version="2.0"><channel><title><![CDATA[Direct &amp; Clean Feed]]></title></channel></rss>""",
                    "application/rss+xml",
                    req.RequestUri)),
                "https://untitled-feed.example.com/" => Task.FromResult(XmlResponse(
                    """<feed xmlns="http://www.w3.org/2005/Atom"></feed>""",
                    "application/atom+xml",
                    req.RequestUri)),
                "https://empty-body.example.com/" => Task.FromResult(HtmlResponse("", req.RequestUri)),
                "https://empty-body.example.com/feed" => Task.FromResult(HtmlResponse("", req.RequestUri)),
                "https://network-fail.example.com/" => throw new HttpRequestException("connection refused"),
                "https://network-fail.example.com/feed" => throw new HttpRequestException("connection refused"),
                "https://server-error.example.com/list" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
            };
        });
        using var http = new HttpClient(handler);
        var discovery = new ExplorationDiscovery(http);

        var direct = await discovery.ProbeFeedAsync("https://direct-feed.example.com", TestContext.Current.CancellationToken);
        Assert.True(direct.FeedDetected);
        Assert.Equal("feed", direct.Kind);
        Assert.Equal("Direct & Clean Feed", direct.DisplayName);

        var untitled = await discovery.ProbeFeedAsync("https://untitled-feed.example.com", TestContext.Current.CancellationToken);
        Assert.True(untitled.FeedDetected);
        Assert.Equal("Untitled Feed", untitled.DisplayName);

        var empty = await discovery.ProbeFeedAsync("https://empty-body.example.com", TestContext.Current.CancellationToken);
        Assert.False(empty.FeedDetected);
        Assert.Equal("blog", empty.Kind);

        var failed = await discovery.ProbeFeedAsync("https://network-fail.example.com", TestContext.Current.CancellationToken);
        Assert.False(failed.FeedDetected);
        Assert.Null(failed.HttpStatus);

        // Empty candidates list short-circuits cleanly.
        Assert.Empty(await discovery.ProbeCandidatesAsync([], TestContext.Current.CancellationToken));

        // Non-2xx blogroll throws HttpRequestException.
        var store = new ExplorationStore(DbPath, _clock);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            discovery.DiscoverFromUrlAsync("https://server-error.example.com/list", store, cancellationToken: TestContext.Current.CancellationToken));

        // Pre-canceled token propagates OperationCanceledException.
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            discovery.ProbeFeedAsync("https://direct-feed.example.com", cts.Token));
    }

    [Fact]
    public async Task Discovery_covers_branch_edge_cases_for_html_yaml_titles_subdomains_and_store_guards()
    {
        var vaultRoot = Path.Join(_temp.Path, "vault-branches");
        Directory.CreateDirectory(vaultRoot);

        // BOM prefix, single-quoted scalar, non-hub type, indented line, comment, 4 sample notes for one host,
        // blog.subdomain host + single-char host label.
        WriteNote(vaultRoot, "Resources/A/Note1.md", "\uFEFF---\ntype: article\n  indented: ignored\n# comment\nsource: 'https://blog.rust-lang.org/1'\n---\nhttps://a.example.com/1");
        WriteNote(vaultRoot, "Resources/A/Note2.md", "---\nkind: hub\nsource:\n  - \"\"\n  - 'https://blog.rust-lang.org/2'\n---\nhttps://a.example.com/2");
        WriteNote(vaultRoot, "Resources/A/Note3.md", "---\nsource: [\"\", 'https://blog.rust-lang.org/3']\n---\nhttps://a.example.com/3");
        WriteNote(vaultRoot, "Resources/A/Note4.md", "---\nsource: https://blog.rust-lang.org/4\n---\nhttps://a.example.com/4");
        WriteNote(vaultRoot, "Resources/Hub.md", "https://hub-title.example.com/1 https://hub-title.example.com/2");

        var store = new ExplorationStore(DbPath, _clock);
        var vaultResult = ExplorationDiscovery.DiscoverFromVault(vaultRoot, store);
        var rust = vaultResult.Candidates.Single(c => c.Host == "blog.rust-lang.org");
        Assert.Equal("Rust Lang blog", rust.DisplayName);
        Assert.Equal(3, rust.SampleNotes.Count);
        Assert.Contains(vaultResult.Candidates, c => c.Host == "a.example.com" && c.DisplayName == "A");
        Assert.Contains(vaultResult.Candidates, c => c.Host == "hub-title.example.com");

        // 4 explored URLs on one host caps SampleNotes at 3.
        for (var i = 1; i <= 4; i++)
        {
            _ = store.RecordVisit(new RecordVisitRequest($"https://many.example.com/p{i}", Verdict: "kept"));
        }

        var explored = ExplorationDiscovery.DiscoverFromExplored(store);
        Assert.Equal(3, explored.Candidates.Single(c => c.Host == "many.example.com").SampleNotes.Count);

        // Option validation branches.
        Assert.Throws<ArgumentException>(() => ExplorationDiscovery.DiscoverFromExplored(store, new ExplorationDiscoveryOptions(MinMentions: 0)));
        Assert.Throws<ArgumentException>(() => ExplorationDiscovery.DiscoverFromExplored(store, new ExplorationDiscoveryOptions(Limit: 0)));
        Assert.Throws<ArgumentException>(() => ExplorationDiscovery.DiscoverFromExplored(store, new ExplorationDiscoveryOptions(Limit: 201)));

        // Store ProposeSources guards: invalid maxPropose, empty list, blank name, invalid URL, blank DisplayName.
        Assert.Throws<ArgumentException>(() => store.ProposeSources(Array.Empty<ExplorationSourceInput>(), maxPropose: 0));
        Assert.Empty(store.ProposeSources(Array.Empty<ExplorationSourceInput>()));
        Assert.Empty(store.ProposeSources([
            new ExplorationSourceInput(null, "  ", "https://blank-name.example.com", "blog", "weekly"),
            new ExplorationSourceInput(null, "Bad Url", "not-a-url", "blog", "weekly"),
        ]));
        var proposedBlankDisplay = ExplorationDiscovery.ProposeCandidates(
            store,
            [new DiscoveryCandidate("clean.example.com", "", "https://clean.example.com", "blog", 2, 4, [], [], "vault", "test")]);
        Assert.Equal(["clean_example_com"], proposedBlankDisplay);

        // Blogroll with empty anchor text, duplicate URLs, single-quoted href, unquoted <link> attributes,
        // whitespace-only <title>, and >2048 char feed XML.
        var bigPadding = new string(' ', 2200);
        using var handler = new StubHttpHandler((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            return Task.FromResult(url switch
            {
                "https://roll.example.org/" => HtmlResponse(
                    """
                    <html><body>
                      <a href='https://dup.example.com/p1'></a>
                      <a href="https://dup.example.com/p1">Same link again</a>
                      <a href="https://dup.example.com/p2">Second</a>
                      <a href="https://dup.example.com/p3">Third</a>
                      <a href="https://dup.example.com/p4">Fourth</a>
                    </body></html>
                    """,
                    req.RequestUri),
                "https://unquoted.example.com/" => HtmlResponse(
                    "<html><head><title>   </title><link rel=alternate type='application/rss+xml' href=/rss.xml></head></html>",
                    req.RequestUri),
                "https://unquoted.example.com/rss.xml" => XmlResponse(
                    "<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>Unquoted</title></channel></rss>",
                    "application/rss+xml",
                    req.RequestUri),
                "https://bigxml.example.com/" => XmlResponse(
                    $"<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>   </title><description>{bigPadding}</description></channel></rss>",
                    "text/xml",
                    req.RequestUri),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        });
        using var http = new HttpClient(handler);
        var discovery = new ExplorationDiscovery(http);

        var rollResult = await discovery.DiscoverFromUrlAsync("https://roll.example.org/", store, cancellationToken: TestContext.Current.CancellationToken);
        var dup = Assert.Single(rollResult.Candidates);
        Assert.Equal("dup.example.com", dup.Host);
        Assert.Equal(5, dup.Mentions);
        Assert.Equal(3, dup.SampleNotes.Count);

        var unquotedProbe = await discovery.ProbeFeedAsync("https://unquoted.example.com/", TestContext.Current.CancellationToken);
        Assert.True(unquotedProbe.FeedDetected);
        Assert.Equal("https://unquoted.example.com/rss.xml", unquotedProbe.FeedUrl);
        Assert.Equal("Unquoted", unquotedProbe.DisplayName);

        var bigXmlProbe = await discovery.ProbeFeedAsync("https://bigxml.example.com/", TestContext.Current.CancellationToken);
        Assert.True(bigXmlProbe.FeedDetected);
        Assert.Equal("Bigxml", bigXmlProbe.DisplayName);
    }

    [Fact]
    public async Task Discovery_enforces_security_destination_policy_ids_schemes_ports_shared_feeds_and_xml_roots()
    {
        // 1. Collision-resistant & <=100-char source IDs.
        var hyphenHostId = ExplorationDiscovery.BuildSourceId("a-b.example.com");
        var dotHostId = ExplorationDiscovery.BuildSourceId("a.b.example.com");
        Assert.NotEqual(hyphenHostId, dotHostId);
        Assert.Equal("a-b_example_com", hyphenHostId);
        Assert.Equal("a_b_example_com", dotHostId);

        var longHost = $"{new string('a', 60)}.{new string('b', 40)}.com";
        var longId = ExplorationDiscovery.BuildSourceId(longHost);
        Assert.True(longId.Length <= 100);
        Assert.Equal(longId, ExplorationDiscovery.BuildSourceId(longHost));
        Assert.StartsWith("src_", ExplorationDiscovery.BuildSourceId("!!!"), StringComparison.Ordinal);

        // 2. Destination IP & URI policy (SSRF protection).
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Loopback));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.IPv6Loopback));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Any));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("10.0.0.1")));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("100.64.0.1")));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("169.254.169.254")));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("172.16.0.1")));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("192.168.1.1")));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("224.0.0.1")));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("fe80::1")));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("fd00::1")));
        Assert.True(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("::ffff:127.0.0.1")));
        Assert.False(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("93.184.216.34")));
        Assert.False(ExplorationDiscovery.IsDisallowedIpAddress(IPAddress.Parse("2606:2800:220:1:248:1893:25c8:1946")));

        Assert.Throws<ArgumentException>(() => ExplorationDiscovery.ValidateDestinationUri(new Uri("http://localhost/test")));
        Assert.Throws<ArgumentException>(() => ExplorationDiscovery.ValidateDestinationUri(new Uri("http://foo.local/test")));
        Assert.Throws<ArgumentException>(() => ExplorationDiscovery.ValidateDestinationUri(new Uri("http://meta.internal/test")));
        Assert.Throws<ArgumentException>(() => ExplorationDiscovery.ValidateDestinationUri(new Uri("http://user:pass@example.com/")));
        Assert.Throws<ArgumentException>(() => ExplorationDiscovery.ValidateDestinationUri(new Uri("http://169.254.169.254/latest/meta-data/")));
        Assert.Throws<ArgumentException>(() => ExplorationDiscovery.ValidateDestinationUri(new Uri("ftp://example.com/")));

        // 3. XML root-marker validation rejects fake MIME/HTML/non-root <rss>, accepts valid roots with BOM/PI/comments/DOCTYPE.
        Assert.False(ExplorationDiscovery.IsValidFeedResponse(""));
        Assert.False(ExplorationDiscovery.IsValidFeedResponse("<html><body><p>&lt;rss&gt; and <rss></p></body></html>"));
        Assert.False(ExplorationDiscovery.IsValidFeedResponse("<?xml version=\"1.0\"?><urlset></urlset>"));
        Assert.False(ExplorationDiscovery.IsValidFeedResponse("<?xml version=\"1.0\""));
        Assert.False(ExplorationDiscovery.IsValidFeedResponse("<!-- unclosed"));
        Assert.False(ExplorationDiscovery.IsValidFeedResponse("<!DOCTYPE html"));
        Assert.True(ExplorationDiscovery.IsValidFeedResponse("\uFEFF <?xml version=\"1.0\"?><!-- hi --><!DOCTYPE rss><rss version=\"2.0\"></rss>"));
        Assert.True(ExplorationDiscovery.IsValidFeedResponse("<rdf:RDF xmlns=\"http://purl.org/rss/1.0/\"></rdf:RDF>"));

        // 4. Explicit MinMentions overrides Technical Blogs single-mention default, and HTTP-only scheme is preserved.
        var vaultRoot = Path.Join(_temp.Path, "vault-scheme-min");
        WriteNote(vaultRoot, "Technical Blogs/HttpOnly.md", "---\nsource: http://legacy.example.com/post\n---\nLegacy HTTP blog.");
        var store = new ExplorationStore(DbPath, _clock);
        var defaultVault = ExplorationDiscovery.DiscoverFromVault(vaultRoot, store);
        var legacy = Assert.Single(defaultVault.Candidates);
        Assert.Equal("http://legacy.example.com", legacy.CandidateUrl);
        Assert.Empty(ExplorationDiscovery.DiscoverFromVault(vaultRoot, store, new ExplorationDiscoveryOptions(MinMentions: 3)).Candidates);

        // 5. Shared feed provider host (feeds.feedburner.com) does NOT block independent websites,
        //    saves human homepage Url + RSS MachineUrl separately, and still blocks exact duplicate MachineUrl.
        var sharedFeedCandidates = new List<DiscoveryCandidate>
        {
            new("alpha-site.example.com", "Alpha", "https://alpha-site.example.com", "feed", 2, 4, [], [], "vault", "alpha", FeedUrl: "https://feeds.feedburner.com/alpha", FeedDetected: true),
            new("beta-site.example.com", "Beta", "https://beta-site.example.com", "feed", 2, 4, [], [], "vault", "beta", FeedUrl: "https://feeds.feedburner.com/beta", FeedDetected: true),
        };
        var sharedProposed = ExplorationDiscovery.ProposeCandidates(store, sharedFeedCandidates, maxPropose: 5);
        Assert.Equal(["alpha-site_example_com", "beta-site_example_com"], sharedProposed);
        Assert.Equal("https://alpha-site.example.com", store.GetSource("alpha-site_example_com")!.Url);
        Assert.Equal("https://feeds.feedburner.com/alpha", store.GetSource("alpha-site_example_com")!.MachineUrl);
        Assert.Equal("https://beta-site.example.com", store.GetSource("beta-site_example_com")!.Url);
        Assert.Equal("https://feeds.feedburner.com/beta", store.GetSource("beta-site_example_com")!.MachineUrl);

        // Exact duplicate machine_url is blocked (both by FilterKnownCandidates and ProposeCandidates),
        // whereas another unrelated blog on feeds.feedburner.com or a distinct query string with trailing ';' is allowed.
        _ = store.UpsertSource(new ExplorationSourceInput("punct-base", "Punct Base", "https://punct-base.example.com/rss?tag=systems", "feed", "weekly"));
        var duplicateFeedCandidates = new List<DiscoveryCandidate>
        {
            new("mirror-alpha.example.com", "Mirror Alpha", "https://mirror-alpha.example.com", "feed", 2, 4, [], [], "vault", "dup feed", FeedUrl: "https://feeds.feedburner.com/alpha", FeedDetected: true),
            new("gamma-site.example.com", "Gamma", "https://gamma-site.example.com", "feed", 2, 4, [], [], "vault", "gamma", FeedUrl: "https://feeds.feedburner.com/gamma", FeedDetected: true),
            new("punct-semi.example.com", "Punct Semi", "https://punct-semi.example.com", "feed", 2, 4, [], [], "vault", "semicolon query", FeedUrl: "https://punct-base.example.com/rss?tag=systems;", FeedDetected: true),
        };
        var (filteredCandidates, excludedAfterProbe) = ExplorationDiscovery.FilterKnownCandidates(store, duplicateFeedCandidates);
        Assert.Equal(1, excludedAfterProbe);
        Assert.Equal(["gamma-site.example.com", "punct-semi.example.com"], filteredCandidates.Select(c => c.Host).ToArray());
        Assert.Equal(["gamma-site_example_com", "punct-semi_example_com"], ExplorationDiscovery.ProposeCandidates(store, duplicateFeedCandidates, maxPropose: 5));
        Assert.Equal("https://punct-base.example.com/rss?tag=systems;", store.GetSource("punct-semi_example_com")!.MachineUrl);

        // Discovery excludes exact MachineUrl (e.g. feeds.feedburner.com/alpha) without blocking other FeedBurner URLs.
        _ = store.RecordVisit(new RecordVisitRequest("https://feeds.feedburner.com/alpha", Verdict: "kept"));
        _ = store.RecordVisit(new RecordVisitRequest("https://feeds.feedburner.com/other", Verdict: "kept"));
        var exploredShared = ExplorationDiscovery.DiscoverFromExplored(store);
        var feedburnerCandidate = Assert.Single(exploredShared.Candidates, c => c.Host == "feeds.feedburner.com");
        Assert.Equal(1, feedburnerCandidate.Mentions);

        // 6. Port preservation on DiscoverFromUrlAsync + redirect-to-private-IP blocking + max-redirects guard.
        var seenUris = new List<string>();
        using var handler = new StubHttpHandler((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            seenUris.Add(url);
            if (url == "http://blogroll.example.org:8080/links")
            {
                return Task.FromResult(HtmlResponse("<a href=\"http://http-blog.example.com/a\">HTTP Blog</a>", req.RequestUri));
            }

            if (url == "https://redir-evil.example.com/")
            {
                return Task.FromResult(RedirectResponse(HttpStatusCode.Found, new Uri("http://127.0.0.1:8090/internal")));
            }

            if (url == "https://redir-loop.example.com/")
            {
                return Task.FromResult(RedirectResponse(HttpStatusCode.MovedPermanently, new Uri("/loop", UriKind.Relative)));
            }

            if (url == "https://redir-loop.example.com/loop")
            {
                return Task.FromResult(RedirectResponse(HttpStatusCode.Found, new Uri("/loop", UriKind.Relative)));
            }

            if (url == "https://fake-mime.example.com/")
            {
                return Task.FromResult(XmlResponse("<html><body>Not a feed</body></html>", "application/rss+xml", req.RequestUri));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using var http = new HttpClient(handler);
        var discovery = new ExplorationDiscovery(http);

        var portResult = await discovery.DiscoverFromUrlAsync("http://blogroll.example.org:8080/links", store, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("http://blogroll.example.org:8080/links", seenUris);
        Assert.Equal("http://http-blog.example.com", Assert.Single(portResult.Candidates).CandidateUrl);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            discovery.DiscoverFromUrlAsync("https://redir-evil.example.com/", store, cancellationToken: TestContext.Current.CancellationToken));
        Assert.DoesNotContain(seenUris, u => u.Contains("127.0.0.1", StringComparison.Ordinal));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            discovery.DiscoverFromUrlAsync("https://redir-loop.example.com/", store, cancellationToken: TestContext.Current.CancellationToken));

        var fakeMimeProbe = await discovery.ProbeFeedAsync("https://fake-mime.example.com/", TestContext.Current.CancellationToken);
        Assert.False(fakeMimeProbe.FeedDetected);
        Assert.False((await discovery.ProbeFeedAsync("http://127.0.0.1/internal", TestContext.Current.CancellationToken)).FeedDetected);
    }

    private static void WriteNote(string root, string relativePath, string content)
    {
        var full = Path.Join(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, Encoding.UTF8);
    }

    private static HttpResponseMessage HtmlResponse(string html, Uri requestUri)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html"),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, requestUri),
        };
        return response;
    }

    private static HttpResponseMessage XmlResponse(string xml, string mediaType, Uri requestUri)
    {
        var content = new StringContent(xml, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content,
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, requestUri),
        };
    }

    private static HttpResponseMessage RedirectResponse(HttpStatusCode status, Uri location)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.Location = location;
        return response;
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
