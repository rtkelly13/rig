using Rig.Core.Chrome;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Chrome;

/// <summary><see cref="ReliefLedger"/> against a temp <c>rig.db</c>: what relief closed in the last 24 hours.</summary>
public sealed class ReliefLedgerTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Closes_count_for_24_hours_and_a_run_that_closed_nothing_leaves_no_row()
    {
        var ledger = new ReliefLedger(Path.Join(_temp.Path, "rig.db"), _clock);
        Assert.Equal(0, ledger.ClosedInLastDay());

        ledger.Record(4, ReliefTrigger.Distress);
        _clock.Advance(TimeSpan.FromHours(12));
        ledger.Record(3, ReliefTrigger.Free);
        ledger.Record(0, ReliefTrigger.None);
        Assert.Equal(7, ledger.ClosedInLastDay());

        _clock.Advance(TimeSpan.FromHours(12) + TimeSpan.FromSeconds(1));
        Assert.Equal(3, ledger.ClosedInLastDay());
    }
}
