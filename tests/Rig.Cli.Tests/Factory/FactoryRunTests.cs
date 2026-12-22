using Rig.Cli.Factory;
using Rig.Core.Storage;
using Rig.Core.Tests;

namespace Rig.Cli.Tests.Factory;

/// <summary><c>rig factory run</c> over a temp rig.db. A harness effect is left waiting.</summary>
public sealed class FactoryRunTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();
    private readonly TimeProvider _clock = new FixedClock(new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero));

    private string Db => Path.Join(_dir.Path, "rig.db");

    public void Dispose()
    {
        _out.Dispose();
        _error.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void An_unchanged_watermark_is_skipped_and_a_move_with_no_gate_is_recorded()
    {
        var first = new FactoryRunRequest("shepherd", "rtkelly13/rig", "shepherd", "head-1 checks=pass", null, null, null, false);
        Assert.Equal(0, FactoryRun.Execute(Db, first, _out, _error, _clock));
        Assert.Equal("observed\n", _out.ToString());

        _out.GetStringBuilder().Clear();
        Assert.Equal(0, FactoryRun.Execute(Db, first, _out, _error, _clock));
        Assert.Equal("skipped\n", _out.ToString());
        Assert.Empty(new FactoryLedger(Db).Read("work/anything"));
    }

    [Fact]
    public void A_conflict_on_the_owners_pull_request_is_surfaced_and_triage_waits_to_produce_a_change()
    {
        var request = new FactoryRunRequest("shepherd", "rtkelly13/rig", "shepherd", "head-2 conflict", "1842", "ConflictNotHead", "owner", false);

        Assert.Equal(0, FactoryRun.Execute(Db, request, _out, _error, _clock));
        var text = _out.ToString();
        Assert.Contains("finding ", text, StringComparison.Ordinal);
        Assert.Contains("surfaced", text, StringComparison.Ordinal);
        Assert.Contains("phase=Asking", text, StringComparison.Ordinal);
        Assert.Contains("phase=Changing", text, StringComparison.Ordinal);
        Assert.Contains("waiting ProduceChange ", text, StringComparison.Ordinal);

        var ledger = new FactoryLedger(Db);
        var before = ledger.Read(Stream(text, "phase=Asking")).Count + ledger.Read(Stream(text, "phase=Changing")).Count;
        _out.GetStringBuilder().Clear();
        Assert.Equal(0, FactoryRun.Execute(Db, request, _out, _error, _clock));
        var after = ledger.Read(Stream(_out.ToString(), "phase=Asking")).Count + ledger.Read(Stream(_out.ToString(), "phase=Changing")).Count;
        Assert.Equal(before, after);
        Assert.DoesNotContain("finding ", _out.ToString(), StringComparison.Ordinal);

        _out.GetStringBuilder().Clear();
        Assert.Equal(0, FactoryRun.Brief(Db, _out));
        Assert.Contains(WorkId(text, "phase=Asking"), _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_blocking_check_waits_for_one_fix_and_another_author_is_not_triaged()
    {
        var check = new FactoryRunRequest("shepherd", "rtkelly13/rig", "shepherd", "head-3 checks=fail", "1842", "CheckFailed", "owner", false);
        Assert.Equal(0, FactoryRun.Execute(Db, check, _out, _error, _clock));
        Assert.Contains("waiting ProduceChange ", _out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("phase=Asking", _out.ToString(), StringComparison.Ordinal);

        _out.GetStringBuilder().Clear();
        var other = new FactoryRunRequest("shepherd", "rtkelly13/rig", "shepherd", "head-4 conflict", "1843", "ConflictNotHead", "other", false);
        Assert.Equal(0, FactoryRun.Execute(Db, other, _out, _error, _clock));
        Assert.Contains("phase=Asking", _out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("waiting ProduceChange ", _out.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, _error.ToString());
    }

    [Fact]
    public void A_refused_pull_exits_1()
    {
        var request = new FactoryRunRequest("shepherd", "rtkelly13/rig", "brief", "head-1", null, "NotAGate", "person", false);
        Assert.Equal(1, FactoryRun.Execute(Db, request, _out, _error, _clock));
        Assert.Equal("trigger is shepherd or triage\n", _error.ToString());
    }

    private static string WorkId(string text, string phase)
    {
        var line = text.Split('\n').Single(candidate => candidate.Contains(phase, StringComparison.Ordinal));
        return line.Split(' ')[0]["work/".Length..];
    }

    private static string Stream(string text, string phase) => "work/" + WorkId(text, phase);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
