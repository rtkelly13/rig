using System.CommandLine;
using Rig.Cli.Chrome;
using Rig.Core.Chrome;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;
using Rig.Core.Workspace;

namespace Rig.Cli.Tests.Chrome;

/// <summary>
/// <c>rig chrome-tabs relieve</c> over a fake session and a fixed memory reading. <see cref="PressureRelief"/>'s own tests
/// hold the policy; these check the wiring: when Chrome is opened, what an unattended run holds, the exit codes.
/// </summary>
public sealed class ChromeReliefCommandTests : IDisposable
{
    // One 10 GB machine; one window whose active tab is protected and whose other three tabs are title-only (tier 2), biggest last.
    private static readonly ChromeWindow Window = new(
        101,
        "Docs",
        "Default",
        "Person 1",
        1,
        false,
        1,
        [
            new(new RuntimeId([1]), 101, 0, "Active", "Active", true, false, true, false) { MemoryMb = 900 },
            new(new RuntimeId([2]), 101, 1, "Small", "Small", false, false, true, false) { MemoryMb = 100 },
            new(new RuntimeId([3]), 101, 2, "Medium", "Medium", false, false, true, false) { MemoryMb = 300 },
            new(new RuntimeId([4]), 101, 3, "Large", "Large", false, false, true, false) { MemoryMb = 700 },
        ]);

    private readonly FakeChromeTabActions _actions = new();
    private readonly FakePresence _presence = new();
    private readonly List<string> _lines = [];
    private readonly List<TimeSpan> _settles = [];
    private readonly Queue<PressureReading?> _readings = new();
    private readonly TempDir _temp = new();
    private ChromeWindow _window = Window;
    private int _opens;
    private long _foreground;

    private ChromeSession Session() =>
        new(
            () => [_window with { Tabs = [.. _window.Tabs.Where(tab => !_actions.Closed.Contains(tab))] }],
            _actions,
            new FakeChromeGroupActions(),
            new FakeChromeSavedGroupActions(),
            new FakeChromeDesktops { Number = null },
            () => _foreground,
            _presence,
            (_, _) => new Dictionary<string, string>());

    private ChromeTabsDriver Driver() =>
        new(
            () =>
            {
                _opens++;
                return Session();
            },
            new FakeGitHub(),
            () => UrlOwners.None);

    public void Dispose() => _temp.Dispose();

    private PressureReading? Next() => _readings.Count > 1 ? _readings.Dequeue() : _readings.Peek();

    private void Free(params int[] percents)
    {
        foreach (var percent in percents)
        {
            _readings.Enqueue(new PressureReading(10_000, percent, false));
        }
    }

    private ReliefLedger Ledger => new(Path.Join(_temp.Path, "rig.db"));

    private async Task<int> Relieve(bool pressure = true, bool holdForeground = false, params string[] args) =>
        await new ChromeReliefCommand(Driver(), pressure ? Next : null, holdForeground, _settles.Add, _lines.Add, Ledger)
            .Build()
            .Parse(args)
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public async Task Without_a_reading_it_does_nothing_and_never_opens_chrome()
    {
        Assert.Equal(0, await Relieve(pressure: false));

        Assert.Equal(["No free-memory reading on this platform; nothing to do"], _lines);
        Assert.Equal(0, _opens);
    }

    [Fact]
    public async Task Without_pressure_it_never_opens_chrome()
    {
        Free(25);

        Assert.Equal(0, await Relieve());

        Assert.Equal("Not under pressure (free 25%, starts at 20% or critical); nothing to close", _lines[^1]);
        Assert.Equal(0, _opens);
    }

    [Fact]
    public async Task Under_pressure_it_closes_the_biggest_closeable_tabs_until_the_target_then_waits_between_batches()
    {
        // 15% free on 10 GB is 1500 MB short of 30%: the first batch of two (700 + 300) is not enough, the reading after it is.
        Free(15, 20, 31);

        Assert.Equal(0, await Relieve(args: ["--unattended", "--batch", "2", "--settle-seconds", "3"]));

        Assert.Equal(["Large", "Medium", "Small"], _actions.Closed.Select(tab => tab.Name));
        Assert.Equal([TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3)], _settles);
        Assert.Equal(1, _opens);
        Assert.Equal("Back at the target. Closed 3 tabs, 1.07 GB", _lines[^1]);
    }

    [Fact]
    public async Task Distress_opens_chrome_at_a_healthy_free_level_closes_its_budget_and_records_it()
    {
        // 40% free is above the target, but the machine wrote 2 GB a minute to swap since the last sample.
        _readings.Enqueue(new PressureReading(10_000, 40, false, [300, 2000]));

        Assert.Equal(0, await Relieve(args: ["--unattended", "--distress-closes", "2"]));

        Assert.Equal(1, _opens);
        Assert.Equal(["Large", "Medium"], _actions.Closed.Select(tab => tab.Name));
        Assert.Equal(2, Ledger.ClosedInLastDay());
        Assert.StartsWith("Closed this tick's 2 tabs for distress", _lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Once_the_day_is_spent_a_run_closes_nothing()
    {
        Ledger.Record(36, ReliefTrigger.Free);
        Free(10);

        Assert.Equal(0, await Relieve());

        Assert.Empty(_actions.Closed);
        Assert.Equal(0, _opens); // neither Chrome nor GitHub is opened for a run that can close nothing
        Assert.Equal("Reached the cap of 36 tabs a day (36 closed in the last 24 hours)", _lines[^1]);
    }

    [Fact]
    public async Task An_unreadable_ledger_counts_as_a_spent_day()
    {
        Directory.CreateDirectory(Path.Join(_temp.Path, "rig.db")); // a directory where the database should be
        Free(10);

        Assert.Equal(0, await Relieve());

        Assert.Empty(_actions.Closed);
        Assert.Equal(0, _opens);
        Assert.Single(_lines, line => line.StartsWith("Could not read today's closes from rig.db", StringComparison.Ordinal));
        Assert.StartsWith("Reached the cap of 36 tabs a day", _lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Calm_must_sit_below_distress()
    {
        Free(10);

        Assert.Equal(2, await Relieve(args: ["--distress-mb-per-minute", "500", "--calm-mb-per-minute", "500"]));

        Assert.Equal(["--calm-mb-per-minute must be below --distress-mb-per-minute."], _lines);
        Assert.Equal(0, _opens);
    }

    [Fact]
    public async Task A_dry_run_lists_the_closes_and_closes_nothing()
    {
        Free(25);

        Assert.Equal(0, await Relieve(args: ["--dry-run", "--no-github"]));

        Assert.Empty(_actions.Closed);
        Assert.Contains(_lines, line => line.EndsWith("title:Large  [Default, window 1, tab 4]  tier 2 (low), frees 700 MB  | Large", StringComparison.Ordinal));
        Assert.Equal("Dry run: would close 2 tabs, 1000 MB", _lines[^1]);
    }

    [Fact]
    public async Task An_unattended_run_closes_nothing_during_a_call()
    {
        Free(10);
        _presence.Devices = ["camera"];

        Assert.Equal(0, await Relieve(args: ["--unattended"]));

        Assert.Empty(_actions.Closed);
        Assert.Equal("Stopped: a call is live: Chrome is using the camera", _lines[^1]);
    }

    [Fact]
    public async Task On_windows_an_unattended_run_also_holds_the_foreground_window()
    {
        Free(10);
        _foreground = 101;

        Assert.Equal(0, await Relieve(holdForeground: true, args: ["--unattended"]));

        Assert.Empty(_actions.Closed);
        Assert.Equal("Nothing left to close at this pressure", _lines[^1]);
    }

    [Fact]
    public async Task An_unattended_run_holds_a_pr_tab_github_did_not_resolve()
    {
        // The fake GitHub answers every lookup with a 404, so the biggest tab, a PR, stays unresolved and is held.
        const string pr = "Fix it · Pull Request #12 · Owner/Repo";
        _window = Window with { Tabs = [.. Window.Tabs.Select(tab => tab.Name == "Large" ? tab with { Name = pr, Title = pr } : tab)] };
        Free(15, 31);

        Assert.Equal(0, await Relieve(args: ["--unattended"]));

        Assert.Equal(["Medium", "Small"], _actions.Closed.Select(tab => tab.Name));
        Assert.Contains(_lines, line => line.StartsWith("GitHub: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_close_the_driver_refuses_fails_the_run()
    {
        Free(10);
        _actions.FailWith = "gone";

        Assert.Equal(1, await Relieve());

        Assert.Equal("Stopped: no tab in the batch closed", _lines[^1]);
    }

    [Fact]
    public async Task The_target_must_sit_above_the_start()
    {
        Free(10);

        Assert.Equal(2, await Relieve(args: ["--start-percent", "30", "--target-percent", "30"]));

        Assert.Equal(["--target-percent must be above --start-percent."], _lines);
        Assert.Equal(0, _opens);
    }

    [Theory]
    [InlineData("--max-tier", "6")]
    [InlineData("--start-percent", "0")]
    [InlineData("--batch", "0")]
    [InlineData("--max-closes", "201")]
    [InlineData("--settle-seconds", "121")]
    [InlineData("--distress-mb-per-minute", "0")]
    [InlineData("--calm-mb-per-minute", "-1")]
    [InlineData("--distress-closes", "0")]
    [InlineData("--daily-closes", "1001")]
    public void Out_of_range_options_are_refused(string option, string value)
    {
        var command = new ChromeReliefCommand(Driver(), Next, false, _settles.Add, _lines.Add).Build();

        Assert.NotEmpty(command.Parse([option, value]).Errors);
    }

    [Fact]
    public void Chrome_tabs_registers_relieve_with_a_driver()
    {
        var tabs = new ChromeTabsCommand(_ => null, "/home", TimeProvider.System, TimeZoneInfo.Utc, TextWriter.Null, Driver());

        Assert.Contains(tabs.Build().Subcommands, command => command.Name == "relieve");
        Assert.DoesNotContain(new ChromeTabsCommand(_ => null, "/home", TimeProvider.System, TimeZoneInfo.Utc, TextWriter.Null).Build().Subcommands, command => command.Name == "relieve");
    }
}
