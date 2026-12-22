using Microsoft.Data.Sqlite;

namespace Rig.Core.Storage;

/// <summary>One row of <c>factory_events</c>. The payload is the event JSON. The host folds it.</summary>
/// <param name="Stream">The stream, <c>work/&lt;id&gt;</c>.</param>
/// <param name="Sequence">The sequence on that stream, starting at 1.</param>
/// <param name="Kind">The event name.</param>
/// <param name="Actor">Who appended it.</param>
/// <param name="Payload">The event JSON.</param>
/// <param name="IdempotencyKey">The key a retry repeats. A second insert with this key is ignored.</param>
/// <param name="At">When the host appended it.</param>
public sealed record FactoryEventRow(string Stream, int Sequence, string Kind, string Actor, string Payload, string IdempotencyKey, string At);

/// <summary>
/// The factory stream in <c>rig.db</c> (migration <c>008_factory_events</c>). Each call opens the database,
/// migrates it, and closes it. An effect key that was carried out is skipped on the next run.
/// </summary>
/// <param name="dbPath">This machine's <c>rig.db</c>.</param>
public sealed class FactoryLedger(string dbPath)
{
    /// <summary>The events on <paramref name="stream"/>, oldest first.</summary>
    /// <param name="stream">The stream name.</param>
    /// <returns>The rows. Empty when the stream has not started.</returns>
    public IReadOnlyList<FactoryEventRow> Read(string stream)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT stream, seq, kind, actor, payload, idempotency_key, at FROM factory_events WHERE stream = $stream ORDER BY seq";
        command.Parameters.AddWithValue("$stream", stream);
        using var reader = command.ExecuteReader();
        var rows = new List<FactoryEventRow>();
        while (reader.Read())
        {
            rows.Add(new FactoryEventRow(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6)));
        }

        return rows;
    }

    /// <summary>Appends <paramref name="row"/> unless its idempotency key is already stored.</summary>
    /// <param name="row">The event.</param>
    /// <returns>False when the key was already there.</returns>
    public bool Append(FactoryEventRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT OR IGNORE INTO factory_events (stream, seq, kind, actor, payload, idempotency_key, at) " +
            "VALUES ($stream, $seq, $kind, $actor, $payload, $key, $at)";
        command.Parameters.AddWithValue("$stream", row.Stream);
        command.Parameters.AddWithValue("$seq", row.Sequence);
        command.Parameters.AddWithValue("$kind", row.Kind);
        command.Parameters.AddWithValue("$actor", row.Actor);
        command.Parameters.AddWithValue("$payload", row.Payload);
        command.Parameters.AddWithValue("$key", row.IdempotencyKey);
        command.Parameters.AddWithValue("$at", row.At);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>True when this effect key was already carried out.</summary>
    /// <param name="effectKey">The effect's idempotency key.</param>
    /// <returns>True when a retry must skip it.</returns>
    public bool IsCarried(string effectKey)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM factory_effects WHERE idempotency_key = $key";
        command.Parameters.AddWithValue("$key", effectKey);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Records that <paramref name="effectKey"/> was carried out.</summary>
    /// <param name="effectKey">The effect's idempotency key.</param>
    /// <param name="stream">The stream it belongs to.</param>
    /// <param name="at">When the host carried it out.</param>
    public void MarkCarried(string effectKey, string stream, string at)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT OR IGNORE INTO factory_effects (idempotency_key, stream, carried_at) VALUES ($key, $stream, $at)";
        command.Parameters.AddWithValue("$key", effectKey);
        command.Parameters.AddWithValue("$stream", stream);
        command.Parameters.AddWithValue("$at", at);
        _ = command.ExecuteNonQuery();
    }

    /// <summary>Takes the lease for <paramref name="workId"/> when it is free, or when this lease already holds it.</summary>
    /// <param name="workId">The work item.</param>
    /// <param name="leaseId">The lease id. A retry of the same id succeeds.</param>
    /// <returns>False when a different lease already holds the item.</returns>
    public bool TryAcquire(string workId, string leaseId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO factory_leases (work_id, lease_id, held) VALUES ($work, $lease, 1) " +
            "ON CONFLICT(work_id) DO UPDATE SET lease_id = excluded.lease_id, held = 1 " +
            "WHERE factory_leases.held = 0 OR factory_leases.lease_id = excluded.lease_id";
        command.Parameters.AddWithValue("$work", workId);
        command.Parameters.AddWithValue("$lease", leaseId);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>Drops the lease for <paramref name="workId"/>.</summary>
    /// <param name="workId">The work item.</param>
    public void Release(string workId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE factory_leases SET held = 0 WHERE work_id = $work";
        command.Parameters.AddWithValue("$work", workId);
        _ = command.ExecuteNonQuery();
    }

    /// <summary>The watermark last recorded for this bot and target. Null when nothing has been recorded.</summary>
    /// <param name="bot">The bot id.</param>
    /// <param name="target">The repository.</param>
    /// <returns>The watermark, or null.</returns>
    public string? Watermark(string bot, string target)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT watermark FROM factory_watermarks WHERE bot_id = $bot AND target = $target";
        command.Parameters.AddWithValue("$bot", bot);
        command.Parameters.AddWithValue("$target", target);
        return command.ExecuteScalar() as string;
    }

    /// <summary>Records the watermark this pull read.</summary>
    /// <param name="bot">The bot id.</param>
    /// <param name="target">The repository.</param>
    /// <param name="watermark">The watermark.</param>
    /// <param name="at">When the host recorded it.</param>
    public void SaveWatermark(string bot, string target, string watermark, string at)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO factory_watermarks (bot_id, target, watermark, observed_at) VALUES ($bot, $target, $watermark, $at) " +
            "ON CONFLICT(bot_id, target) DO UPDATE SET watermark = excluded.watermark, observed_at = excluded.observed_at";
        command.Parameters.AddWithValue("$bot", bot);
        command.Parameters.AddWithValue("$target", target);
        command.Parameters.AddWithValue("$watermark", watermark);
        command.Parameters.AddWithValue("$at", at);
        _ = command.ExecuteNonQuery();
    }

    /// <summary>Records a finding. A second insert of the same effect key is ignored.</summary>
    /// <param name="effectKey">The finding effect's idempotency key.</param>
    /// <param name="workId">The work item.</param>
    /// <param name="heldForLater">True when the brief leaves it out.</param>
    /// <param name="at">When the host recorded it.</param>
    public void RecordFinding(string effectKey, string workId, bool heldForLater, string at)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT OR IGNORE INTO factory_findings (effect_key, work_id, held_for_later, at) VALUES ($key, $work, $held, $at)";
        command.Parameters.AddWithValue("$key", effectKey);
        command.Parameters.AddWithValue("$work", workId);
        command.Parameters.AddWithValue("$held", heldForLater ? 1 : 0);
        command.Parameters.AddWithValue("$at", at);
        _ = command.ExecuteNonQuery();
    }

    /// <summary>The surfaced findings, newest first. A held idea is left out.</summary>
    /// <param name="limit">How many to return. The brief uses five.</param>
    /// <returns>The work-item ids.</returns>
    public IReadOnlyList<string> Surfaced(int limit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT work_id FROM factory_findings WHERE held_for_later = 0 ORDER BY at DESC, effect_key DESC LIMIT $limit";
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private SqliteConnection Open() => RigDatabase.Open(dbPath);
}
