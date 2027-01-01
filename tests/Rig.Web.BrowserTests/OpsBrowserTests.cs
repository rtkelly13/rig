using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Rig.Web.BrowserTests;

/// <summary>
/// The <c>/ops</c> pages of the SPA, driven against canned API answers. Playwright supplies every ops route's answer, so
/// the pages are tested without live state on either side.
/// </summary>
public sealed class OpsBrowserTests(BrowserFixture fixture) : BrowserTest(fixture)
{
    private const string Trace = "0af7651916cd43dd8448eb211c80319c";

    private const string Explorers = """
        {"hyperdx_url": "http://localhost:8080", "hyperdx_reachable": true, "hyperdx_trace_url": "http://localhost:8080/trace/{trace_id}",
         "aspire_url": "", "aspire_reachable": false, "aspire_trace_url": ""}
        """;

    private const string Jobs = """
        [
          {"name": "sync", "description": "Fetch every managed repo", "cadence": "hourly", "triggers": ["tick"], "timeout_minutes": 10,
           "last": {"started": "2026-11-05T09:00:00+00:00", "seconds": 4.2, "returncode": 1, "trigger": "tick", "error": null, "ok": false}},
          {"name": "prune", "description": "Prune merged branches", "cadence": "daily", "triggers": ["tick", "manual"], "timeout_minutes": 5, "last": null}
        ]
        """;

    private const string Runs = $$"""
        [{"job": "sync", "run_id": "r2", "started": "2026-11-05T09:00:00+00:00", "seconds": 4.2, "returncode": 1, "trigger": "tick",
          "error": null, "ok": false, "has_output": true, "trace_id": "{{Trace}}"}]
        """;

    private const string Decisions = """
        {"decisions": [{"kind": "unpushed", "repo": "rig", "path": "C:/code/personal/rig/.worktrees/old", "reason": "idle with unpushed commits",
                        "size_bytes": 2048, "suggested_action": "push or delete", "command": "git -C C:/code/personal/rig/.worktrees/old push"}],
         "written": "2026-11-05T08:00:00+00:00", "note": ""}
        """;

    private const string Trim = """
        {"scanned_at": "2026-11-05T09:30:00+00:00",
         "candidates": [
           {"worktree": "C:/code/personal/blog/.worktrees/a", "path": "C:/code/personal/blog/.worktrees/a/node_modules", "category": "node_modules", "freeable": 300000000, "refused": ""},
           {"worktree": "C:/code/personal/blog/.worktrees/b", "path": "C:/code/personal/blog/.worktrees/b/node_modules", "category": "node_modules", "freeable": 100000000, "refused": "dirty worktree"}],
         "scanning": false, "error": ""}
        """;

    private const string Explore = """
        {"sources": [
           {"id": "hacker-news", "name": "Hacker News", "url": "https://news.ycombinator.com", "machine_url": null, "kind": "feed", "cadence": "daily",
            "schedule_cron": "0 8 * * *", "timezone": "Europe/London", "priority": "high", "max_items": 15, "enabled": true, "is_due": true,
            "topics": "engineering,ai", "notes": "Front page", "last_checked_at": null, "next_check_at": null, "updated_at": "2026-11-05T08:00:00+00:00"},
           {"id": "danluu-com", "name": "Dan Luu", "url": "https://danluu.com", "machine_url": "https://danluu.com/atom.xml", "kind": "feed", "cadence": "weekly",
            "schedule_cron": null, "timezone": "Europe/London", "priority": "normal", "max_items": 10, "enabled": false, "is_due": false,
            "topics": "systems", "notes": "Proposed by factory: 4 vault mention(s) (score 8)", "last_checked_at": null, "next_check_at": null, "updated_at": "2026-11-05T08:00:00+00:00"}
         ],
         "urls": [
           {"normalized_url": "https://news.ycombinator.com", "raw_url": "https://news.ycombinator.com/", "host": "news.ycombinator.com",
            "source_id": "hacker-news", "recheck_policy": "daily", "next_check_at": "2026-11-06T08:00:00+00:00",
            "first_seen_at": "2026-11-01T08:00:00+00:00", "last_seen_at": "2026-11-05T08:00:00+00:00", "visit_count": 3,
            "etag": null, "content_hash": null, "verdict": "feed", "note_path": null, "reason": "daily scan"}
         ],
         "stats": {"active_sources": 1, "due_sources": 1, "disabled_sources": 1, "tracked_urls": 1, "due_urls": 0, "next_scheduled_check": null},
         "sync": {"peer_url": "http://dev-linux:8090", "last_synced_at": "2026-11-05T08:00:00+00:00", "last_status": "ok", "last_error": null}}
        """;

    private readonly List<string[]> _applied = [];
    private readonly List<string?> _started = [];
    private readonly List<(string Id, bool Enabled)> _exploreToggled = [];
    private readonly List<string?> _explorePeers = [];
    private readonly List<(string? Id, string Name, string Url, string? MachineUrl, bool Enabled, bool CreateOnly)> _exploreAdded = [];
    private readonly List<(string Mode, bool ProbeFeeds)> _exploreDiscovers = [];
    private int _exploreSyncRuns;

    /// <inheritdoc />
    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var traces = $$"""
            {"source": "clickhouse", "note": "",
             "traces": [{"trace_id": "{{Trace}}", "service": "rig", "root": "job.sync", "start_ns": 1793000000000000000, "duration_ms": 4200, "spans": 7, "errors": 1}]}
            """;
        var answers = new (string Pattern, string Json)[]
        {
            ("**/api/ops/telemetry/status", $$"""{"store": {"source": "clickhouse", "clickhouse_reachable": true, "detail": "ClickHouse answered."}, "explorers": {{Explorers}} }"""),
            ("**/api/ops/telemetry/traces*", traces),
            ("**/api/ops/decisions", Decisions),
            ("**/api/ops/estate/disk", """{"path": "C:\\", "total": 1000, "used": 950, "free": 50}"""),
            ("**/api/ops/estate/trim*", Trim),
            ("**/api/ops/jobs", Jobs),
            ("**/api/ops/runs/*/*/output", """{"job": "sync", "run_id": "r2", "output": "fatal: remote hung up"}"""),
            ("**/api/ops/runs?*", Runs),
            ("**/api/ops/runs", Runs),
            ("**/api/ops/explore?*", Explore),
            ("**/api/ops/explore", Explore),
        };
        foreach (var (pattern, json) in answers)
        {
            await Page.RouteAsync(pattern, route => route.FulfillAsync(new() { Body = json, ContentType = "application/json" }));
        }

        await Page.RouteAsync("**/api/ops/estate/trim/apply", async route =>
        {
            var paths = JsonNode.Parse(route.Request.PostData ?? "{}")!["paths"]!.AsArray().Select(path => (string)path!).ToArray();
            _applied.Add(paths);
            var removed = new JsonArray([.. paths.Select(path => (JsonNode)new JsonObject { ["path"] = path, ["status"] = "removed", ["freeable"] = 300_000_000 })]);
            await route.FulfillAsync(new() { Body = removed.ToJsonString(), ContentType = "application/json" });
        });
        await Page.RouteAsync("**/api/ops/jobs/run", async route =>
        {
            var job = (string?)JsonNode.Parse(route.Request.PostData ?? "{}")!["job"];
            _started.Add(job);
            await route.FulfillAsync(new() { Body = new JsonObject { ["job"] = job, ["pid"] = 4242 }.ToJsonString(), ContentType = "application/json" });
        });
        await Page.RouteAsync("**/api/ops/explore/sources/toggle", async route =>
        {
            var body = JsonNode.Parse(route.Request.PostData ?? "{}")!;
            var id = (string)body["id"]!;
            var enabled = (bool)body["enabled"]!;
            _exploreToggled.Add((id, enabled));
            await route.FulfillAsync(new()
            {
                Body = $$"""{"id":"{{id}}","name":"Hacker News","url":"https://news.ycombinator.com","kind":"feed","cadence":"daily","schedule_cron":"0 8 * * *","timezone":"Europe/London","priority":"high","max_items":15,"enabled":{{(enabled ? "true" : "false")}},"is_due":false,"topics":"engineering,ai","notes":"Front page","last_checked_at":null,"next_check_at":null,"updated_at":"2026-11-05T08:00:00+00:00"}""",
                ContentType = "application/json",
            });
        });
        await Page.RouteAsync("**/api/ops/explore/sync/peer", async route =>
        {
            var peerUrl = (string?)JsonNode.Parse(route.Request.PostData ?? "{}")!["peer_url"];
            _explorePeers.Add(peerUrl);
            await route.FulfillAsync(new()
            {
                Body = new JsonObject
                {
                    ["peer_url"] = peerUrl,
                    ["last_synced_at"] = null,
                    ["last_status"] = null,
                    ["last_error"] = null,
                }.ToJsonString(),
                ContentType = "application/json",
            });
        });
        await Page.RouteAsync("**/api/ops/explore/sync/run", async route =>
        {
            _exploreSyncRuns++;
            await route.FulfillAsync(new()
            {
                Body = """{"peer_url":"http://dev-linux:8090","status":"ok","synced_at":"2026-11-05T09:00:00+00:00","local_stats":{"sources_added":1,"sources_updated":0,"sources_tombstoned":0,"urls_added":2,"urls_updated":0},"remote_stats":{"sources_added":0,"sources_updated":0,"sources_tombstoned":0,"urls_added":0,"urls_updated":0},"error":null}""",
                ContentType = "application/json",
            });
        });
        await Page.RouteAsync("**/api/ops/explore/discover", async route =>
        {
            var body = JsonNode.Parse(route.Request.PostData ?? "{}")!;
            var mode = (string?)body["mode"] ?? "explored";
            var probe = (bool?)body["probe_feeds"] ?? false;
            _exploreDiscovers.Add((mode, probe));
            await route.FulfillAsync(new()
            {
                Body = """
                    {
                      "candidates": [
                        {
                          "host": "jvns.ca",
                          "display_name": "Julia Evans",
                          "candidate_url": "https://jvns.ca",
                          "kind": "feed",
                          "mentions": 4,
                          "score": 9,
                          "topics": ["networking", "linux"],
                          "sample_notes": ["DNS Notes", "TCP"],
                          "origin": "explored",
                          "rationale": "4 explored URL(s), 6 total visit(s)",
                          "feed_url": "https://jvns.ca/atom.xml",
                          "feed_detected": true,
                          "http_status": 200,
                          "suggested_id": "jvns_ca"
                        },
                        {
                          "host": "rachelbythebay.com",
                          "display_name": "Rachel by the Bay",
                          "candidate_url": "https://rachelbythebay.com",
                          "kind": "blog",
                          "mentions": 2,
                          "score": 5,
                          "topics": ["systems"],
                          "sample_notes": ["Postmortem"],
                          "origin": "explored",
                          "rationale": "2 explored URL(s), 2 total visit(s)",
                          "feed_url": null,
                          "feed_detected": false,
                          "http_status": 200,
                          "suggested_id": "rachelbythebay_com"
                        }
                      ],
                      "proposed_ids": [],
                      "stats": {"scanned_items": 12, "candidates_found": 2, "feeds_detected": 1, "proposed_count": 0, "excluded_existing": 1, "excluded_noise": 3}
                    }
                    """,
                ContentType = "application/json",
            });
        });
        await Page.RouteAsync("**/api/ops/explore/sources", async route =>
        {
            var body = JsonNode.Parse(route.Request.PostData ?? "{}")!;
            var id = (string?)body["id"];
            var name = (string)body["name"]!;
            var url = (string)body["url"]!;
            var machineUrl = (string?)body["machine_url"];
            var enabled = (bool?)body["enabled"] ?? true;
            var createOnly = (bool?)body["create_only"] ?? false;
            _exploreAdded.Add((id, name, url, machineUrl, enabled, createOnly));
            await route.FulfillAsync(new()
            {
                Body = new JsonObject
                {
                    ["id"] = id ?? "added-src",
                    ["name"] = name,
                    ["url"] = url,
                    ["machine_url"] = machineUrl,
                    ["kind"] = (string?)body["kind"] ?? "feed",
                    ["cadence"] = (string?)body["cadence"] ?? "weekly",
                    ["schedule_cron"] = (string?)body["schedule_cron"],
                    ["timezone"] = (string?)body["timezone"] ?? "Europe/London",
                    ["priority"] = (string?)body["priority"] ?? "normal",
                    ["max_items"] = (int?)body["max_items"] ?? 10,
                    ["enabled"] = enabled,
                    ["is_due"] = enabled,
                    ["topics"] = (string?)body["topics"] ?? "",
                    ["notes"] = (string?)body["notes"] ?? "",
                    ["last_checked_at"] = null,
                    ["next_check_at"] = null,
                    ["updated_at"] = "2026-11-05T08:00:00+00:00",
                }.ToJsonString(),
                ContentType = "application/json",
            });
        });
    }

    [Fact]
    public async Task Attention_lists_failed_jobs_and_decisions_and_opens_the_run()
    {
        await Page.GotoAsync($"{Origin}/ops");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Attention", Level = 1 })).ToBeVisibleAsync();
        await Expect(Page).ToHaveTitleAsync("Rig / Operations / Attention");
        await Expect(Page.Text("sync failed")).ToBeVisibleAsync();
        await Expect(Page.Text("unpushed: rig")).ToBeVisibleAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Open the run's output" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync($"{Origin}/ops/runs?job=sync&run=r2");
        await Expect(Page.Text("fatal: remote hung up")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Jobs_link_to_their_runs_and_runs_link_to_traces()
    {
        await Page.GotoAsync($"{Origin}/ops/jobs");
        await Expect(Page.GetByRole(AriaRole.Region, new() { Name = "Failing" })).ToContainTextAsync("Fetch every managed repo");
        await Expect(Page.GetByRole(AriaRole.Region, new() { Name = "Not run yet" })).ToContainTextAsync("Prune merged branches");
        await Page.Button("sync").ClickAsync();
        await Expect(Page).ToHaveURLAsync($"{Origin}/ops/runs?job=sync");
        await Expect(Page.Link("HyperDX", exact: false)).ToHaveAttributeAsync("href", $"http://localhost:8080/trace/{Trace}");
        await Page.Button("View", exact: false).ClickAsync();
        await Expect(Page.Text("fatal: remote hung up")).ToBeVisibleAsync();
        await Page.Button("Close", exact: false).ClickAsync();
        await Expect(Page).ToHaveURLAsync($"{Origin}/ops/runs?job=sync");
    }

    [Fact]
    public async Task Jobs_open_with_what_is_failing_and_lead_to_its_output_on_a_phone()
    {
        await Page.ViewportAsync(390, 844);
        await Page.GotoAsync($"{Origin}/ops/jobs");
        await Expect(Page.Text("1 of 2 jobs is failing")).ToBeVisibleAsync();
        await Expect(Page.Text("1 has not run yet.")).ToBeVisibleAsync();
        var failing = Page.GetByRole(AriaRole.Region, new() { Name = "Failing" });
        await Expect(failing).ToContainTextAsync("Exited with code 1");
        await Expect(failing.Locator("strong svg")).ToHaveCountAsync(1);
        Assert.True(await Page.FitsWidthAsync());
        await failing.Button("Open output").ClickAsync();
        await Expect(Page).ToHaveURLAsync($"{Origin}/ops/runs?job=sync&run=r2");
        await Expect(Page.Text("fatal: remote hung up")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Telemetry_lists_traces_with_explorer_links()
    {
        await Page.GotoAsync($"{Origin}/ops/telemetry");
        await Expect(Page.Text("Source: ClickHouse")).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Table)).ToContainTextAsync("job.sync");
        await Expect(Page.Link("Open HyperDX", exact: false)).ToHaveAttributeAsync("href", "http://localhost:8080");
    }

    [Fact]
    public async Task Decisions_show_the_suggested_command()
    {
        await Page.GotoAsync($"{Origin}/ops/decisions");
        await Expect(Page.GetByRole(AriaRole.Table)).ToContainTextAsync("idle with unpushed commits");
        await Expect(Page.Text("git -C C:/code/personal/rig/.worktrees/old push")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Trim_applies_only_the_selected_safe_paths()
    {
        await Page.GotoAsync($"{Origin}/ops/trim");
        await Expect(Page.GetByRole(AriaRole.Table)).ToContainTextAsync("dirty worktree");
        var refused = Page.GetByRole(AriaRole.Checkbox, new() { Name = "Trim C:/code/personal/blog/.worktrees/b/node_modules" });
        await Expect(refused).ToBeDisabledAsync();
        await Page.GetByRole(AriaRole.Checkbox, new() { Name = "Trim C:/code/personal/blog/.worktrees/a/node_modules" }).CheckAsync();
        await Page.Button("Trim 1 selected", exact: false).ClickAsync();
        await Page.GetByRole(AriaRole.Alertdialog).Button("Trim", exact: false).ClickAsync();
        await Expect(Page.Text("Removed 1 of 1")).ToBeVisibleAsync();
        Assert.Equal(["C:/code/personal/blog/.worktrees/a/node_modules"], Assert.Single(_applied));
    }

    [Fact]
    public async Task An_unknown_ops_page_is_not_found()
    {
        await Page.GotoAsync($"{Origin}/ops/nope");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Page not found" })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Jobs_start_one_job_or_every_due_job_in_the_background()
    {
        await Page.GotoAsync($"{Origin}/ops/jobs");
        await Page.Button("Run due jobs", exact: false).ClickAsync();
        await Expect(Page.Text("Started a run of the due jobs")).ToBeVisibleAsync();
        await Page.Button("Run now: sync").ClickAsync();
        await Expect(Page.Text("Started sync")).ToBeVisibleAsync();
        Assert.Equal([null, "sync"], _started);
    }

    [Fact]
    public async Task Explore_lists_websites_and_toggles_activation()
    {
        await Page.GotoAsync($"{Origin}/ops/explore");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Explore", Level = 1 })).ToBeVisibleAsync();
        await Expect(Page).ToHaveTitleAsync("Rig / Operations / Explore");
        await Expect(Page.Text("Hacker News")).ToBeVisibleAsync();
        await Expect(Page.Text("0 8 * * *")).ToBeVisibleAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Deactivate Hacker News" }).ClickAsync();
        await Expect(Page.Text("Deactivated Hacker News")).ToBeVisibleAsync();
        Assert.Equal([("hacker-news", false)], _exploreToggled);

        await Page.GetByRole(AriaRole.Button, new() { Name = "Sync now" }).ClickAsync();
        await Expect(Page.Text("Synced with http://dev-linux:8090")).ToBeVisibleAsync();
        Assert.Equal(1, _exploreSyncRuns);

        await Page.GetByRole(AriaRole.Button, new() { Name = "Save peer" }).ClickAsync();
        await Expect(Page.Text("Saved sync peer")).ToBeVisibleAsync();
        Assert.Equal(["http://dev-linux:8090"], _explorePeers);
    }

    [Fact]
    public async Task Explore_discovers_sources_adds_active_or_paused_and_filters_paused_proposed()
    {
        await Page.GotoAsync($"{Origin}/ops/explore");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Explore", Level = 1 })).ToBeVisibleAsync();

        // Filter to Paused / Proposed tab and verify factory-proposed source is visible.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Paused / Proposed (1)" }).ClickAsync();
        await Expect(Page.Text("Dan Luu")).ToBeVisibleAsync();
        await Expect(Page.Text("proposed", exact: true)).ToBeVisibleAsync();
        await Expect(Page.Text("Hacker News")).Not.ToBeVisibleAsync();

        // Open Discover sources panel and run discovery.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Discover sources" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Discover sources" })).ToBeVisibleAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Discover", Exact = true }).ClickAsync();

        await Expect(Page.Text("Julia Evans")).ToBeVisibleAsync();
        await Expect(Page.Text("RSS/Atom feed", exact: true)).ToBeVisibleAsync();
        await Expect(Page.Text("Samples: DNS Notes, TCP")).ToBeVisibleAsync();
        Assert.Equal([("explored", true)], _exploreDiscovers);

        // One-click Add active removes Julia Evans from candidate list and posts enabled=true.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add active Julia Evans" }).ClickAsync();
        await Expect(Page.Text("Added Julia Evans (active)")).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Add active Julia Evans" })).Not.ToBeVisibleAsync();

        // One-click Add paused removes Rachel by the Bay and posts enabled=false.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add paused Rachel by the Bay" }).ClickAsync();
        await Expect(Page.Text("Added Rachel by the Bay (paused)")).ToBeVisibleAsync();
        Assert.Equal(
            [
                ("jvns_ca", "Julia Evans", "https://jvns.ca", "https://jvns.ca/atom.xml", true, true),
                ("rachelbythebay_com", "Rachel by the Bay", "https://rachelbythebay.com", null, false, true),
            ],
            _exploreAdded);
    }

    [Fact]
    public async Task Explore_displays_and_edits_separate_homepage_and_machine_urls()
    {
        await Page.GotoAsync($"{Origin}/ops/explore");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Explore", Level = 1 })).ToBeVisibleAsync();

        // Dan Luu row shows primary human homepage link and compact secondary feed link.
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "https://danluu.com", Exact = true }))
            .ToHaveAttributeAsync("href", "https://danluu.com");
        var feedLink = Page.GetByRole(AriaRole.Link, new() { Name = "Feed URL for Dan Luu" });
        await Expect(feedLink).ToHaveAttributeAsync("href", "https://danluu.com/atom.xml");
        await Expect(feedLink).ToHaveAttributeAsync("title", "https://danluu.com/atom.xml");

        // Hacker News has no machine_url, so no feed badge link is rendered for it.
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Feed URL for Hacker News" })).ToHaveCountAsync(0);

        // Add website form submits Homepage URL and optional Machine URL separately.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add website" }).ClickAsync();
        await Page.GetByLabel("Name").FillAsync("Stephen Cleary");
        await Page.GetByLabel("Homepage URL").FillAsync("https://blog.stephencleary.com");
        await Page.GetByLabel("Machine URL (RSS / Atom / API)").FillAsync("https://feeds.feedburner.com/NitoPrograms");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add website" }).Last.ClickAsync();
        await Expect(Page.Text("Added Stephen Cleary")).ToBeVisibleAsync();

        // Edit Dan Luu loads existing machine_url and allows clearing it.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Edit Dan Luu" }).ClickAsync();
        var machineInput = Page.GetByLabel("Machine URL (RSS / Atom / API)");
        await Expect(machineInput).ToHaveValueAsync("https://danluu.com/atom.xml");
        await machineInput.FillAsync("");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await Expect(Page.Text("Updated Dan Luu")).ToBeVisibleAsync();

        Assert.Equal(
            [
                (null, "Stephen Cleary", "https://blog.stephencleary.com", "https://feeds.feedburner.com/NitoPrograms", true, false),
                ("danluu-com", "Dan Luu", "https://danluu.com", null, false, false),
            ],
            _exploreAdded);
    }
}
