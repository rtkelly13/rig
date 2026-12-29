using Microsoft.Data.Sqlite;
using Rig.Core.Storage;
using Rig.Core.Text;

namespace Rig.Core.Exploration;

/// <summary>
/// SQLite persistence for <c>exploration_sources</c> and <c>explored_urls</c> in <c>rig.db</c>.
/// Every write is transactional and safe for concurrent CLI and web callers.
/// </summary>
public sealed class ExplorationStore
{
    private readonly string _dbPath;
    private readonly TimeProvider _clock;

    /// <summary>Opens a store backed by <paramref name="dbPath"/>.</summary>
    public ExplorationStore(string dbPath, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(dbPath);
        _dbPath = dbPath;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Lists configured exploration sources, optionally filtered by enabled state and/or due status.</summary>
    public IReadOnlyList<ExplorationSource> ListSources(bool? enabled = null, bool dueOnly = false)
    {
        using var connection = RigDatabase.Open(_dbPath, _clock);
        var all = ReadSources(connection);
        var now = _clock.GetUtcNow();
        return
        [
            .. all.Where(source =>
                (enabled is null || source.Enabled == enabled.Value)
                && (!dueOnly || ExplorationSchedule.IsSourceDue(source, now))),
        ];
    }

    /// <summary>Reads a single source by its <paramref name="id"/>, or null if absent.</summary>
    public ExplorationSource? GetSource(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var connection = RigDatabase.Open(_dbPath, _clock);
        return ReadSourceById(connection, id.Trim().ToLowerInvariant());
    }

    /// <summary>Creates or updates an exploration source, normalizing its URL and validating its schedule.</summary>
    /// <exception cref="ArgumentException">Any field is invalid or the URL belongs to another source id.</exception>
    public ExplorationSource UpsertSource(ExplorationSourceInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            throw new ArgumentException("name is required.", nameof(input));
        }

        var normalizedUrl = ExplorationVocabulary.NormalizeHttpUrl(input.Url);
        var id = ExplorationVocabulary.NormalizeId(input.Id, name);
        var kind = ExplorationVocabulary.NormalizeKind(input.Kind);
        var cadence = ExplorationVocabulary.NormalizeCadence(input.Cadence);
        var cron = string.IsNullOrWhiteSpace(input.ScheduleCron) ? null : CronSchedule.Parse(input.ScheduleCron).Expression;
        var timezone = ExplorationSchedule.NormalizeTimezone(input.Timezone);
        var priority = ExplorationVocabulary.NormalizePriority(input.Priority);
        var maxItems = ExplorationVocabulary.ValidateMaxItems(input.MaxItems);
        var topics = input.Topics?.Trim() ?? string.Empty;
        var notes = input.Notes?.Trim() ?? string.Empty;
        var now = _clock.GetUtcNow();
        var nowIso = ExplorationSchedule.FormatUtc(now);

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);

        var urlOwner = FindSourceIdByUrl(connection, tx, normalizedUrl);
        if (urlOwner is not null && !string.Equals(urlOwner, id, StringComparison.Ordinal))
        {
            throw new ArgumentException($"A source with URL '{normalizedUrl}' already exists (id: {urlOwner}).", nameof(input));
        }

        var existing = ReadSourceById(connection, id, tx);
        var lastCheckedAt = existing?.LastCheckedAt;
        string? nextCheckAt;
        if (input.ResetDue)
        {
            nextCheckAt = null;
        }
        else if (lastCheckedAt is not null && ExplorationSchedule.TryParseTimestamp(lastCheckedAt, out var lastCheckedUtc))
        {
            var computed = ExplorationSchedule.ComputeSourceNextCheck(lastCheckedUtc, cadence, cron, timezone);
            nextCheckAt = computed is { } ts ? ExplorationSchedule.FormatUtc(ts) : null;
        }
        else
        {
            nextCheckAt = null;
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = """
                INSERT INTO exploration_sources (
                    id, name, url, kind, cadence, schedule_cron, timezone, priority, max_items,
                    enabled, topics, notes, last_checked_at, next_check_at, updated_at
                )
                VALUES (
                    $id, $name, $url, $kind, $cadence, $cron, $tz, $priority, $max_items,
                    $enabled, $topics, $notes, $last_checked, $next_check, $updated_at
                )
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    url = excluded.url,
                    kind = excluded.kind,
                    cadence = excluded.cadence,
                    schedule_cron = excluded.schedule_cron,
                    timezone = excluded.timezone,
                    priority = excluded.priority,
                    max_items = excluded.max_items,
                    enabled = excluded.enabled,
                    topics = excluded.topics,
                    notes = excluded.notes,
                    next_check_at = excluded.next_check_at,
                    updated_at = excluded.updated_at
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$url", normalizedUrl);
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$cadence", cadence);
            command.Parameters.AddWithValue("$cron", (object?)cron ?? DBNull.Value);
            command.Parameters.AddWithValue("$tz", timezone);
            command.Parameters.AddWithValue("$priority", priority);
            command.Parameters.AddWithValue("$max_items", maxItems);
            command.Parameters.AddWithValue("$enabled", input.Enabled ? 1 : 0);
            command.Parameters.AddWithValue("$topics", topics);
            command.Parameters.AddWithValue("$notes", notes);
            command.Parameters.AddWithValue("$last_checked", (object?)lastCheckedAt ?? DBNull.Value);
            command.Parameters.AddWithValue("$next_check", (object?)nextCheckAt ?? DBNull.Value);
            command.Parameters.AddWithValue("$updated_at", nowIso);
            command.ExecuteNonQuery();
        }

        var saved = ReadSourceById(connection, id, tx)!;
        tx.Commit();
        return saved;
    }

    /// <summary>Enables or disables a configured source, returning null when the id does not exist.</summary>
    public ExplorationSource? SetSourceEnabled(string id, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var normalizedId = id.Trim().ToLowerInvariant();
        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());
        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = "UPDATE exploration_sources SET enabled = $enabled, updated_at = $updated_at WHERE id = $id";
            command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
            command.Parameters.AddWithValue("$updated_at", nowIso);
            command.Parameters.AddWithValue("$id", normalizedId);
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }
        }

        var updated = ReadSourceById(connection, normalizedId, tx);
        tx.Commit();
        return updated;
    }

    /// <summary>Clears <c>next_check_at</c> on a source so the next run picks it up immediately.</summary>
    public ExplorationSource? ResetSourceDue(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var normalizedId = id.Trim().ToLowerInvariant();
        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());
        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = "UPDATE exploration_sources SET next_check_at = NULL, updated_at = $updated_at WHERE id = $id";
            command.Parameters.AddWithValue("$updated_at", nowIso);
            command.Parameters.AddWithValue("$id", normalizedId);
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }
        }

        var updated = ReadSourceById(connection, normalizedId, tx);
        tx.Commit();
        return updated;
    }

    /// <summary>Deletes a source by id; returns true if a row was removed.</summary>
    public bool DeleteSource(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM exploration_sources WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.Trim().ToLowerInvariant());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Idempotently seeds exploration sources. Any row whose <c>id</c> or normalized <c>url</c> already exists
    /// is left untouched so user edits, custom URLs, and deactivations are never clobbered.
    /// </summary>
    public SeedResult SeedSources(IReadOnlyList<ExplorationSourceInput> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());
        var addedIds = new List<string>();
        var skipped = 0;

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);
        foreach (var entry in entries)
        {
            var name = entry.Name?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                throw new ArgumentException("Catalog entry is missing a name.", nameof(entries));
            }

            var normalizedUrl = ExplorationVocabulary.NormalizeHttpUrl(entry.Url);
            var id = ExplorationVocabulary.NormalizeId(entry.Id, name);
            var kind = ExplorationVocabulary.NormalizeKind(entry.Kind);
            var cadence = ExplorationVocabulary.NormalizeCadence(entry.Cadence);
            var cron = string.IsNullOrWhiteSpace(entry.ScheduleCron) ? null : CronSchedule.Parse(entry.ScheduleCron).Expression;
            var timezone = ExplorationSchedule.NormalizeTimezone(entry.Timezone);
            var priority = ExplorationVocabulary.NormalizePriority(entry.Priority);
            var maxItems = ExplorationVocabulary.ValidateMaxItems(entry.MaxItems);

            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                INSERT OR IGNORE INTO exploration_sources (
                    id, name, url, kind, cadence, schedule_cron, timezone, priority, max_items,
                    enabled, topics, notes, last_checked_at, next_check_at, updated_at
                )
                VALUES (
                    $id, $name, $url, $kind, $cadence, $cron, $tz, $priority, $max_items,
                    $enabled, $topics, $notes, NULL, NULL, $updated_at
                )
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$url", normalizedUrl);
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$cadence", cadence);
            command.Parameters.AddWithValue("$cron", (object?)cron ?? DBNull.Value);
            command.Parameters.AddWithValue("$tz", timezone);
            command.Parameters.AddWithValue("$priority", priority);
            command.Parameters.AddWithValue("$max_items", maxItems);
            command.Parameters.AddWithValue("$enabled", entry.Enabled ? 1 : 0);
            command.Parameters.AddWithValue("$topics", entry.Topics?.Trim() ?? string.Empty);
            command.Parameters.AddWithValue("$notes", entry.Notes?.Trim() ?? string.Empty);
            command.Parameters.AddWithValue("$updated_at", nowIso);
            if (command.ExecuteNonQuery() > 0)
            {
                addedIds.Add(id);
            }
            else
            {
                skipped++;
            }
        }

        tx.Commit();
        return new SeedResult(addedIds.Count, skipped, entries.Count, addedIds);
    }

    /// <summary>Checks whether <paramref name="rawUrl"/> is due to visit or should be skipped.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Raw URL text normalized on lookup.")]
    public UrlCheckResult CheckUrl(string rawUrl, ExplorationVaultContext? vault = null)
    {
        var normalized = ExplorationVocabulary.NormalizeHttpUrl(rawUrl);
        using var connection = RigDatabase.Open(_dbPath, _clock);
        var visited = ReadUrlByNormalized(connection, normalized);
        return ExplorationSchedule.EvaluateUrlCheck(normalized, visited, vault ?? ExplorationVaultContext.Empty, _clock.GetUtcNow());
    }

    /// <summary>
    /// Records a visit to a URL in <c>explored_urls</c> (incrementing <c>visit_count</c> and preserving
    /// <c>first_seen_at</c>). If <c>source_id</c> is provided or the URL matches a configured source, that source's
    /// <c>last_checked_at</c> and <c>next_check_at</c> are updated in the same transaction.
    /// </summary>
    public ExploredUrl RecordVisit(RecordVisitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalized = ExplorationVocabulary.NormalizeHttpUrl(request.RawUrl);
        var host = ExplorationVocabulary.ExtractHost(normalized);
        var verdict = ExplorationVocabulary.NormalizeOptionalVerdict(request.Verdict);
        var now = _clock.GetUtcNow();
        var nowIso = ExplorationSchedule.FormatUtc(now);

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);

        var existing = ReadUrlByNormalized(connection, normalized, tx);
        var policy = request.RecheckPolicy is not null
            ? ExplorationVocabulary.NormalizeRecheckPolicy(request.RecheckPolicy)
            : existing?.RecheckPolicy ?? "once";
        var nextCheckUtc = ExplorationSchedule.ComputeUrlNextCheck(now, policy);
        var nextCheckIso = nextCheckUtc is { } ts ? ExplorationSchedule.FormatUtc(ts) : null;

        var matchedSource = !string.IsNullOrWhiteSpace(request.SourceId)
            ? ReadSourceById(connection, request.SourceId.Trim().ToLowerInvariant(), tx)
            : ReadSourceByUrl(connection, normalized, tx);
        var effectiveSourceId = !string.IsNullOrWhiteSpace(request.SourceId)
            ? request.SourceId.Trim().ToLowerInvariant()
            : matchedSource?.Id ?? existing?.SourceId;

        var firstSeen = existing?.FirstSeenAt ?? nowIso;
        var visitCount = (existing?.VisitCount ?? 0) + 1;
        var etag = request.Etag ?? existing?.Etag;
        var contentHash = request.ContentHash ?? existing?.ContentHash;
        var effectiveVerdict = request.Verdict is not null ? verdict : existing?.Verdict;
        var notePath = request.NotePath ?? existing?.NotePath;
        var reason = request.Reason ?? existing?.Reason;

        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = """
                INSERT INTO explored_urls (
                    normalized_url, raw_url, host, source_id, recheck_policy, next_check_at,
                    first_seen_at, last_seen_at, visit_count, etag, content_hash, verdict, note_path, reason
                )
                VALUES (
                    $norm, $raw, $host, $source_id, $policy, $next_check,
                    $first_seen, $last_seen, $count, $etag, $hash, $verdict, $note_path, $reason
                )
                ON CONFLICT(normalized_url) DO UPDATE SET
                    raw_url = excluded.raw_url,
                    host = excluded.host,
                    source_id = excluded.source_id,
                    recheck_policy = excluded.recheck_policy,
                    next_check_at = excluded.next_check_at,
                    last_seen_at = excluded.last_seen_at,
                    visit_count = excluded.visit_count,
                    etag = excluded.etag,
                    content_hash = excluded.content_hash,
                    verdict = excluded.verdict,
                    note_path = excluded.note_path,
                    reason = excluded.reason
                """;
            command.Parameters.AddWithValue("$norm", normalized);
            command.Parameters.AddWithValue("$raw", request.RawUrl.Trim());
            command.Parameters.AddWithValue("$host", host);
            command.Parameters.AddWithValue("$source_id", (object?)effectiveSourceId ?? DBNull.Value);
            command.Parameters.AddWithValue("$policy", policy);
            command.Parameters.AddWithValue("$next_check", (object?)nextCheckIso ?? DBNull.Value);
            command.Parameters.AddWithValue("$first_seen", firstSeen);
            command.Parameters.AddWithValue("$last_seen", nowIso);
            command.Parameters.AddWithValue("$count", visitCount);
            command.Parameters.AddWithValue("$etag", (object?)etag ?? DBNull.Value);
            command.Parameters.AddWithValue("$hash", (object?)contentHash ?? DBNull.Value);
            command.Parameters.AddWithValue("$verdict", (object?)effectiveVerdict ?? DBNull.Value);
            command.Parameters.AddWithValue("$note_path", (object?)notePath ?? DBNull.Value);
            command.Parameters.AddWithValue("$reason", (object?)reason ?? DBNull.Value);
            command.ExecuteNonQuery();
        }

        if (matchedSource is not null)
        {
            var sourceNext = ExplorationSchedule.ComputeSourceNextCheck(now, matchedSource.Cadence, matchedSource.ScheduleCron, matchedSource.Timezone);
            var sourceNextIso = sourceNext is { } next ? ExplorationSchedule.FormatUtc(next) : null;
            using var updateSource = connection.CreateCommand();
            updateSource.Transaction = tx;
            updateSource.CommandText = """
                UPDATE exploration_sources
                SET last_checked_at = $checked, next_check_at = $next, updated_at = $updated
                WHERE id = $id
                """;
            updateSource.Parameters.AddWithValue("$checked", nowIso);
            updateSource.Parameters.AddWithValue("$next", (object?)sourceNextIso ?? DBNull.Value);
            updateSource.Parameters.AddWithValue("$updated", nowIso);
            updateSource.Parameters.AddWithValue("$id", matchedSource.Id);
            updateSource.ExecuteNonQuery();
        }

        var saved = ReadUrlByNormalized(connection, normalized, tx)!;
        tx.Commit();
        return saved;
    }

    /// <summary>Updates a tracked URL's recheck policy (recomputing <c>next_check_at</c>) and optional verdict/reason.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URL text lookup.")]
    public ExploredUrl? UpdateUrlPolicy(
        string url,
        string? recheckPolicy = null,
        string? verdict = null,
        bool updateVerdict = false,
        string? reason = null,
        bool updateReason = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var normalized = UrlNormalization.TryNormalize(url.Trim());
        var key = normalized.Length > 0 ? normalized : url.Trim();

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);
        var existing = ReadUrlByNormalized(connection, key, tx);
        if (existing is null)
        {
            return null;
        }

        var nextPolicy = recheckPolicy is not null
            ? ExplorationVocabulary.NormalizeRecheckPolicy(recheckPolicy)
            : existing.RecheckPolicy;
        var baseTime = ExplorationSchedule.TryParseTimestamp(existing.LastSeenAt, out var lastSeenUtc)
            ? lastSeenUtc
            : _clock.GetUtcNow();
        var nextCheckUtc = ExplorationSchedule.ComputeUrlNextCheck(baseTime, nextPolicy);
        var nextCheckIso = nextCheckUtc is { } ts ? ExplorationSchedule.FormatUtc(ts) : null;
        var nextVerdict = updateVerdict ? ExplorationVocabulary.NormalizeOptionalVerdict(verdict) : existing.Verdict;
        var nextReason = updateReason ? (string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()) : existing.Reason;

        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = """
                UPDATE explored_urls
                SET recheck_policy = $policy, next_check_at = $next, verdict = $verdict, reason = $reason
                WHERE normalized_url = $norm
                """;
            command.Parameters.AddWithValue("$policy", nextPolicy);
            command.Parameters.AddWithValue("$next", (object?)nextCheckIso ?? DBNull.Value);
            command.Parameters.AddWithValue("$verdict", (object?)nextVerdict ?? DBNull.Value);
            command.Parameters.AddWithValue("$reason", (object?)nextReason ?? DBNull.Value);
            command.Parameters.AddWithValue("$norm", existing.NormalizedUrl);
            command.ExecuteNonQuery();
        }

        var updated = ReadUrlByNormalized(connection, existing.NormalizedUrl, tx);
        tx.Commit();
        return updated;
    }

    /// <summary>Lists tracked visited URLs with optional search, host, policy, and limit filters.</summary>
    public IReadOnlyList<ExploredUrl> ListUrls(string? query = null, string? host = null, string? policy = null, int limit = 200)
    {
        var clampedLimit = Math.Clamp(limit, 1, 1000);
        var normalizedPolicy = string.IsNullOrWhiteSpace(policy) ? null : ExplorationVocabulary.NormalizeRecheckPolicy(policy);
        using var connection = RigDatabase.Open(_dbPath, _clock);
        return ReadUrls(connection, query, host, normalizedPolicy, clampedLimit);
    }

    /// <summary>Returns filtered sources, filtered URLs, and overall summary stats in one consistent read.</summary>
    public ExplorationSnapshot GetSnapshot(string? query = null, string? policy = null, bool? enabled = null, int urlLimit = 200)
    {
        var clampedLimit = Math.Clamp(urlLimit, 1, 1000);
        var normalizedPolicy = string.IsNullOrWhiteSpace(policy) ? null : ExplorationVocabulary.NormalizeRecheckPolicy(policy);
        var now = _clock.GetUtcNow();

        using var connection = RigDatabase.Open(_dbPath, _clock);
        var allSources = ReadSources(connection);
        var filteredSources = enabled is null
            ? allSources
            : [.. allSources.Where(s => s.Enabled == enabled.Value)];

        var activeSources = 0;
        var dueSources = 0;
        var disabledSources = 0;
        DateTimeOffset? nextFuture = null;
        DateTimeOffset? nextAny = null;
        foreach (var source in allSources)
        {
            if (!source.Enabled)
            {
                disabledSources++;
                continue;
            }

            activeSources++;
            if (ExplorationSchedule.IsSourceDue(source, now))
            {
                dueSources++;
            }

            if (ExplorationSchedule.TryParseTimestamp(source.NextCheckAt, out var next))
            {
                if (nextAny is null || next < nextAny.Value)
                {
                    nextAny = next;
                }

                if (next > now && (nextFuture is null || next < nextFuture.Value))
                {
                    nextFuture = next;
                }
            }
        }

        var nextScheduled = nextFuture ?? nextAny;
        var (trackedUrls, dueUrls) = ReadUrlCounts(connection, now);
        var urls = ReadUrls(connection, query, host: null, normalizedPolicy, clampedLimit);

        return new ExplorationSnapshot(
            filteredSources,
            urls,
            new ExplorationStats(
                ActiveSources: activeSources,
                DueSources: dueSources,
                DisabledSources: disabledSources,
                TrackedUrls: trackedUrls,
                DueUrls: dueUrls,
                NextScheduledCheck: nextScheduled is { } ts ? ExplorationSchedule.FormatUtc(ts) : null));
    }

    private static List<ExplorationSource> ReadSources(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, name, url, kind, cadence, schedule_cron, timezone, priority, max_items,
                   enabled, topics, notes, last_checked_at, next_check_at, updated_at
            FROM exploration_sources
            ORDER BY enabled DESC,
                     CASE priority WHEN 'high' THEN 0 WHEN 'normal' THEN 1 ELSE 2 END,
                     name COLLATE NOCASE ASC
            """;
        var results = new List<ExplorationSource>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadSource(reader));
        }

        return results;
    }

    private static ExplorationSource? ReadSourceById(SqliteConnection connection, string id, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT id, name, url, kind, cadence, schedule_cron, timezone, priority, max_items,
                   enabled, topics, notes, last_checked_at, next_check_at, updated_at
            FROM exploration_sources
            WHERE id = $id
            """;
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSource(reader) : null;
    }

    private static ExplorationSource? ReadSourceByUrl(SqliteConnection connection, string normalizedUrl, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT id, name, url, kind, cadence, schedule_cron, timezone, priority, max_items,
                   enabled, topics, notes, last_checked_at, next_check_at, updated_at
            FROM exploration_sources
            WHERE url = $url
            """;
        command.Parameters.AddWithValue("$url", normalizedUrl);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSource(reader) : null;
    }

    private static string? FindSourceIdByUrl(SqliteConnection connection, SqliteTransaction tx, string normalizedUrl)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT id FROM exploration_sources WHERE url = $url";
        command.Parameters.AddWithValue("$url", normalizedUrl);
        return command.ExecuteScalar() as string;
    }

    private static ExploredUrl? ReadUrlByNormalized(SqliteConnection connection, string normalizedUrl, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT normalized_url, raw_url, host, source_id, recheck_policy, next_check_at,
                   first_seen_at, last_seen_at, visit_count, etag, content_hash, verdict, note_path, reason
            FROM explored_urls
            WHERE normalized_url = $norm
            """;
        command.Parameters.AddWithValue("$norm", normalizedUrl);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadUrl(reader) : null;
    }

    private static List<ExploredUrl> ReadUrls(SqliteConnection connection, string? query, string? host, string? policy, int limit)
    {
        using var command = connection.CreateCommand();
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(query))
        {
            clauses.Add("(normalized_url LIKE $q ESCAPE '\\' OR raw_url LIKE $q ESCAPE '\\' OR host LIKE $q ESCAPE '\\' OR COALESCE(reason, '') LIKE $q ESCAPE '\\' OR COALESCE(note_path, '') LIKE $q ESCAPE '\\')");
            var escaped = query.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
            command.Parameters.AddWithValue("$q", $"%{escaped}%");
        }

        if (!string.IsNullOrWhiteSpace(host))
        {
            clauses.Add("LOWER(host) = LOWER($host)");
            command.Parameters.AddWithValue("$host", host.Trim());
        }

        if (!string.IsNullOrWhiteSpace(policy))
        {
            clauses.Add("recheck_policy = $policy");
            command.Parameters.AddWithValue("$policy", policy);
        }

        var where = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : string.Empty;
        // Clauses are fixed SQL fragments with parameterized values only.
#pragma warning disable CA2100
        command.CommandText = $"""
            SELECT normalized_url, raw_url, host, source_id, recheck_policy, next_check_at,
                   first_seen_at, last_seen_at, visit_count, etag, content_hash, verdict, note_path, reason
            FROM explored_urls
            {where}
            ORDER BY last_seen_at DESC, normalized_url ASC
            LIMIT $limit
            """;
#pragma warning restore CA2100
        command.Parameters.AddWithValue("$limit", limit);
        var results = new List<ExploredUrl>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadUrl(reader));
        }

        return results;
    }

    private static (int Tracked, int Due) ReadUrlCounts(SqliteConnection connection, DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT recheck_policy, next_check_at FROM explored_urls";
        var tracked = 0;
        var due = 0;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            tracked++;
            var policy = reader.GetString(0);
            var next = reader.IsDBNull(1) ? null : reader.GetString(1);
            if (policy == "always"
                || (policy != "once" && (string.IsNullOrWhiteSpace(next) || !ExplorationSchedule.TryParseTimestamp(next, out var ts) || ts <= now.ToUniversalTime())))
            {
                due++;
            }
        }

        return (tracked, due);
    }

    private static ExplorationSource ReadSource(SqliteDataReader reader) =>
        new(
            Id: reader.GetString(0),
            Name: reader.GetString(1),
            Url: reader.GetString(2),
            Kind: reader.GetString(3),
            Cadence: reader.GetString(4),
            ScheduleCron: reader.IsDBNull(5) ? null : reader.GetString(5),
            Timezone: reader.GetString(6),
            Priority: reader.GetString(7),
            MaxItems: reader.GetInt32(8),
            Enabled: reader.GetInt32(9) != 0,
            Topics: reader.GetString(10),
            Notes: reader.GetString(11),
            LastCheckedAt: reader.IsDBNull(12) ? null : reader.GetString(12),
            NextCheckAt: reader.IsDBNull(13) ? null : reader.GetString(13),
            UpdatedAt: reader.GetString(14));

    private static ExploredUrl ReadUrl(SqliteDataReader reader) =>
        new(
            NormalizedUrl: reader.GetString(0),
            RawUrl: reader.GetString(1),
            Host: reader.GetString(2),
            SourceId: reader.IsDBNull(3) ? null : reader.GetString(3),
            RecheckPolicy: reader.GetString(4),
            NextCheckAt: reader.IsDBNull(5) ? null : reader.GetString(5),
            FirstSeenAt: reader.GetString(6),
            LastSeenAt: reader.GetString(7),
            VisitCount: reader.GetInt32(8),
            Etag: reader.IsDBNull(9) ? null : reader.GetString(9),
            ContentHash: reader.IsDBNull(10) ? null : reader.GetString(10),
            Verdict: reader.IsDBNull(11) ? null : reader.GetString(11),
            NotePath: reader.IsDBNull(12) ? null : reader.GetString(12),
            Reason: reader.IsDBNull(13) ? null : reader.GetString(13));
}
