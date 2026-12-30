using System.Globalization;
using Microsoft.Data.Sqlite;
using Rig.Core.Storage;

namespace Rig.Core.Bots;

/// <summary>One persisted work lease row from <c>factory_leases</c>.</summary>
/// <param name="LeaseId">Unique lease identifier.</param>
/// <param name="BotId">Bot holding the lease.</param>
/// <param name="Repository">Repository slug (<c>owner/name</c>).</param>
/// <param name="Target">Canonical target string (for example, <c>rtkelly-labs/Diffra@pr/42</c>).</param>
/// <param name="WorkItemId">Work item identifier owning the lease.</param>
/// <param name="AcquiredAt">UTC acquisition time.</param>
/// <param name="HeartbeatAt">UTC latest heartbeat time.</param>
/// <param name="ExpiresAt">UTC expiry deadline.</param>
/// <param name="ReleasedAt">UTC release time, or <see langword="null"/> while active.</param>
public sealed record FactoryLease(
    string LeaseId,
    string BotId,
    string Repository,
    string Target,
    string WorkItemId,
    DateTimeOffset AcquiredAt,
    DateTimeOffset HeartbeatAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ReleasedAt);

/// <summary>Outcome of a conditional lease and cap-slot reservation attempt.</summary>
/// <param name="Acquired">Whether the lease and cap slot were atomically acquired.</param>
/// <param name="Lease">The granted lease when <paramref name="Acquired"/> is <see langword="true"/>.</param>
/// <param name="DenialReason">Machine-readable denial reason when <paramref name="Acquired"/> is <see langword="false"/>.</param>
public sealed record LeaseAcquireResult(bool Acquired, FactoryLease? Lease, string? DenialReason);

/// <summary>
/// Conditional SQLite lease and cap-slot store over <c>factory_leases</c> (migration <c>012_factory_events</c>).
/// Uses immediate write transactions (<c>deferred: false</c>) so stale expiry, target exclusivity, and per-bot,
/// per-repo, and global capacity checks execute atomically.
/// </summary>
public sealed class FactoryLeaseStore
{
    private readonly string _dbPath;
    private readonly TimeProvider _clock;

    /// <summary>Creates a lease store backed by the rig SQLite database at <paramref name="dbPath"/>.</summary>
    public FactoryLeaseStore(string dbPath, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        _dbPath = dbPath;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Atomically expires stale leases, verifies target exclusivity and capacity caps
    /// (<paramref name="maxPerBot"/>, <paramref name="maxPerRepo"/>, <paramref name="maxGlobal"/>), and inserts a
    /// new active lease when permitted.
    /// </summary>
    public LeaseAcquireResult TryAcquire(
        string botId,
        string repository,
        string target,
        string workItemId,
        TimeSpan ttl,
        int maxPerBot = 1,
        int maxPerRepo = 1,
        int maxGlobal = 4)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(botId);
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(workItemId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPerBot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPerRepo);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxGlobal);

        var now = _clock.GetUtcNow().ToUniversalTime();
        var nowText = FactoryEventLedger.FormatUtc(now);
        var expiresAt = now + ttl;
        var expiresText = FactoryEventLedger.FormatUtc(expiresAt);

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var transaction = connection.BeginTransaction(deferred: false);

        _ = ExpireStaleInTransaction(connection, transaction, nowText);

        if (CountActive(connection, transaction, "target = $value", target) > 0)
        {
            transaction.Commit();
            return new LeaseAcquireResult(false, null, "target_leased");
        }

        if (CountActive(connection, transaction, "bot_id = $value", botId) >= maxPerBot)
        {
            transaction.Commit();
            return new LeaseAcquireResult(false, null, "bot_cap_exceeded");
        }

        if (CountActive(connection, transaction, "repository = $value", repository) >= maxPerRepo)
        {
            transaction.Commit();
            return new LeaseAcquireResult(false, null, "repo_cap_exceeded");
        }

        if (CountActive(connection, transaction, whereClause: null, parameterValue: null) >= maxGlobal)
        {
            transaction.Commit();
            return new LeaseAcquireResult(false, null, "global_cap_exceeded");
        }

        var leaseId = $"lease-{Guid.NewGuid():N}";
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO factory_leases(
                    lease_id, bot_id, repository, target, work_item_id,
                    acquired_at, heartbeat_at, expires_at, released_at)
                VALUES ($leaseId, $botId, $repository, $target, $workItemId, $now, $now, $expiresAt, NULL)
                """;
            insert.Parameters.AddWithValue("$leaseId", leaseId);
            insert.Parameters.AddWithValue("$botId", botId);
            insert.Parameters.AddWithValue("$repository", repository);
            insert.Parameters.AddWithValue("$target", target);
            insert.Parameters.AddWithValue("$workItemId", workItemId);
            insert.Parameters.AddWithValue("$now", nowText);
            insert.Parameters.AddWithValue("$expiresAt", expiresText);
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
        return new LeaseAcquireResult(
            true,
            new FactoryLease(leaseId, botId, repository, target, workItemId, now, now, expiresAt, null),
            null);
    }

    /// <summary>Finds an active, non-expired lease held by <paramref name="workItemId"/>, if one exists.</summary>
    public FactoryLease? FindActiveForWorkItem(string workItemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workItemId);
        var nowText = FactoryEventLedger.FormatUtc(_clock.GetUtcNow());

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var transaction = connection.BeginTransaction(deferred: false);
        _ = ExpireStaleInTransaction(connection, transaction, nowText);

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT lease_id, bot_id, repository, target, work_item_id, acquired_at, heartbeat_at, expires_at, released_at
            FROM factory_leases
            WHERE work_item_id = $workItemId AND released_at IS NULL AND expires_at > $now
            ORDER BY acquired_at DESC
            LIMIT 1
            """;
        command.Parameters.AddWithValue("$workItemId", workItemId);
        command.Parameters.AddWithValue("$now", nowText);

        using var reader = command.ExecuteReader();
        var lease = reader.Read() ? ReadRow(reader) : null;
        transaction.Commit();
        return lease;
    }

    /// <summary>
    /// Renews the heartbeat and extends <see cref="FactoryLease.ExpiresAt"/> for an active, unexpired lease.
    /// Returns <see langword="null"/> when the lease is unknown, already released, or already expired.
    /// </summary>
    public FactoryLease? RenewHeartbeat(string leaseId, TimeSpan ttl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);

        var now = _clock.GetUtcNow().ToUniversalTime();
        var nowText = FactoryEventLedger.FormatUtc(now);
        var expiresAt = now + ttl;
        var expiresText = FactoryEventLedger.FormatUtc(expiresAt);

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var transaction = connection.BeginTransaction(deferred: false);

        _ = ExpireStaleInTransaction(connection, transaction, nowText);

        int updated;
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE factory_leases
                SET heartbeat_at = $now, expires_at = $expiresAt
                WHERE lease_id = $leaseId AND released_at IS NULL AND expires_at > $now
                """;
            update.Parameters.AddWithValue("$leaseId", leaseId);
            update.Parameters.AddWithValue("$now", nowText);
            update.Parameters.AddWithValue("$expiresAt", expiresText);
            updated = update.ExecuteNonQuery();
        }

        if (updated == 0)
        {
            transaction.Commit();
            return null;
        }

        using var select = connection.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = """
            SELECT lease_id, bot_id, repository, target, work_item_id, acquired_at, heartbeat_at, expires_at, released_at
            FROM factory_leases
            WHERE lease_id = $leaseId
            LIMIT 1
            """;
        select.Parameters.AddWithValue("$leaseId", leaseId);
        using var reader = select.ExecuteReader();
        var renewed = reader.Read() ? ReadRow(reader) : null;
        transaction.Commit();
        return renewed;
    }

    /// <summary>Releases an active lease. Returns <see langword="true"/> if an active lease was released.</summary>
    public bool Release(string leaseId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseId);
        var nowText = FactoryEventLedger.FormatUtc(_clock.GetUtcNow());

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE factory_leases
            SET released_at = $now
            WHERE lease_id = $leaseId AND released_at IS NULL
            """;
        command.Parameters.AddWithValue("$leaseId", leaseId);
        command.Parameters.AddWithValue("$now", nowText);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Marks every expired active lease as released and returns the count released.</summary>
    public int ReleaseExpired()
    {
        var nowText = FactoryEventLedger.FormatUtc(_clock.GetUtcNow());
        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var transaction = connection.BeginTransaction(deferred: false);
        var released = ExpireStaleInTransaction(connection, transaction, nowText);
        transaction.Commit();
        return released;
    }

    /// <summary>Lists all active, unexpired leases ordered by acquisition time.</summary>
    public IReadOnlyList<FactoryLease> ListActive()
    {
        var nowText = FactoryEventLedger.FormatUtc(_clock.GetUtcNow());
        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var transaction = connection.BeginTransaction(deferred: false);
        _ = ExpireStaleInTransaction(connection, transaction, nowText);

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT lease_id, bot_id, repository, target, work_item_id, acquired_at, heartbeat_at, expires_at, released_at
            FROM factory_leases
            WHERE released_at IS NULL AND expires_at > $now
            ORDER BY acquired_at ASC, lease_id ASC
            """;
        command.Parameters.AddWithValue("$now", nowText);

        var items = new List<FactoryLease>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(ReadRow(reader));
        }

        transaction.Commit();
        return items;
    }

    private static int ExpireStaleInTransaction(SqliteConnection connection, SqliteTransaction transaction, string nowText)
    {
        using var expire = connection.CreateCommand();
        expire.Transaction = transaction;
        expire.CommandText = """
            UPDATE factory_leases
            SET released_at = $now
            WHERE released_at IS NULL AND expires_at <= $now
            """;
        expire.Parameters.AddWithValue("$now", nowText);
        return expire.ExecuteNonQuery();
    }

    private static long CountActive(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string? whereClause,
        string? parameterValue)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
#pragma warning disable CA2100 // whereClause is selected only from fixed literal predicates inside this class.
        cmd.CommandText = whereClause is null
            ? "SELECT COUNT(*) FROM factory_leases WHERE released_at IS NULL"
            : $"SELECT COUNT(*) FROM factory_leases WHERE released_at IS NULL AND {whereClause}";
#pragma warning restore CA2100
        if (parameterValue is not null)
        {
            cmd.Parameters.AddWithValue("$value", parameterValue);
        }

        return Convert.ToInt64(cmd.ExecuteScalar()!, CultureInfo.InvariantCulture);
    }

    private static FactoryLease ReadRow(SqliteDataReader reader) =>
        new(
            LeaseId: reader.GetString(0),
            BotId: reader.GetString(1),
            Repository: reader.GetString(2),
            Target: reader.GetString(3),
            WorkItemId: reader.GetString(4),
            AcquiredAt: ParseUtc(reader.GetString(5)),
            HeartbeatAt: ParseUtc(reader.GetString(6)),
            ExpiresAt: ParseUtc(reader.GetString(7)),
            ReleasedAt: reader.IsDBNull(8) ? null : ParseUtc(reader.GetString(8)));

    private static DateTimeOffset ParseUtc(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
