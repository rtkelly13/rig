using Microsoft.Data.Sqlite;
using Rig.Core.Bots;
using Rig.Core.Bots.Machines;
using Rig.Core.Storage;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Bots;

/// <summary>Tests for migration <c>012_factory_events</c> and <see cref="FactoryEventLedger"/>.</summary>
public sealed class FactoryEventLedgerTests : IDisposable
{
    private readonly TempDir _temp = new();

    private string DbPath => Path.Join(_temp.Path, "rig.db");

    public void Dispose() => _temp.Dispose();

    private static BotConfig ShepherdBot() => new(
        BotId: "shepherd",
        TrustZone: TrustZone.PublicOss,
        AllowedEffects: WorkMachineDefinition.PublicOssZoneEffects,
        CollectorModules: ValueList.Of("pr-shepherd"),
        AllowlistedReviewers: WorkMachineDefinition.DefaultAllowlistedReviewers);

    [Fact]
    public void Migration_012_enforces_unique_stream_seq_and_idempotency_key_constraints()
    {
        using var conn = RigDatabase.Open(DbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO factory_events(stream, seq, kind, actor, payload, idempotency_key, at)
            VALUES ('work/item-1', 1, 'triggered', 'system', '{}', 'key-1', '2026-12-30T00:00:00.000000Z')
            """;
        cmd.ExecuteNonQuery();

        // Duplicate (stream, seq) must fail.
        cmd.CommandText = """
            INSERT INTO factory_events(stream, seq, kind, actor, payload, idempotency_key, at)
            VALUES ('work/item-1', 1, 'triggered', 'system', '{}', 'key-2', '2026-12-30T00:00:01.000000Z')
            """;
        Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());

        // Duplicate idempotency_key must fail.
        cmd.CommandText = """
            INSERT INTO factory_events(stream, seq, kind, actor, payload, idempotency_key, at)
            VALUES ('work/item-1', 2, 'triggered', 'system', '{}', 'key-1', '2026-12-30T00:00:02.000000Z')
            """;
        Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
    }

    [Fact]
    public void Append_assigns_monotonic_sequences_and_deduplicates_by_idempotency_key()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var ledger = new FactoryEventLedger(DbPath, clock);

        var first = ledger.Append("work/item-1", "triggered", "system", "{\"a\":1}", "idem-1");
        var duplicate = ledger.Append("work/item-1", "triggered", "system", "{\"a\":999}", "idem-1");
        var second = ledger.Append("work/item-1", "precheck_passed", "bot", "{\"b\":2}", "idem-2");

        Assert.Equal(1, first.Seq);
        Assert.Equal(first, duplicate);
        Assert.Equal(2, second.Seq);
        Assert.True(ledger.HasIdempotencyKey("idem-1"));
        Assert.False(ledger.HasIdempotencyKey("missing-key"));

        var stream = ledger.ReadStream("work/item-1");
        Assert.Equal(2, stream.Count);
        Assert.Equal([1L, 2L], stream.Select(e => e.Seq));
    }

    [Fact]
    public void Append_refuses_human_only_event_from_bot_or_system_and_invalid_actor()
    {
        var ledger = new FactoryEventLedger(DbPath);

        Assert.Throws<InvalidOperationException>(() =>
            ledger.Append("bot/shepherd", "verdict", "bot", "{}", "bad-1"));
        Assert.Throws<InvalidOperationException>(() =>
            ledger.Append("bot/shepherd", "policy_merged", "system", "{}", "bad-2"));
        Assert.Throws<ArgumentException>(() =>
            ledger.Append("work/x", "triggered", "alien", "{}", "bad-3"));
    }

    [Fact]
    public void FoldWorkItem_replays_persisted_events_through_WorkMachine_skipping_effect_applied_markers()
    {
        var t0 = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock(t0);
        var ledger = new FactoryEventLedger(DbPath, clock);
        var bot = ShepherdBot();
        var pr = new PullRequestTarget("rtkelly-labs/Diffra", 42, "fix/shepherd");
        var target = new WorkTarget("rtkelly-labs/Diffra", "pr/42", PullRequest: pr);

        _ = ledger.AppendEvent("work/pr-42", new TriggeredEvent("shepherd", target, WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd), "k1", t0);
        _ = ledger.AppendEffectApplied("work/pr-42", "work/pr-42:1:0", "{\"ok\":true}", t0.AddSeconds(1));
        _ = ledger.AppendEvent("work/pr-42", new PrecheckPassedEvent(new WorkWatermark("sha1", "c1", "r1")), "k2", t0.AddSeconds(2));
        _ = ledger.AppendEvent("work/pr-42", new LeaseGrantedEvent("lease-1", new CapReservation(CapKind.OpenBotDraftsRepo, "lease-1")), "k3", t0.AddSeconds(3));
        _ = ledger.AppendEvent("work/pr-42", new CollectorReturnedEvent("pr-shepherd", ValueList.Of(new Claim("c1", "required-check", ClaimTrust.Trusted, true, "sha1", "check failed"))), "k4", t0.AddSeconds(4));
        _ = ledger.AppendEvent("work/pr-42", new BarrierClosedEvent(ValueList.Of("pr-shepherd"), ValueList.Empty<string>()), "k5", t0.AddSeconds(5));

        var folded = ledger.FoldWorkItem("work/pr-42", bot);

        Assert.Equal(WorkState.Judged, folded.State.Phase);
        Assert.Equal("lease-1", folded.State.LeaseId);
        Assert.Single(folded.State.CollectedClaims);
        Assert.Contains(folded.Effects, e => e.Effect.Kind == EffectKind.Classify);
    }

    [Fact]
    public void FoldBotStandDown_folds_calibration_reverts_verdicts_and_human_recovery_events()
    {
        var t0 = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var ledger = new FactoryEventLedger(DbPath, new ManualClock(t0));
        var bot = ShepherdBot();
        var human = HumanActor.Verified("rtkelly13");

        _ = ledger.AppendEvent("bot/shepherd", new CalibrationScoredEvent(0.55, 0.80), "cal-1", t0);
        var narrowed = ledger.FoldBotStandDown("shepherd", bot);
        Assert.Equal(StandDownLevel.Narrowed, narrowed.Flag);

        _ = ledger.AppendEvent("bot/shepherd", new RefinementCompletedEvent(Winner: false), "ref-1", t0.AddMinutes(1));
        _ = ledger.AppendEvent("bot/shepherd", new RefinementCompletedEvent(Winner: false), "ref-2", t0.AddMinutes(2));
        var quarantined = ledger.FoldBotStandDown("shepherd", bot);
        Assert.Equal(StandDownLevel.Quarantined, quarantined.Flag);

        _ = ledger.AppendEvent("bot/shepherd", new QuarantineLiftedEvent(human, "operator verified fix"), "lift-1", t0.AddMinutes(3));
        var cleared = ledger.FoldBotStandDown("shepherd", bot);
        Assert.Equal(StandDownLevel.Clear, cleared.Flag);
    }

    [Fact]
    public void Codec_round_trips_every_supported_WorkEvent_kind()
    {
        var t0 = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var ledger = new FactoryEventLedger(DbPath, new ManualClock(t0));
        var human = HumanActor.Verified("rtkelly13");
        var pr = new PullRequestTarget("rtkelly-labs/Diffra", 7, "feat/x");
        var target = new WorkTarget("rtkelly-labs/Diffra", "pr/7", pr);
        var claim = new Claim("c1", "lint", ClaimTrust.Trusted, true, "h1", "summary");
        var cluster = new ClaimCluster("cl1", "rtkelly-labs/Diffra:shepherd:1", "lint", ValueList.Of(claim), ChangeRequested: true);

        WorkEvent[] events =
        [
            new TriggeredEvent("shepherd", target, WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "c1", "r1")),
            new PrecheckSkippedEvent(new WorkWatermark("h1", "c1", "r1")),
            new LeaseGrantedEvent("l1", new CapReservation(CapKind.OpenBotDraftsRepo, "l1")),
            new LeaseDeniedEvent("l2", new CapReservation(CapKind.OpenBotDraftsRepo, "l2")),
            new CapacityFreedEvent(CapKind.OpenBotDraftsRepo),
            new LeaseExpiredEvent("l1"),
            new CollectorReturnedEvent("m1", ValueList.Of(claim)),
            new CollectorTimedOutEvent("m2"),
            new BarrierClosedEvent(ValueList.Of("m1"), ValueList.Of("m2")),
            new ResolvedEvent(ValueList.Of(cluster)),
            new VotesReturnedEvent("cl1", ValueList.Of(new Vote("v1", true, "ok"))),
            new EvidenceCheckedEvent(true, "rcpt", ValueList.Of("dotnet test"), "hash1"),
            new ChangeProducedEvent("diff1", "sha1", ValueList.Of("src/A.cs"), null),
            new EmittedEvent("f1", pr, "lint"),
            new EffectFailedEvent("k1", false, "transient"),
            new RevertAttributedEvent("rev1", pr),
            new CalibrationScoredEvent(0.9, 0.8),
            new RefinementCompletedEvent(true, "diff-pol"),
            new RunMissedEvent("2026-12-30T08:00Z"),
            new AgedOutEvent("f1"),
            new VerdictEvent(human, "f1", "lint", VerdictOutcome.Useful),
            new AnswerEvent(human, "q1", "option a", "A", Requeue: true),
            new LabelledReadyEvent(human, "rtkelly-labs/Diffra#12", ValueList.Of("dotnet test"), "testhash"),
            new QueuedToLandEvent(human, pr, false),
            new PolicyMergedEvent(human, "polsha"),
            new CategoryUnmutedEvent(human, "lint"),
            new QuarantineLiftedEvent(human, "fixed"),
        ];

        for (var i = 0; i < events.Length; i++)
        {
            var stored = ledger.AppendEvent("work/roundtrip", events[i], $"rt-{i}", t0.AddSeconds(i));
            var decoded = FactoryEventCodec.TryDecode(stored);
            Assert.Equal(events[i], decoded);
        }

        // Unknown custom bookkeeping kind decodes to null; tampered human-only event with system actor throws.
        var custom = ledger.Append("work/roundtrip", "custom_telemetry", "system", "{}", "custom-1", t0.AddHours(1));
        Assert.Null(FactoryEventCodec.TryDecode(custom));
        var tampered = custom with { Kind = "verdict", Actor = "bot" };
        Assert.Throws<InvalidOperationException>(() => FactoryEventCodec.TryDecode(tampered));
    }
}
