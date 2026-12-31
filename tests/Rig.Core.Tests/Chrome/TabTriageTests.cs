using Microsoft.Data.Sqlite;
using Rig.Core.Chrome;
using Rig.Core.GitHub;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;
using Rig.Core.Text;
using Rig.Core.Vault;

namespace Rig.Core.Tests.Chrome;

/// <summary>
/// End-to-end unit tests for Chrome tab triage: classification, idle/open-length tracking, Chrome History &amp;
/// Bookmarks readers, Obsidian vault URL indexing, TSV ledger export, SQLite store, and <see cref="TabTriageService"/>.
/// </summary>
public sealed class TabTriageTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Classifier_separates_easy_closes_idle_recoverable_vault_candidates_and_protected()
    {
        var now = new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);
        var browser = new TabBrowser();
        browser.Window(
            new TabSpec("Active Work Tab", Selected: true, Loaded: true, Mb: 250, Url: "https://linear.app/team/issue/ENG-1"),
            new TabSpec("Meet – Daily Standup", Loaded: true, Mb: 400, Url: "https://meet.google.com/abc-defg-hij"),
            new TabSpec("Pinned Docs", Pinned: true, Loaded: true, Mb: 120, Url: "https://docs.github.com/en"),
            new TabSpec("New Tab", Loaded: true, Mb: 30, Url: "chrome://newtab/"),
            new TabSpec("Sign in - Google Accounts", Loaded: true, Mb: 40, Url: "https://accounts.google.com/signin"),
            new TabSpec(TabBrowser.PrTitle(10, "Merged PR"), Loaded: true, Mb: 100, Url: $"https://github.com/{TabBrowser.Repo}/pull/10"),
            new TabSpec("sqlite wal mode - Google Search", Loaded: true, Mb: 90, Url: "https://www.google.com/search?q=sqlite+wal+mode"),
            new TabSpec("fresh query - Google Search", Loaded: true, Mb: 80, Url: "https://www.google.com/search?q=fresh+query"),
            new TabSpec("Already Saved Guide", Loaded: false, Mb: 0, Url: "https://example.com/posts/already-saved?utm_source=x"),
            new TabSpec("Bookmarked Reference", Loaded: false, Mb: 0, Url: "https://example.com/bookmarked"),
            new TabSpec("Deep Dive into SQLite Internals", Loaded: true, Mb: 180, Url: "https://blog.cloudflare.com/sqlite-internals-deep-dive?utm_medium=social"),
            new TabSpec("agent-framework", Loaded: true, Mb: 150, Url: "https://github.com/coolorg/agent-framework"),
            new TabSpec("Local App", Loaded: true, Mb: 110, Url: "http://localhost:3000/dashboard"));

        var resolution = new Resolution(
            new Dictionary<PrRef, PrState>
            {
                [new PrRef("acme-corp", "data-platform", 10)] = new(PrStatus.Merged),
            },
            [],
            new Dictionary<string, string>());

        var visits = new Dictionary<string, ChromeVisit>(StringComparer.Ordinal)
        {
            [UrlNormalization.Normalize("https://www.google.com/search?q=sqlite+wal+mode")] = new(now.AddHours(-2), 1),
            [UrlNormalization.Normalize("https://www.google.com/search?q=fresh+query")] = new(now.AddMinutes(-15), 1),
            [UrlNormalization.Normalize("https://blog.cloudflare.com/sqlite-internals-deep-dive")] = new(now.AddHours(-3), 2),
        };
        var bookmarks = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UrlNormalization.Normalize("https://example.com/bookmarked")] = "Bookmarks Bar/Reading",
        };
        var vault = new TabVaultContext(
            SavedUrls: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [UrlNormalization.Normalize("https://example.com/posts/already-saved")] = "Resources/Engineering/Saved.md",
            },
            StarredUrls: new HashSet<string>(StringComparer.Ordinal)
            {
                "https://github.com/coolorg/agent-framework",
            });

        var context = new TabTriageContext(
            Now: now,
            IdleMinutesThreshold: 60,
            Vault: vault,
            VisitsByProfile: new Dictionary<string, IReadOnlyDictionary<string, ChromeVisit>> { ["Profile 4"] = visits },
            BookmarksByProfile: new Dictionary<string, IReadOnlyDictionary<string, string>> { ["Profile 4"] = bookmarks });

        var plan = TabTriageClassifier.Classify(browser.Windows, resolution, context);

        TriagedTab ByTitle(string title) => plan.Tabs.Single(tab => tab.Title == title);

        Assert.Equal(TabBuckets.Protected, ByTitle("Active Work Tab").Bucket);
        Assert.Equal("active", ByTitle("Active Work Tab").IdleSource);
        Assert.Equal(0, ByTitle("Active Work Tab").IdleMinutes);
        Assert.Equal(TabBuckets.Protected, ByTitle("Meet – Daily Standup").Bucket);
        Assert.Equal(TabBuckets.Protected, ByTitle("Pinned Docs").Bucket);

        Assert.Equal(TabBuckets.AutoClose, ByTitle("New Tab").Bucket);
        Assert.Equal(TabBuckets.AutoClose, ByTitle("Sign in - Google Accounts").Bucket);
        Assert.Equal(TabBuckets.AutoClose, ByTitle(TabBrowser.PrTitle(10, "Merged PR")).Bucket);
        Assert.Equal(TabBuckets.AutoClose, ByTitle("sqlite wal mode - Google Search").Bucket);
        Assert.Equal(120, ByTitle("sqlite wal mode - Google Search").IdleMinutes);
        Assert.Equal("chrome_history", ByTitle("sqlite wal mode - Google Search").IdleSource);

        // Fresh search (<60m idle) is NOT auto-closed yet.
        Assert.Equal(TabBuckets.Review, ByTitle("fresh query - Google Search").Bucket);

        // Discarded tabs already in vault or bookmarked auto-close.
        Assert.Equal(TabBuckets.AutoClose, ByTitle("Already Saved Guide").Bucket);
        Assert.Equal("Resources/Engineering/Saved.md", ByTitle("Already Saved Guide").VaultNote);
        Assert.Equal(TabBuckets.AutoClose, ByTitle("Bookmarked Reference").Bucket);
        Assert.Equal("Bookmarks Bar/Reading", ByTitle("Bookmarked Reference").BookmarkFolder);

        // Vault candidates: article + starred GitHub repo, starred ranked first with suggested folders.
        Assert.Equal(TabBuckets.VaultCandidate, ByTitle("Deep Dive into SQLite Internals").Bucket);
        Assert.Equal("Resources/Engineering/Databases/", ByTitle("Deep Dive into SQLite Internals").SuggestedFolder);
        Assert.Equal(TabBuckets.VaultCandidate, ByTitle("agent-framework").Bucket);
        Assert.True(ByTitle("agent-framework").Starred);
        Assert.Equal("Resources/Engineering/AI/Agents/", ByTitle("agent-framework").SuggestedFolder);
        Assert.Equal("agent-framework", plan.VaultCandidates[0].Title);

        // Localhost stays in review.
        Assert.Equal(TabBuckets.Review, ByTitle("Local App").Bucket);
        Assert.Equal("local-dev", ByTitle("Local App").Category);
    }

    [Fact]
    public void Classifier_respects_user_keep_snooze_and_include_stale_review()
    {
        var now = new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);
        var browser = new TabBrowser();
        browser.Window(
            new TabSpec("Old Search Kept", Loaded: false, Url: "https://www.google.com/search?q=kept"),
            new TabSpec("Idle Unclassified", Loaded: true, Url: "https://app.customtool.io/workspace/123"),
            new TabSpec("Localhost Idle", Loaded: false, Url: "http://localhost:5173/"));

        var prior = new Dictionary<string, TabPriorState>(StringComparer.Ordinal)
        {
            ["Profile 4|https://google.com/search?q=kept"] = new("Profile 4|https://google.com/search?q=kept", now.AddHours(-3), null, null, TabDispositions.Kept),
            ["Profile 4|https://app.customtool.io/workspace/123"] = new("Profile 4|https://app.customtool.io/workspace/123", now.AddHours(-2), now.AddMinutes(-90), now, null),
        };

        var withoutStale = TabTriageClassifier.Classify(
            browser.Windows,
            Resolution.Empty,
            new TabTriageContext(now, IdleMinutesThreshold: 60, IncludeStaleReview: false, PriorByKey: prior));
        Assert.Equal(TabBuckets.Review, withoutStale.Tabs[0].Bucket);
        Assert.Equal(TabDispositions.Kept, withoutStale.Tabs[0].Disposition);
        Assert.Equal(TabBuckets.Review, withoutStale.Tabs[1].Bucket);
        Assert.Equal(90, withoutStale.Tabs[1].IdleMinutes);

        var withStale = TabTriageClassifier.Classify(
            browser.Windows,
            Resolution.Empty,
            new TabTriageContext(now, IdleMinutesThreshold: 60, IncludeStaleReview: true, PriorByKey: prior));
        Assert.Equal(TabBuckets.Review, withStale.Tabs[0].Bucket);
        Assert.Equal(TabBuckets.AutoClose, withStale.Tabs[1].Bucket);
        Assert.Equal("stale-idle", withStale.Tabs[1].Category);
        Assert.Equal(TabBuckets.Review, withStale.Tabs[2].Bucket);
    }

    [Fact]
    public void ChromeHistory_reads_visits_and_resolves_profile_paths_across_platforms()
    {
        var historyPath = _temp.File("History");
        var visitTime = new DateTimeOffset(2026, 12, 22, 15, 30, 0, TimeSpan.Zero);
        using (var connection = new SqliteConnection($"Data Source={historyPath};Pooling=false"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "CREATE TABLE urls (url TEXT, title TEXT, visit_count INTEGER, last_visit_time INTEGER);"
                + "INSERT INTO urls VALUES ('https://www.example.com/guide/?utm_source=rss', 'Guide', 4, $ts);";
            cmd.Parameters.AddWithValue("$ts", ChromeHistory.ToChromeTimestamp(visitTime));
            cmd.ExecuteNonQuery();
        }

        var visits = ChromeHistory.VisitsByUrl(historyPath, ["https://example.com/guide"]);
        var key = UrlNormalization.Normalize("https://example.com/guide");
        Assert.True(visits.TryGetValue(key, out var found));
        Assert.Equal(visitTime, found.LastVisitAt);
        Assert.Equal(4, found.VisitCount);

        Assert.Null(ChromeHistory.FromChromeTimestamp(0));
        Assert.EndsWith("Google/Chrome/Default/History", ChromeHistory.ProfileFilePath(_ => null, "/home/u", "Default", "History", isMacOs: true, isWindows: false)!.Replace('\\', '/'), StringComparison.Ordinal);
        Assert.EndsWith("User Data/Profile 2/Bookmarks", ChromeHistory.ProfileFilePath(k => k == "LOCALAPPDATA" ? "C:/Users/u/AppData/Local" : null, "C:/Users/u", "Profile 2", "Bookmarks", isMacOs: false, isWindows: true)!.Replace('\\', '/'), StringComparison.Ordinal);
        Assert.EndsWith("google-chrome/Default/History", ChromeHistory.ProfileFilePath(_ => null, "/home/u", "Default", "History", isMacOs: false, isWindows: false)!.Replace('\\', '/'), StringComparison.Ordinal);
    }

    [Fact]
    public void ChromeBookmarks_and_VaultUrlIndex_extract_normalized_urls()
    {
        var bookmarksPath = _temp.File("Bookmarks");
        File.WriteAllText(bookmarksPath, """
            {
              "roots": {
                "bookmark_bar": {
                  "name": "Bookmarks Bar",
                  "type": "folder",
                  "children": [
                    {
                      "name": "Reading",
                      "type": "folder",
                      "children": [
                        { "name": "Article", "type": "url", "url": "https://www.example.com/read/?utm_source=test#top" }
                      ]
                    }
                  ]
                }
              }
            }
            """);
        var bookmarks = ChromeBookmarks.ReadByUrl(bookmarksPath);
        Assert.Equal("Bookmarks Bar/Reading", bookmarks["https://example.com/read"]);
        Assert.Empty(ChromeBookmarks.ReadByUrl(Path.Join(_temp.Path, "missing")));

        var vaultRoot = _temp.Folder("obsidian-vault/Vault");
        var dataDir = _temp.Folder("obsidian-vault/data");
        Directory.CreateDirectory(Path.Join(vaultRoot, "Resources/Tools"));
        Directory.CreateDirectory(Path.Join(vaultRoot, "Archive"));
        File.WriteAllText(Path.Join(vaultRoot, "Resources/Tools/Ripgrep.md"), """
            ---
            type: resource
            source: https://github.com/BurntSushi/ripgrep?utm_source=hn
            status: active
            created: 2026-10-01
            ---
            See also https://docs.example.com/grep/
            """);
        File.WriteAllText(Path.Join(vaultRoot, "Archive/Old.md"), "https://archived.example.com/old");
        File.WriteAllText(Path.Join(dataDir, "starred.tsv"), "2026-12-01\towner/cool-repo\thttps://github.com/owner/cool-repo\n");

        var index = VaultUrlIndex.Read(vaultRoot);
        Assert.Equal("Resources/Tools/Ripgrep.md", index.SavedUrls["https://github.com/BurntSushi/ripgrep"]);
        Assert.Equal("Resources/Tools/Ripgrep.md", index.SavedUrls["https://docs.example.com/grep"]);
        Assert.DoesNotContain("https://archived.example.com/old", index.SavedUrls.Keys);
        Assert.Contains("https://github.com/owner/cool-repo", index.StarredUrls);
    }

    [Fact]
    public async Task Service_tracks_open_length_across_refreshes_cleans_and_exports_vault_ledger()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));
        var dbPath = Path.Join(_temp.Path, "rig.db");
        var ledgerPath = Path.Join(_temp.Path, "temp", "triage", "chrome-vault-candidates.tsv");
        var actions = new FakeChromeTabActions();
        var browser = new TabBrowser();
        browser.Window(
            new TabSpec("New Tab", Loaded: true, Mb: 20, Url: "chrome://newtab/"),
            new TabSpec("search terms - Google Search", Loaded: true, Mb: 50, Url: "https://www.google.com/search?q=search+terms"),
            new TabSpec("Design Systems Handbook", Loaded: true, Mb: 120, Url: "https://example.substack.com/p/design-systems-handbook?utm_source=twitter"));

        var session = new ChromeSession(
            () => browser.Windows,
            actions,
            new FakeChromeGroupActions(),
            new FakeChromeSavedGroupActions(),
            new NoChromeDesktops(),
            () => 1000,
            new FakePresence(),
            static (_, _) => new Dictionary<string, string>());

        var service = new TabTriageService(
            new TabTriageStore(dbPath, clock),
            new TabTriagePorts(
                () => session,
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock));

        // First refresh at 10:00: search tab is just seen, so not auto-closed yet.
        var first = await service.RefreshAsync(new TabTriageOptions(GitHub: false, IdleMinutes: 60), TestContext.Current.CancellationToken);
        Assert.Equal(3, first.Summary.OpenTabs);
        Assert.Equal(1, first.Summary.AutoCloseCount); // New Tab only
        Assert.Equal(1, first.Summary.VaultCandidateCount);

        // Advance clock by 75 minutes and refresh again: search tab is now idle 75m and qualifies for auto-close!
        clock.Advance(TimeSpan.FromMinutes(75));
        var second = await service.RefreshAsync(new TabTriageOptions(GitHub: false, IdleMinutes: 60), TestContext.Current.CancellationToken);
        Assert.Equal(2, second.Summary.AutoCloseCount);
        var searchTab = second.Tabs.Single(t => t.Title.Contains("Google Search", StringComparison.Ordinal));
        Assert.Equal(75, searchTab.IdleMinutes);
        Assert.Equal(75, searchTab.OpenMinutes);
        Assert.Equal("observed", searchTab.IdleSource);

        // Dry-run clean closes nothing.
        var dry = await service.CleanAsync(new TabTriageOptions(GitHub: false, IdleMinutes: 60), apply: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(dry.Applied);
        Assert.Equal(2, dry.Plan.AutoCloses.Count);
        Assert.Empty(actions.Closed);

        // Apply clean closes both easy tabs.
        var applied = await service.CleanAsync(new TabTriageOptions(GitHub: false, IdleMinutes: 60), apply: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(applied.Applied);
        Assert.Equal(2, applied.ClosedCount);
        Assert.Equal(2, actions.Closed.Count);

        // Queue the Substack vault candidate and close it, exporting the vault-triage TSV ledger.
        var vaultTab = second.Tabs.Single(t => t.Bucket == TabBuckets.VaultCandidate);
        var actionResult = service.ApplyAction([vaultTab.TabKey], "vault_queue_and_close", "great essay");
        Assert.Equal(1, actionResult.UpdatedCount);
        Assert.Equal(1, actionResult.ClosedCount);
        Assert.Equal(ledgerPath, actionResult.LedgerPath);
        Assert.Equal(1, actionResult.LedgerRowCount);
        Assert.True(File.Exists(ledgerPath));
        var tsv = await File.ReadAllTextAsync(ledgerPath, TestContext.Current.CancellationToken);
        Assert.Contains("https://example.substack.com/p/design-systems-handbook", tsv, StringComparison.Ordinal);
        Assert.DoesNotContain("utm_source", tsv, StringComparison.Ordinal);
        Assert.Contains("Resources/Design/", tsv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_and_apply_execute_structured_agent_decisions_with_safety_gates_and_idempotency()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero));
        var dbPath = Path.Join(_temp.Path, "rig.db");
        var ledgerPath = Path.Join(_temp.Path, "temp", "triage", "agent-ledger.tsv");
        var actions = new FakeChromeTabActions();
        var browser = new TabBrowser();
        browser.Window(
            new TabSpec("Active Tab", Selected: true, Loaded: true, Mb: 100, Url: "https://example.com/active"),
            new TabSpec("New Tab", Loaded: true, Mb: 20, Url: "chrome://newtab/"),
            new TabSpec("Preview hosting | Vizzly Docs", Loaded: true, Mb: 80, Url: "https://docs.vizzly.dev/features/preview-hosting/"),
            new TabSpec("Old Localhost", Loaded: true, Mb: 50, Url: "http://localhost:8122/proofmark/"));

        var session = new ChromeSession(
            () => browser.Windows,
            actions,
            new FakeChromeGroupActions(),
            new FakeChromeSavedGroupActions(),
            new NoChromeDesktops(),
            () => 1000,
            new FakePresence(),
            static (_, _) => new Dictionary<string, string>());

        var service = new TabTriageService(
            new TabTriageStore(dbPath, clock),
            new TabTriagePorts(
                () => session,
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock));

        // 1. Read-only plan proposes close for auto_close, review (with suggested_action=vault_queue) for vault candidates.
        var planDoc = await service.PlanAsync(new TabTriageOptions(GitHub: false), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(TabTriagePlanDocument.CurrentSchemaVersion, planDoc.SchemaVersion);
        Assert.Equal(4, planDoc.Actions.Count);
        Assert.Equal(TabPlanActions.Close, planDoc.Actions.Single(a => a.Title == "New Tab").Action);
        var vizzlyPlan = planDoc.Actions.Single(a => a.Title == "Preview hosting | Vizzly Docs");
        Assert.Equal(TabPlanActions.Review, vizzlyPlan.Action);
        Assert.Equal(TabPlanActions.VaultQueue, vizzlyPlan.SuggestedAction);
        Assert.False(File.Exists(dbPath)); // Plan is strictly read-only.

        // 2. Agent submits a minimal URL-based JSON plan with custom folder, close on protected tab, and already-closed tab.
        var agentJson = """
            {
              "actions": [
                { "url": "https://example.com/active", "action": "close", "reason": "try closing protected" },
                { "url": "http://localhost:8122/proofmark/", "action": "close", "reason": "stale dev server" },
                { "url": "https://docs.vizzly.dev/features/preview-hosting/", "action": "vault_queue_and_close", "suggested_folder": "Resources/Engineering/Frontend/", "note": "Visual preview hosting" },
                { "url": "https://already-gone.example.com/page", "action": "close" },
                { "tab_key": "Profile 4|chrome://newtab/", "action": "review" }
              ]
            }
            """;
        var parsed = TabTriagePlanCodec.Parse(agentJson);

        // Dry-run validates and previews without mutating Chrome or ledger.
        var dry = await service.ApplyPlanAsync(parsed, dryRun: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(dry.DryRun);
        Assert.Equal(1, dry.Refused);
        Assert.Equal(2, dry.Closed);
        Assert.Equal(1, dry.AlreadyClosed);
        Assert.Equal(1, dry.VaultQueued);
        Assert.Equal(1, dry.Skipped);
        Assert.Empty(actions.Closed);
        Assert.False(File.Exists(ledgerPath));

        // Real apply refuses the protected tab, closes localhost + Vizzly, writes the TSV ledger with custom folder!
        var applied = await service.ApplyPlanAsync(parsed, dryRun: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(applied.DryRun);
        Assert.Equal(1, applied.Refused);
        Assert.Equal(2, applied.Closed);
        Assert.Equal(1, applied.AlreadyClosed);
        Assert.Equal(1, applied.VaultQueued);
        Assert.Equal(2, actions.Closed.Count);
        Assert.True(File.Exists(ledgerPath));
        var tsv = await File.ReadAllTextAsync(ledgerPath, TestContext.Current.CancellationToken);
        Assert.Contains("Resources/Engineering/Frontend/", tsv, StringComparison.Ordinal);
        Assert.Contains("Visual preview hosting", tsv, StringComparison.Ordinal);

        // Accepts jq-friendly shapes: bare JSON array, single action object, and NDJSON stream.
        var fromArray = TabTriagePlanCodec.Parse("""[{"url":"https://a.com","action":"close"},{"url":"https://b.com","action":"keep"}]""");
        Assert.Equal(2, fromArray.Actions.Count);
        var fromSingle = TabTriagePlanCodec.Parse("""{"url":"https://a.com","action":"close"}""");
        Assert.Single(fromSingle.Actions);
        var fromNdjson = TabTriagePlanCodec.Parse("""
            {"url":"https://a.com","action":"close"}
            {"url":"https://b.com","action":"vault_queue","suggested_folder":"Resources/Tools/"}
            """);
        Assert.Equal(2, fromNdjson.Actions.Count);
        Assert.Equal("Resources/Tools/", fromNdjson.Actions[1].SuggestedFolder);

        // Schema validation rejects unknown actions, bad versions, and conflicting duplicate entries.
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"schema_version": 99, "actions": []}"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"actions": [{"url": "https://a.com", "action": "explode"}]}"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"actions": [{"url": "https://a.com", "action": "close"}, {"url": "https://a.com", "action": "keep"}]}"""));

        // Different profiles targeting the same URL do not conflict.
        var multiProfile = TabTriagePlanCodec.Parse("""
            [
              {"url":"https://example.com/page","profile":"Default","action":"close"},
              {"url":"https://example.com/page","profile":"Profile 4","action":"keep"}
            ]
            """);
        Assert.Equal(2, multiProfile.Actions.Count);
    }

    [Fact]
    public async Task Apply_refuses_navigated_tabs_persists_synthetic_vault_queues_and_enforces_protection()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 23, 2, 0, 0, TimeSpan.Zero));
        var dbPath = Path.Join(_temp.Path, "rig-nav.db");
        var ledgerPath = Path.Join(_temp.Path, "temp", "triage", "nav-ledger.tsv");
        var actions = new FakeChromeTabActions();
        var browser = new TabBrowser();
        browser.Window(
            new TabSpec("Pinned Tab", Pinned: true, Loaded: true, Mb: 40, Url: "https://example.com/pinned"),
            new TabSpec("Original Page", Loaded: true, Mb: 30, Url: "https://example.com/original"));

        var session = new ChromeSession(
            () => browser.Windows,
            actions,
            new FakeChromeGroupActions(),
            new FakeChromeSavedGroupActions(),
            new NoChromeDesktops(),
            () => 1000,
            new FakePresence(),
            static (_, _) => new Dictionary<string, string>());

        var store = new TabTriageStore(dbPath, clock);
        var service = new TabTriageService(
            store,
            new TabTriagePorts(
                () => session,
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock));

        var plan = await service.PlanAsync(new TabTriageOptions(GitHub: false), cancellationToken: TestContext.Current.CancellationToken);
        var originalEntry = plan.Actions.Single(a => a.Title == "Original Page");

        // Navigate the tab in-place to a new URL while keeping the same window handle and runtime ID.
        var win = browser.Windows[0];
        var navigatedTab = win.Tabs[1] with { Url = new Uri("https://example.com/replacement"), Title = "Replacement Page" };
        var navigatedWindows = new List<ChromeWindow> { win with { Tabs = [win.Tabs[0], navigatedTab] } };
        var navigatedSession = new ChromeSession(
            () => navigatedWindows,
            actions,
            new FakeChromeGroupActions(),
            new FakeChromeSavedGroupActions(),
            new NoChromeDesktops(),
            () => 1000,
            new FakePresence(),
            static (_, _) => new Dictionary<string, string>());
        var navigatedService = new TabTriageService(
            store,
            new TabTriagePorts(
                () => navigatedSession,
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock));

        // 1. Applying the old close entry must refuse the navigated tab instead of closing the replacement page.
        var stalePlan = new TabTriagePlanDocument(1, null, null, null, [originalEntry with { Action = TabPlanActions.Close }]);
        var staleApply = await navigatedService.ApplyPlanAsync(stalePlan, dryRun: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, staleApply.Refused);
        Assert.Equal(0, staleApply.Closed);
        Assert.Empty(actions.Closed);

        // 2. Direct ApplyAction refuses closing protected (pinned) tabs without forceProtected.
        var snap = await navigatedService.RefreshAsync(new TabTriageOptions(GitHub: false), cancellationToken: TestContext.Current.CancellationToken);
        var pinnedKey = snap.Tabs.Single(t => t.Pinned).TabKey;
        var direct = navigatedService.ApplyAction([pinnedKey], "close");
        Assert.Equal(0, direct.ClosedCount);
        Assert.Single(direct.CloseErrors);
        Assert.Contains("protected", direct.CloseErrors[0], StringComparison.OrdinalIgnoreCase);

        // 3. Synthetic URL-only vault_queue persists across subsequent exports, while invalid URLs fail cleanly.
        var synthPlan = TabTriagePlanCodec.Parse("""
            [
              {"url":"https://docs.example.org/deep-guide","title":"Deep Guide","action":"vault_queue","suggested_folder":"Resources/Docs/"},
              {"tab_key":"missing-no-url","action":"vault_queue"}
            ]
            """);
        var synthResult = await navigatedService.ApplyPlanAsync(synthPlan, dryRun: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, synthResult.VaultQueued);
        Assert.Equal(1, synthResult.Failed);
        var (_, exportedRows) = navigatedService.ExportVaultLedger(queuedOnly: true);
        Assert.Equal(1, exportedRows);
        var exportedText = await File.ReadAllTextAsync(ledgerPath, TestContext.Current.CancellationToken);
        Assert.Contains("https://docs.example.org/deep-guide", exportedText, StringComparison.Ordinal);
        Assert.Contains("Resources/Docs/", exportedText, StringComparison.Ordinal);
    }

    [Fact]
    public void Edge_cases_preserve_ports_balanced_parens_timestamp_bounds_duplicate_identity_and_empty_refresh()
    {
        // Overflow-safe Chrome WebKit timestamps.
        Assert.Null(ChromeHistory.FromChromeTimestamp(1_844_674_407_370_955_162L));
        Assert.NotNull(ChromeHistory.FromChromeTimestamp(ChromeHistory.ToChromeTimestamp(new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero))));

        // Lossless non-default ports prevent cross-port bookmark/tab collisions.
        Assert.NotEqual(
            UrlNormalization.TryNormalizeWithPort("https://example.com:8443/work"),
            UrlNormalization.TryNormalizeWithPort("https://example.com:9443/work"));
        Assert.Equal(
            UrlNormalization.TryNormalizeWithPort("https://example.com:443/work"),
            UrlNormalization.TryNormalizeWithPort("https://example.com/work"));

        // Balanced parentheses in inline Markdown URLs (e.g., Wikipedia) are preserved in VaultUrlIndex.
        var vaultDir = _temp.Folder("vault-parens");
        Directory.CreateDirectory(Path.Join(vaultDir, "Resources"));
        File.WriteAllText(
            Path.Join(vaultDir, "Resources", "Math.md"),
            "See [Function](https://en.wikipedia.org/wiki/Function_(mathematics)) for details.\n");
        var vaultIndex = VaultUrlIndex.Read(vaultDir);
        Assert.True(vaultIndex.SavedUrls.ContainsKey("https://en.wikipedia.org/wiki/Function_(mathematics)"));

        // Duplicate tab survival preserves kept decision on #2 after #1 closes, and empty refresh updates LastRefreshedAt.
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero));
        var dbPath = Path.Join(_temp.Path, "rig-dup.db");
        var store = new TabTriageStore(dbPath, clock);
        var dupBrowser = new TabBrowser();
        dupBrowser.Window(
            new TabSpec("Docs", Loaded: false, Mb: 10, Url: "https://example.com/dup"),
            new TabSpec("Docs", Loaded: false, Mb: 10, Url: "https://example.com/dup"));
        var win = dupBrowser.Windows[0] with { ProfileDir = "Profile 4", ProfileName = "Work" };
        var first = TabTriageClassifier.Classify([win], Resolution.Empty, new TabTriageContext(clock.GetUtcNow()));
        store.SaveSnapshot(first.Tabs, clock.GetUtcNow(), profileAliases: [(win.ProfileKey, win.ProfileDir, win.ProfileName)]);
        var secondKey = first.Tabs[1].TabKey;
        Assert.True(store.RecordAction(secondKey, "keep", "preserve survivor"));
        Assert.Contains("Profile 4", store.ResolveProfileKeys("Work"));

        // Close duplicate #1; survivor #2 keeps its TabKey and Kept disposition!
        var survivingWin = win with { Tabs = [win.Tabs[1] with { Index = 0 }] };
        var second = TabTriageClassifier.Classify(
            [survivingWin],
            Resolution.Empty,
            new TabTriageContext(clock.GetUtcNow().AddMinutes(10), PriorByKey: store.ReadPriorStates()));
        Assert.Single(second.Tabs);
        Assert.Equal(secondKey, second.Tabs[0].TabKey);
        Assert.Equal(TabDispositions.Kept, second.Tabs[0].Disposition);

        // Vault-queued tab retains vault_queued disposition when later closed via plain close.
        Assert.True(store.RecordAction(secondKey, "vault_queue", "save it", suggestedFolder: "Resources/Custom/"));
        Assert.True(store.RecordAction(secondKey, "close", "done reading", markClosed: true));
        var afterClose = store.ReadSnapshot();
        var closedTab = afterClose.Tabs.Single(t => t.TabKey == secondKey);
        Assert.Equal(TabDispositions.VaultQueued, closedTab.Disposition);
        Assert.False(closedTab.OpenNow);
        Assert.Equal("Resources/Custom/", closedTab.SuggestedFolder);

        // Empty refresh still updates LastRefreshedAt.
        var emptyTime = clock.GetUtcNow().AddHours(1);
        store.SaveSnapshot([], emptyTime);
        var afterEmpty = store.ReadSnapshot();
        Assert.NotNull(afterEmpty.LastRefreshedAt);
        Assert.Contains("04:00:00", afterEmpty.LastRefreshedAt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Atomic_feed_publishes_to_standard_rig_home_path()
    {
        // Standard cross-platform ~/.rig/feeds/tab-triage.json path + RIG_FEEDS_DIR override.
        Assert.Equal(
            Path.Join("/home/example", ".rig", "feeds", "tab-triage.json"),
            TabTriageFeed.DefaultPath("/home/example"));
        Assert.Equal(
            Path.Join("/custom/feeds", "tab-triage.json"),
            TabTriageFeed.DefaultPath("/home/example", "/custom/feeds"));

        var clock = new ManualClock(new DateTimeOffset(2026, 12, 23, 5, 0, 0, TimeSpan.Zero));
        var dbPath = Path.Join(_temp.Path, "rig-feed.db");
        var feedPath = TabTriageFeed.DefaultPath(_temp.Path);
        var ledgerPath = Path.Join(_temp.Path, "vault-candidates.tsv");
        var actions = new FakeChromeTabActions();
        var browser = new TabBrowser();
        browser.Window(
            new TabSpec("Preview hosting | Vizzly Docs", Loaded: true, Mb: 80, Url: "https://docs.vizzly.dev/features/preview-hosting/?utm_source=test"));

        var session = new ChromeSession(
            () => browser.Windows,
            actions,
            new FakeChromeGroupActions(),
            new FakeChromeSavedGroupActions(),
            new NoChromeDesktops(),
            () => 1000,
            new FakePresence(),
            static (_, _) => new Dictionary<string, string>());

        var service = new TabTriageService(
            new TabTriageStore(dbPath, clock),
            new TabTriagePorts(
                () => session,
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock,
                feedPath));

        var plan = TabTriagePlanCodec.Parse("""
            [{"url":"https://docs.vizzly.dev/features/preview-hosting/?utm_source=test","action":"vault_queue_and_close","suggested_folder":"Resources/Engineering/Frontend/","note":"Worth reading"}]
            """);
        var applied = await service.ApplyPlanAsync(plan, dryRun: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(feedPath, applied.FeedPath);
        Assert.True(File.Exists(feedPath));

        var feedJson = await File.ReadAllTextAsync(feedPath, TestContext.Current.CancellationToken);
        Assert.Contains(TabTriageFeed.Schema, feedJson, StringComparison.Ordinal);
        Assert.Contains("tab-triage:https://docs.vizzly.dev/features/preview-hosting", feedJson, StringComparison.Ordinal);
        Assert.Contains("https://docs.vizzly.dev/features/preview-hosting/", feedJson, StringComparison.Ordinal);
        Assert.Contains("Resources/Engineering/Frontend/", feedJson, StringComparison.Ordinal);
        Assert.Contains("\"closed_in_browser\": true", feedJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Classifier_covers_vault_folders_candidates_recoverable_rules_and_threshold_reevaluation()
    {
        // FormatDuration branches.
        Assert.Equal("<1m", TabTriageClassifier.FormatDuration(0));
        Assert.Equal("45m", TabTriageClassifier.FormatDuration(45));
        Assert.Equal("2h", TabTriageClassifier.FormatDuration(120));
        Assert.Equal("2h 15m", TabTriageClassifier.FormatDuration(135));
        Assert.Equal("1d", TabTriageClassifier.FormatDuration(1440));
        Assert.Equal("1d 2h", TabTriageClassifier.FormatDuration(1560));

        // All SuggestVaultFolder branches.
        Assert.Equal("Resources/Design/", TabTriageClassifier.SuggestVaultFolder("Figma Tokens", null, "design-reference"));
        Assert.Equal("Resources/Engineering/AI/Agents/", TabTriageClassifier.SuggestVaultFolder("MCP Coding Agent Skills", null, "article"));
        Assert.Equal("Resources/Engineering/AI/", TabTriageClassifier.SuggestVaultFolder("Transformer Embeddings", null, "article"));
        Assert.Equal("Resources/Engineering/Databases/", TabTriageClassifier.SuggestVaultFolder("SQLite MVCC B-Tree", null, "article"));
        Assert.Equal("Resources/Engineering/Distributed-Systems/", TabTriageClassifier.SuggestVaultFolder("Raft Consensus", null, "article"));
        Assert.Equal("Resources/Engineering/DotNet/", TabTriageClassifier.SuggestVaultFolder("Roslyn C# Analyzer", null, "article"));
        Assert.Equal("Resources/Engineering/Frontend/", TabTriageClassifier.SuggestVaultFolder("React Tailwind CSS", null, "article"));
        Assert.Equal("Resources/Engineering/Architecture/", TabTriageClassifier.SuggestVaultFolder("Zero Trust OAuth Architecture", null, "article"));
        Assert.Equal("Resources/Engineering/Engineering-Process/", TabTriageClassifier.SuggestVaultFolder("OpenTelemetry Code Review", null, "article"));
        Assert.Equal("Resources/Tools/", TabTriageClassifier.SuggestVaultFolder("Ghostty Terminal CLI", null, "article"));
        Assert.Equal("Resources/Leadership/", TabTriageClassifier.SuggestVaultFolder("Engineering Manager Feedback", null, "article"));
        Assert.Equal("Resources/Career/", TabTriageClassifier.SuggestVaultFolder("Staff Engineer Promotion", null, "article"));
        Assert.Equal("Resources/Inbox/", TabTriageClassifier.SuggestVaultFolder("General Notes", null, "article"));

        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var oldVisit = new ChromeVisit(now.AddHours(-3), 4);
        var browser = new TabBrowser();
        browser.Window(
            // Protected tabs: call, audible, pinned, active, evidence-unknown.
            new TabSpec("Google Meet - Standup", Loaded: true, Url: "https://meet.google.com/abc-defg-hij"),
            new TabSpec("Podcast", Audible: true, Loaded: true, Url: "https://example.com/podcast"),
            new TabSpec("Pinned", Pinned: true, Loaded: true, Url: "https://example.com/pinned"),
            new TabSpec("Active", Selected: true, Loaded: true, Url: "https://example.com/active"),
            // Immediate closes: temp scratch, OAuth/auth0/error.
            new TabSpec("Preview", Loaded: true, Url: "file:///tmp/scratch.html"),
            new TabSpec("Authorize", Loaded: true, Url: "https://tenant.auth0.com/oauth/authorize"),
            new TabSpec("Sign in to GitHub", Loaded: true, Url: "https://example.com/login"),
            // Recoverable pages: searches, dashboards, GitHub views, tracked PR subpage.
            new TabSpec("c# records - Google Search", Loaded: true, Url: "https://www.google.com/search?q=csharp"),
            new TabSpec("Kagi Search", Loaded: true, Url: "https://kagi.com/search?q=dotnet"),
            new TabSpec("GitHub Search", Loaded: true, Url: "https://github.com/search?q=rig"),
            new TabSpec("npm Search", Loaded: true, Url: "https://www.npmjs.com/search?q=react"),
            new TabSpec("NuGet Search", Loaded: true, Url: "https://www.nuget.org/packages?q=xunit"),
            new TabSpec("SO Search", Loaded: true, Url: "https://stackoverflow.com/search?q=sqlite"),
            new TabSpec("GitHub Notifications", Loaded: true, Url: "https://github.com/notifications"),
            new TabSpec("Billing", Loaded: true, Url: "https://example.com/settings/billing"),
            new TabSpec("Claude", Loaded: true, Url: "https://claude.ai/new"),
            new TabSpec("ChatGPT", Loaded: true, Url: "https://chatgpt.com/"),
            new TabSpec("Gmail", Loaded: true, Url: "https://mail.google.com/mail/u/0/#inbox"),
            new TabSpec("Drive", Loaded: true, Url: "https://drive.google.com/drive/my-drive"),
            new TabSpec("Calendar", Loaded: true, Url: "https://calendar.google.com/calendar/u/0/r"),
            new TabSpec("AWS Console", Loaded: true, Url: "https://eu-west-1.console.aws.amazon.com/console/home"),
            new TabSpec("Codespace", Loaded: true, Url: "https://github.com/codespaces/my-space"),
            new TabSpec("Commit view", Loaded: true, Url: "https://github.com/rtkelly13/rig/commit/1234567"),
            new TabSpec("Tracked PR files", Loaded: true, Url: "https://github.com/rtkelly13/rig/pull/500/files"),
            // Vault candidates across all heuristics.
            new TabSpec("Interesting Repo", Loaded: true, Url: "https://github.com/acme/widget"),
            new TabSpec("Markdown Guide", Loaded: true, Url: "https://github.com/acme/widget/blob/main/docs/guide.md"),
            new TabSpec("Own Vault Repo", Loaded: true, Url: "https://github.com/rtkelly13/obsidian-vault"),
            new TabSpec("X Post", Loaded: true, Url: "https://x.com/alice/status/1234567890"),
            new TabSpec("Dribbble Shots", Loaded: true, Url: "https://dribbble.com/shots/12345"),
            new TabSpec("MDN Docs", Loaded: true, Url: "https://developer.mozilla.org/en-US/docs/Web/API"),
            new TabSpec("HN Thread", Loaded: true, Url: "https://news.ycombinator.com/item?id=99999"),
            new TabSpec("Engineering Blog", Loaded: true, Url: "https://simonwillison.net/2026/Dec/23/post/"),
            new TabSpec("Conference Talk", Loaded: true, Url: "https://www.youtube.com/watch?v=dQw4w9WgXcQ"),
            new TabSpec("Custom Blog", Loaded: true, Url: "https://example.org/blog/deep-dive-into-wal"),
            new TabSpec("Custom Guide", Loaded: true, Url: "https://example.org/docs/getting-started"),
            new TabSpec("NuGet Package", Loaded: true, Url: "https://www.nuget.org/packages/Thunder.DocSnippets/0.1.2"),
            // Stale general review & local dev.
            new TabSpec("Random Idle Page", Loaded: true, Url: "https://random-vendor.example/page"),
            new TabSpec("Local Dev", Loaded: true, Url: "http://127.0.0.1:5173/"));

        var allUrls = browser.Windows[0].Tabs
            .Select(t => UrlNormalization.TryNormalizeWithPort(t.Url?.OriginalString))
            .Where(u => u.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(u => u, _ => oldVisit, StringComparer.Ordinal);
        var visitsByProfile = new Dictionary<string, IReadOnlyDictionary<string, ChromeVisit>>(StringComparer.Ordinal)
        {
            [browser.Windows[0].ProfileKey] = allUrls,
        };
        var vault = new TabVaultContext(
            new Dictionary<string, string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal) { "https://github.com/acme/widget" });
        var tracked = new HashSet<string>(StringComparer.Ordinal) { "https://github.com/rtkelly13/rig/pull/500" };

        var plan = TabTriageClassifier.Classify(
            browser.Windows,
            Resolution.Empty,
            new TabTriageContext(
                Now: now,
                IdleMinutesThreshold: 60,
                IncludeStaleReview: true,
                Vault: vault,
                TrackedGitHubUrls: tracked,
                VisitsByProfile: visitsByProfile));

        Assert.Equal(TabBuckets.Protected, plan.Tabs.Single(t => t.Title == "Google Meet - Standup").Bucket);
        Assert.Equal(TabBuckets.Protected, plan.Tabs.Single(t => t.Title == "Podcast").Bucket);
        Assert.Equal(TabBuckets.AutoClose, plan.Tabs.Single(t => t.Title == "Preview").Bucket);
        Assert.Equal(TabBuckets.AutoClose, plan.Tabs.Single(t => t.Title == "Authorize").Bucket);
        Assert.Equal(TabBuckets.AutoClose, plan.Tabs.Single(t => t.Title == "Kagi Search").Bucket);
        Assert.Equal(TabBuckets.AutoClose, plan.Tabs.Single(t => t.Title == "Tracked PR files").Bucket);
        Assert.Equal(TabBuckets.AutoClose, plan.Tabs.Single(t => t.Title == "Random Idle Page").Bucket);
        Assert.Equal(TabBuckets.Review, plan.Tabs.Single(t => t.Title == "Local Dev").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, plan.Tabs.Single(t => t.Title == "Interesting Repo").Bucket);
        Assert.True(plan.Tabs.Single(t => t.Title == "Markdown Guide").Starred);
        Assert.NotEqual(TabBuckets.VaultCandidate, plan.Tabs.Single(t => t.Title == "Own Vault Repo").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, plan.Tabs.Single(t => t.Title == "X Post").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, plan.Tabs.Single(t => t.Title == "HN Thread").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, plan.Tabs.Single(t => t.Title == "Conference Talk").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, plan.Tabs.Single(t => t.Title == "NuGet Package").Bucket);

        // ReevaluateForThreshold flips 180m-idle recoverable tabs to Review at threshold=300m and back to AutoClose at 60m.
        var raised = TabTriageClassifier.ReevaluateForThreshold(plan.Tabs, 300);
        Assert.Equal(TabBuckets.Review, raised.Single(t => t.Title == "Kagi Search").Bucket);
        var lowered = TabTriageClassifier.ReevaluateForThreshold(raised, 60);
        Assert.Equal(TabBuckets.AutoClose, lowered.Single(t => t.Title == "Kagi Search").Bucket);

        // EvidenceUnknown finished PR honors kept override.
        var unknownPrTab = new ChromeTab(new RuntimeId([9, 1]), 999, 0, "PR #12", "Fix bug · Pull Request #12 · acme/app", false, false, true, false)
        {
            Url = new Uri("https://github.com/acme/app/pull/12"),
            Alerts = [Rig.Core.Chrome.MacOS.MacRead.MetadataUnavailable],
        };
        var unknownWin = new ChromeWindow(999, "Chrome", "Default", "Personal", 1, false, 1, [unknownPrTab]);
        var prResolution = new Resolution(
            new Dictionary<PrRef, PrState>
            {
                [new PrRef("acme", "app", 12)] = new PrState(PrStatus.Merged),
            },
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            0);
        var prKey = "Default|https://github.com/acme/app/pull/12";
        var keptUnknown = TabTriageClassifier.Classify(
            [unknownWin],
            prResolution,
            new TabTriageContext(
                now,
                PriorByKey: new Dictionary<string, TabPriorState>(StringComparer.Ordinal)
                {
                    [prKey] = new TabPriorState(prKey, now.AddHours(-2), null, null, TabDispositions.Kept),
                }));
        Assert.Equal(TabBuckets.Review, keptUnknown.Tabs[0].Bucket);
        var unkeptUnknown = TabTriageClassifier.Classify([unknownWin], prResolution, new TabTriageContext(now));
        Assert.Equal(TabBuckets.AutoClose, unkeptUnknown.Tabs[0].Bucket);
    }

    [Fact]
    public async Task Store_service_and_plan_codec_cover_non_close_actions_failures_and_edge_cases()
    {
        // TabPlanActions.Normalize aliases & errors.
        Assert.Equal(TabPlanActions.Keep, TabPlanActions.Normalize("kept"));
        Assert.Equal(TabPlanActions.Snooze, TabPlanActions.Normalize("snoozed"));
        Assert.Equal(TabPlanActions.Drop, TabPlanActions.Normalize("dropped"));
        Assert.Equal(TabPlanActions.Resume, TabPlanActions.Normalize("resumed"));
        Assert.Equal(TabPlanActions.Review, TabPlanActions.Normalize("skip"));
        Assert.Equal(TabPlanActions.Review, TabPlanActions.Normalize("noop"));
        Assert.Equal(TabPlanActions.Review, TabPlanActions.Normalize("none"));
        Assert.Throws<ArgumentException>(() => TabPlanActions.Normalize(""));

        // TabTriagePlanCodec.Parse edge cases.
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("   "));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("{not-json"));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("[123]"));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"actions":[null]}"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"actions":[{"action":"close"}]}"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"actions":[{"url":"https://a.com","action":"close"},{"url":"https://a.com","profile":"Default","action":"keep"}]}"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"actions":[{"url":"https://a.com","profile":"Default","action":"close"},{"url":"https://a.com","action":"keep"}]}"""));

        // UrlNormalization malformed authority + TryNormalizeWithPort fallback.
        Assert.Equal(string.Empty, UrlNormalization.TryNormalize("https://bad[host]/x"));
        Assert.Equal(string.Empty, UrlNormalization.TryNormalizeWithPort("https://bad[host]/x"));

        // ChromeBookmarks & VaultUrlIndex graceful handling on missing/corrupt files.
        Assert.Empty(ChromeBookmarks.ReadByUrl(Path.Join(_temp.Path, "missing-bookmarks")));
        var badBookmarks = Path.Join(_temp.Path, "bad-bookmarks.json");
        await File.WriteAllTextAsync(badBookmarks, "{not-json", TestContext.Current.CancellationToken);
        Assert.Empty(ChromeBookmarks.ReadByUrl(badBookmarks));
        Assert.Empty(VaultUrlIndex.Read(Path.Join(_temp.Path, "no-vault")).SavedUrls);

        // Store non-migrating read on a database without tab_triage_items + ReadTrackedGitHubUrls with open/closed/malformed rows.
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 23, 6, 0, 0, TimeSpan.Zero));
        var legacyDb = Path.Join(_temp.Path, "legacy.db");
        using (var conn = new SqliteConnection($"Data Source={legacyDb};Pooling=false"))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE triage_items (repo TEXT NOT NULL, number INTEGER NOT NULL, payload TEXT NOT NULL, PRIMARY KEY (repo, number));
                INSERT INTO triage_items VALUES ('rtkelly13/rig', 101, '{"state":"OPEN","kind":"pr","in_scope":true}');
                INSERT INTO triage_items VALUES ('rtkelly13/rig', 102, '{"state":"OPEN","kind":"issue","in_scope":true}');
                INSERT INTO triage_items VALUES ('rtkelly13/rig', 103, '{"state":"CLOSED","kind":"pr","in_scope":true}');
                INSERT INTO triage_items VALUES ('rtkelly13/rig', 104, '{bad-json');
                """;
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var legacyStore = new TabTriageStore(legacyDb, clock);
        Assert.Empty(legacyStore.ReadPriorStates());
        Assert.Empty(legacyStore.ReadSnapshot().Tabs);
        var tracked = legacyStore.ReadTrackedGitHubUrls();
        Assert.Contains("https://github.com/rtkelly13/rig/pull/101", tracked);
        Assert.Contains("https://github.com/rtkelly13/rig/issues/102", tracked);
        Assert.DoesNotContain("https://github.com/rtkelly13/rig/pull/103", tracked);

        // Full service paths: CleanAsync dry-run & onlyTabKeys, ApplyPlanAsync non-close actions + OpenChrome=null + close failures, ApplyAction non-close + OpenChrome=null.
        var dbPath = Path.Join(_temp.Path, "service-full.db");
        var feedPath = Path.Join(_temp.Path, "tab-triage.json");
        var ledgerPath = Path.Join(_temp.Path, "ledger.tsv");
        var store = new TabTriageStore(dbPath, clock);
        var browser = new TabBrowser();
        browser.Window(
            new TabSpec("New Tab", Loaded: true, Mb: 20, Url: "chrome://newtab/"),
            new TabSpec("MDN Reference", Loaded: true, Mb: 50, Url: "https://developer.mozilla.org/en-US/docs/Web/HTTP"),
            new TabSpec("General Work", Loaded: true, Mb: 40, Url: "https://internal.example.com/work"));

        var failingActions = new FakeChromeTabActions { FailWith = "Simulated refusal" };
        var session = new ChromeSession(
            () => browser.Windows,
            failingActions,
            new FakeChromeGroupActions(),
            new FakeChromeSavedGroupActions(),
            new NoChromeDesktops(),
            () => 1000,
            new FakePresence(),
            static (_, _) => new Dictionary<string, string>());

        var service = new TabTriageService(
            store,
            new TabTriagePorts(
                () => session,
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock,
                feedPath));

        // PlanAsync with proposeVault + actionableOnly.
        var proposed = await service.PlanAsync(new TabTriageOptions(GitHub: false), proposeVault: true, actionableOnly: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains(proposed.Actions, a => a.Action == TabPlanActions.VaultQueue);
        Assert.DoesNotContain(proposed.Actions, a => a.Action == TabPlanActions.Review);

        // CleanAsync dry-run + filtered onlyTabKeys.
        var dryClean = await service.CleanAsync(new TabTriageOptions(GitHub: false), apply: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(dryClean.Applied);
        Assert.Single(dryClean.Plan.AutoCloses);

        var snap = await service.RefreshAsync(new TabTriageOptions(GitHub: false), cancellationToken: TestContext.Current.CancellationToken);
        var workKey = snap.Tabs.Single(t => t.Title == "General Work").TabKey;
        var mdnKey = snap.Tabs.Single(t => t.Title == "MDN Reference").TabKey;

        // ApplyPlanAsync non-close actions (keep, snooze, drop, resume, not_found) + close failure + dry-run non-close.
        var mixedPlan = TabTriagePlanCodec.Parse($$"""
            [
              {"tab_key":"{{workKey}}","action":"keep","note":"need it"},
              {"tab_key":"{{mdnKey}}","action":"drop"},
              {"tab_key":"nonexistent","action":"snooze"},
              {"url":"chrome://newtab/","action":"close"}
            ]
            """);
        var mixedDry = await service.ApplyPlanAsync(mixedPlan, dryRun: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, mixedDry.Updated);
        Assert.Equal(1, mixedDry.Failed);
        var mixedApplied = await service.ApplyPlanAsync(mixedPlan, dryRun: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, mixedApplied.Updated);
        Assert.Equal(2, mixedApplied.Failed); // 1 not_found + 1 FailClose

        // ApplyAction resume + unknown + unsupported action on store.
        var resumed = service.ApplyAction([workKey], "resume");
        Assert.Equal(1, resumed.UpdatedCount);
        Assert.False(store.RecordAction("missing-key", "keep"));
        Assert.Throws<ArgumentException>(() => store.RecordAction(workKey, "explode"));

        // Service with OpenChrome == null handles ApplyPlanAsync close and ApplyAction close gracefully.
        var offlineService = new TabTriageService(
            store,
            new TabTriagePorts(
                null,
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock,
                feedPath));
        var offlineApply = await offlineService.ApplyPlanAsync(
            TabTriagePlanCodec.Parse("""[{"url":"chrome://newtab/","action":"close"}]"""),
            dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, offlineApply.Failed);
        var offlineAction = offlineService.ApplyAction([workKey], "close");
        Assert.Single(offlineAction.CloseErrors);
    }

    [Fact]
    public async Task Service_store_and_classifier_cover_remaining_plan_match_profile_scope_and_pr_branches()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero));
        var dbPath = Path.Join(_temp.Path, "rig-cov2.db");
        var feedPath = Path.Join(_temp.Path, "tab-triage-cov2.json");
        var ledgerPath = Path.Join(_temp.Path, "ledger-cov2.tsv");
        var store = new TabTriageStore(dbPath, clock);

        var actions = new FakeChromeTabActions();
        var browser = new TabBrowser();
        browser.Window(
            new TabSpec("New Tab", Loaded: true, Mb: 20, Url: "chrome://newtab/"),
            new TabSpec("Docs Guide", Loaded: true, Mb: 60, Url: "https://docs.example.com/guide"),
            new TabSpec("Slack Home", Loaded: true, Mb: 40, Url: "https://app.slack.com/home"),
            new TabSpec("Grok Home", Loaded: true, Mb: 40, Url: "https://grok.com/"),
            new TabSpec("Fix 1 · Pull Request #1 · acme/repo", Loaded: true, Mb: 40, Url: "https://github.com/acme/repo/pull/1"),
            new TabSpec("Fix 1 · Pull Request #1 · acme/repo", Loaded: true, Mb: 40, Url: "https://github.com/acme/repo/pull/1"),
            new TabSpec("Fix 2 · Pull Request #2 · acme/repo", Loaded: true, Mb: 40, Url: "https://github.com/acme/repo/pull/2"));
        var workWin = browser.Windows[0] with { ProfileDir = "Profile 4", ProfileName = "Work" };
        var liveWindows = new List<ChromeWindow> { workWin };

        var session = new ChromeSession(
            () => liveWindows,
            actions,
            new FakeChromeGroupActions(),
            new FakeChromeSavedGroupActions(),
            new NoChromeDesktops(),
            () => 1000,
            new FakePresence(),
            static (_, _) => new Dictionary<string, string>());

        var service = new TabTriageService(
            store,
            new TabTriagePorts(
                () => session,
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock,
                feedPath));

        // 1. Refresh with explicit profile filter ("Work" display name -> Profile 4 alias) and check closed-tab prior state.
        var snap = await service.RefreshAsync(new TabTriageOptions(Profile: "Work", GitHub: false), cancellationToken: TestContext.Current.CancellationToken);
        var docsTab = snap.Tabs.Single(t => t.Title == "Docs Guide");
        var newTab = snap.Tabs.Single(t => t.Title == "New Tab");

        // Cover PrPrune immediateClose (duplicate + closed PR) and StripTrailingNote non-matching parens.
        var prResolution = new Resolution(
            new Dictionary<PrRef, PrState>
            {
                [new PrRef("acme", "repo", 1)] = new PrState(PrStatus.Merged),
                [new PrRef("acme", "repo", 2)] = new PrState(PrStatus.Closed),
            },
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            0);
        var prPlan = TabTriageClassifier.Classify(liveWindows, prResolution, new TabTriageContext(clock.GetUtcNow()));
        Assert.Contains(prPlan.Tabs, t => t.Category == "pr-merged");
        Assert.Contains(prPlan.Tabs, t => t.Category == "pr-closed");
        var nonMatchingParen = docsTab with { Category = "search", Bucket = TabBuckets.Review, Reason = "Search (custom)" };
        Assert.Contains("Search (custom)", TabTriageClassifier.ReevaluateForThreshold([nonMatchingParen], 0)[0].Reason, StringComparison.Ordinal);

        // 2. ApplyPlanAsync with only review (skipped) actions returns early cleanly.
        var skippedOnly = await service.ApplyPlanAsync(
            TabTriagePlanCodec.Parse("""[{"url":"https://docs.example.com/guide","action":"review"}]"""),
            dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, skippedOnly.Skipped);
        Assert.Empty(skippedOnly.Outcomes);

        // 3. ApplyPlanAsync vault_queue on live/stored tab + vault_queue_and_close on non-HTTP tab + already-closed vault_queue_and_close (valid + invalid URL + dry-run).
        var queuePlan = TabTriagePlanCodec.Parse($$"""
            [
              {"tab_key":"{{docsTab.TabKey}}","action":"vault_queue","suggested_folder":"Resources/Docs/","note":"keep for later"},
              {"tab_key":"{{newTab.TabKey}}","action":"vault_queue_and_close"},
              {"url":"https://already-closed.example.org/essay","title":"Closed Essay","action":"vault_queue_and_close","suggested_folder":"Resources/Essays/"},
              {"tab_key":"missing-non-http","action":"vault_queue_and_close"}
            ]
            """);
        var queueDry = await service.ApplyPlanAsync(queuePlan, dryRun: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, queueDry.VaultQueued);
        Assert.Equal(2, queueDry.Failed);
        var queueLive = await service.ApplyPlanAsync(queuePlan, dryRun: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, queueLive.VaultQueued);
        Assert.Equal(2, queueLive.Failed);

        // 4. MatchPlanEntry conflict refusals (wrong profile, wrong URL, wrong runtime ID, runtime-only match, runtime wrong profile).
        var conflictPlan = TabTriagePlanCodec.Parse($$"""
            [
              {"tab_key":"{{docsTab.TabKey}}","profile":"OtherProfile","action":"close"},
              {"tab_key":"{{docsTab.TabKey}}","url":"https://other.example.com/","action":"close"},
              {"tab_key":"{{docsTab.TabKey}}","window_handle":{{docsTab.WindowHandle}},"runtime_id":"99-99-99","action":"close"},
              {"window_handle":{{docsTab.WindowHandle}},"runtime_id":"{{docsTab.RuntimeIdText}}","url":"https://docs.example.com/guide","profile":"OtherProfile","action":"close"},
              {"window_handle":{{docsTab.WindowHandle}},"runtime_id":"{{docsTab.RuntimeIdText}}","url":"https://docs.example.com/guide","profile":"Profile 4","action":"keep"}
            ]
            """);
        var conflictRes = await service.ApplyPlanAsync(conflictPlan, dryRun: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(4, conflictRes.Refused);
        Assert.Equal(1, conflictRes.Updated);

        // 5. CleanAsync with onlyTabKeys matching nothing -> 0 closes.
        var emptyClean = await service.CleanAsync(
            new TabTriageOptions(Profile: "Work", GitHub: false),
            apply: true,
            onlyTabKeys: new HashSet<string>(StringComparer.Ordinal) { "no-such-key" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emptyClean.Applied);
        Assert.Empty(emptyClean.Outcomes);

        // 6. ApplyAction edge cases: empty keys throws, unknown key reports error, vault_queue non-close, URL+title fallback, navigated runtime refusal, disappeared tab marks closed.
        Assert.Throws<ArgumentException>(() => service.ApplyAction([], "close"));
        var unknownRes = service.ApplyAction(["unknown-tab-key"], "close");
        Assert.Contains(unknownRes.CloseErrors, e => e.Contains("Unknown tab", StringComparison.Ordinal));
        var vaultOnly = service.ApplyAction([docsTab.TabKey], "vault_queue", "bookmark later");
        Assert.Equal(1, vaultOnly.UpdatedCount);
        Assert.Equal(feedPath, vaultOnly.FeedPath);

        // Navigate docsTab in-place (same runtime ID, different URL) -> ApplyAction refuses close.
        var navDocs = workWin.Tabs[1] with { Url = new Uri("https://docs.example.com/other-page") };
        liveWindows = [workWin with { Tabs = [workWin.Tabs[0], navDocs] }];
        var navAction = service.ApplyAction([docsTab.TabKey], "close");
        Assert.Contains(navAction.CloseErrors, e => e.Contains("navigated", StringComparison.OrdinalIgnoreCase));

        // Change runtime ID on newTab while keeping URL+Title -> FindLiveTab matches via URL+Title fallback and closes it.
        var movedNewTab = workWin.Tabs[0] with { RuntimeId = new RuntimeId([77, 77, 77]) };
        liveWindows = [workWin with { Tabs = [movedNewTab] }];
        var fallbackClose = service.ApplyAction([newTab.TabKey], "close");
        Assert.Equal(1, fallbackClose.ClosedCount);

        // Disappeared tab (removed from liveWindows) -> ApplyAction marks closed cleanly, and ReadPriorStates remembers closed vault_queued tab!
        liveWindows = [workWin with { Tabs = [] }];
        var goneClose = service.ApplyAction([docsTab.TabKey], "close");
        Assert.Equal(1, goneClose.ClosedCount);
        var priors = store.ReadPriorStates();
        Assert.True(priors.ContainsKey(docsTab.TabKey));
        Assert.Equal(TabDispositions.VaultQueued, priors[docsTab.TabKey].UserDecision);

        // Profile-filtered refresh with empty window marks remaining profile tabs closed; non-SQLite DB read degrades gracefully.
        _ = await service.RefreshAsync(new TabTriageOptions(Profile: "Work", GitHub: false), cancellationToken: TestContext.Current.CancellationToken);
        var corruptDb = Path.Join(_temp.Path, "corrupt.db");
        await File.WriteAllTextAsync(corruptDb, "not a sqlite file", TestContext.Current.CancellationToken);
        var corruptStore = new TabTriageStore(corruptDb, clock);
        Assert.Empty(corruptStore.ReadSnapshot().Tabs);
        Assert.Empty(corruptStore.ReadPriorStates());

        // Exercise remaining RecordAction verb aliases, ChromeHistory variant lookup, ChromeBookmarks nested folders, and VaultUrlIndex starred slugs.
        foreach (var verb in new[] { "kept", "snoozed", "vault_queue_and_close", "dropped", "closed", "resumed" })
        {
            Assert.True(store.RecordAction(docsTab.TabKey, verb, "alias-check"));
        }

        var histPath = Path.Join(_temp.Path, "History");
        using (var histConn = new SqliteConnection($"Data Source={histPath};Pooling=false"))
        {
            await histConn.OpenAsync(TestContext.Current.CancellationToken);
            using var hcmd = histConn.CreateCommand();
            var older = ChromeHistory.ToChromeTimestamp(clock.GetUtcNow().AddHours(-3));
            var newer = ChromeHistory.ToChromeTimestamp(clock.GetUtcNow().AddMinutes(-5));
            hcmd.CommandText = """
                CREATE TABLE urls (url TEXT, last_visit_time INTEGER, visit_count INTEGER);
                INSERT INTO urls VALUES ('https://example.org/post', $older, 1);
                INSERT INTO urls VALUES ('https://www.example.org/post?utm_source=x', $newer, 5);
                """;
            hcmd.Parameters.AddWithValue("$older", older);
            hcmd.Parameters.AddWithValue("$newer", newer);
            await hcmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var visits = ChromeHistory.VisitsByUrl(histPath, ["https://example.org/post"]);
        Assert.True(visits.TryGetValue("https://example.org/post", out var mergedVisit));
        Assert.Equal(5, mergedVisit.VisitCount);
        Assert.Empty(ChromeHistory.VisitsByUrl(corruptDb, ["https://example.org/post"]));
        Assert.NotNull(ChromeHistory.ProfileFilePath(_ => null, "/home/u", "Default", "History", isMacOs: false, isWindows: false));
        Assert.NotNull(ChromeHistory.ProfileFilePath(_ => null, "/Users/u", "Default", "History", isMacOs: true, isWindows: false));
        Assert.NotNull(ChromeHistory.ProfileFilePath(k => k == "LOCALAPPDATA" ? "C:\\Local" : null, "C:\\Users\\u", "Default", "History", isMacOs: false, isWindows: true));

        var vaultDir = _temp.Folder("vault-full");
        Directory.CreateDirectory(Path.Join(vaultDir, "Resources"));
        Directory.CreateDirectory(Path.Join(vaultDir, "data"));
        await File.WriteAllTextAsync(
            Path.Join(vaultDir, "Resources", "Note.md"),
            "---\nsource: https://example.org/from-frontmatter\nurl: https://example.org/url-field\nsource_tweet: https://x.com/u/status/555\n---\n**[Bold Guide](https://example.org/bold-guide)** and |[Table](https://example.org/table-link)|\n",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(vaultDir, "data", "starred.tsv"),
            "acme/cool-repo\thttps://github.com/acme/other-repo\n",
            TestContext.Current.CancellationToken);
        var vaultSnap = VaultUrlIndex.Read(vaultDir);
        Assert.True(vaultSnap.SavedUrls.ContainsKey("https://example.org/from-frontmatter"));
        Assert.True(vaultSnap.SavedUrls.ContainsKey("https://example.org/bold-guide"));
        Assert.True(vaultSnap.SavedUrls.ContainsKey("https://example.org/table-link"));
        Assert.True(vaultSnap.SavedUrls.ContainsKey("https://x.com/i/status/555"));
        Assert.Contains("https://github.com/acme/cool-repo", vaultSnap.StarredUrls);
        Assert.Contains("https://github.com/acme/other-repo", vaultSnap.StarredUrls);

        // Live alias dry-run resolution & resolved-target conflict detection ("Profile 4" close vs "Work" keep).
        var aliasDb = Path.Join(_temp.Path, "rig-alias.db");
        var aliasSvc = new TabTriageService(
            new TabTriageStore(aliasDb, clock),
            new TabTriagePorts(
                () => new ChromeSession(
                    () => [workWin],
                    new FakeChromeTabActions(),
                    new FakeChromeGroupActions(),
                    new FakeChromeSavedGroupActions(),
                    new NoChromeDesktops(),
                    () => 1000,
                    new FakePresence(),
                    static (_, _) => new Dictionary<string, string>()),
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                Path.Join(_temp.Path, "alias.tsv"),
                clock,
                Path.Join(_temp.Path, "alias.json")));
        var dryAlias = await aliasSvc.ApplyPlanAsync(
            TabTriagePlanCodec.Parse("""[{"url":"https://docs.example.com/guide","profile":"Work","action":"close"}]"""),
            dryRun: true,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, dryAlias.Closed);
        var aliasConflict = await aliasSvc.ApplyPlanAsync(
            TabTriagePlanCodec.Parse("""[{"url":"https://docs.example.com/guide","profile":"Profile 4","action":"close"},{"url":"https://docs.example.com/guide","profile":"Work","action":"keep"}]"""),
            dryRun: true,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, aliasConflict.Refused);

        // Newer History visit overrides older persisted lastActiveAt so active-in-history tabs stay in review.
        var recentVisit = new ChromeVisit(clock.GetUtcNow().AddMinutes(-5), 2);
        var recentPlan = TabTriageClassifier.Classify(
            [workWin],
            Resolution.Empty,
            new TabTriageContext(
                Now: clock.GetUtcNow(),
                IdleMinutesThreshold: 60,
                VisitsByProfile: new Dictionary<string, IReadOnlyDictionary<string, ChromeVisit>>(StringComparer.Ordinal)
                {
                    ["Profile 4"] = new Dictionary<string, ChromeVisit>(StringComparer.Ordinal)
                    {
                        ["https://app.slack.com/home"] = recentVisit,
                    },
                },
                PriorByKey: new Dictionary<string, TabPriorState>(StringComparer.Ordinal)
                {
                    ["Profile 4|https://app.slack.com/home"] = new TabPriorState(
                        "Profile 4|https://app.slack.com/home",
                        clock.GetUtcNow().AddHours(-3),
                        clock.GetUtcNow().AddHours(-2),
                        clock.GetUtcNow().AddHours(-2),
                        null),
                }));
        var slackTab = recentPlan.Tabs.Single(t => t.Title == "Slack Home");
        Assert.Equal(5, slackTab.IdleMinutes);
        Assert.Equal("chrome_history", slackTab.IdleSource);
        Assert.Equal(TabBuckets.Review, slackTab.Bucket);
        Assert.Equal(1L, ((IPlacedTab)slackTab).WindowAge);
        Assert.Equal("https://app.slack.com/home", ((IPlacedTab)slackTab).Label);
        Assert.False(slackTab.IsDiscarded);

        // Additional vault/dashboard/ephemeral heuristics and ChromeBookmarks nested folders.
        var extraBrowser = new TabBrowser();
        extraBrowser.Window(
            new TabSpec("Accounts", Loaded: true, Url: "https://accounts.google.com/signin"),
            new TabSpec("Device Auth", Loaded: true, Url: "https://example.com/oauth/device"),
            new TabSpec("Pricing", Loaded: true, Url: "https://example.com/pricing"),
            new TabSpec("Onboarding", Loaded: true, Url: "https://example.com/onboarding"),
            new TabSpec("Subscriptions", Loaded: true, Url: "https://play.google.com/store/account/subscriptions"),
            new TabSpec("Mend", Loaded: true, Url: "https://developer.mend.io/dashboard"),
            new TabSpec("ReadTheDocs", Loaded: true, Url: "https://mytool.readthedocs.io/en/latest/"),
            new TabSpec("GitHub Pages", Loaded: true, Url: "https://fsprojects.github.io/FSharp.Formatting/"),
            new TabSpec("Lobsters", Loaded: true, Url: "https://lobste.rs/s/abc123/story"),
            new TabSpec("Short Video", Loaded: true, Url: "https://youtu.be/abc123"),
            new TabSpec("Substack Essay", Loaded: true, Url: "https://author.substack.com/p/great-essay"));
        var extraPlan = TabTriageClassifier.Classify(extraBrowser.Windows, Resolution.Empty, new TabTriageContext(clock.GetUtcNow()));
        Assert.Equal(TabBuckets.AutoClose, extraPlan.Tabs.Single(t => t.Title == "Accounts").Bucket);
        Assert.Equal(TabBuckets.AutoClose, extraPlan.Tabs.Single(t => t.Title == "Device Auth").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, extraPlan.Tabs.Single(t => t.Title == "ReadTheDocs").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, extraPlan.Tabs.Single(t => t.Title == "GitHub Pages").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, extraPlan.Tabs.Single(t => t.Title == "Lobsters").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, extraPlan.Tabs.Single(t => t.Title == "Short Video").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, extraPlan.Tabs.Single(t => t.Title == "Substack Essay").Bucket);

        var bookmarksFile = Path.Join(_temp.Path, "Bookmarks");
        await File.WriteAllTextAsync(
            bookmarksFile,
            """{"roots":{"bookmark_bar":{"type":"folder","name":"Bookmarks Bar","children":[{"type":"folder","name":"Reading","children":[{"type":"url","name":"Guide","url":"https://docs.example.com/guide"}]}]}}}""",
            TestContext.Current.CancellationToken);
        var bmarks = ChromeBookmarks.ReadByUrl(bookmarksFile);
        Assert.Equal("Bookmarks Bar/Reading", bmarks["https://docs.example.com/guide"]);

        // Remaining ChromeBookmarks, ChromeHistory, VaultUrlIndex, TabTriagePlanDocument, TabTriageStore, TabTriageService & Classifier edge branches.
        var rootBookmarkFile = Path.Join(_temp.Path, "BookmarksRoot");
        await File.WriteAllTextAsync(
            rootBookmarkFile,
            """{"roots":{"other":{"type":"url","url":"https://root-bookmark.example.com/a"},"bad_url":{"type":"url","url":"javascript:void(0)"},"empty":{}}}""",
            TestContext.Current.CancellationToken);
        Assert.Equal("Bookmarks", ChromeBookmarks.ReadByUrl(rootBookmarkFile)["https://root-bookmark.example.com/a"]);
        var noRootsFile = Path.Join(_temp.Path, "BookmarksNoRoots");
        await File.WriteAllTextAsync(noRootsFile, """{"version":1}""", TestContext.Current.CancellationToken);
        Assert.Empty(ChromeBookmarks.ReadByUrl(noRootsFile));

        Assert.Null(ChromeHistory.FromChromeTimestamp(0));
        Assert.Null(ChromeHistory.FromChromeTimestamp(-10));
        Assert.Null(ChromeHistory.ProfileFilePath(_ => null, "/home/u", null, "History"));
        Assert.Null(ChromeHistory.ProfileFilePath(_ => null, "C:\\u", "Default", "History", isMacOs: false, isWindows: true));
        Assert.Contains("google-chrome", ChromeHistory.ProfileFilePath(k => k == "XDG_CONFIG_HOME" ? "/xdg" : null, "/home/u", "Default", "History", isMacOs: false, isWindows: false), StringComparison.Ordinal);
        Assert.Empty(ChromeHistory.VisitsByUrl(null, ["https://example.com"]));
        Assert.Empty(ChromeHistory.VisitsByUrl(histPath, ["", "   "]));

        // VaultUrlIndex trailing punctuation, angle brackets, and markdown links.
        var punctVault = _temp.Folder("vault-punct");
        Directory.CreateDirectory(Path.Join(punctVault, "Resources"));
        await File.WriteAllTextAsync(
            Path.Join(punctVault, "Resources", "Links.md"),
            "See <https://example.org/angle>, https://example.org/punct., and (https://example.org/wrapped).\n",
            TestContext.Current.CancellationToken);
        var punctSnap = VaultUrlIndex.Read(punctVault);
        Assert.True(punctSnap.SavedUrls.ContainsKey("https://example.org/angle"));
        Assert.True(punctSnap.SavedUrls.ContainsKey("https://example.org/punct"));
        Assert.True(punctSnap.SavedUrls.ContainsKey("https://example.org/wrapped"));

        // Plan codec edge cases: empty array, missing actions, TabKey conflict, trailing garbage, Serialize/SerializeResult.
        Assert.Empty(TabTriagePlanCodec.Parse("[]").Actions);
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"schema_version":1}"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"actions":[{"tab_key":"k1","action":"close"},{"tab_key":"k1","action":"keep"}]}"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"url":"https://a.com","action":"close"} trailing"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"url":"https://a.com","action":"close"} 123"""));
        Assert.Contains("schema_version", TabTriagePlanCodec.Serialize(new TabTriagePlanDocument(1, null, null, null, [])), StringComparison.Ordinal);

        // Classifier duplicate tabs (Dedupe.Plan), BuildBaseKey title fallback, GitHub installations view, non-default search/dashboard.
        var dupBrowser = new TabBrowser();
        dupBrowser.Window(
            new TabSpec("Same Page", Loaded: true, Url: "https://example.org/same"),
            new TabSpec("Same Page", Loaded: true, Url: "https://example.org/same"),
            new TabSpec("No URL Tab", Loaded: true, Url: null),
            new TabSpec("App Install", Loaded: true, Url: "https://github.com/settings/installations/12345"),
            new TabSpec("ChatGPT Settings", Loaded: true, Url: "https://chatgpt.com/settings/general"),
            new TabSpec("Gmail Sent", Loaded: true, Url: "https://mail.google.com/mail/u/0/#sent"),
            new TabSpec("Deep Dive Guide", Loaded: true, Url: "https://example.org/guide/deep-dive"),
            new TabSpec("NuGet Browse", Loaded: true, Url: "https://www.nuget.org/packages"),
            new TabSpec("Bing Search", Loaded: true, Url: "https://bing.com/search?q=rig"));
        var dupPlan = TabTriageClassifier.Classify(dupBrowser.Windows, Resolution.Empty, new TabTriageContext(clock.GetUtcNow(), IdleMinutesThreshold: 0));
        Assert.Contains(dupPlan.Tabs, t => t.Category == "duplicate");
        Assert.Contains(dupPlan.Tabs, t => t.TabKey.Contains("title:No URL Tab", StringComparison.Ordinal));
        Assert.Equal(TabBuckets.AutoClose, dupPlan.Tabs.Single(t => t.Title == "App Install").Bucket);
        Assert.Equal(TabBuckets.AutoClose, dupPlan.Tabs.Single(t => t.Title == "ChatGPT Settings").Bucket);
        Assert.Equal(TabBuckets.AutoClose, dupPlan.Tabs.Single(t => t.Title == "Gmail Sent").Bucket);
        Assert.Equal(TabBuckets.AutoClose, dupPlan.Tabs.Single(t => t.Title == "Bing Search").Bucket);

        // Store edge cases: missing DB ResolveProfileKeys, empty filter, Linux browser-prefixed profile suffix match, and malformed signals_json.
        var missingStore = new TabTriageStore(Path.Join(_temp.Path, "nope.db"), clock);
        Assert.Empty(missingStore.ReadTrackedGitHubUrls());
        Assert.Empty(missingStore.ResolveProfileKeys("   "));
        Assert.Contains("Default", missingStore.ResolveProfileKeys("Default"));
        var linuxWin = workWin with { ProfileScope = "google-chrome/Profile 9", ProfileDir = "Profile 9", ProfileName = "LinuxWork" };
        var linuxPlan = TabTriageClassifier.Classify([linuxWin], Resolution.Empty, new TabTriageContext(clock.GetUtcNow()));
        store.SaveSnapshot(linuxPlan.Tabs, clock.GetUtcNow());
        Assert.Contains("google-chrome/Profile 9", store.ResolveProfileKeys("Profile 9"));
        Assert.Equal(0, new TabCleanResult(dupPlan, false, []).FailedCount);

        // ApplyPlanAsync already_closed on a stored tab (non-vault close) + CleanResult FailedCount.
        var closedStored = await service.ApplyPlanAsync(
            TabTriagePlanCodec.Parse($$"""[{"tab_key":"{{docsTab.TabKey}}","action":"close"}]"""),
            dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, closedStored.AlreadyClosed);
        Assert.Equal(1, closedStored.Updated);

        // ApplyPlanAsync already_closed vault_queue_and_close on a stored tab (matchedStored != null, matchedLive == null).
        var closedVaultStored = await service.ApplyPlanAsync(
            TabTriagePlanCodec.Parse($$"""[{"tab_key":"{{docsTab.TabKey}}","action":"vault_queue_and_close","suggested_folder":"Resources/Docs/","note":"archived note"}]"""),
            dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, closedVaultStored.AlreadyClosed);
        Assert.Equal(1, closedVaultStored.VaultQueued);
        Assert.Equal(1, closedVaultStored.Updated);

        // TabTriagePlanCodec.Parse additional error & serialization paths.
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("null"));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"actions":"not-an-array"}"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("[{bad}]"));
        Assert.Contains("closed", TabTriagePlanCodec.SerializeResult(closedVaultStored), StringComparison.Ordinal);

        // ChromeHistory VisitsByUrl with null columns + higher visit_count on older visit.
        var hist2Path = Path.Join(_temp.Path, "History2");
        using (var hc2 = new SqliteConnection($"Data Source={hist2Path};Pooling=false"))
        {
            await hc2.OpenAsync(TestContext.Current.CancellationToken);
            using var hcmd2 = hc2.CreateCommand();
            var t1 = ChromeHistory.ToChromeTimestamp(clock.GetUtcNow().AddHours(-1));
            var t2 = ChromeHistory.ToChromeTimestamp(clock.GetUtcNow().AddHours(-4));
            hcmd2.CommandText = """
                CREATE TABLE urls (url TEXT, last_visit_time INTEGER, visit_count INTEGER);
                INSERT INTO urls VALUES ('https://example.org/multi', $t1, 1);
                INSERT INTO urls VALUES ('https://www.example.org/multi?utm_source=a', $t2, 9);
                INSERT INTO urls VALUES ('https://example.org/nulls', NULL, NULL);
                INSERT INTO urls VALUES ('https://example.org/zero', 0, NULL);
                """;
            hcmd2.Parameters.AddWithValue("$t1", t1);
            hcmd2.Parameters.AddWithValue("$t2", t2);
            await hcmd2.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var v2 = ChromeHistory.VisitsByUrl(hist2Path, ["https://example.org/multi", "https://example.org/nulls", "https://example.org/zero"]);
        Assert.Equal(9, v2["https://example.org/multi"].VisitCount);
        Assert.False(v2.ContainsKey("https://example.org/nulls"));

        // Classifier additional branches: tree/.md, non-md blob, twitter.com, x.com home, non-search google/kagi, deep gmail/drive, account/billing paths, LookupProfileMap by ProfileKey, non-HTTP rawUrl.
        var branchBrowser = new TabBrowser();
        branchBrowser.Window(
            new TabSpec("Tree Markdown", Loaded: true, Url: "https://github.com/acme/lib/tree/main/docs/README.md"),
            new TabSpec("Source Code", Loaded: true, Url: "https://github.com/acme/lib/blob/main/src/App.cs"),
            new TabSpec("Old Tweet", Loaded: true, Url: "https://twitter.com/alice/status/987654321"),
            new TabSpec("X Home", Loaded: true, Url: "https://x.com/home"),
            new TabSpec("Google Maps", Loaded: true, Url: "https://www.google.com/maps"),
            new TabSpec("Kagi About", Loaded: true, Url: "https://kagi.com/about"),
            new TabSpec("Account Settings", Loaded: true, Url: "https://example.com/settings/account"),
            new TabSpec("Team Billing", Loaded: true, Url: "https://example.com/team/billing"),
            new TabSpec("Gmail Thread", Loaded: true, Url: "https://mail.google.com/mail/u/0/#inbox/FMfcgzG"),
            new TabSpec("Drive Doc", Loaded: true, Url: "https://drive.google.com/file/d/12345/view"),
            new TabSpec("Chrome Settings", Loaded: true, Url: "chrome://settings/"));
        var branchWin = branchBrowser.Windows[0] with { ProfileDir = null, ProfileScope = "custom-scope" };
        var branchPlan = TabTriageClassifier.Classify(
            [branchWin],
            Resolution.Empty,
            new TabTriageContext(
                clock.GetUtcNow(),
                IdleMinutesThreshold: 0,
                BookmarksByProfile: new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
                {
                    ["custom-scope"] = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["https://example.com/team/billing"] = "Bookmarks Bar",
                    },
                }));
        Assert.Equal(TabBuckets.VaultCandidate, branchPlan.Tabs.Single(t => t.Title == "Tree Markdown").Bucket);
        Assert.Equal(TabBuckets.VaultCandidate, branchPlan.Tabs.Single(t => t.Title == "Old Tweet").Bucket);
        Assert.Equal(TabBuckets.Review, branchPlan.Tabs.Single(t => t.Title == "Gmail Thread").Bucket);
        Assert.Equal(TabBuckets.Review, branchPlan.Tabs.Single(t => t.Title == "Drive Doc").Bucket);

        // Store DecodeSignals malformed JSON + all boolean column branches + RecordAction with folder & markClosed.
        using (var rawConn = new SqliteConnection($"Data Source={dbPath};Pooling=false"))
        {
            await rawConn.OpenAsync(TestContext.Current.CancellationToken);
            using var upd = rawConn.CreateCommand();
            upd.CommandText = "UPDATE tab_triage_items SET signals_json = '{bad', pinned = 1, audible = 1, loaded = 0, selected = 1, minimized = 1, starred = 1, last_active_at = $now, last_loaded_at = $now, last_visit_at = $now WHERE tab_key = $k";
            upd.Parameters.AddWithValue("$now", clock.GetUtcNow().ToString("O"));
            upd.Parameters.AddWithValue("$k", docsTab.TabKey);
            await upd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var decoded = store.ReadSnapshot();
        var decodedDocs = decoded.Tabs.Single(t => t.TabKey == docsTab.TabKey);
        Assert.Empty(decodedDocs.Signals);
        Assert.True(decodedDocs.Pinned);
        Assert.True(decodedDocs.Audible);
        Assert.True(decodedDocs.Starred);
        Assert.True(store.RecordAction(docsTab.TabKey, "vault_queue", "folder-note", markClosed: false, suggestedFolder: "Resources/Custom2/"));
        Assert.True(store.RecordAction(docsTab.TabKey, "vault_queue", "closed-note", markClosed: true, suggestedFolder: "Resources/Custom3/"));

        // ApplyAction vault_queue_and_close when Chrome refuses close still records vault_queued without marking closed.
        var failCloseActions = new FakeChromeTabActions { FailWith = "Window busy" };
        var failSvc = new TabTriageService(
            store,
            new TabTriagePorts(
                () => new ChromeSession(
                    () => [workWin],
                    failCloseActions,
                    new FakeChromeGroupActions(),
                    new FakeChromeSavedGroupActions(),
                    new NoChromeDesktops(),
                    () => 1000,
                    new FakePresence(),
                    static (_, _) => new Dictionary<string, string>()),
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock,
                feedPath));
        _ = await failSvc.RefreshAsync(new TabTriageOptions(GitHub: false), cancellationToken: TestContext.Current.CancellationToken);
        var failVaultRes = failSvc.ApplyAction([docsTab.TabKey], "vault_queue_and_close", "keep queued");
        Assert.Equal(0, failVaultRes.ClosedCount);
        Assert.Equal(1, failVaultRes.UpdatedCount);
        Assert.NotEmpty(failVaultRes.CloseErrors);

        // Final branch coverage pass: openMinutes >= 1440, StripTrailingNote without parens, IsBlankOrInternal variants,
        // VaultQueued protected from includeStaleReview, ApplyPlanAsync vault_queue_and_close failure, forceProtected ApplyAction,
        // TabTriageFeed/Ledger non-HTTP filtering, PlanCodec non-object top-level JSON, Store missing tables.
        var blankBrowser = new TabBrowser();
        blankBrowser.Window(
            new TabSpec("A", Loaded: true, Url: "about:blank"),
            new TabSpec("B", Loaded: true, Url: "chrome://new-tab-page/"),
            new TabSpec("C", Loaded: true, Url: "chrome://whats-new/"),
            new TabSpec("D", Loaded: true, Url: "edge://newtab/"),
            new TabSpec("   ", Loaded: true, Url: "https://example.org/blank-title"),
            new TabSpec("Old Vault Guide", Loaded: true, Url: "https://docs.example.org/two-day-guide"),
            new TabSpec("Queued Stale", Loaded: true, Url: "https://vendor.example.org/queued-stale"),
            new TabSpec("No Uri Search", Loaded: true, Url: null));
        var twoDaysAgo = clock.GetUtcNow().AddHours(-30);
        var blankPlan = TabTriageClassifier.Classify(
            blankBrowser.Windows,
            Resolution.Empty,
            new TabTriageContext(
                Now: clock.GetUtcNow(),
                IdleMinutesThreshold: 60,
                IncludeStaleReview: true,
                PriorByKey: new Dictionary<string, TabPriorState>(StringComparer.Ordinal)
                {
                    ["Profile 4|https://docs.example.org/two-day-guide"] = new TabPriorState("Profile 4|https://docs.example.org/two-day-guide", twoDaysAgo, null, null, null),
                    ["Profile 4|https://vendor.example.org/queued-stale"] = new TabPriorState("Profile 4|https://vendor.example.org/queued-stale", twoDaysAgo, null, null, TabDispositions.VaultQueued),
                }));
        Assert.Equal(TabBuckets.AutoClose, blankPlan.Tabs.Single(t => t.Url == "about:blank").Bucket);
        Assert.Equal(TabBuckets.AutoClose, blankPlan.Tabs.Single(t => t.Url == "chrome://new-tab-page/").Bucket);
        Assert.Equal(TabBuckets.AutoClose, blankPlan.Tabs.Single(t => t.Url == "chrome://whats-new/").Bucket);
        Assert.Equal(TabBuckets.AutoClose, blankPlan.Tabs.Single(t => t.Url == "edge://newtab/").Bucket);
        Assert.Equal(TabBuckets.Review, blankPlan.Tabs.Single(t => t.Title == "Queued Stale").Bucket);
        Assert.True(blankPlan.Tabs.Single(t => t.Title == "Old Vault Guide").Score >= 4);

        var plainSearch = docsTab with { Category = "search", Bucket = TabBuckets.Review, Reason = "Plain search reason", OpenNow = true, Loaded = true, Selected = false, IdleMinutes = 0 };
        Assert.Equal("Plain search reason (recoverable once idle 1h)", TabTriageClassifier.ReevaluateForThreshold([plainSearch], 60)[0].Reason);
        var discardedSearch = plainSearch with { Loaded = false };
        Assert.Equal(TabBuckets.AutoClose, TabTriageClassifier.ReevaluateForThreshold([plainSearch with { Loaded = true }, discardedSearch], 60)[1].Bucket);

        // TabTriageFeed & TabTriageLedger skip empty / non-HTTP URLs and duplicate URLs.
        var mixedTabs = new[]
        {
            docsTab with { Url = "", NormalizedUrl = "" },
            docsTab with { Url = "chrome://newtab/", NormalizedUrl = "chrome://newtab" },
            docsTab with { Url = "https://example.org/dedup", NormalizedUrl = "" },
            docsTab with { Url = "https://example.org/dedup", NormalizedUrl = "" },
        };
        Assert.Equal(1, TabTriageFeed.Write(Path.Join(_temp.Path, "feed-edge.json"), mixedTabs, clock.GetUtcNow()));
        Assert.Equal(1, TabTriageLedger.WriteTsv(Path.Join(_temp.Path, "ledger-edge.tsv"), mixedTabs, clock.GetUtcNow()));

        // PlanCodec top-level non-object JSON and bad array item.
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("123"));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""[{"url":"https://a.com","action":"close"}, "bad"]"""));

        // ApplyPlanAsync vault_queue_and_close close failure records failure while still queueing.
        var failPlanApply = await failSvc.ApplyPlanAsync(
            TabTriagePlanCodec.Parse("""[{"url":"https://docs.example.com/guide","action":"vault_queue_and_close","suggested_folder":"Resources/Docs/"}]"""),
            dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, failPlanApply.Failed);
        Assert.Equal(1, failPlanApply.VaultQueued);

        // ApplyAction forceProtected allows closing a pinned tab; drop on a review tab preserves review bucket.
        var pinnedWin = workWin with { Tabs = [workWin.Tabs[1] with { Pinned = true }] };
        var okActions = new FakeChromeTabActions();
        var forceSvc = new TabTriageService(
            store,
            new TabTriagePorts(
                () => new ChromeSession(
                    () => [pinnedWin],
                    okActions,
                    new FakeChromeGroupActions(),
                    new FakeChromeSavedGroupActions(),
                    new NoChromeDesktops(),
                    () => 1000,
                    new FakePresence(),
                    static (_, _) => new Dictionary<string, string>()),
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock,
                feedPath));
        _ = await forceSvc.RefreshAsync(new TabTriageOptions(GitHub: false), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, forceSvc.ApplyAction([docsTab.TabKey], "close", forceProtected: true).ClosedCount);
        Assert.True(store.RecordAction(docsTab.TabKey, "drop", "not needed"));

        // Store on empty SQLite DB (no tables yet) covers missing triage_items / tab_triage_meta paths cleanly.
        var emptyDb = Path.Join(_temp.Path, "empty-sqlite.db");
        using (var ec = new SqliteConnection($"Data Source={emptyDb};Pooling=false"))
        {
            await ec.OpenAsync(TestContext.Current.CancellationToken);
            using var ecmd = ec.CreateCommand();
            ecmd.CommandText = "CREATE TABLE dummy (id INTEGER PRIMARY KEY)";
            await ecmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var emptyStore = new TabTriageStore(emptyDb, clock);
        Assert.Empty(emptyStore.ReadTrackedGitHubUrls());
        Assert.Single(emptyStore.ResolveProfileKeys("Work"));
        Assert.Single(corruptStore.ResolveProfileKeys("Work"));

        // Classifier vault-candidate, search, dashboard, recoverable GitHub, starred-md, and empty-URL branches.
        var sweepBrowser = new TabBrowser();
        sweepBrowser.Window(
            new TabSpec("Anchor", Loaded: true, Selected: true, Url: "https://example.org/anchor"),
            new TabSpec("Guide MD", Loaded: true, Url: "https://github.com/org/repo/blob/main/docs/guide.md"),
            new TabSpec("Good Systems", Loaded: true, Url: "https://newsletter.substack.com/p/good-systems"),
            new TabSpec("UI Shot", Loaded: true, Url: "https://dribbble.com/shots/12345"),
            new TabSpec("sqlite3 docs", Loaded: true, Url: "https://docs.python.org/3/library/sqlite3.html"),
            new TabSpec("MyProj Docs", Loaded: true, Url: "https://myproj.readthedocs.io/en/latest/"),
            new TabSpec("Handbook", Loaded: true, Url: "https://user.github.io/handbook/"),
            new TabSpec("HN Thread", Loaded: true, Url: "https://news.ycombinator.com/item?id=12345"),
            new TabSpec("Lobsters", Loaded: true, Url: "https://lobste.rs/s/abc123/design"),
            new TabSpec("Microservices", Loaded: true, Url: "https://martinfowler.com/articles/microservices.html"),
            new TabSpec("Short Video", Loaded: true, Url: "https://youtu.be/dQw4w9WgXcQ"),
            new TabSpec("Long Talk", Loaded: true, Url: "https://www.youtube.com/watch?v=abc123"),
            new TabSpec("Deep Dive", Loaded: true, Url: "https://example.org/blog/deep-dive-testing"),
            new TabSpec("Reference", Loaded: true, Url: "https://example.org/docs/reference"),
            new TabSpec("Newtonsoft.Json", Loaded: true, Url: "https://www.nuget.org/packages/Newtonsoft.Json"),
            new TabSpec("npm search", Loaded: true, Url: "https://www.npmjs.com/search?q=vite"),
            new TabSpec("nuget search", Loaded: true, Url: "https://www.nuget.org/packages?q=xunit"),
            new TabSpec("so search", Loaded: true, Url: "https://stackoverflow.com/search?q=csharp"),
            new TabSpec("gh search", Loaded: true, Url: "https://github.com/search?q=rig"),
            new TabSpec("bing search", Loaded: true, Url: "https://www.bing.com/search?q=dotnet"),
            new TabSpec("Claude", Loaded: true, Url: "https://claude.ai/new"),
            new TabSpec("ChatGPT Settings", Loaded: true, Url: "https://chatgpt.com/settings"),
            new TabSpec("Inbox", Loaded: true, Url: "https://mail.google.com/mail/u/0/#inbox"),
            new TabSpec("Drive", Loaded: true, Url: "https://drive.google.com/drive/my-drive"),
            new TabSpec("Calendar", Loaded: true, Url: "https://calendar.google.com/calendar/u/0/r"),
            new TabSpec("Grok", Loaded: true, Url: "https://grok.com/"),
            new TabSpec("AWS Console", Loaded: true, Url: "https://us-east-1.console.aws.amazon.com/console/home"),
            new TabSpec("Subscriptions", Loaded: true, Url: "https://play.google.com/store/account/subscriptions"),
            new TabSpec("Pricing", Loaded: true, Url: "https://example.com/pricing"),
            new TabSpec("Billing", Loaded: true, Url: "https://github.com/settings/billing"),
            new TabSpec("Codespace", Loaded: true, Url: "https://github.com/codespaces/abc"),
            new TabSpec("Commit", Loaded: true, Url: "https://github.com/org/repo/commit/deadbeef"),
            new TabSpec("PR Files", Loaded: true, Url: "https://github.com/org/repo/pull/99/files"),
            new TabSpec("Starred README", Loaded: true, Url: "https://github.com/org/starred-repo/blob/main/README.md"),
            new TabSpec("Untitled blank", Loaded: true, Url: null));
        var sweepPlan = TabTriageClassifier.Classify(
            sweepBrowser.Windows,
            Resolution.Empty,
            new TabTriageContext(
                clock.GetUtcNow(),
                IdleMinutesThreshold: 60,
                Vault: new TabVaultContext(
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    new HashSet<string>(StringComparer.Ordinal) { "https://github.com/org/starred-repo" }),
                TrackedGitHubUrls: new HashSet<string>(StringComparer.Ordinal) { "https://github.com/org/repo/pull/99" }));
        Assert.Equal(35, sweepPlan.Tabs.Count);
        Assert.Contains(sweepPlan.Tabs, t => t.Category == "design-reference");
        Assert.Contains(sweepPlan.Tabs, t => t.Category == "discussion");
        Assert.Contains(sweepPlan.Tabs, t => t.Category == "video");
        Assert.Contains(sweepPlan.Tabs, t => t.Starred);
        Assert.Contains(sweepPlan.Tabs, t => t.TabKey.Contains("|title:", StringComparison.Ordinal));

        // Additional PlanCodec JSON error paths.
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"schema_version":1,"actions":"bad"}"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("""{"tab_key":123,"action":"close"}"""));
        Assert.Throws<ArgumentException>(() => TabTriagePlanCodec.Parse("{not-json"));

        // IPlacedTab defensive properties on offline/empty-URL TriagedTab.
        IPlacedTab offlinePlaced = docsTab with { LiveTab = null, Url = "" };
        Assert.Throws<InvalidOperationException>(() => _ = offlinePlaced.Tab);
        Assert.Equal(docsTab.Title, offlinePlaced.Label);

        // ApplyAction refuses when the runtime tab has navigated to a different URL since the snapshot.
        var navWin = workWin with
        {
            Tabs =
            [
                workWin.Tabs[0],
                workWin.Tabs[1] with { Url = new Uri("https://example.org/navigated-elsewhere") },
            ],
        };
        var navSvc = new TabTriageService(
            store,
            new TabTriagePorts(
                () => new ChromeSession(
                    () => [navWin],
                    new FakeChromeTabActions(),
                    new FakeChromeGroupActions(),
                    new FakeChromeSavedGroupActions(),
                    new NoChromeDesktops(),
                    () => 1000,
                    new FakePresence(),
                    static (_, _) => new Dictionary<string, string>()),
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath,
                clock,
                feedPath));
        var navRes = navSvc.ApplyAction([docsTab.TabKey], "close");
        Assert.Equal(0, navRes.ClosedCount);
        Assert.NotEmpty(navRes.CloseErrors);
    }

    [Fact]
    public void Rules_keep_single_gmail_and_classify_keep_recover_discard_with_staleness()
    {
        var now = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
        var rules = TabTriageRules.Packaged();
        var browser = new TabBrowser();
        browser.Window(
            new TabSpec("Inbox - Gmail", Loaded: false, Url: "https://mail.google.com/mail/u/1/#inbox"),
            new TabSpec("Inbox 2 - Gmail", Loaded: false, Url: "https://mail.google.com/mail/u/2/#inbox"),
            new TabSpec("Fix PR · Pull Request #10 · rtkelly13/rig", Loaded: false, Url: "https://github.com/rtkelly13/rig/pull/10"),
            new TabSpec("TMView", Loaded: false, Url: "https://www.tmdn.org/tmview/#/results"),
            new TabSpec("Fresh Dev", Loaded: true, Url: "http://127.0.0.1:8090/ops/explore"),
            new TabSpec("Stale Dev", Loaded: false, Url: "http://127.0.0.1:5174/"));

        var visits = new Dictionary<string, IReadOnlyDictionary<string, ChromeVisit>>(StringComparer.Ordinal)
        {
            ["Default"] = new Dictionary<string, ChromeVisit>(StringComparer.Ordinal)
            {
                ["https://mail.google.com/mail/u/1/#inbox"] = new(now.AddDays(-5), 10),
                ["https://mail.google.com/mail/u/2/#inbox"] = new(now.AddDays(-5), 1),
                ["https://github.com/rtkelly13/rig/pull/10"] = new(now.AddDays(-3), 2),
                ["https://tmdn.org/tmview/#/results"] = new(now.AddDays(-4), 1),
                ["http://127.0.0.1:8090/ops/explore"] = new(now.AddHours(-2), 5),
                ["http://127.0.0.1:5174"] = new(now.AddDays(-5), 2),
            },
        };

        var win = browser.Windows[0] with { ProfileDir = "Default" };
        var plan = TabTriageClassifier.Classify(
            [win],
            Resolution.Empty,
            new TabTriageContext(
                Now: now,
                IdleMinutesThreshold: 60,
                IncludeStaleReview: true,
                VisitsByProfile: visits,
                Rules: rules));

        var gmail1 = plan.Tabs.Single(t => t.Title == "Inbox - Gmail");
        var gmail2 = plan.Tabs.Single(t => t.Title == "Inbox 2 - Gmail");
        var pr = plan.Tabs.Single(t => t.Url.Contains("/pull/10", StringComparison.Ordinal));
        var tmview = plan.Tabs.Single(t => t.Title == "TMView");
        var freshDev = plan.Tabs.Single(t => t.Title == "Fresh Dev");
        var staleDev = plan.Tabs.Single(t => t.Title == "Stale Dev");

        // First Gmail tab is protected as single-per-profile keep; second Gmail falls through to normal rule.
        Assert.Equal(TabBuckets.Protected, gmail1.Bucket);
        Assert.Equal("rule-keep-single", gmail1.Category);
        Assert.Equal(TabBuckets.Review, gmail2.Bucket);
        Assert.Equal("rule-keep", gmail2.Category);

        // Stale PR matches recover rule; stale TMView matches discard rule.
        Assert.Equal(TabBuckets.AutoClose, pr.Bucket);
        Assert.Equal("rule-recover", pr.Category);
        Assert.Equal(TabBuckets.AutoClose, tmview.Bucket);
        Assert.Equal("rule-discard", tmview.Category);

        // Fresh localhost stays kept within max_idle_minutes; stale localhost expires into stale-idle.
        Assert.Equal(TabBuckets.Review, freshDev.Bucket);
        Assert.Equal("rule-keep", freshDev.Category);
        Assert.Equal(TabBuckets.AutoClose, staleDev.Bucket);
        Assert.Equal("stale-idle", staleDev.Category);

        var doc = TabTriagePlanCodec.FromClassified(plan, now, 60);
        Assert.Equal(TabPlanActions.Recover, doc.Actions.Single(a => a.Url == pr.Url).Action);
        Assert.Equal(TabPlanActions.Discard, doc.Actions.Single(a => a.Url == tmview.Url).Action);
        Assert.Equal(TabPlanActions.Recover, doc.Actions.Single(a => a.Url == staleDev.Url).Action);
    }

    [Fact]
    public async Task Apply_recover_and_discard_record_dispositions_and_learner_suggests_rules_including_reopens()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));
        var dbPath = Path.Join(_temp.Path, "rig-learn.db");
        var store = new TabTriageStore(dbPath, clock);
        var actions = new FakeChromeTabActions();
        var browser = new TabBrowser();
        browser.Window(
            new TabSpec("Lookup 1", Loaded: true, Url: "https://ephemeral.example.org/a"),
            new TabSpec("Lookup 2", Loaded: true, Url: "https://ephemeral.example.org/b"),
            new TabSpec("Ref 1", Loaded: true, Url: "https://reference.example.org/1"),
            new TabSpec("Ref 2", Loaded: true, Url: "https://reference.example.org/2"),
            new TabSpec("Squarespace", Loaded: true, Url: "https://account.squarespace.com/domains"));
        var liveWindows = new List<ChromeWindow>(browser.Windows);

        var rules = TabTriageRules.Packaged();
        var service = new TabTriageService(
            store,
            new TabTriagePorts(
                () => new ChromeSession(
                    () => liveWindows,
                    actions,
                    new FakeChromeGroupActions(),
                    new FakeChromeSavedGroupActions(),
                    new NoChromeDesktops(),
                    () => 1000,
                    new FakePresence(),
                    static (_, _) => new Dictionary<string, string>()),
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                Path.Join(_temp.Path, "learn.tsv"),
                clock,
                Path.Join(_temp.Path, "learn.json"),
                () => rules));

        _ = await service.RefreshAsync(new TabTriageOptions(GitHub: false), cancellationToken: TestContext.Current.CancellationToken);

        var applyPlan = TabTriagePlanCodec.Parse("""
            [
              {"url":"https://ephemeral.example.org/a","action":"discard","note":"stale lookup"},
              {"url":"https://ephemeral.example.org/b","action":"discard","note":"stale lookup"},
              {"url":"https://reference.example.org/1","action":"recover","note":"might need later"},
              {"url":"https://reference.example.org/2","action":"recover","note":"might need later"},
              {"url":"https://account.squarespace.com/domains","action":"discard","note":"one-off"}
            ]
            """);
        var applied = await service.ApplyPlanAsync(applyPlan, dryRun: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(5, applied.Closed);
        Assert.Equal(0, applied.Failed);

        var afterApply = store.ReadSnapshot();
        Assert.Equal(2, afterApply.Tabs.Count(t => t.Disposition == TabDispositions.Recovered));
        Assert.Equal(3, afterApply.Tabs.Count(t => t.Disposition == TabDispositions.Dropped));

        // Simulate the user reopening the discarded Squarespace tab -> SaveSnapshot logs a `reopened` event!
        clock.Advance(TimeSpan.FromHours(1));
        liveWindows = [browser.Windows[0] with { Tabs = [browser.Windows[0].Tabs[4]] }];
        _ = await service.RefreshAsync(new TabTriageOptions(GitHub: false), cancellationToken: TestContext.Current.CancellationToken);

        var suggestions = service.SuggestRules(minEvidence: 2);
        Assert.Contains(suggestions, s => s.Pattern == "ephemeral.example.org" && s.ProposedDisposition == TabRuleDispositions.Discard);
        Assert.Contains(suggestions, s => s.Pattern == "reference.example.org" && s.ProposedDisposition == TabRuleDispositions.Recover);
        Assert.Contains(suggestions, s => s.Pattern == "account.squarespace.com" && s.ProposedDisposition == TabRuleDispositions.Recover && s.CurrentDisposition == TabRuleDispositions.Discard);

        // Verify Merge + Save + Load round-trip cleanly.
        var rulesPath = Path.Join(_temp.Path, "chrome-tab-triage.json");
        var merged = rules.Merge(suggestions.Select(s => new TabTriageRule(s.Pattern, s.ProposedDisposition, Reason: s.Evidence)));
        merged.Save(rulesPath);
        var reloaded = TabTriageRules.Load(rulesPath);
        Assert.Equal(TabRuleDispositions.Discard, reloaded.Match(new Uri("https://ephemeral.example.org/c"))?.Disposition);
        Assert.Equal(TabRuleDispositions.Recover, reloaded.Match(new Uri("https://account.squarespace.com/domains"))?.Disposition);
    }
}
