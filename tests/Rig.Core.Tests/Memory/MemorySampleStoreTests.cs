using Rig.Core.Memory;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Memory;

/// <summary><see cref="MemorySampleStore"/> against a temp <c>rig.db</c>: recording, pruning, the CPU baseline and the daily history.</summary>
public sealed class MemorySampleStoreTests : IDisposable
{
    private const long Megabyte = 1024 * 1024;
    private const long Second = 1_000_000_000L;
    private const string Claude = "/Users/me/.local/share/claude/versions/2.1.332";
    private const string Chrome = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";

    private readonly TempDir _temp = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));

    private string Db => Path.Join(_temp.Path, "rig.db");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Each_day_averages_its_samples_and_keeps_its_largest_families()
    {
        var store = new MemorySampleStore(Db, _clock);
        Record(store, Probe(PressureLevel.Normal, swapMb: 100, chromeMb: 400, "macOS 26.4"), families: 2, retentionDays: 90);
        _clock.Advance(TimeSpan.FromHours(1));
        Record(store, Probe(PressureLevel.Warning, swapMb: 300, chromeMb: 200, "macOS 27.2.1"), families: 2, retentionDays: 90);
        _clock.Advance(TimeSpan.FromDays(1));
        Record(store, Probe(PressureLevel.Critical, swapMb: 500, chromeMb: 0, "macOS 27.2.1"), families: 2, retentionDays: 90);

        var days = store.History(days: 7, top: 1);

        Assert.Equal(2, days.Count);
        var first = days[0];
        Assert.Equal(["macOS 26.4", "macOS 27.2.1"], first.OsVersions);
        Assert.Equal((2, 0.5, 200 * Megabyte, 300 * Megabyte), (first.Samples, first.PressuredShare, first.AverageSwapUsedBytes, first.PeakSwapUsedBytes));
        Assert.Equal([new FamilyAverage("Claude Code", 1000 * Megabyte)], first.Families);
        Assert.Equal(1.0, days[1].PressuredShare);
        Assert.Null(first.Cpu);
        Assert.Empty(first.CpuFamilies);
    }

    [Fact]
    public void Samples_past_retention_are_pruned_with_their_families()
    {
        var store = new MemorySampleStore(Db, _clock);
        Record(store, Probe(PressureLevel.Normal, 0, 400, "macOS 27.2.1"), families: 5, retentionDays: 3);
        _clock.Advance(TimeSpan.FromDays(4));

        Assert.Equal(1, Record(store, Probe(PressureLevel.Normal, 0, 400, "macOS 27.2.1"), families: 5, retentionDays: 3));

        var day = Assert.Single(store.History(days: 30, top: 5));
        Assert.Equal(1, day.Samples);
        using var connection = Rig.Core.Storage.RigDatabase.Open(Db, _clock);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM memory_families";
        Assert.Equal(2L, (long)command.ExecuteScalar()!);
    }

    [Fact]
    public void An_empty_history_is_no_days()
    {
        Assert.Empty(new MemorySampleStore(Db, _clock).History(days: 14, top: 5));
    }

    [Fact]
    public void A_sample_without_counters_leaves_no_baseline()
    {
        var store = new MemorySampleStore(Db, _clock);
        Assert.Null(store.Baseline());

        Record(store, Probe(PressureLevel.Normal, 0, 400, "macOS 27.2.1"), families: 5, retentionDays: 90);

        Assert.Null(store.Baseline());
    }

    [Fact]
    public void Recent_counters_come_oldest_first_with_a_null_for_a_sample_stored_without_them()
    {
        var store = new MemorySampleStore(Db, _clock);
        Assert.Empty(store.RecentCounters(8));
        var probe = Probe(PressureLevel.Normal, 0, chromeMb: 400, "macOS 27.2.1");
        Record(store, probe, families: 1, retentionDays: 90);
        probe.Counters = new MachineCounters(100 * Second, new CpuTicks(1, 1, 1, 1), new PagingCounters(1, 2, 3, 4));
        Record(store, probe, families: 1, retentionDays: 90);
        probe.Counters = new MachineCounters(200 * Second, new CpuTicks(1, 1, 1, 1), new PagingCounters(5, 6, 7, 8));
        Record(store, probe, families: 1, retentionDays: 90);

        var recent = store.RecentCounters(8);

        Assert.Equal(3, recent.Count);
        Assert.Null(recent[0]);
        Assert.Equal(new MachineCounters(100 * Second, null, new PagingCounters(1, 2, 3, 4)), recent[1]);
        Assert.Equal(200 * Second, recent[2]!.AwakeNanoseconds);
        Assert.Equal([recent[1], recent[2]], store.RecentCounters(2));
    }

    [Fact]
    public void The_next_sample_diffs_against_the_stored_baseline_and_history_carries_its_cpu()
    {
        var store = new MemorySampleStore(Db, _clock);
        var probe = Probe(PressureLevel.Normal, 0, chromeMb: 400, "macOS 27.2.1");
        probe.Counters = new MachineCounters(100 * Second, new CpuTicks(1000, 500, 8000, 0), new PagingCounters(0, 0, 10, 5));
        Record(store, probe, families: 1, retentionDays: 90);

        var baseline = store.Baseline();
        Assert.NotNull(baseline);
        Assert.Equal((100 * Second, 2), (baseline.Counters.AwakeNanoseconds, baseline.Processes.Count));
        Assert.Equal(new PagingCounters(0, 0, 10, 5), baseline.Counters.Paging);

        // Ten awake seconds later Chrome, the smaller family, has spent 5 s of CPU and Claude Code 1 s.
        _clock.Advance(TimeSpan.FromMinutes(5));
        probe.Spend(10, 1).Spend(20, 5);
        probe.Counters = new MachineCounters(110 * Second, new CpuTicks(1300, 600, 8600, 0), new PagingCounters(0, 4, 20, 5));
        Record(store, probe, families: 1, retentionDays: 90);

        var day = Assert.Single(store.History(days: 1, top: 2));
        Assert.NotNull(day.Cpu);
        Assert.Equal((0.4, 0.1, 0.4), (Math.Round(day.Cpu.AverageBusy, 9), Math.Round(day.Cpu.AverageSystem, 9), Math.Round(day.Cpu.PeakBusy, 9)));
        Assert.Equal([new FamilyCpu("Chrome", 0.5), new FamilyCpu("Claude Code", 0.1)], day.CpuFamilies);
    }

    private static int Record(MemorySampleStore store, FakeMemoryProbe probe, int families, int retentionDays)
    {
        var previous = store.Baseline();
        var snapshot = probe.Read();
        return store.Record(snapshot, MemoryAttribution.Attribute(snapshot, MemoryRules.Default(), previous), families, retentionDays);
    }

    private static FakeMemoryProbe Probe(PressureLevel pressure, long swapMb, long chromeMb, string os)
    {
        var probe = new FakeMemoryProbe
        {
            System = new SystemMemory(8L << 30, 0, 0, swapMb * Megabyte, 4L << 30, pressure, os),
        };
        probe.Add(10, 1, Claude, 1000, startedSeconds: 1);
        if (chromeMb > 0)
        {
            probe.Add(20, 1, Chrome, chromeMb, startedSeconds: 2);
        }

        return probe;
    }
}
