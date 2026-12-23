using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Rig.Core.Chrome;
using Rig.Core.Estate;
using Rig.Core.ReviewQueue;
using Rig.Core.Tests;
using Rig.Core.Worktrees;
using Rig.Web.Ops;

namespace Rig.Web.Tests;

/// <summary>HTTP contract tests for <c>/api/triage/tabs</c> alongside existing <c>/api/triage</c> routes.</summary>
public sealed class TabTriageRoutesTests : IAsyncLifetime
{
    private readonly TempDir _temp = new();
    private readonly StubTabActions _actions = new();
    private readonly List<ChromeWindow> _windows = [];
    private RigWebHost _host = null!;
    private AgentSignals _signals = null!;
    private TriageInbox _triage = null!;
    private OpsRoutes _ops = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Join(_temp.Path, "config"));
        var registry = Path.Join(_temp.Path, "config", "managed-projects.json");
        await File.WriteAllTextAsync(registry, """{"projects":[]}""", Encoding.UTF8, TestContext.Current.CancellationToken);

        _windows.Add(new ChromeWindow(
            Handle: 1000,
            Title: "Chrome",
            ProfileDir: "Default",
            ProfileName: "Personal",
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
                new ChromeTab(new RuntimeId([42, 1000, 2]), 1000, 1, "Writing Great Agents", "Writing Great Agents", Selected: false, Pinned: false, Loaded: true, Audible: false)
                {
                    MemoryMb = 110,
                    Url = new Uri("https://anthropic.com/engineering/writing-great-agents"),
                },
            ]));

        var dbPath = Path.Join(_temp.Path, "rig.db");
        var queuePath = Path.Join(_temp.Path, "temp", "triage", "queue.md");
        var ledgerPath = Path.Join(_temp.Path, "temp", "triage", "chrome-vault-candidates.tsv");
        var session = new ChromeSession(
            () => _windows,
            _actions,
            new StubGroupActions(),
            new StubSavedGroupActions(),
            new NoChromeDesktops(),
            () => 1000,
            new StubPresence(),
            static (_, _) => new Dictionary<string, string>());

        var tabService = new TabTriageService(
            new TabTriageStore(dbPath),
            new TabTriagePorts(
                () => session,
                null,
                () => TabVaultContext.Empty,
                static (_, _) => new Dictionary<string, ChromeVisit>(),
                static _ => new Dictionary<string, string>(),
                ledgerPath));

        var settings = new WebHostSettings(
            "127.0.0.1",
            0,
            false,
            Path.Join(_temp.Path, "templates"),
            Path.Join(_temp.Path, "assets"),
            dbPath,
            registry,
            _temp.Path,
            Path.Join(_temp.Path, "personal"),
            Path.Join(_temp.Path, "decisions.json"),
            queuePath,
            Path.Join(_temp.Path, "temp", "traces", "sdk"));

        _signals = new AgentSignals(() => [], _ => Task.FromResult<IReadOnlyList<Worktree>>([]), _ => null, () => 0);
        _triage = new TriageInbox(dbPath, new EmptyQueueSource(), queuePath, _signals);
        _ops = new OpsRoutes(_triage, EstateOps.ForSettings(settings), Telemetry.ForTraces(settings.TracesDir), tabService);
        _host = await RigWebHost.CreateAsync(settings, routes: _ops);
        await _host.StartAsync(TestContext.Current.CancellationToken);
        _client = new HttpClient { BaseAddress = _host.Address };
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _ops.Dispose();
        _triage.Dispose();
        _signals.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task Refresh_clean_action_and_export_endpoints_work_without_breaking_triage_routes()
    {
        using var initial = await _client.GetAsync(new Uri("/api/triage/tabs", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        var initialJson = JsonNode.Parse(await initial.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.True((bool)initialJson["chrome_available"]!);
        Assert.Empty(initialJson["tabs"]!.AsArray());

        using var refresh = await PostAsync("/api/triage/tabs/refresh", """{"github":false,"idle_minutes":60}""");
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var refreshed = JsonNode.Parse(await refresh.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(2, (int?)refreshed["summary"]!["open_tabs"]);
        Assert.Equal(1, (int?)refreshed["summary"]!["auto_close_count"]);
        Assert.Equal(1, (int?)refreshed["summary"]!["vault_candidate_count"]);

        using var clean = await PostAsync("/api/triage/tabs/clean", """{"apply":true,"github":false,"idle_minutes":60}""");
        Assert.Equal(HttpStatusCode.OK, clean.StatusCode);
        var cleaned = JsonNode.Parse(await clean.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(1, (int?)cleaned["closed_count"]);
        Assert.Single(_actions.Closed);

        var vaultKey = (string)refreshed["tabs"]!.AsArray()
            .Single(node => (string?)node!["bucket"] == "vault_candidate")!["tab_key"]!;
        using var action = await PostAsync(
            "/api/triage/tabs/action",
            $$"""{"tab_keys":["{{vaultKey}}"],"action":"vault_queue_and_close","note":"solid"}""");
        Assert.Equal(HttpStatusCode.OK, action.StatusCode);
        var acted = JsonNode.Parse(await action.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(1, (int?)acted["closed_count"]);
        Assert.Contains("writing-great-agents", (string?)acted["ledger_tsv"] ?? string.Empty, StringComparison.Ordinal);

        using var export = await PostAsync("/api/triage/tabs/export", """{"queued_only":true}""");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        var exported = JsonNode.Parse(await export.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Contains("Resources/Engineering/AI/Agents/", (string?)exported["ledger_tsv"] ?? string.Empty, StringComparison.Ordinal);

        // Structured plan apply over HTTP (dry-run).
        using var applyDry = await PostAsync(
            "/api/triage/tabs/apply?dry_run=1",
            """{"actions":[{"url":"chrome://newtab/","action":"close"}]}""");
        Assert.Equal(HttpStatusCode.OK, applyDry.StatusCode);
        var appliedDry = JsonNode.Parse(await applyDry.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.True((bool)appliedDry["dry_run"]!);
        Assert.Equal(1, (int?)appliedDry["closed"]);

        // Existing /api/triage unknown catch-all still returns 400.
        using var unknown = await _client.GetAsync(new Uri("/api/triage/nope", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        // Input validation returns 400 on bad action/idle_minutes payloads.
        using var badKeys = await PostAsync("/api/triage/tabs/action", """{"tab_keys":[],"action":"keep"}""");
        Assert.Equal(HttpStatusCode.BadRequest, badKeys.StatusCode);
        using var badAction = await PostAsync("/api/triage/tabs/action", """{"tab_keys":["k"],"action":""}""");
        Assert.Equal(HttpStatusCode.BadRequest, badAction.StatusCode);
        using var badIdle = await PostAsync("/api/triage/tabs/refresh", """{"idle_minutes":-1}""");
        Assert.Equal(HttpStatusCode.BadRequest, badIdle.StatusCode);
        using var invalidApply = await PostAsync("/api/triage/tabs/apply", """{"actions":[{"action":"close"}]}""");
        Assert.Equal(HttpStatusCode.BadRequest, invalidApply.StatusCode);
    }

    private async Task<HttpResponseMessage> PostAsync(string path, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        content.Headers.ContentType!.CharSet = null;
        return await _client.PostAsync(new Uri(path, UriKind.Relative), content, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private sealed class StubTabActions : IChromeTabActions
    {
        public List<ChromeTab> Closed { get; } = [];

        public IReadOnlyList<CloseOutcome> CloseTabs(IReadOnlyList<ChromeTab> tabs)
        {
            Closed.AddRange(tabs);
            return [.. tabs.Select(_ => new CloseOutcome(true, "closed", TimeSpan.Zero))];
        }

        public IReadOnlyDictionary<long, ChromeTab?> RestoreSelection(
            IEnumerable<ChromeWindow> before,
            IReadOnlyDictionary<long, ChromeTab>? fallbacks = null) =>
            before.ToDictionary(window => window.Handle, _ => (ChromeTab?)null);
    }

    private sealed class StubGroupActions : IChromeGroupActions
    {
        public ForegroundLease Foreground(long handle, TimeSpan? timeout = null) => new(false);

        public GroupOutcome GroupTab(ChromeTab tab, string title, bool isNew, long? homeHandle = null, TimeSpan? timeout = null) =>
            new(false, "unused", TimeSpan.Zero);

        public GroupOutcome Ungroup(ChromeTab tab, string title, TimeSpan? timeout = null) =>
            new(false, "unused", TimeSpan.Zero);

        public MoveOutcome MoveToWindow(ChromeTab tab, long targetHandle, TimeSpan? timeout = null) =>
            new(new GroupOutcome(false, "unused", TimeSpan.Zero));
    }

    private sealed class StubSavedGroupActions : IChromeSavedGroupActions
    {
        public IReadOnlyList<SavedGroup> SavedGroups(long handle, string profile) => [];

        public SavedDeleteOutcome DeleteSavedGroup(long handle, string profile, string title, TimeSpan? timeout = null) =>
            new(false, "unused", [], TimeSpan.Zero);
    }

    private sealed class StubPresence : IPresence
    {
        public uint NowTick() => 0;

        public uint LastInputTick() => 0;

        public bool SessionLocked() => false;

        public IReadOnlyList<string> DevicesInUse() => [];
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
