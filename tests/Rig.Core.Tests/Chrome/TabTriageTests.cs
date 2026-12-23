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
    public async Task Decoupled_feed_publishes_outbox_ndjson_atomic_snapshot_and_tsv_under_standard_rig_home()
    {
        // Standard cross-platform ~/.rig/feeds/tab-triage path + RIG_FEEDS_DIR override.
        var defaultDir = TabTriageFeed.DefaultDirectory("/home/example");
        Assert.Equal(Path.Join("/home/example", ".rig", "feeds", "tab-triage"), defaultDir);
        Assert.Equal(Path.Join("/custom/feeds", "tab-triage"), TabTriageFeed.DefaultDirectory("/home/example", "/custom/feeds"));

        var clock = new ManualClock(new DateTimeOffset(2026, 12, 23, 5, 0, 0, TimeSpan.Zero));
        var dbPath = Path.Join(_temp.Path, "rig-feed.db");
        var feedDir = TabTriageFeed.DefaultDirectory(_temp.Path);
        var ledgerPath = TabTriageFeed.DefaultLedgerPath(feedDir);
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
                feedDir));

        // Queue and close via plan apply -> writes outbox.ndjson, queued.json, and vault-candidates.tsv.
        var plan = TabTriagePlanCodec.Parse("""
            [{"url":"https://docs.vizzly.dev/features/preview-hosting/?utm_source=test","action":"vault_queue_and_close","suggested_folder":"Resources/Engineering/Frontend/","note":"Worth reading"}]
            """);
        var applied = await service.ApplyPlanAsync(plan, dryRun: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(feedDir, applied.FeedDir);
        Assert.Equal(TabTriageFeed.OutboxPath(feedDir), applied.OutboxPath);
        Assert.Equal(TabTriageFeed.SnapshotPath(feedDir), applied.SnapshotPath);
        Assert.Equal(ledgerPath, applied.LedgerPath);
        Assert.Equal(1, applied.OutboxEventsAppended);

        var outboxEvents = TabTriageFeed.ReadOutbox(applied.OutboxPath!);
        Assert.Single(outboxEvents);
        Assert.Equal(TabTriageFeed.EventSchema, outboxEvents[0].Schema);
        Assert.Equal("tab.queued", outboxEvents[0].EventType);
        Assert.Equal("https://docs.vizzly.dev/features/preview-hosting/", outboxEvents[0].Url);
        Assert.Equal("tab-triage:https://docs.vizzly.dev/features/preview-hosting", outboxEvents[0].IdempotencyKey);
        Assert.Equal("Resources/Engineering/Frontend/", outboxEvents[0].SuggestedFolder);
        Assert.Equal("Worth reading", outboxEvents[0].Note);
        Assert.True(outboxEvents[0].ClosedInBrowser);

        // Atomic JSON snapshot exists and matches schema.
        var snapshotJson = await File.ReadAllTextAsync(applied.SnapshotPath!, TestContext.Current.CancellationToken);
        Assert.Contains(TabTriageFeed.SnapshotSchema, snapshotJson, StringComparison.Ordinal);
        Assert.Contains("https://docs.vizzly.dev/features/preview-hosting/", snapshotJson, StringComparison.Ordinal);

        // Re-publishing unchanged state is idempotent on outbox.ndjson (no duplicate spam).
        var republished = service.PublishFeed(queuedOnly: true);
        Assert.Equal(1, republished.SnapshotCount);
        Assert.Equal(0, republished.EventsAppended);
        Assert.Single(TabTriageFeed.ReadOutbox(applied.OutboxPath!));
    }
}
