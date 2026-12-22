using Rig.Core.Storage;

namespace Rig.Core.Tests.Storage;

/// <summary><see cref="FactoryLedger"/> against a temp rig.db: append, lease, watermark and the brief.</summary>
public sealed class FactoryLedgerTests : IDisposable
{
    private readonly TempDir temp = new();

    private string Db => Path.Join(temp.Path, "rig.db");

    public void Dispose() => temp.Dispose();

    [Fact]
    public void An_event_is_appended_once_and_a_lease_stays_with_its_id()
    {
        var ledger = new FactoryLedger(Db);
        var row = new FactoryEventRow("work/a", 1, "Triggered", "System", "{}", "work/a:1", "2026-12-22T00:00:00.0000000+00:00");

        Assert.True(ledger.Append(row));
        Assert.False(ledger.Append(row));
        var read = Assert.Single(ledger.Read("work/a"));
        Assert.Equal(row, read);

        Assert.True(ledger.TryAcquire("a", "lease-a"));
        Assert.True(ledger.TryAcquire("a", "lease-a"));
        Assert.False(ledger.TryAcquire("a", "lease-b"));
        ledger.Release("a");
        Assert.True(ledger.TryAcquire("a", "lease-b"));
    }

    [Fact]
    public void The_brief_lists_surfaced_findings_and_leaves_a_held_idea_out()
    {
        var ledger = new FactoryLedger(Db);
        ledger.RecordFinding("work/a:1:0", "a", heldForLater: false, "2026-12-22T00:00:00.0000000+00:00");
        ledger.RecordFinding("work/b:1:0", "b", heldForLater: true, "2026-12-22T00:00:01.0000000+00:00");
        ledger.RecordFinding("work/a:1:0", "a", heldForLater: false, "2026-12-22T00:00:02.0000000+00:00");
        ledger.SaveWatermark("shepherd", "rtkelly13/rig", "head-1", "2026-12-22T00:00:00.0000000+00:00");

        Assert.Equal(["a"], ledger.Surfaced(5));
        Assert.Equal("head-1", ledger.Watermark("shepherd", "rtkelly13/rig"));
        Assert.False(ledger.IsCarried("work/a:1:0"));
        ledger.MarkCarried("work/a:1:0", "work/a", "2026-12-22T00:00:00.0000000+00:00");
        Assert.True(ledger.IsCarried("work/a:1:0"));
    }
}
