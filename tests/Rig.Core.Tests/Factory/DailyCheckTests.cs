using Rig.Core.Factory;

namespace Rig.Core.Tests.Factory;

/// <summary>The daily watermark check. The same inputs stay the same item.</summary>
public sealed class DailyCheckTests
{
    [Fact]
    public void An_unchanged_watermark_starts_nothing_and_a_gate_starts_an_item()
    {
        Assert.Equal(DailyObservation.Start, DailyCheck.Decide(null, "head-1 checks=fail", namedGate: true));
        Assert.Equal(DailyObservation.Recorded, DailyCheck.Decide(null, "head-1 checks=pass", namedGate: false));
        Assert.Equal(DailyObservation.Unchanged, DailyCheck.Decide("head-1 checks=pass", "head-1 checks=pass", namedGate: true));
        Assert.Equal(DailyObservation.Start, DailyCheck.Decide("head-1 checks=pass", "head-2 checks=fail", namedGate: true));
    }

    [Fact]
    public void The_work_id_is_sixteen_hex_characters_and_it_changes_with_the_trigger()
    {
        var shepherd = DailyCheck.WorkId("shepherd", "rtkelly13/rig", "1842", "head-1", "ConflictNotHead", "Shepherd");
        var again = DailyCheck.WorkId("shepherd", "rtkelly13/rig", "1842", "head-1", "ConflictNotHead", "Shepherd");
        var triage = DailyCheck.WorkId("shepherd", "rtkelly13/rig", "1842", "head-1", "ConflictNotHead", "Triage");

        Assert.Equal(shepherd, again);
        Assert.NotEqual(shepherd, triage);
        Assert.Equal(16, shepherd.Length);
        Assert.Matches("^[0-9a-f]{16}$", shepherd);
    }

    [Fact]
    public void Every_event_round_trips_and_a_bad_payload_is_refused()
    {
        WorkEvent[] events =
        [
            new Triggered("shepherd", "rtkelly13/rig", TriggerKind.Shepherd, "1842", PullGate.CheckFailed, "thread", PullAuthor.Owner, true),
            new PrecheckPassed("head-1"),
            new PrecheckSkipped("head-1"),
            new LeaseGranted("lease-1"),
            new LeaseDenied("lease"),
            new CapacityFreed("drafts"),
            new LeaseExpired("lease-1"),
            new CollectorReturned("module"),
            new CollectorTimedOut("module"),
            new BarrierClosed(1, 0),
            new Resolved(JudgeCall.Hold, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false, Idea: true),
            new VotesReturned(JudgeCall.Change, Receipt: true, UntrustedOnly: false, Idea: true),
            new EvidenceChecked(Passed: false, TestsIntact: true),
            new ChangeProduced(null, AddsSurface: true, TouchesImmutable: false),
            new ReviewReturned(ReviewCall.Ask),
            new GateObserved(PullGate.CodeRabbit, "PRRT_1"),
            new Emitted("finding", "1842"),
            new EffectFailed("work/a:1:0", Fatal: true),
            new Verdict("finding", Useful: false),
            new Answer("yes"),
            new LabelledReady("9", "dotnet test", "hash"),
            new QueuedToLand("1842"),
            new RevertAttributed("abc", "1842"),
            new CalibrationScored(1, 2),
            new RefinementCompleted(Winner: false),
            new PolicyMerged("abc"),
            new CategoryUnmuted("style"),
            new QuarantineLifted("reviewed"),
            new RunMissed("night"),
            new AgedOut("finding"),
        ];

        foreach (var happened in events)
        {
            Assert.Equal(happened, WorkEvents.Read(WorkEvents.Write(happened)));
        }

        Assert.Throws<InvalidDataException>(() => WorkEvents.Read("null"));
        Assert.Throws<InvalidDataException>(() => WorkEvents.Read("{ }"));
    }
}
