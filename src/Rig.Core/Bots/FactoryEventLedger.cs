using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Rig.Core.Bots.Machines;
using Rig.Core.Storage;

namespace Rig.Core.Bots;

/// <summary>One persisted event row from <c>factory_events</c>.</summary>
/// <param name="Id">Auto-increment primary key.</param>
/// <param name="Stream">Stream identifier (for example, <c>work/&lt;id&gt;</c> or <c>bot/&lt;id&gt;</c>).</param>
/// <param name="Seq">Monotonic per-stream sequence number.</param>
/// <param name="Kind">Event kind discriminator.</param>
/// <param name="Actor">Event author (<c>bot</c>, <c>human</c>, or <c>system</c>).</param>
/// <param name="PayloadJson">Serialized JSON payload.</param>
/// <param name="IdempotencyKey">Globally unique idempotency key.</param>
/// <param name="At">UTC event timestamp.</param>
public sealed record StoredFactoryEvent(
    long Id,
    string Stream,
    long Seq,
    string Kind,
    string Actor,
    string PayloadJson,
    string IdempotencyKey,
    DateTimeOffset At);

/// <summary>
/// Encodes and decodes ADR 0031 <see cref="WorkEvent"/> payloads for persistence in <c>factory_events</c>.
/// </summary>
public static class FactoryEventCodec
{
    /// <summary>Host bookkeeping event kind emitted after an effect completes idempotently.</summary>
    public const string EffectAppliedKind = "effect_applied";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly HashSet<string> HumanOnlyKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "verdict",
        "answer",
        "labelled_ready",
        "queued_to_land",
        "policy_merged",
        "category_unmuted",
        "quarantine_lifted",
    };

    /// <summary>Whether <paramref name="kind"/> may only be authored by a verified <c>human</c> actor.</summary>
    public static bool IsHumanOnlyKind(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        return HumanOnlyKinds.Contains(kind);
    }

    /// <summary>Serializes a <see cref="WorkEvent"/> into its canonical kind, actor, and JSON payload.</summary>
    public static (string Kind, string Actor, string PayloadJson) Encode(WorkEvent workEvent)
    {
        ArgumentNullException.ThrowIfNull(workEvent);
        var actor = workEvent is HumanEvent ? "human" : "system";
        return workEvent switch
        {
            TriggeredEvent e => ("triggered", actor, Serialize(e)),
            PrecheckPassedEvent e => ("precheck_passed", actor, Serialize(e)),
            PrecheckSkippedEvent e => ("precheck_skipped", actor, Serialize(e)),
            LeaseGrantedEvent e => ("lease_granted", actor, Serialize(e)),
            LeaseDeniedEvent e => ("lease_denied", actor, Serialize(e)),
            CapacityFreedEvent e => ("capacity_freed", actor, Serialize(e)),
            LeaseExpiredEvent e => ("lease_expired", actor, Serialize(e)),
            CollectorReturnedEvent e => ("collector_returned", actor, Serialize(new CollectorReturnedWire(e.Module, [.. e.Claims]))),
            CollectorTimedOutEvent e => ("collector_timed_out", actor, Serialize(e)),
            BarrierClosedEvent e => ("barrier_closed", actor, Serialize(new BarrierClosedWire([.. e.ModulesReturned], [.. e.ModulesMissing]))),
            ResolvedEvent e => ("resolved", actor, Serialize(new ResolvedWire([.. e.Clusters.Select(ToWire)]))),
            VotesReturnedEvent e => ("votes_returned", actor, Serialize(new VotesReturnedWire(e.ClusterId, [.. e.Votes]))),
            EvidenceCheckedEvent e => ("evidence_checked", actor, Serialize(new EvidenceCheckedWire(e.Passed, e.Receipt, [.. e.CommandsExecuted], e.ObservedTestFileHash))),
            ChangeProducedEvent e => ("change_produced", actor, Serialize(new ChangeProducedWire(e.DiffHash, e.CommitSha, e.TouchedPaths is { } paths ? [.. paths] : null, e.ProducerQuestion))),
            EmittedEvent e => ("emitted", actor, Serialize(e)),
            EffectFailedEvent e => ("effect_failed", actor, Serialize(e)),
            RevertAttributedEvent e => ("revert_attributed", actor, Serialize(e)),
            CalibrationScoredEvent e => ("calibration_scored", actor, Serialize(e)),
            RefinementCompletedEvent e => ("refinement_completed", actor, Serialize(e)),
            RunMissedEvent e => ("run_missed", actor, Serialize(e)),
            AgedOutEvent e => ("aged_out", actor, Serialize(e)),
            VerdictEvent e => ("verdict", actor, Serialize(new VerdictWire(e.HumanActor.Login, e.FindingId, e.Category, e.Outcome))),
            AnswerEvent e => ("answer", actor, Serialize(new AnswerWire(e.HumanActor.Login, e.QuestionId, e.Response, e.ChosenOption, e.Requeue))),
            LabelledReadyEvent e => ("labelled_ready", actor, Serialize(new LabelledReadyWire(e.HumanActor.Login, e.IssueRef, [.. e.FrozenCommands], e.TestFileHash))),
            QueuedToLandEvent e => ("queued_to_land", actor, Serialize(new QueuedToLandWire(e.HumanActor.Login, e.PullRequest, e.RepositoryHasMergeQueue))),
            PolicyMergedEvent e => ("policy_merged", actor, Serialize(new PolicyMergedWire(e.HumanActor.Login, e.PolicyCommit))),
            CategoryUnmutedEvent e => ("category_unmuted", actor, Serialize(new CategoryUnmutedWire(e.HumanActor.Login, e.Category))),
            QuarantineLiftedEvent e => ("quarantine_lifted", actor, Serialize(new QuarantineLiftedWire(e.HumanActor.Login, e.Reason))),
            _ => throw new InvalidOperationException($"Unsupported work event type '{workEvent.GetType().Name}'."),
        };
    }

    /// <summary>
    /// Decodes a stored event into a <see cref="WorkEvent"/>, or returns <see langword="null"/> for host bookkeeping
    /// events such as <see cref="EffectAppliedKind"/>.
    /// </summary>
    public static WorkEvent? TryDecode(StoredFactoryEvent stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (stored.Kind.Equals(EffectAppliedKind, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (IsHumanOnlyKind(stored.Kind) && !stored.Actor.Equals("human", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Event '{stored.Kind}' requires actor 'human', but stored actor was '{stored.Actor}'.");
        }

        return stored.Kind.ToLowerInvariant() switch
        {
            "triggered" => Deserialize<TriggeredEvent>(stored.PayloadJson),
            "precheck_passed" => Deserialize<PrecheckPassedEvent>(stored.PayloadJson),
            "precheck_skipped" => Deserialize<PrecheckSkippedEvent>(stored.PayloadJson),
            "lease_granted" => Deserialize<LeaseGrantedEvent>(stored.PayloadJson),
            "lease_denied" => Deserialize<LeaseDeniedEvent>(stored.PayloadJson),
            "capacity_freed" => Deserialize<CapacityFreedEvent>(stored.PayloadJson),
            "lease_expired" => Deserialize<LeaseExpiredEvent>(stored.PayloadJson),
            "collector_returned" => FromWire(Deserialize<CollectorReturnedWire>(stored.PayloadJson)),
            "collector_timed_out" => Deserialize<CollectorTimedOutEvent>(stored.PayloadJson),
            "barrier_closed" => FromWire(Deserialize<BarrierClosedWire>(stored.PayloadJson)),
            "resolved" => FromWire(Deserialize<ResolvedWire>(stored.PayloadJson)),
            "votes_returned" => FromWire(Deserialize<VotesReturnedWire>(stored.PayloadJson)),
            "evidence_checked" => FromWire(Deserialize<EvidenceCheckedWire>(stored.PayloadJson)),
            "change_produced" => FromWire(Deserialize<ChangeProducedWire>(stored.PayloadJson)),
            "emitted" => Deserialize<EmittedEvent>(stored.PayloadJson),
            "effect_failed" => Deserialize<EffectFailedEvent>(stored.PayloadJson),
            "revert_attributed" => Deserialize<RevertAttributedEvent>(stored.PayloadJson),
            "calibration_scored" => Deserialize<CalibrationScoredEvent>(stored.PayloadJson),
            "refinement_completed" => Deserialize<RefinementCompletedEvent>(stored.PayloadJson),
            "run_missed" => Deserialize<RunMissedEvent>(stored.PayloadJson),
            "aged_out" => Deserialize<AgedOutEvent>(stored.PayloadJson),
            "verdict" => FromWire(Deserialize<VerdictWire>(stored.PayloadJson)),
            "answer" => FromWire(Deserialize<AnswerWire>(stored.PayloadJson)),
            "labelled_ready" => FromWire(Deserialize<LabelledReadyWire>(stored.PayloadJson)),
            "queued_to_land" => FromWire(Deserialize<QueuedToLandWire>(stored.PayloadJson)),
            "policy_merged" => FromWire(Deserialize<PolicyMergedWire>(stored.PayloadJson)),
            "category_unmuted" => FromWire(Deserialize<CategoryUnmutedWire>(stored.PayloadJson)),
            "quarantine_lifted" => FromWire(Deserialize<QuarantineLiftedWire>(stored.PayloadJson)),
            _ => null,
        };
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, JsonOptions)
        ?? throw new InvalidDataException($"Could not deserialize factory event payload as {typeof(T).Name}.");

    private static ClaimClusterWire ToWire(ClaimCluster cluster) =>
        new(
            cluster.ClusterId,
            cluster.FindingId,
            cluster.Category,
            [.. cluster.Claims],
            cluster.IsAmbiguous,
            cluster.PriorRejectionsCount,
            cluster.IsSuppressed,
            cluster.RequiresHumanDecision,
            cluster.ChangeRequested);

    private static CollectorReturnedEvent FromWire(CollectorReturnedWire w) =>
        new(w.Module, new ValueList<Claim>(w.Claims));

    private static BarrierClosedEvent FromWire(BarrierClosedWire w) =>
        new(new ValueList<string>(w.ModulesReturned), new ValueList<string>(w.ModulesMissing));

    private static ResolvedEvent FromWire(ResolvedWire w) =>
        new(new ValueList<ClaimCluster>(w.Clusters.Select(c => new ClaimCluster(
            c.ClusterId,
            c.FindingId,
            c.Category,
            new ValueList<Claim>(c.Claims),
            c.IsAmbiguous,
            c.PriorRejectionsCount,
            c.IsSuppressed,
            c.RequiresHumanDecision,
            c.ChangeRequested))));

    private static VotesReturnedEvent FromWire(VotesReturnedWire w) =>
        new(w.ClusterId, new ValueList<Vote>(w.Votes));

    private static EvidenceCheckedEvent FromWire(EvidenceCheckedWire w) =>
        new(w.Passed, w.Receipt, new ValueList<string>(w.CommandsExecuted), w.ObservedTestFileHash);

    private static ChangeProducedEvent FromWire(ChangeProducedWire w) =>
        new(w.DiffHash, w.CommitSha, w.TouchedPaths is { } paths ? new ValueList<string>(paths) : null, w.ProducerQuestion);

    private static VerdictEvent FromWire(VerdictWire w) =>
        new(HumanActor.Verified(w.HumanLogin), w.FindingId, w.Category, w.Outcome);

    private static AnswerEvent FromWire(AnswerWire w) =>
        new(HumanActor.Verified(w.HumanLogin), w.QuestionId, w.Response, w.ChosenOption, w.Requeue);

    private static LabelledReadyEvent FromWire(LabelledReadyWire w) =>
        new(HumanActor.Verified(w.HumanLogin), w.IssueRef, new ValueList<string>(w.FrozenCommands), w.TestFileHash);

    private static QueuedToLandEvent FromWire(QueuedToLandWire w) =>
        new(HumanActor.Verified(w.HumanLogin), w.PullRequest, w.RepositoryHasMergeQueue);

    private static PolicyMergedEvent FromWire(PolicyMergedWire w) =>
        new(HumanActor.Verified(w.HumanLogin), w.PolicyCommit);

    private static CategoryUnmutedEvent FromWire(CategoryUnmutedWire w) =>
        new(HumanActor.Verified(w.HumanLogin), w.Category);

    private static QuarantineLiftedEvent FromWire(QuarantineLiftedWire w) =>
        new(HumanActor.Verified(w.HumanLogin), w.Reason);

    private sealed record CollectorReturnedWire(string Module, List<Claim> Claims);

    private sealed record BarrierClosedWire(List<string> ModulesReturned, List<string> ModulesMissing);

    private sealed record ClaimClusterWire(
        string ClusterId,
        string FindingId,
        string Category,
        List<Claim> Claims,
        bool IsAmbiguous,
        int PriorRejectionsCount,
        bool IsSuppressed,
        bool RequiresHumanDecision,
        bool ChangeRequested);

    private sealed record ResolvedWire(List<ClaimClusterWire> Clusters);

    private sealed record VotesReturnedWire(string ClusterId, List<Vote> Votes);

    private sealed record EvidenceCheckedWire(bool Passed, string? Receipt, List<string> CommandsExecuted, string? ObservedTestFileHash);

    private sealed record ChangeProducedWire(string DiffHash, string? CommitSha, List<string>? TouchedPaths, string? ProducerQuestion);

    private sealed record VerdictWire(string HumanLogin, string FindingId, string Category, VerdictOutcome Outcome);

    private sealed record AnswerWire(string HumanLogin, string QuestionId, string Response, string? ChosenOption, bool Requeue);

    private sealed record LabelledReadyWire(string HumanLogin, string IssueRef, List<string> FrozenCommands, string TestFileHash);

    private sealed record QueuedToLandWire(string HumanLogin, PullRequestTarget PullRequest, bool RepositoryHasMergeQueue);

    private sealed record PolicyMergedWire(string HumanLogin, string PolicyCommit);

    private sealed record CategoryUnmutedWire(string HumanLogin, string Category);

    private sealed record QuarantineLiftedWire(string HumanLogin, string Reason);
}

/// <summary>
/// Append-only SQLite event ledger over <c>factory_events</c> (ADR 0031, migration <c>012_factory_events</c>).
/// Enforces <c>UNIQUE(stream, seq)</c> and idempotent <c>UNIQUE(idempotency_key)</c> writes, and folds
/// <c>work/&lt;id&gt;</c> and <c>bot/&lt;id&gt;</c> streams through <see cref="WorkMachine"/> and
/// <see cref="StandDownProjection"/>.
/// </summary>
public sealed class FactoryEventLedger
{
    private static readonly HashSet<string> ValidActors = new(StringComparer.Ordinal) { "bot", "human", "system" };

    private readonly string _dbPath;
    private readonly TimeProvider _clock;

    /// <summary>Creates a ledger backed by the rig SQLite database at <paramref name="dbPath"/>.</summary>
    public FactoryEventLedger(string dbPath, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        _dbPath = dbPath;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Transactionally appends one event to <paramref name="stream"/>. If <paramref name="idempotencyKey"/> already
    /// exists, returns the existing <see cref="StoredFactoryEvent"/> without inserting a duplicate.
    /// </summary>
    public StoredFactoryEvent Append(
        string stream,
        string kind,
        string actor,
        string payloadJson,
        string idempotencyKey,
        DateTimeOffset? at = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ArgumentNullException.ThrowIfNull(payloadJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);

        var normalizedActor = actor.Trim().ToLowerInvariant();
        if (!ValidActors.Contains(normalizedActor))
        {
            throw new ArgumentException($"Actor '{actor}' must be one of: bot, human, system.", nameof(actor));
        }

        if (FactoryEventCodec.IsHumanOnlyKind(kind) && !normalizedActor.Equals("human", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Event kind '{kind}' requires actor 'human', not '{normalizedActor}'.");
        }

        var timestamp = (at ?? _clock.GetUtcNow()).ToUniversalTime();
        var formattedAt = FormatUtc(timestamp);

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var transaction = connection.BeginTransaction(deferred: false);

        var existing = ReadByIdempotencyKey(connection, transaction, idempotencyKey);
        if (existing is not null)
        {
            transaction.Commit();
            return existing;
        }

        long nextSeq;
        using (var seqCmd = connection.CreateCommand())
        {
            seqCmd.Transaction = transaction;
            seqCmd.CommandText = "SELECT COALESCE(MAX(seq), 0) + 1 FROM factory_events WHERE stream = $stream";
            seqCmd.Parameters.AddWithValue("$stream", stream);
            nextSeq = Convert.ToInt64(seqCmd.ExecuteScalar()!, CultureInfo.InvariantCulture);
        }

        long id;
        using (var insertCmd = connection.CreateCommand())
        {
            insertCmd.Transaction = transaction;
            insertCmd.CommandText = """
                INSERT INTO factory_events(stream, seq, kind, actor, payload, idempotency_key, at)
                VALUES ($stream, $seq, $kind, $actor, $payload, $idempotencyKey, $at);
                SELECT last_insert_rowid();
                """;
            insertCmd.Parameters.AddWithValue("$stream", stream);
            insertCmd.Parameters.AddWithValue("$seq", nextSeq);
            insertCmd.Parameters.AddWithValue("$kind", kind);
            insertCmd.Parameters.AddWithValue("$actor", normalizedActor);
            insertCmd.Parameters.AddWithValue("$payload", payloadJson);
            insertCmd.Parameters.AddWithValue("$idempotencyKey", idempotencyKey);
            insertCmd.Parameters.AddWithValue("$at", formattedAt);
            id = Convert.ToInt64(insertCmd.ExecuteScalar()!, CultureInfo.InvariantCulture);
        }

        transaction.Commit();
        return new StoredFactoryEvent(id, stream, nextSeq, kind, normalizedActor, payloadJson, idempotencyKey, timestamp);
    }

    /// <summary>Encodes and appends a typed <see cref="WorkEvent"/> idempotently.</summary>
    public StoredFactoryEvent AppendEvent(
        string stream,
        WorkEvent workEvent,
        string idempotencyKey,
        DateTimeOffset? at = null,
        string? actor = null)
    {
        ArgumentNullException.ThrowIfNull(workEvent);
        var (kind, defaultActor, payloadJson) = FactoryEventCodec.Encode(workEvent);
        return Append(stream, kind, actor ?? defaultActor, payloadJson, idempotencyKey, at);
    }

    /// <summary>
    /// Appends an <c>effect_applied</c> marker with idempotency key <c>effect:&lt;effectKey&gt;</c> so a crash and
    /// resume never repeats an already-completed effect.
    /// </summary>
    public StoredFactoryEvent AppendEffectApplied(
        string stream,
        string effectKey,
        string payloadJson,
        DateTimeOffset? at = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(effectKey);
        return Append(stream, FactoryEventCodec.EffectAppliedKind, "system", payloadJson, EffectIdempotencyKey(effectKey), at);
    }

    /// <summary>Canonical idempotency key recorded for a completed effect.</summary>
    public static string EffectIdempotencyKey(string effectKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(effectKey);
        return $"effect:{effectKey}";
    }

    /// <summary>Reads every event on <paramref name="stream"/> in ascending sequence order.</summary>
    public IReadOnlyList<StoredFactoryEvent> ReadStream(string stream)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, stream, seq, kind, actor, payload, idempotency_key, at
            FROM factory_events
            WHERE stream = $stream
            ORDER BY seq ASC
            """;
        command.Parameters.AddWithValue("$stream", stream);

        var items = new List<StoredFactoryEvent>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(ReadRow(reader));
        }

        return items;
    }

    /// <summary>Whether an event with <paramref name="idempotencyKey"/> has already been persisted.</summary>
    public bool HasIdempotencyKey(string idempotencyKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        return TryGetByIdempotencyKey(idempotencyKey) is not null;
    }

    /// <summary>Returns the stored event matching <paramref name="idempotencyKey"/>, or <see langword="null"/>.</summary>
    public StoredFactoryEvent? TryGetByIdempotencyKey(string idempotencyKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        using var connection = RigDatabase.Open(_dbPath, _clock);
        return ReadByIdempotencyKey(connection, transaction: null, idempotencyKey);
    }

    /// <summary>
    /// Returns the most recently written stream matching <paramref name="baseStream"/> or
    /// <c>&lt;baseStream&gt;:pass-*</c>, or <see langword="null"/> when none exists yet.
    /// </summary>
    public string? FindLatestStreamForTarget(string baseStream)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseStream);
        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT stream
            FROM factory_events
            WHERE stream = $exact OR stream LIKE $prefix
            ORDER BY id DESC
            LIMIT 1
            """;
        command.Parameters.AddWithValue("$exact", baseStream);
        command.Parameters.AddWithValue("$prefix", $"{baseStream}:pass-%");
        return command.ExecuteScalar() as string;
    }

    /// <summary>
    /// Folds the recorded <see cref="WorkEvent"/>s on <paramref name="stream"/> through <see cref="WorkMachine"/>,
    /// skipping host bookkeeping events while preserving exact ledger sequence numbers for deterministic effect keys.
    /// </summary>
    public StepResult FoldWorkItem(
        string stream,
        BotConfig bot,
        BotStandDownState? standDown = null,
        WorkTarget? initialTarget = null,
        bool weeklyRefinementCapExceeded = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        ArgumentNullException.ThrowIfNull(bot);

        var workItemId = stream.StartsWith("work/", StringComparison.Ordinal) ? stream[5..] : stream;
        var initial = WorkMachine.Initial(workItemId, bot, standDown, initialTarget, weeklyRefinementCapExceeded);
        var stored = ReadStream(stream);
        var ledgerEvents = new List<LedgerEvent>(stored.Count);
        foreach (var row in stored)
        {
            if (FactoryEventCodec.TryDecode(row) is { } domainEvent)
            {
                ledgerEvents.Add(new LedgerEvent(row.Stream, row.Seq, domainEvent, row.At));
            }
        }

        return WorkMachine.Fold(initial, ledgerEvents);
    }

    /// <summary>
    /// Folds stream <c>bot/&lt;botId&gt;</c> into the bot's monotonic <see cref="BotStandDownState"/> projection.
    /// </summary>
    public BotStandDownState FoldBotStandDown(string botId, BotConfig bot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(botId);
        ArgumentNullException.ThrowIfNull(bot);

        var stream = botId.StartsWith("bot/", StringComparison.Ordinal) ? botId : $"bot/{botId}";
        var stored = ReadStream(stream);
        var events = new List<WorkEvent>(stored.Count);
        foreach (var row in stored)
        {
            if (FactoryEventCodec.TryDecode(row) is { } domainEvent)
            {
                events.Add(domainEvent);
            }
        }

        return StandDownProjection.Fold(BotStandDownState.Clear, events, bot);
    }

    private static StoredFactoryEvent? ReadByIdempotencyKey(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string idempotencyKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT id, stream, seq, kind, actor, payload, idempotency_key, at
            FROM factory_events
            WHERE idempotency_key = $key
            LIMIT 1
            """;
        command.Parameters.AddWithValue("$key", idempotencyKey);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRow(reader) : null;
    }

    private static StoredFactoryEvent ReadRow(SqliteDataReader reader) =>
        new(
            Id: reader.GetInt64(0),
            Stream: reader.GetString(1),
            Seq: reader.GetInt64(2),
            Kind: reader.GetString(3),
            Actor: reader.GetString(4),
            PayloadJson: reader.GetString(5),
            IdempotencyKey: reader.GetString(6),
            At: DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal));

    internal static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
}
