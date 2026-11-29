using Rig.Core.Chrome;
using Rig.Core.Chrome.MacOS;

namespace Rig.Core.Tests.Chrome;

/// <summary><see cref="PressureRelief"/>: the tiers, when relief starts and stops, the batch order, and a run over fake ports.</summary>
public sealed class PressureReliefTests
{
    private const double TotalMb = 10_000;

    private static readonly ReliefOptions Options = new();

    private static PressureReading Free(int? percent, bool critical = false) => new(TotalMb, percent, critical);

    // A healthy free level (above the target) with the machine swapping out at these rates, oldest first.
    private static PressureReading Swapping(params double?[] rates) => new(TotalMb, 35, false, rates);

    private static RankedTab Item(int id, int score, double mb, string protectedBy = "", bool selected = false, long age = 1, IReadOnlyList<string>? alerts = null) =>
        new(
            new ChromeTab(new RuntimeId([id]), 100, id, $"tab {id}", $"tab {id}", selected, false, true, false) { MemoryMb = mb, Alerts = alerts ?? [] },
            "Default",
            age,
            1,
            $"tab {id}",
            protectedBy,
            score,
            [],
            []);

    [Theory]
    [InlineData(-5, CloseTier.Spent)]
    [InlineData(-2, CloseTier.Spent)]
    [InlineData(-1, CloseTier.Low)]
    [InlineData(0, CloseTier.Neutral)]
    [InlineData(1, CloseTier.Useful)]
    [InlineData(2, CloseTier.Valuable)]
    [InlineData(7, CloseTier.Valuable)]
    public void Scores_fall_in_five_tiers(int score, CloseTier tier)
    {
        Assert.Equal(tier, PressureRelief.Tier(Item(1, score, 100)));
    }

    [Fact]
    public void Protected_tabs_and_tabs_whose_audio_is_unknown_are_never_tiered_for_closing()
    {
        Assert.Equal(CloseTier.Protected, PressureRelief.Tier(Item(1, -3, 100, protectedBy: "audible")));
        Assert.Equal(CloseTier.Protected, PressureRelief.Tier(Item(2, -3, 100, alerts: [MacRead.MetadataUnavailable])));
    }

    [Theory]
    [InlineData(25, false, false, 0)] // between start and target, not started: hysteresis holds
    [InlineData(25, false, true, 500)] // the same, mid-run: keep going to the target
    [InlineData(20, false, false, 1000)] // at the start
    [InlineData(25, true, false, 500)] // critical starts it early
    [InlineData(30, true, false, 0)] // at the target there is nothing to do, critical or not
    [InlineData(null, true, false, 0)] // no reading, no relief
    public void Shortfall_starts_at_the_start_and_runs_to_the_target(int? free, bool critical, bool started, double expected)
    {
        Assert.Equal(expected, PressureRelief.Shortfall(Free(free, critical), Options, started));
    }

    [Theory]
    [InlineData(new double[0], false)] // no rates: never distress
    [InlineData(new[] { 1500.0 }, true)] // at the distress threshold
    [InlineData(new[] { 1499.0 }, false)]
    [InlineData(new[] { 2000.0, 700.0 }, true)] // between the thresholds after a distress: carries on
    [InlineData(new[] { 500.0, 700.0 }, false)] // between them from calm: does not start
    [InlineData(new[] { 2000.0, 700.0, 599.0 }, false)] // below calm: ends
    [InlineData(new[] { 2000.0, 599.0, 700.0 }, false)] // and stays ended until the threshold again
    [InlineData(new[] { 2000.0, -1.0, 700.0 }, false)] // a missing rate (-1 here) ends it too
    public void Distress_starts_at_its_threshold_and_ends_below_calm(double[] rates, bool expected)
    {
        Assert.Equal(expected, PressureRelief.Distressed(Swapping([.. rates.Select(rate => rate < 0 ? (double?)null : rate)]), Options));
    }

    [Fact]
    public void A_missing_rate_now_is_never_distress()
    {
        Assert.False(PressureRelief.Distressed(Swapping(5000, null), Options));
        Assert.False(PressureRelief.Distressed(Free(35), Options));
        Assert.Null(Free(35).SwapOutNow);
    }

    [Fact]
    public void Ceiling_rises_one_tier_under_critical_pressure_and_stays_in_range()
    {
        Assert.Equal(CloseTier.Neutral, Options.Ceiling(Free(15)));
        Assert.Equal(CloseTier.Useful, Options.Ceiling(Free(15, critical: true)));
        Assert.Equal(CloseTier.Valuable, (Options with { MaxTier = 5 }).Ceiling(Free(15, critical: true)));
    }

    [Fact]
    public void Batch_takes_the_lowest_tier_first_and_the_biggest_first_within_it()
    {
        var ranked = new[]
        {
            Item(1, 0, 900),
            Item(2, -1, 100),
            Item(3, -1, 300),
            Item(4, -2, 50),
            Item(5, 1, 2000), // above the ceiling
            Item(6, -3, 800, protectedBy: "pinned"),
            Item(7, -3, 0), // unloaded: closing frees nothing
            Item(8, -3, 700, selected: true),
        };

        var batch = PressureRelief.Batch(ranked, CloseTier.Neutral, 4, new HashSet<RuntimeId> { new([8]) });

        Assert.Equal([4, 3, 2, 1], batch.Closes.Select(close => close.Item.Tab.Index));
        Assert.Equal(1350, batch.Mb);
        Assert.Equal("tier 1 (spent), frees 50 MB", batch.Closes[0].Reason);
        Assert.Empty(PressureRelief.Batch(ranked, CloseTier.Neutral, 0).Closes);
    }

    [Fact]
    public void Tier_lines_count_every_tier_and_say_which_may_close()
    {
        var lines = PressureRelief.TierLines([Item(1, -2, 100), Item(2, 2, 1536), Item(3, 0, 10, protectedBy: "audible")], CloseTier.Neutral);

        Assert.Equal(6, lines.Count);
        Assert.Equal("  tier 0 protected   1 tabs     10 MB  never closed", lines[0]);
        Assert.Equal("  tier 1 spent       1 tabs    100 MB  may close", lines[1]);
        Assert.Equal("  tier 5 valuable    1 tabs   1.50 GB  kept at this pressure", lines[5]);
    }

    [Fact]
    public void Describe_names_the_free_share_and_critical_pressure()
    {
        Assert.Equal("free 18% of 9.77 GB, critical", PressureRelief.Describe(Free(18, critical: true)));
        Assert.Equal("free unknown of 9.77 GB", PressureRelief.Describe(Free(null)));
        Assert.Equal("free 35% of 9.77 GB, swapping out 1.46 GB/min", PressureRelief.Describe(Swapping(100, 1500)));
    }

    [Fact]
    public void Without_distress_the_line_says_how_fast_the_machine_is_swapping()
    {
        var run = new Run(Swapping(400));

        var outcome = run.Go();

        Assert.Equal("Not under pressure (free 35%, starts at 20% or critical; swapping out 400 MB/min, distress at 1500 MB/min); nothing to close", outcome.Stop);
        Assert.Equal(ReliefTrigger.None, outcome.Trigger);
        Assert.Equal(0, run.Reads);
    }

    [Fact]
    public void Distress_closes_one_budget_of_tabs_though_free_memory_is_above_the_target()
    {
        var run = new Run(Swapping(2000), tabs: [.. Enumerable.Range(1, 9).Select(id => Item(id, -2, 10 * id))]) { Options = Options with { BatchSize = 2, DistressCloses = 3 } };

        var outcome = run.Go();

        Assert.Equal(ReliefTrigger.Distress, outcome.Trigger);
        Assert.Equal([9, 8, 7], run.Closed); // biggest first; the reading never reaches a target, the budget stops it
        Assert.Equal("Closed this tick's 3 tabs for distress; the next sample's rate decides whether to go on", outcome.Stop);
        Assert.Contains("In distress: swapping out at or above 1500 MB/min since the last sample", run.Lines);
        Assert.Contains("Closing up to tier 3, at most 3 tabs", run.Lines);
    }

    [Fact]
    public void A_distress_dry_run_plans_its_budget()
    {
        var run = new Run(Swapping(2000), tabs: [.. Enumerable.Range(1, 9).Select(id => Item(id, -2, 10))]);

        Assert.Equal("Dry run: would close 4 tabs, 40 MB", run.Go(dryRun: true).Stop);
    }

    [Fact]
    public void The_daily_cap_holds_across_runs_and_triggers()
    {
        var spent = new Run(Free(5), tabs: [Item(1, -2, 10)]) { ClosedToday = 36 };
        var outcome = spent.Go();
        Assert.Equal("Reached the cap of 36 tabs a day (36 closed in the last 24 hours)", outcome.Stop);
        Assert.Equal(ReliefTrigger.Free, outcome.Trigger);
        Assert.Equal(0, spent.Reads);

        var nearly = new Run(Free(5), Free(5), tabs: [.. Enumerable.Range(1, 9).Select(id => Item(id, -2, 10))]) { ClosedToday = 34 };
        Assert.Equal("Reached the cap of 2 tabs this run", nearly.Go().Stop);
        Assert.Equal(2, nearly.Closed.Count);
    }

    [Fact]
    public void No_reading_does_nothing()
    {
        var run = new Run((PressureReading?)null);

        var outcome = run.Go();

        Assert.Equal("No free-memory reading on this platform; nothing to do", outcome.Stop);
        Assert.Equal(0, run.Reads);
    }

    [Fact]
    public void Without_pressure_nothing_is_read_from_chrome()
    {
        var run = new Run(Free(25));

        var outcome = run.Go();

        Assert.Equal("Not under pressure (free 25%, starts at 20% or critical); nothing to close", outcome.Stop);
        Assert.Equal(0, run.Reads);
    }

    [Fact]
    public void A_dry_run_without_pressure_plans_for_memory_at_the_start()
    {
        var run = new Run(Free(25), tabs: [Item(1, -1, 600), Item(2, -1, 500), Item(3, -1, 400)]);

        var outcome = run.Go(dryRun: true);

        // At 20% free the shortfall is 1000 MB: 600 then 500 covers it, so the third tab stays.
        Assert.Equal("Dry run: would close 2 tabs, 1.07 GB", outcome.Stop);
        Assert.Contains("Not under pressure; at 20% free a run would be short by 1000 MB", run.Lines);
        Assert.Empty(run.Closed);
    }

    [Fact]
    public void Relief_stops_once_memory_is_back_at_the_target()
    {
        var run = new Run(Free(15), Free(31), tabs: [Item(1, -2, 100), Item(2, -1, 100), Item(3, 0, 100)]) { Options = Options with { BatchSize = 2 } };

        var outcome = run.Go();

        Assert.Equal("Back at the target", outcome.Stop);
        Assert.Equal([1, 2], run.Closed);
        Assert.Equal(1, run.Settled);
        Assert.Contains("Back at the target. Closed 2 tabs, 200 MB", run.Lines);
    }

    [Fact]
    public void Relief_stops_when_the_closed_tabs_cover_the_shortfall_though_the_kernel_lags()
    {
        // 1500 MB short; the kernel still says 15% after the first batch, but the batch reported 1600 MB.
        var run = new Run(Free(15), Free(15), tabs: [Item(1, -2, 800), Item(2, -2, 800), Item(3, -2, 800)]) { Options = Options with { BatchSize = 2 } };

        var outcome = run.Go();

        Assert.Equal("Closed tabs account for the shortfall; the system will catch up", outcome.Stop);
        Assert.Equal(2, outcome.Closed);
        Assert.Equal(1600, outcome.FreedMb);
    }

    [Fact]
    public void A_batch_stops_at_the_tab_that_covers_what_is_still_short()
    {
        // 500 MB short (25% free mid-run would not start it; 25% at critical does): the first 600 MB tab covers it, so the
        // rest of the batch of four stays open, as the dry run says.
        var run = new Run(Free(25, critical: true), tabs: [Item(1, -2, 600), Item(2, -2, 400), Item(3, -2, 300), Item(4, -2, 200)]);

        var dry = run.Go(dryRun: true);
        var outcome = run.Go();

        Assert.Equal("Dry run: would close 1 tabs, 600 MB", dry.Stop);
        Assert.Equal([1], run.Closed);
        Assert.Equal("Closed tabs account for the shortfall; the system will catch up", outcome.Stop);
        Assert.Equal(["tab 2", "tab 3"], PressureRelief.Covering(PressureRelief.Batch(run.Ranked, CloseTier.Spent, 4), 601).Closes.Select(close => close.Item.Label));
    }

    [Fact]
    public void A_later_batch_covers_only_what_the_latest_reading_says_is_short()
    {
        // 2000 MB short; the first batch frees 1100 MB, but the next reading is only 200 MB short (memory came back from
        // elsewhere too), so the second batch stops at the 400 MB tab rather than covering the 900 MB the closes alone suggest.
        var run = new Run(Free(10), Free(28), Free(31), tabs: [Item(1, -2, 600), Item(2, -2, 500), Item(3, -2, 400), Item(4, -2, 300), Item(5, -2, 200)])
        {
            Options = Options with { BatchSize = 2 },
        };

        var outcome = run.Go();

        Assert.Equal([1, 2, 3], run.Closed);
        Assert.Equal("Back at the target", outcome.Stop);
    }

    [Fact]
    public void Relief_reads_and_ranks_again_between_batches_and_stops_at_the_cap()
    {
        var run = new Run(Free(5), Free(5), Free(5), tabs: [.. Enumerable.Range(1, 9).Select(id => Item(id, -2, 10))])
        {
            Options = Options with { BatchSize = 2, MaxCloses = 3 },
        };

        var outcome = run.Go();

        Assert.Equal("Reached the cap of 3 tabs this run", outcome.Stop);
        Assert.Equal([1, 2, 3], run.Closed);
        Assert.Equal(2, run.Reads);
    }

    [Fact]
    public void Relief_stops_when_nothing_is_left_at_this_pressure()
    {
        var run = new Run(Free(5), Free(5), tabs: [Item(1, -2, 10), Item(2, 2, 5000)]);

        var outcome = run.Go();

        Assert.Equal("Nothing left to close at this pressure", outcome.Stop);
        Assert.Equal([1], run.Closed);
    }

    [Fact]
    public void Relief_stops_when_blocked_and_when_no_close_succeeds()
    {
        var blocked = new Run(Free(5), tabs: [Item(1, -2, 10)]) { Block = "a call is live: camera" };
        Assert.Equal("Stopped: a call is live: camera", blocked.Go().Stop);
        Assert.Empty(blocked.Closed);

        var failing = new Run(Free(5), tabs: [Item(1, -2, 10)]) { Fail = true };
        var outcome = failing.Go();
        Assert.Equal("Stopped: no tab in the batch closed", outcome.Stop);
        Assert.Equal(1, outcome.Failed);
        Assert.Contains(failing.Lines, line => line.Contains("not closed: refused", StringComparison.Ordinal));
    }

    [Fact]
    public void Held_tabs_stay()
    {
        var run = new Run(Free(5), Free(5), tabs: [Item(1, -2, 10, selected: true), Item(2, -2, 10)]) { HoldSelected = true };

        _ = run.Go();

        Assert.Equal([2], run.Closed);
    }

    // Fake ports: readings in order (the last repeats), one window of tabs that closes remove.
    private sealed class Run(params PressureReading?[] readings)
    {
        private readonly List<RankedTab> _tabs = [];
        private int _reading;

        public Run(PressureReading? first, PressureReading? second, IEnumerable<RankedTab> tabs)
            : this(first, second)
        {
            _tabs.AddRange(tabs);
        }

        public Run(PressureReading? first, PressureReading? second, PressureReading? third, IEnumerable<RankedTab> tabs)
            : this(first, second, third)
        {
            _tabs.AddRange(tabs);
        }

        public Run(PressureReading? first, IEnumerable<RankedTab> tabs)
            : this(first)
        {
            _tabs.AddRange(tabs);
        }

        public ReliefOptions Options { get; init; } = new();

        public string? Block { get; init; }

        public bool Fail { get; init; }

        public bool HoldSelected { get; init; }

        public int ClosedToday { get; init; }

        public List<string> Lines { get; } = [];

        public List<int> Closed { get; } = [];

        public int Reads { get; private set; }

        public int Settled { get; private set; }

        public IReadOnlyList<RankedTab> Ranked => _tabs;

        public ReliefOutcome Go(bool dryRun = false) =>
            PressureRelief.Run(
                new ReliefPorts(
                    () => readings[Math.Min(_reading++, readings.Length - 1)],
                    () =>
                    {
                        Reads++;
                        return [];
                    },
                    _ => [.. _tabs],
                    HoldSelected ? _ => _tabs.Where(item => item.Tab.Selected).Select(item => item.Tab.RuntimeId).ToHashSet() : null,
                    _ => Block,
                    (batch, _) => [.. batch.Closes.Select(Close)],
                    () => Settled++,
                    Lines.Add)
                {
                    ClosedInLastDay = () => ClosedToday,
                },
                Options,
                dryRun);

        private AppliedClose Close(ReliefClose close)
        {
            if (Fail)
            {
                return new AppliedClose(close, false, "refused", TimeSpan.Zero);
            }

            _tabs.Remove(close.Item);
            Closed.Add(close.Item.Tab.Index);
            return new AppliedClose(close, true, "closed", TimeSpan.Zero);
        }
    }
}
