using Rig.Core.Memory;

namespace Rig.Core.Tests.Memory;

/// <summary><see cref="CpuRates"/>: intervals, per-process diffs and machine shares from two readings of cumulative counters.</summary>
public sealed class CpuRatesTests
{
    private const long Second = 1_000_000_000L;

    private static readonly DateTimeOffset At = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(100L, 400L, 300L)]
    [InlineData(400L, 100L, null)] // the clock went backwards: a reboot
    [InlineData(100L, 100L, null)]
    [InlineData(0L, 3601L, null)] // past an hour
    [InlineData(0L, 3600L, 3600L)]
    public void An_interval_is_the_awake_time_between_readings_within_an_hour(long beforeSeconds, long nowSeconds, long? expectedSeconds)
    {
        var interval = CpuRates.Interval(Counters(nowSeconds), Baseline(Counters(beforeSeconds)));

        Assert.Equal(expectedSeconds * Second, interval);
    }

    [Fact]
    public void There_is_no_interval_without_both_readings()
    {
        Assert.Null(CpuRates.Interval(null, Baseline(Counters(1))));
        Assert.Null(CpuRates.Interval(Counters(1), null));
    }

    [Fact]
    public void A_process_is_diffed_against_its_own_reading_and_a_new_one_counts_in_full()
    {
        var previous = Baseline(Counters(100), (new ProcessKey(10, 5 * Second), 2 * Second));

        Assert.Equal(3 * Second, CpuRates.Spent(Process(10, startedSeconds: 5, cpuSeconds: 5), previous));
        Assert.Equal(4 * Second, CpuRates.Spent(Process(10, startedSeconds: 150, cpuSeconds: 4), previous)); // pid reused since
        Assert.Equal(0, CpuRates.Spent(Process(20, startedSeconds: 50, cpuSeconds: 9), previous)); // there before, but unread
        Assert.Equal(0, CpuRates.Spent(Process(10, startedSeconds: 5, cpuSeconds: 1), previous)); // never negative
    }

    [Fact]
    public void Machine_shares_count_nice_as_user_and_survive_a_tick_wrap()
    {
        var before = Counters(100, new CpuTicks(uint.MaxValue - 9L, 100, 1000, 0));
        var now = Counters(110, new CpuTicks(20, 120, 1030, 20)); // user wrapped: 10 + 20, and 20 nice

        var cpu = CpuRates.Machine(now, Baseline(before), cores: 8);

        Assert.NotNull(cpu);
        Assert.Equal((10 * Second, 0.5, 0.2, 8), (cpu.IntervalNanoseconds, cpu.User, cpu.System, cpu.Cores));
        Assert.Equal(0.7, cpu.Busy, 9);
    }

    [Fact]
    public void There_is_no_machine_share_without_ticks_on_both_readings()
    {
        Assert.Null(CpuRates.Machine(Counters(110), Baseline(Counters(100, new CpuTicks(1, 1, 1, 1))), 8));
        Assert.Null(CpuRates.Machine(Counters(110, new CpuTicks(1, 1, 1, 1)), Baseline(Counters(100)), 8));
    }

    [Fact]
    public void Swap_out_rates_are_mb_per_awake_minute_between_consecutive_readings()
    {
        const long Page = 16384; // 64 pages to the MB
        static MachineCounters? At(long seconds, long swapOuts) => new MachineCounters(seconds * Second, null, new PagingCounters(0, swapOuts, 0, 0));

        var rates = CpuRates.SwapOutMbPerMinute(
            [
                At(0, 0),
                At(60, 64 * 300), // 300 MB in a minute
                At(180, 64 * 900), // 600 MB more in two minutes
                null, // stored without counters
                At(300, 64 * 1000),
                Counters(360), // no paging counters
                At(420, 64 * 1100),
                At(4100, 64 * 1200), // past an hour
                At(4160, 64 * 1100), // the counter went backwards
                At(4220, 64 * 1200), // 100 MB in a minute
                At(4250, 64 * 1300), // half a minute: too short to say
            ],
            Page);

        Assert.Equal([300.0, 300.0, null, null, null, null, null, null, 100.0, null], rates);
        Assert.Empty(CpuRates.SwapOutMbPerMinute([At(0, 0)], Page));
    }

    [Fact]
    public void A_snapshot_without_counters_leaves_no_baseline()
    {
        var system = new SystemMemory(1, 0, 0, 0, 0, PressureLevel.Normal, "test");
        Assert.Null(CpuRates.Baseline(new MemorySnapshot(system, [Process(1, 0, 1)], 0, HasParents: true), At));

        var baseline = CpuRates.Baseline(new MemorySnapshot(system, [Process(1, 3, 2)], 0, HasParents: true, Counters(9)), At);

        Assert.NotNull(baseline);
        Assert.Equal(2 * Second, baseline.Processes[new ProcessKey(1, 3 * Second)]);
    }

    private static MachineCounters Counters(long awakeSeconds, CpuTicks? ticks = null) => new(awakeSeconds * Second, ticks, Paging: null);

    private static CpuBaseline Baseline(MachineCounters counters, params (ProcessKey Key, long Cpu)[] processes) =>
        new(At, counters, processes.ToDictionary(process => process.Key, process => process.Cpu));

    private static ProcessUsage Process(int pid, long startedSeconds, double cpuSeconds) =>
        new(pid, 1, "/usr/bin/x", "", 1, (long)(cpuSeconds * Second), startedSeconds * Second);
}
