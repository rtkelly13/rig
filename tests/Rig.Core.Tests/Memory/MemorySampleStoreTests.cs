using Rig.Core.Memory;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Memory;

/// <summary><see cref="MemorySampleStore"/> against a temp <c>rig.db</c>: recording, pruning and the daily history.</summary>
public sealed class MemorySampleStoreTests : IDisposable
{
    private const long Megabyte = 1024 * 1024;

    private readonly TempDir _temp = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));

    private string Db => Path.Join(_temp.Path, "rig.db");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Each_day_averages_its_samples_and_keeps_its_largest_families()
    {
        var store = new MemorySampleStore(Db, _clock);
        store.Record(Report(PressureLevel.Normal, swapMb: 100, chromeMb: 400, "macOS 26.4"), families: 2, retentionDays: 90);
        _clock.Advance(TimeSpan.FromHours(1));
        store.Record(Report(PressureLevel.Warning, swapMb: 300, chromeMb: 200, "macOS 27.2.1"), families: 2, retentionDays: 90);
        _clock.Advance(TimeSpan.FromDays(1));
        store.Record(Report(PressureLevel.Critical, swapMb: 500, chromeMb: 0, "macOS 27.2.1"), families: 2, retentionDays: 90);

        var days = store.History(days: 7, top: 1);

        Assert.Equal(2, days.Count);
        var first = days[0];
        Assert.Equal(["macOS 26.4", "macOS 27.2.1"], first.OsVersions);
        Assert.Equal((2, 0.5, 200 * Megabyte, 300 * Megabyte), (first.Samples, first.PressuredShare, first.AverageSwapUsedBytes, first.PeakSwapUsedBytes));
        Assert.Equal([new FamilyAverage("Claude Code", 1000 * Megabyte)], first.Families);
        Assert.Equal(1.0, days[1].PressuredShare);
    }

    [Fact]
    public void Samples_past_retention_are_pruned_with_their_families()
    {
        var store = new MemorySampleStore(Db, _clock);
        store.Record(Report(PressureLevel.Normal, 0, 400, "macOS 27.2.1"), families: 5, retentionDays: 3);
        _clock.Advance(TimeSpan.FromDays(4));

        Assert.Equal(1, store.Record(Report(PressureLevel.Normal, 0, 400, "macOS 27.2.1"), families: 5, retentionDays: 3));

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

    private static MemoryReport Report(PressureLevel pressure, long swapMb, long chromeMb, string os)
    {
        var probe = new FakeMemoryProbe
        {
            System = new SystemMemory(8L << 30, 0, 0, swapMb * Megabyte, 4L << 30, pressure, os),
        };
        probe.Add(10, 1, "/Users/me/.local/share/claude/versions/2.1.332", 1000);
        if (chromeMb > 0)
        {
            probe.Add(20, 1, "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", chromeMb);
        }

        return MemoryAttribution.Attribute(probe.Read(), MemoryRules.Default());
    }
}
