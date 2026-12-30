using Microsoft.Data.Sqlite;
using Rig.Core.Storage;
using Rig.Core.Text;

namespace Rig.Core.Exploration;

/// <summary>
/// SQLite persistence for <c>exploration_sources</c>, <c>explored_urls</c>, and <c>exploration_sync_state</c> in
/// <c>rig.db</c>. Every write is transactional and safe for concurrent CLI and web callers.
/// </summary>
public sealed class ExplorationStore
{
    private const string SyncStateKey = "default";

    private readonly string _dbPath;
    private readonly TimeProvider _clock;

    /// <summary>Opens a store backed by <paramref name="dbPath"/>.</summary>
    public ExplorationStore(string dbPath, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(dbPath);
        _dbPath = dbPath;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Lists active exploration sources, optionally filtered by enabled state and/or due status.</summary>
    public IReadOnlyList<ExplorationSource> ListSources(bool? enabled = null, bool dueOnly = false)
    {
        using var connection = RigDatabase.Open(_dbPath, _clock);
        var all = ReadSources(connection, includeDeleted: false);
        var now = _clock.GetUtcNow();
        return
        [
            .. all.Where(source =>
                (enabled is null || source.Enabled == enabled.Value)
                && (!dueOnly || ExplorationSchedule.IsSourceDue(source, now))),
        ];
    }

    /// <summary>Lists all exploration sources including tombstoned (<c>deleted_at IS NOT NULL</c>) rows.</summary>
    public IReadOnlyList<ExplorationSource> ListAllSourcesIncludingDeleted()
    {
        using var connection = RigDatabase.Open(_dbPath, _clock);
        return ReadSources(connection, includeDeleted: true, orderById: true);
    }

    /// <summary>Lists all tracked URLs in <c>explored_urls</c> without a row limit.</summary>
    public IReadOnlyList<ExploredUrl> ListAllUrls()
    {
        using var connection = RigDatabase.Open(_dbPath, _clock);
        return ReadAllUrls(connection);
    }

    /// <summary>
    /// Inserts up to <paramref name="maxPropose"/> proposed sources in a disabled (paused) state for human review.
    /// Strictly skips any proposal whose <c>id</c>, normalized <c>url</c>, or original website host already exists in
    /// <c>exploration_sources</c> (including tombstoned rows where <c>deleted_at IS NOT NULL</c>).
    /// </summary>
    public IReadOnlyList<string> ProposeSources(IReadOnlyList<ExplorationSourceInput> proposals, int maxPropose = 5)
    {
        ArgumentNullException.ThrowIfNull(proposals);
        return ProposeSources([.. proposals.Select(source => new ExplorationSourceProposal(source))], maxPropose);
    }

    /// <summary>
    /// Inserts up to <paramref name="maxPropose"/> proposed sources in a disabled (paused) state for human review,
    /// deduplicating hosts by each proposal's original website host rather than a shared external feed host.
    /// </summary>
    public IReadOnlyList<string> ProposeSources(IReadOnlyList<ExplorationSourceProposal> proposals, int maxPropose = 5)
    {
        ArgumentNullException.ThrowIfNull(proposals);
        if (maxPropose is < 1 or > 100)
        {
            throw new ArgumentException("max_propose must be between 1 and 100.", nameof(maxPropose));
        }

        if (proposals.Count == 0)
        {
            return [];
        }

        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());
        var addedIds = new List<string>();

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);

        var existingAll = ReadSources(connection, includeDeleted: true, orderById: true, tx: tx);
        var knownIds = new HashSet<string>(StringComparer.Ordinal);
        var knownUrls = new HashSet<string>(StringComparer.Ordinal);
        var knownHosts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var existing in existingAll)
        {
            knownIds.Add(existing.Id);
            knownUrls.Add(existing.Url);
            if (!string.IsNullOrWhiteSpace(existing.MachineUrl))
            {
                knownUrls.Add(existing.MachineUrl);
            }

            if (Uri.TryCreate(existing.Url, UriKind.Absolute, out var uri) && uri.Host.Length > 0)
            {
                knownHosts.Add(StripWww(uri.Host));
            }
        }

        foreach (var proposal in proposals)
        {
            if (addedIds.Count >= maxPropose)
            {
                break;
            }

            var entry = proposal.Source;
            var name = entry.Name?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                continue;
            }

            string normalizedUrl;
            string? normalizedMachineUrl;
            try
            {
                normalizedUrl = ExplorationVocabulary.NormalizeHttpUrl(entry.Url);
                normalizedMachineUrl = ExplorationVocabulary.NormalizeOptionalHttpUrl(entry.MachineUrl);
            }
            catch (ArgumentException)
            {
                continue;
            }

            var dedupHost = !string.IsNullOrWhiteSpace(proposal.CandidateHost)
                ? StripWww(proposal.CandidateHost)
                : StripWww(ExplorationVocabulary.ExtractHost(normalizedUrl));
            string id;
            try
            {
                id = ExplorationVocabulary.NormalizeId(entry.Id, name);
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (knownIds.Contains(id)
                || knownUrls.Contains(normalizedUrl)
                || (normalizedMachineUrl is not null && knownUrls.Contains(normalizedMachineUrl))
                || knownHosts.Contains(dedupHost))
            {
                continue;
            }

            var kind = ExplorationVocabulary.NormalizeKind(entry.Kind);
            var cadence = ExplorationVocabulary.NormalizeCadence(entry.Cadence);
            var cron = string.IsNullOrWhiteSpace(entry.ScheduleCron) ? null : CronSchedule.Parse(entry.ScheduleCron).Expression;
            var timezone = ExplorationSchedule.NormalizeTimezone(entry.Timezone);
            var priority = ExplorationVocabulary.NormalizePriority(entry.Priority);
            var maxItems = ExplorationVocabulary.ValidateMaxItems(entry.MaxItems);

            var row = new ExplorationSource(
                Id: id,
                Name: name,
                Url: normalizedUrl,
                Kind: kind,
                Cadence: cadence,
                ScheduleCron: cron,
                Timezone: timezone,
                Priority: priority,
                MaxItems: maxItems,
                Enabled: false,
                Topics: entry.Topics?.Trim() ?? string.Empty,
                Notes: entry.Notes?.Trim() ?? string.Empty,
                LastCheckedAt: null,
                NextCheckAt: null,
                UpdatedAt: nowIso,
                DeletedAt: null,
                MachineUrl: normalizedMachineUrl);
            InsertSourceRow(connection, tx, row);

            knownIds.Add(id);
            knownUrls.Add(normalizedUrl);
            if (normalizedMachineUrl is not null)
            {
                knownUrls.Add(normalizedMachineUrl);
            }

            knownHosts.Add(dedupHost);
            addedIds.Add(id);
        }

        tx.Commit();
        return addedIds;
    }

    /// <summary>
    /// Inserts vault frontmatter <c>source:</c> URLs into <c>explored_urls</c> when absent, using
    /// <c>recheck_policy = "once"</c>, <c>verdict = "saved"</c>, and <c>reason = "imported from vault"</c>.
    /// Existing rows in <c>explored_urls</c> are never overwritten.
    /// </summary>
    public VaultVisitedImportResult ImportVisitedUrls(IReadOnlyList<VaultVisitedUrlEntry> entries, int notesScanned)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());
        var imported = 0;
        var skipped = 0;

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);

        foreach (var entry in entries)
        {
            var normalized = ExplorationVocabulary.NormalizeHttpUrl(entry.NormalizedUrl);
            var host = ExplorationVocabulary.ExtractHost(normalized);
            var raw = string.IsNullOrWhiteSpace(entry.RawUrl) ? normalized : entry.RawUrl.Trim();
            var notePath = string.IsNullOrWhiteSpace(entry.NotePath) ? null : entry.NotePath.Trim();

            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                INSERT OR IGNORE INTO explored_urls (
                    normalized_url, raw_url, host, source_id, recheck_policy, next_check_at,
                    first_seen_at, last_seen_at, visit_count, etag, content_hash, verdict, note_path, reason, updated_at
                )
                VALUES (
                    $norm, $raw, $host, NULL, 'once', NULL,
                    $now, $now, 1, NULL, NULL, 'saved', $note_path, 'imported from vault', $now
                )
                """;
            command.Parameters.AddWithValue("$norm", normalized);
            command.Parameters.AddWithValue("$raw", raw);
            command.Parameters.AddWithValue("$host", host);
            command.Parameters.AddWithValue("$note_path", (object?)notePath ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", nowIso);
            if (command.ExecuteNonQuery() > 0)
            {
                imported++;
            }
            else
            {
                skipped++;
            }
        }

        tx.Commit();
        return new VaultVisitedImportResult(notesScanned, entries.Count, imported, skipped);
    }

    private static string StripWww(string host)
    {
        var lower = host.Trim().ToLowerInvariant();
        return lower.StartsWith("www.", StringComparison.Ordinal) ? lower[4..] : lower;
    }

    /// <summary>Reads a single active source by its <paramref name="id"/>, or null if absent or tombstoned.</summary>
    public ExplorationSource? GetSource(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var connection = RigDatabase.Open(_dbPath, _clock);
        return ReadSourceById(connection, id.Trim().ToLowerInvariant());
    }

    /// <summary>
    /// Creates or updates an exploration source, normalizing its URL and validating its schedule.
    /// If a tombstoned row with the same <c>id</c> exists, it is resurrected cleanly.
    /// </summary>
    /// <exception cref="ArgumentException">Any field is invalid or the URL belongs to another active source id.</exception>
    public ExplorationSource UpsertSource(ExplorationSourceInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            throw new ArgumentException("name is required.", nameof(input));
        }

        var normalizedUrl = ExplorationVocabulary.NormalizeHttpUrl(input.Url);
        var normalizedMachineUrl = ExplorationVocabulary.NormalizeOptionalHttpUrl(input.MachineUrl);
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

        // Only active rows carry forward last_checked_at; resurrecting a tombstone starts fresh.
        var existing = ReadSourceById(connection, id, tx);
        if (input.CreateOnly)
        {
            if (existing is not null || HasAnySourceId(connection, tx, id))
            {
                throw new ArgumentException($"A source with id '{id}' already exists.", nameof(input));
            }

            var exactUrlOwner = FindAnySourceIdByUrlOrMachineUrl(connection, tx, normalizedUrl);
            if (exactUrlOwner is not null)
            {
                throw new ArgumentException($"A source with URL '{normalizedUrl}' already exists (id: {exactUrlOwner}).", nameof(input));
            }

            if (normalizedMachineUrl is not null)
            {
                var machineOwner = FindAnySourceIdByUrlOrMachineUrl(connection, tx, normalizedMachineUrl);
                if (machineOwner is not null)
                {
                    throw new ArgumentException($"A source with machine URL '{normalizedMachineUrl}' already exists (id: {machineOwner}).", nameof(input));
                }
            }
        }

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
                    id, name, url, machine_url, kind, cadence, schedule_cron, timezone, priority, max_items,
                    enabled, topics, notes, last_checked_at, next_check_at, updated_at, deleted_at
                )
                VALUES (
                    $id, $name, $url, $machine_url, $kind, $cadence, $cron, $tz, $priority, $max_items,
                    $enabled, $topics, $notes, $last_checked, $next_check, $updated_at, NULL
                )
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    url = excluded.url,
                    machine_url = excluded.machine_url,
                    kind = excluded.kind,
                    cadence = excluded.cadence,
                    schedule_cron = excluded.schedule_cron,
                    timezone = excluded.timezone,
                    priority = excluded.priority,
                    max_items = excluded.max_items,
                    enabled = excluded.enabled,
                    topics = excluded.topics,
                    notes = excluded.notes,
                    last_checked_at = excluded.last_checked_at,
                    next_check_at = excluded.next_check_at,
                    updated_at = excluded.updated_at,
                    deleted_at = NULL
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$url", normalizedUrl);
            command.Parameters.AddWithValue("$machine_url", (object?)normalizedMachineUrl ?? DBNull.Value);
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

    /// <summary>Enables or disables an active source, returning null when the id does not exist or is tombstoned.</summary>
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
            command.CommandText = "UPDATE exploration_sources SET enabled = $enabled, updated_at = $updated_at WHERE id = $id AND deleted_at IS NULL";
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

    /// <summary>Clears <c>next_check_at</c> on an active source so the next run picks it up immediately.</summary>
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
            command.CommandText = "UPDATE exploration_sources SET next_check_at = NULL, updated_at = $updated_at WHERE id = $id AND deleted_at IS NULL";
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

    /// <summary>Tombstones an active source by id so deletes propagate across peer syncs; returns false if absent or already tombstoned.</summary>
    public bool DeleteSource(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());
        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE exploration_sources SET deleted_at = $now, updated_at = $now WHERE id = $id AND deleted_at IS NULL";
        command.Parameters.AddWithValue("$now", nowIso);
        command.Parameters.AddWithValue("$id", id.Trim().ToLowerInvariant());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Idempotently seeds exploration sources. Any active row whose <c>id</c> or normalized <c>url</c> already exists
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
            var normalizedMachineUrl = ExplorationVocabulary.NormalizeOptionalHttpUrl(entry.MachineUrl);
            var id = ExplorationVocabulary.NormalizeId(entry.Id, name);
            var kind = ExplorationVocabulary.NormalizeKind(entry.Kind);
            var cadence = ExplorationVocabulary.NormalizeCadence(entry.Cadence);
            var cron = string.IsNullOrWhiteSpace(entry.ScheduleCron) ? null : CronSchedule.Parse(entry.ScheduleCron).Expression;
            var timezone = ExplorationSchedule.NormalizeTimezone(entry.Timezone);
            var priority = ExplorationVocabulary.NormalizePriority(entry.Priority);
            var maxItems = ExplorationVocabulary.ValidateMaxItems(entry.MaxItems);

            if (ReadSourceById(connection, id, tx) is not null
                || FindSourceIdByUrl(connection, tx, normalizedUrl) is not null)
            {
                skipped++;
                continue;
            }

            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                INSERT INTO exploration_sources (
                    id, name, url, machine_url, kind, cadence, schedule_cron, timezone, priority, max_items,
                    enabled, topics, notes, last_checked_at, next_check_at, updated_at, deleted_at
                )
                VALUES (
                    $id, $name, $url, $machine_url, $kind, $cadence, $cron, $tz, $priority, $max_items,
                    $enabled, $topics, $notes, NULL, NULL, $updated_at, NULL
                )
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    url = excluded.url,
                    machine_url = excluded.machine_url,
                    kind = excluded.kind,
                    cadence = excluded.cadence,
                    schedule_cron = excluded.schedule_cron,
                    timezone = excluded.timezone,
                    priority = excluded.priority,
                    max_items = excluded.max_items,
                    enabled = excluded.enabled,
                    topics = excluded.topics,
                    notes = excluded.notes,
                    last_checked_at = NULL,
                    next_check_at = NULL,
                    updated_at = excluded.updated_at,
                    deleted_at = NULL
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$url", normalizedUrl);
            command.Parameters.AddWithValue("$machine_url", (object?)normalizedMachineUrl ?? DBNull.Value);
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
            command.ExecuteNonQuery();
            addedIds.Add(id);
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
    /// <c>first_seen_at</c>). If <c>source_id</c> is provided or the URL matches an active configured source, that
    /// source's <c>last_checked_at</c> and <c>next_check_at</c> are updated in the same transaction.
    /// </summary>
    public ExploredUrl RecordVisit(RecordVisitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalized = ExplorationVocabulary.NormalizeHttpUrl(request.RawUrl);
        var normalizedWithPort = ExplorationVocabulary.NormalizeOptionalHttpUrl(request.RawUrl);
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
            : ReadSourceByUrl(connection, normalized, normalizedWithPort, tx);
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
                    first_seen_at, last_seen_at, visit_count, etag, content_hash, verdict, note_path, reason, updated_at
                )
                VALUES (
                    $norm, $raw, $host, $source_id, $policy, $next_check,
                    $first_seen, $last_seen, $count, $etag, $hash, $verdict, $note_path, $reason, $updated_at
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
                    reason = excluded.reason,
                    updated_at = excluded.updated_at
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
            command.Parameters.AddWithValue("$updated_at", nowIso);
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
                WHERE id = $id AND deleted_at IS NULL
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
        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());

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
                SET recheck_policy = $policy, next_check_at = $next, verdict = $verdict, reason = $reason, updated_at = $updated_at
                WHERE normalized_url = $norm
                """;
            command.Parameters.AddWithValue("$policy", nextPolicy);
            command.Parameters.AddWithValue("$next", (object?)nextCheckIso ?? DBNull.Value);
            command.Parameters.AddWithValue("$verdict", (object?)nextVerdict ?? DBNull.Value);
            command.Parameters.AddWithValue("$reason", (object?)nextReason ?? DBNull.Value);
            command.Parameters.AddWithValue("$updated_at", nowIso);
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

    /// <summary>Returns filtered active sources, filtered URLs, and overall summary stats in one consistent read.</summary>
    public ExplorationSnapshot GetSnapshot(string? query = null, string? policy = null, bool? enabled = null, int urlLimit = 200)
    {
        var clampedLimit = Math.Clamp(urlLimit, 1, 1000);
        var normalizedPolicy = string.IsNullOrWhiteSpace(policy) ? null : ExplorationVocabulary.NormalizeRecheckPolicy(policy);
        var now = _clock.GetUtcNow();

        using var connection = RigDatabase.Open(_dbPath, _clock);
        var allSources = ReadSources(connection, includeDeleted: false);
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

    /// <summary>Reads the configured sync peer and last sync telemetry from <c>exploration_sync_state</c>.</summary>
    public ExplorationSyncState GetSyncState()
    {
        using var connection = RigDatabase.Open(_dbPath, _clock);
        return ReadSyncState(connection);
    }

    /// <summary>Validates and saves the sync peer base URL in <c>exploration_sync_state</c>.</summary>
    /// <exception cref="ArgumentException"><paramref name="peerUrl"/> is not a valid HTTP(S) peer base URL.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Peer base URL text validated by ExplorationVocabulary.")]
    public ExplorationSyncState SetSyncPeer(string peerUrl)
    {
        var normalized = ExplorationVocabulary.NormalizePeerUrl(peerUrl);
        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);
        var existing = ReadSyncState(connection, tx);
        var samePeer = string.Equals(existing.PeerUrl, normalized, StringComparison.Ordinal);

        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = """
                INSERT INTO exploration_sync_state (key, peer_url, last_synced_at, last_status, last_error, updated_at)
                VALUES ($key, $peer_url, $last_synced_at, $last_status, $last_error, $updated_at)
                ON CONFLICT(key) DO UPDATE SET
                    peer_url = excluded.peer_url,
                    last_synced_at = excluded.last_synced_at,
                    last_status = excluded.last_status,
                    last_error = excluded.last_error,
                    updated_at = excluded.updated_at
                """;
            command.Parameters.AddWithValue("$key", SyncStateKey);
            command.Parameters.AddWithValue("$peer_url", normalized);
            command.Parameters.AddWithValue("$last_synced_at", samePeer ? (object?)existing.LastSyncedAt ?? DBNull.Value : DBNull.Value);
            command.Parameters.AddWithValue("$last_status", samePeer ? (object?)existing.LastStatus ?? DBNull.Value : DBNull.Value);
            command.Parameters.AddWithValue("$last_error", samePeer ? (object?)existing.LastError ?? DBNull.Value : DBNull.Value);
            command.Parameters.AddWithValue("$updated_at", nowIso);
            command.ExecuteNonQuery();
        }

        var updated = ReadSyncState(connection, tx);
        tx.Commit();
        return updated;
    }

    /// <summary>Clears the saved sync peer and telemetry from <c>exploration_sync_state</c>.</summary>
    public ExplorationSyncState ClearSyncPeer()
    {
        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM exploration_sync_state WHERE key = $key";
        command.Parameters.AddWithValue("$key", SyncStateKey);
        command.ExecuteNonQuery();
        return ExplorationSyncState.Empty;
    }

    /// <summary>
    /// Records the outcome of a sync attempt against <paramref name="peerUrl"/> in <c>exploration_sync_state</c>.
    /// When <paramref name="onlyIfPeerMatches"/> is true, the write is skipped if the saved peer was cleared or
    /// changed while the sync was in flight.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Peer base URL text validated by ExplorationVocabulary.")]
    public ExplorationSyncState RecordSyncResult(string peerUrl, string status, string? error, bool onlyIfPeerMatches = false)
    {
        var normalized = ExplorationVocabulary.NormalizePeerUrl(peerUrl);
        if (string.IsNullOrWhiteSpace(status))
        {
            throw new ArgumentException("status is required.", nameof(status));
        }

        var normalizedStatus = status.Trim().ToLowerInvariant();
        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);
        var existing = ReadSyncState(connection, tx);
        var samePeer = string.Equals(existing.PeerUrl, normalized, StringComparison.Ordinal);
        if (onlyIfPeerMatches && !samePeer)
        {
            return existing;
        }

        var lastSyncedAt = normalizedStatus == "ok"
            ? nowIso
            : samePeer ? existing.LastSyncedAt : null;
        var lastError = normalizedStatus == "ok"
            ? null
            : string.IsNullOrWhiteSpace(error) ? "Sync failed." : error.Trim();

        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = """
                INSERT INTO exploration_sync_state (key, peer_url, last_synced_at, last_status, last_error, updated_at)
                VALUES ($key, $peer_url, $last_synced_at, $last_status, $last_error, $updated_at)
                ON CONFLICT(key) DO UPDATE SET
                    peer_url = excluded.peer_url,
                    last_synced_at = excluded.last_synced_at,
                    last_status = excluded.last_status,
                    last_error = excluded.last_error,
                    updated_at = excluded.updated_at
                """;
            command.Parameters.AddWithValue("$key", SyncStateKey);
            command.Parameters.AddWithValue("$peer_url", normalized);
            command.Parameters.AddWithValue("$last_synced_at", (object?)lastSyncedAt ?? DBNull.Value);
            command.Parameters.AddWithValue("$last_status", normalizedStatus);
            command.Parameters.AddWithValue("$last_error", (object?)lastError ?? DBNull.Value);
            command.Parameters.AddWithValue("$updated_at", nowIso);
            command.ExecuteNonQuery();
        }

        var updated = ReadSyncState(connection, tx);
        tx.Commit();
        return updated;
    }

    /// <summary>Exports all <c>exploration_sources</c> (including tombstones) and all <c>explored_urls</c> for peer sync.</summary>
    public ExplorationSyncPayload ExportSyncPayload()
    {
        using var connection = RigDatabase.Open(_dbPath, _clock);
        var sources = ReadSources(connection, includeDeleted: true, orderById: true);
        var urls = ReadAllUrls(connection);
        return new ExplorationSyncPayload(sources, urls);
    }

    /// <summary>
    /// Commutatively and idempotently merges a remote <see cref="ExplorationSyncPayload"/> into this store inside a
    /// single immediate write transaction.
    /// </summary>
    public ExplorationSyncMergeStats MergeSyncPayload(ExplorationSyncPayload remote)
    {
        ArgumentNullException.ThrowIfNull(remote);
        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());

        var normalizedRemoteSources = (remote.Sources ?? [])
            .Select(source => NormalizeSyncSource(source, nowIso))
            .ToList();
        var normalizedRemoteUrls = (remote.Urls ?? [])
            .Select(url => NormalizeSyncUrl(url, nowIso))
            .ToList();

        using var connection = RigDatabase.Open(_dbPath, _clock);
        using var tx = connection.BeginTransaction(deferred: false);

        var (sourcesAdded, sourcesUpdated, sourcesTombstoned) = MergeSourcesInTransaction(connection, tx, normalizedRemoteSources);
        var (urlsAdded, urlsUpdated) = MergeUrlsInTransaction(connection, tx, normalizedRemoteUrls);

        tx.Commit();
        return new ExplorationSyncMergeStats(sourcesAdded, sourcesUpdated, sourcesTombstoned, urlsAdded, urlsUpdated);
    }

    private static (int Added, int Updated, int Tombstoned) MergeSourcesInTransaction(
        SqliteConnection connection,
        SqliteTransaction tx,
        List<ExplorationSource> remoteSources)
    {
        var localById = ReadSources(connection, includeDeleted: true, orderById: true, tx: tx)
            .ToDictionary(s => s.Id, StringComparer.Ordinal);
        var mergedById = new Dictionary<string, ExplorationSource>(localById, StringComparer.Ordinal);

        foreach (var remote in remoteSources)
        {
            mergedById[remote.Id] = mergedById.TryGetValue(remote.Id, out var existing)
                ? MergeSource(existing, remote)
                : remote with { HasMachineUrl = true };
        }

        // Resolve any active URL collisions across distinct IDs deterministically so the partial unique index
        // on (url) WHERE deleted_at IS NULL is always satisfied and both peers converge to the exact same winner.
        var activeGroups = mergedById.Values
            .Where(s => s.DeletedAt is null)
            .GroupBy(s => s.Url, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();
        foreach (var group in activeGroups)
        {
            var ordered = group
                .OrderByDescending(s => s, SourcePrecedenceComparer.Instance)
                .ToList();
            var winner = ordered[0];
            foreach (var loser in ordered.Skip(1))
            {
                var tombstoneAt = MaxTimestamp(loser.UpdatedAt, winner.UpdatedAt) ?? winner.UpdatedAt;
                mergedById[loser.Id] = loser with { DeletedAt = tombstoneAt, UpdatedAt = tombstoneAt };
            }
        }

        var toInsert = new List<ExplorationSource>();
        var toUpdate = new List<ExplorationSource>();
        var added = 0;
        var updated = 0;
        var tombstoned = 0;

        foreach (var (id, merged) in mergedById)
        {
            if (!localById.TryGetValue(id, out var local))
            {
                toInsert.Add(merged);
                if (merged.DeletedAt is not null)
                {
                    tombstoned++;
                }
                else
                {
                    added++;
                }
            }
            else if (merged != local)
            {
                toUpdate.Add(merged);
                if (local.DeletedAt is null && merged.DeletedAt is not null)
                {
                    tombstoned++;
                }
                else
                {
                    updated++;
                }
            }
        }

        if (toInsert.Count == 0 && toUpdate.Count == 0)
        {
            return (0, 0, 0);
        }

        // Phase 1: Write tombstoned updates first so their active URLs are freed immediately.
        foreach (var row in toUpdate.Where(r => r.DeletedAt is not null))
        {
            UpdateSourceRow(connection, tx, row);
        }

        // Phase 2a: Park any active row whose URL is changing onto a unique sentinel so active URL swaps
        // (e.g. A and B exchanging URLs) never collide with the partial unique index mid-update.
        var activeUpdates = toUpdate.Where(r => r.DeletedAt is null).ToList();
        foreach (var row in activeUpdates)
        {
            if (!string.Equals(localById[row.Id].Url, row.Url, StringComparison.Ordinal))
            {
                using var park = connection.CreateCommand();
                park.Transaction = tx;
                park.CommandText = "UPDATE exploration_sources SET url = $tmp WHERE id = $id";
                park.Parameters.AddWithValue("$tmp", $"__sync_swap__:{row.Id}");
                park.Parameters.AddWithValue("$id", row.Id);
                park.ExecuteNonQuery();
            }
        }

        // Phase 2b: Apply active updates and all inserts cleanly.
        foreach (var row in activeUpdates)
        {
            UpdateSourceRow(connection, tx, row);
        }

        foreach (var row in toInsert)
        {
            InsertSourceRow(connection, tx, row);
        }

        return (added, updated, tombstoned);
    }

    private static (int Added, int Updated) MergeUrlsInTransaction(
        SqliteConnection connection,
        SqliteTransaction tx,
        List<ExploredUrl> remoteUrls)
    {
        var localByUrl = ReadAllUrls(connection, tx)
            .ToDictionary(u => u.NormalizedUrl, StringComparer.Ordinal);
        var mergedByUrl = new Dictionary<string, ExploredUrl>(localByUrl, StringComparer.Ordinal);

        foreach (var remote in remoteUrls)
        {
            mergedByUrl[remote.NormalizedUrl] = mergedByUrl.TryGetValue(remote.NormalizedUrl, out var existing)
                ? MergeUrl(existing, remote)
                : remote;
        }

        var added = 0;
        var updated = 0;
        foreach (var (key, merged) in mergedByUrl)
        {
            if (!localByUrl.TryGetValue(key, out var local))
            {
                UpsertUrlRow(connection, tx, merged);
                added++;
            }
            else if (merged != local)
            {
                UpsertUrlRow(connection, tx, merged);
                updated++;
            }
        }

        return (added, updated);
    }

    private static ExplorationSource MergeSource(ExplorationSource a, ExplorationSource b)
    {
        if (a == b)
        {
            return a;
        }

        var (winner, loser) = SourcePrecedenceComparer.Instance.Compare(a, b) >= 0 ? (a, b) : (b, a);
        // Preserve a configured machine_url when a newer update comes from a legacy peer that omitted machine_url,
        // while allowing explicit nulls from upgraded peers (HasMachineUrl == true) to clear it.
        var mergedMachineUrl = !winner.HasMachineUrl && loser.HasMachineUrl
            ? loser.MachineUrl
            : winner.MachineUrl;
        if (winner.DeletedAt is null && loser.DeletedAt is not null)
        {
            // Resurrecting a previously tombstoned source starts with fresh scheduling; never carry pre-deletion
            // last_checked_at / next_check_at from an older tombstone into the recreated active row.
            return winner with { MachineUrl = mergedMachineUrl, HasMachineUrl = true };
        }

        var mergedLastChecked = MaxTimestamp(winner.LastCheckedAt, loser.LastCheckedAt);
        var scheduleChanged = !string.Equals(winner.Cadence, loser.Cadence, StringComparison.Ordinal)
            || !string.Equals(winner.ScheduleCron, loser.ScheduleCron, StringComparison.Ordinal)
            || !string.Equals(winner.Timezone, loser.Timezone, StringComparison.Ordinal);

        string? mergedNextCheck;
        var lastCheckedAdvancedBeyondWinner = CompareTimestamps(mergedLastChecked, winner.LastCheckedAt) > 0;
        if (scheduleChanged)
        {
            if (winner.NextCheckAt is null)
            {
                mergedNextCheck = null;
            }
            else if (lastCheckedAdvancedBeyondWinner
                && ExplorationSchedule.TryParseTimestamp(mergedLastChecked, out var lastCheckedUtc))
            {
                var recomputed = ExplorationSchedule.ComputeSourceNextCheck(lastCheckedUtc, winner.Cadence, winner.ScheduleCron, winner.Timezone);
                mergedNextCheck = recomputed is { } dt ? ExplorationSchedule.FormatUtc(dt) : null;
            }
            else
            {
                mergedNextCheck = winner.NextCheckAt;
            }
        }
        else if (winner.NextCheckAt is null && winner.LastCheckedAt is not null)
        {
            // Winning side explicitly cleared next_check_at (reset-due) after a check.
            mergedNextCheck = null;
        }
        else if (lastCheckedAdvancedBeyondWinner)
        {
            mergedNextCheck = loser.NextCheckAt;
        }
        else
        {
            mergedNextCheck = winner.NextCheckAt;
        }

        return winner with
        {
            MachineUrl = mergedMachineUrl,
            LastCheckedAt = mergedLastChecked,
            NextCheckAt = mergedNextCheck,
            HasMachineUrl = true,
        };
    }

    private static ExploredUrl MergeUrl(ExploredUrl a, ExploredUrl b)
    {
        if (a == b)
        {
            return a;
        }

        var (winner, loser) = UrlPrecedenceComparer.Instance.Compare(a, b) >= 0 ? (a, b) : (b, a);
        var firstSeen = MinTimestamp(a.FirstSeenAt, b.FirstSeenAt) ?? winner.FirstSeenAt;
        var lastSeen = MaxTimestamp(a.LastSeenAt, b.LastSeenAt) ?? winner.LastSeenAt;
        var visitCount = Math.Max(a.VisitCount, b.VisitCount);
        var winnerUpdatedAt = EffectiveUpdatedAt(winner);

        string? nextCheck;
        if (winner.RecheckPolicy == "once")
        {
            nextCheck = null;
        }
        else if (CompareTimestamps(lastSeen, winner.LastSeenAt) > 0
            && ExplorationSchedule.TryParseTimestamp(lastSeen, out var lastSeenUtc))
        {
            var recomputed = ExplorationSchedule.ComputeUrlNextCheck(lastSeenUtc, winner.RecheckPolicy);
            nextCheck = recomputed is { } dt ? ExplorationSchedule.FormatUtc(dt) : null;
        }
        else
        {
            nextCheck = winner.NextCheckAt;
        }

        // Preserve non-null metadata from the other side when the winning record's optional field is null,
        // except when the winning record was an explicit policy/verdict update (updated_at > last_seen_at).
        var explicitPolicyUpdate = CompareTimestamps(winnerUpdatedAt, winner.LastSeenAt) > 0;
        var verdict = explicitPolicyUpdate ? winner.Verdict : winner.Verdict ?? loser.Verdict;
        var reason = explicitPolicyUpdate ? winner.Reason : winner.Reason ?? loser.Reason;

        return new ExploredUrl(
            NormalizedUrl: winner.NormalizedUrl,
            RawUrl: winner.RawUrl,
            Host: winner.Host,
            SourceId: winner.SourceId ?? loser.SourceId,
            RecheckPolicy: winner.RecheckPolicy,
            NextCheckAt: nextCheck,
            FirstSeenAt: firstSeen,
            LastSeenAt: lastSeen,
            VisitCount: visitCount,
            Etag: winner.Etag ?? loser.Etag,
            ContentHash: winner.ContentHash ?? loser.ContentHash,
            Verdict: verdict,
            NotePath: winner.NotePath ?? loser.NotePath,
            Reason: reason,
            UpdatedAt: winnerUpdatedAt);
    }

    private static ExplorationSource NormalizeSyncSource(ExplorationSource source, string fallbackNowIso)
    {
        ArgumentNullException.ThrowIfNull(source);
        var name = source.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            throw new ArgumentException("Sync source is missing a name.", nameof(source));
        }

        var normalizedUrl = ExplorationVocabulary.NormalizeHttpUrl(source.Url);
        var normalizedMachineUrl = ExplorationVocabulary.NormalizeOptionalHttpUrl(source.MachineUrl);
        var id = ExplorationVocabulary.NormalizeId(source.Id, name);
        var kind = ExplorationVocabulary.NormalizeKind(source.Kind);
        var cadence = ExplorationVocabulary.NormalizeCadence(source.Cadence);
        var cron = string.IsNullOrWhiteSpace(source.ScheduleCron) ? null : CronSchedule.Parse(source.ScheduleCron).Expression;
        var timezone = ExplorationSchedule.NormalizeTimezone(source.Timezone);
        var priority = ExplorationVocabulary.NormalizePriority(source.Priority);
        var maxItems = ExplorationVocabulary.ValidateMaxItems(source.MaxItems);
        var updatedAt = string.IsNullOrWhiteSpace(source.UpdatedAt) ? fallbackNowIso : source.UpdatedAt.Trim();
        var deletedAt = string.IsNullOrWhiteSpace(source.DeletedAt) ? null : source.DeletedAt.Trim();
        var lastChecked = string.IsNullOrWhiteSpace(source.LastCheckedAt) ? null : source.LastCheckedAt.Trim();
        var nextCheck = string.IsNullOrWhiteSpace(source.NextCheckAt) ? null : source.NextCheckAt.Trim();

        return new ExplorationSource(
            Id: id,
            Name: name,
            Url: normalizedUrl,
            Kind: kind,
            Cadence: cadence,
            ScheduleCron: cron,
            Timezone: timezone,
            Priority: priority,
            MaxItems: maxItems,
            Enabled: source.Enabled,
            Topics: source.Topics?.Trim() ?? string.Empty,
            Notes: source.Notes?.Trim() ?? string.Empty,
            LastCheckedAt: lastChecked,
            NextCheckAt: nextCheck,
            UpdatedAt: updatedAt,
            DeletedAt: deletedAt,
            MachineUrl: normalizedMachineUrl,
            HasMachineUrl: source.HasMachineUrl);
    }

    private static ExploredUrl NormalizeSyncUrl(ExploredUrl url, string fallbackNowIso)
    {
        ArgumentNullException.ThrowIfNull(url);
        var normalized = ExplorationVocabulary.NormalizeHttpUrl(url.NormalizedUrl);
        var raw = string.IsNullOrWhiteSpace(url.RawUrl) ? normalized : url.RawUrl.Trim();
        var host = ExplorationVocabulary.ExtractHost(normalized);
        var policy = ExplorationVocabulary.NormalizeRecheckPolicy(url.RecheckPolicy);
        var verdict = ExplorationVocabulary.NormalizeOptionalVerdict(url.Verdict);
        var firstSeen = string.IsNullOrWhiteSpace(url.FirstSeenAt) ? fallbackNowIso : url.FirstSeenAt.Trim();
        var lastSeen = string.IsNullOrWhiteSpace(url.LastSeenAt) ? firstSeen : url.LastSeenAt.Trim();
        var updatedAt = string.IsNullOrWhiteSpace(url.UpdatedAt) ? lastSeen : url.UpdatedAt.Trim();

        return new ExploredUrl(
            NormalizedUrl: normalized,
            RawUrl: raw,
            Host: host,
            SourceId: string.IsNullOrWhiteSpace(url.SourceId) ? null : url.SourceId.Trim().ToLowerInvariant(),
            RecheckPolicy: policy,
            NextCheckAt: string.IsNullOrWhiteSpace(url.NextCheckAt) ? null : url.NextCheckAt.Trim(),
            FirstSeenAt: firstSeen,
            LastSeenAt: lastSeen,
            VisitCount: Math.Max(1, url.VisitCount),
            Etag: string.IsNullOrWhiteSpace(url.Etag) ? null : url.Etag,
            ContentHash: string.IsNullOrWhiteSpace(url.ContentHash) ? null : url.ContentHash,
            Verdict: verdict,
            NotePath: string.IsNullOrWhiteSpace(url.NotePath) ? null : url.NotePath.Trim(),
            Reason: string.IsNullOrWhiteSpace(url.Reason) ? null : url.Reason.Trim(),
            UpdatedAt: updatedAt);
    }

    private static string EffectiveUpdatedAt(ExploredUrl url) =>
        string.IsNullOrWhiteSpace(url.UpdatedAt) ? url.LastSeenAt : url.UpdatedAt;

    private static int CompareTimestamps(string? left, string? right)
    {
        var leftEmpty = string.IsNullOrWhiteSpace(left);
        var rightEmpty = string.IsNullOrWhiteSpace(right);
        if (leftEmpty && rightEmpty)
        {
            return 0;
        }

        if (leftEmpty)
        {
            return -1;
        }

        if (rightEmpty)
        {
            return 1;
        }

        if (ExplorationSchedule.TryParseTimestamp(left, out var leftUtc)
            && ExplorationSchedule.TryParseTimestamp(right, out var rightUtc))
        {
            return leftUtc.CompareTo(rightUtc);
        }

        return StringComparer.Ordinal.Compare(left, right);
    }

    private static string? MaxTimestamp(string? left, string? right) =>
        CompareTimestamps(left, right) >= 0 ? left : right;

    private static string? MinTimestamp(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left))
        {
            return right;
        }

        if (string.IsNullOrWhiteSpace(right))
        {
            return left;
        }

        return CompareTimestamps(left, right) <= 0 ? left : right;
    }

    private static void InsertSourceRow(SqliteConnection connection, SqliteTransaction tx, ExplorationSource source)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO exploration_sources (
                id, name, url, machine_url, kind, cadence, schedule_cron, timezone, priority, max_items,
                enabled, topics, notes, last_checked_at, next_check_at, updated_at, deleted_at
            )
            VALUES (
                $id, $name, $url, $machine_url, $kind, $cadence, $cron, $tz, $priority, $max_items,
                $enabled, $topics, $notes, $last_checked, $next_check, $updated_at, $deleted_at
            )
            """;
        BindSourceParameters(command, source);
        command.ExecuteNonQuery();
    }

    private static void UpdateSourceRow(SqliteConnection connection, SqliteTransaction tx, ExplorationSource source)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            UPDATE exploration_sources SET
                name = $name,
                url = $url,
                machine_url = $machine_url,
                kind = $kind,
                cadence = $cadence,
                schedule_cron = $cron,
                timezone = $tz,
                priority = $priority,
                max_items = $max_items,
                enabled = $enabled,
                topics = $topics,
                notes = $notes,
                last_checked_at = $last_checked,
                next_check_at = $next_check,
                updated_at = $updated_at,
                deleted_at = $deleted_at
            WHERE id = $id
            """;
        BindSourceParameters(command, source);
        command.ExecuteNonQuery();
    }

    private static void BindSourceParameters(SqliteCommand command, ExplorationSource source)
    {
        command.Parameters.AddWithValue("$id", source.Id);
        command.Parameters.AddWithValue("$name", source.Name);
        command.Parameters.AddWithValue("$url", source.Url);
        command.Parameters.AddWithValue("$machine_url", (object?)source.MachineUrl ?? DBNull.Value);
        command.Parameters.AddWithValue("$kind", source.Kind);
        command.Parameters.AddWithValue("$cadence", source.Cadence);
        command.Parameters.AddWithValue("$cron", (object?)source.ScheduleCron ?? DBNull.Value);
        command.Parameters.AddWithValue("$tz", source.Timezone);
        command.Parameters.AddWithValue("$priority", source.Priority);
        command.Parameters.AddWithValue("$max_items", source.MaxItems);
        command.Parameters.AddWithValue("$enabled", source.Enabled ? 1 : 0);
        command.Parameters.AddWithValue("$topics", source.Topics);
        command.Parameters.AddWithValue("$notes", source.Notes);
        command.Parameters.AddWithValue("$last_checked", (object?)source.LastCheckedAt ?? DBNull.Value);
        command.Parameters.AddWithValue("$next_check", (object?)source.NextCheckAt ?? DBNull.Value);
        command.Parameters.AddWithValue("$updated_at", source.UpdatedAt);
        command.Parameters.AddWithValue("$deleted_at", (object?)source.DeletedAt ?? DBNull.Value);
    }

    private static void UpsertUrlRow(SqliteConnection connection, SqliteTransaction tx, ExploredUrl url)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO explored_urls (
                normalized_url, raw_url, host, source_id, recheck_policy, next_check_at,
                first_seen_at, last_seen_at, visit_count, etag, content_hash, verdict, note_path, reason, updated_at
            )
            VALUES (
                $norm, $raw, $host, $source_id, $policy, $next_check,
                $first_seen, $last_seen, $count, $etag, $hash, $verdict, $note_path, $reason, $updated_at
            )
            ON CONFLICT(normalized_url) DO UPDATE SET
                raw_url = excluded.raw_url,
                host = excluded.host,
                source_id = excluded.source_id,
                recheck_policy = excluded.recheck_policy,
                next_check_at = excluded.next_check_at,
                first_seen_at = excluded.first_seen_at,
                last_seen_at = excluded.last_seen_at,
                visit_count = excluded.visit_count,
                etag = excluded.etag,
                content_hash = excluded.content_hash,
                verdict = excluded.verdict,
                note_path = excluded.note_path,
                reason = excluded.reason,
                updated_at = excluded.updated_at
            """;
        command.Parameters.AddWithValue("$norm", url.NormalizedUrl);
        command.Parameters.AddWithValue("$raw", url.RawUrl);
        command.Parameters.AddWithValue("$host", url.Host);
        command.Parameters.AddWithValue("$source_id", (object?)url.SourceId ?? DBNull.Value);
        command.Parameters.AddWithValue("$policy", url.RecheckPolicy);
        command.Parameters.AddWithValue("$next_check", (object?)url.NextCheckAt ?? DBNull.Value);
        command.Parameters.AddWithValue("$first_seen", url.FirstSeenAt);
        command.Parameters.AddWithValue("$last_seen", url.LastSeenAt);
        command.Parameters.AddWithValue("$count", url.VisitCount);
        command.Parameters.AddWithValue("$etag", (object?)url.Etag ?? DBNull.Value);
        command.Parameters.AddWithValue("$hash", (object?)url.ContentHash ?? DBNull.Value);
        command.Parameters.AddWithValue("$verdict", (object?)url.Verdict ?? DBNull.Value);
        command.Parameters.AddWithValue("$note_path", (object?)url.NotePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$reason", (object?)url.Reason ?? DBNull.Value);
        command.Parameters.AddWithValue("$updated_at", EffectiveUpdatedAt(url));
        command.ExecuteNonQuery();
    }

    private static ExplorationSyncState ReadSyncState(SqliteConnection connection, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT peer_url, last_synced_at, last_status, last_error
            FROM exploration_sync_state
            WHERE key = $key
            """;
        command.Parameters.AddWithValue("$key", SyncStateKey);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return ExplorationSyncState.Empty;
        }

        return new ExplorationSyncState(
            PeerUrl: reader.GetString(0),
            LastSyncedAt: reader.IsDBNull(1) ? null : reader.GetString(1),
            LastStatus: reader.IsDBNull(2) ? null : reader.GetString(2),
            LastError: reader.IsDBNull(3) ? null : reader.GetString(3));
    }

    private static List<ExplorationSource> ReadSources(
        SqliteConnection connection,
        bool includeDeleted,
        bool orderById = false,
        SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        var where = includeDeleted ? string.Empty : "WHERE deleted_at IS NULL";
        var order = orderById
            ? "ORDER BY id ASC"
            : """
              ORDER BY enabled DESC,
                       CASE priority WHEN 'high' THEN 0 WHEN 'normal' THEN 1 ELSE 2 END,
                       name COLLATE NOCASE ASC
              """;
        // Fixed SQL clauses only; no external input enters the query text.
#pragma warning disable CA2100
        command.CommandText = $"""
            SELECT id, name, url, kind, cadence, schedule_cron, timezone, priority, max_items,
                   enabled, topics, notes, last_checked_at, next_check_at, updated_at, deleted_at, machine_url
            FROM exploration_sources
            {where}
            {order}
            """;
#pragma warning restore CA2100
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
                   enabled, topics, notes, last_checked_at, next_check_at, updated_at, deleted_at, machine_url
            FROM exploration_sources
            WHERE id = $id AND deleted_at IS NULL
            """;
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSource(reader) : null;
    }

    private static ExplorationSource? ReadSourceByUrl(
        SqliteConnection connection,
        string normalizedUrl,
        string? normalizedWithPort = null,
        SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT id, name, url, kind, cadence, schedule_cron, timezone, priority, max_items,
                   enabled, topics, notes, last_checked_at, next_check_at, updated_at, deleted_at, machine_url
            FROM exploration_sources
            WHERE (url = $url OR machine_url = $url OR ($machine_url IS NOT NULL AND machine_url = $machine_url))
              AND deleted_at IS NULL
            ORDER BY CASE
                WHEN url = $url THEN 0
                WHEN $machine_url IS NOT NULL AND machine_url = $machine_url THEN 1
                ELSE 2
            END, id ASC
            LIMIT 1
            """;
        command.Parameters.AddWithValue("$url", normalizedUrl);
        command.Parameters.AddWithValue("$machine_url", (object?)normalizedWithPort ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSource(reader) : null;
    }

    private static string? FindSourceIdByUrl(SqliteConnection connection, SqliteTransaction tx, string normalizedUrl)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT id FROM exploration_sources WHERE url = $url AND deleted_at IS NULL";
        command.Parameters.AddWithValue("$url", normalizedUrl);
        return command.ExecuteScalar() as string;
    }

    private static bool HasAnySourceId(SqliteConnection connection, SqliteTransaction tx, string id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT 1 FROM exploration_sources WHERE id = $id LIMIT 1";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is not null;
    }

    private static string? FindAnySourceIdByUrlOrMachineUrl(SqliteConnection connection, SqliteTransaction tx, string url)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT id FROM exploration_sources WHERE url = $url OR machine_url = $url ORDER BY id ASC LIMIT 1";
        command.Parameters.AddWithValue("$url", url);
        return command.ExecuteScalar() as string;
    }

    private static ExploredUrl? ReadUrlByNormalized(SqliteConnection connection, string normalizedUrl, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT normalized_url, raw_url, host, source_id, recheck_policy, next_check_at,
                   first_seen_at, last_seen_at, visit_count, etag, content_hash, verdict, note_path, reason,
                   COALESCE(updated_at, last_seen_at, first_seen_at)
            FROM explored_urls
            WHERE normalized_url = $norm
            """;
        command.Parameters.AddWithValue("$norm", normalizedUrl);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadUrl(reader) : null;
    }

    private static List<ExploredUrl> ReadAllUrls(SqliteConnection connection, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT normalized_url, raw_url, host, source_id, recheck_policy, next_check_at,
                   first_seen_at, last_seen_at, visit_count, etag, content_hash, verdict, note_path, reason,
                   COALESCE(updated_at, last_seen_at, first_seen_at)
            FROM explored_urls
            ORDER BY normalized_url ASC
            """;
        var results = new List<ExploredUrl>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadUrl(reader));
        }

        return results;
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
                   first_seen_at, last_seen_at, visit_count, etag, content_hash, verdict, note_path, reason,
                   COALESCE(updated_at, last_seen_at, first_seen_at)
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
            UpdatedAt: reader.GetString(14),
            DeletedAt: reader.IsDBNull(15) ? null : reader.GetString(15),
            MachineUrl: reader.IsDBNull(16) ? null : reader.GetString(16));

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
            Reason: reader.IsDBNull(13) ? null : reader.GetString(13),
            UpdatedAt: reader.IsDBNull(14) ? reader.GetString(7) : reader.GetString(14));

    private static int FirstNonZero(params ReadOnlySpan<int> comparisons)
    {
        foreach (var comparison in comparisons)
        {
            if (comparison != 0)
            {
                return comparison;
            }
        }

        return 0;
    }

    // Deterministic total ordering for source merge and URL collision tie-breaking (strictly symmetric).
    private sealed class SourcePrecedenceComparer : IComparer<ExplorationSource>
    {
        public static SourcePrecedenceComparer Instance { get; } = new();

        public int Compare(ExplorationSource? x, ExplorationSource? y) =>
            ReferenceEquals(x, y) ? 0
            : x is null ? -1
            : y is null ? 1
            : FirstNonZero(
                CompareTimestamps(x.UpdatedAt, y.UpdatedAt),
                CompareTimestamps(x.DeletedAt, y.DeletedAt),
                StringComparer.Ordinal.Compare(x.Name, y.Name),
                StringComparer.Ordinal.Compare(x.Url, y.Url),
                StringComparer.Ordinal.Compare(x.MachineUrl, y.MachineUrl),
                StringComparer.Ordinal.Compare(x.Kind, y.Kind),
                StringComparer.Ordinal.Compare(x.Cadence, y.Cadence),
                StringComparer.Ordinal.Compare(x.ScheduleCron, y.ScheduleCron),
                StringComparer.Ordinal.Compare(x.Timezone, y.Timezone),
                StringComparer.Ordinal.Compare(x.Priority, y.Priority),
                x.MaxItems.CompareTo(y.MaxItems),
                x.Enabled.CompareTo(y.Enabled),
                StringComparer.Ordinal.Compare(x.Topics, y.Topics),
                StringComparer.Ordinal.Compare(x.Notes, y.Notes),
                CompareTimestamps(x.LastCheckedAt, y.LastCheckedAt),
                CompareTimestamps(x.NextCheckAt, y.NextCheckAt),
                StringComparer.Ordinal.Compare(x.Id, y.Id));
    }

    // Deterministic total ordering for URL merge tie-breaking (strictly symmetric).
    private sealed class UrlPrecedenceComparer : IComparer<ExploredUrl>
    {
        public static UrlPrecedenceComparer Instance { get; } = new();

        public int Compare(ExploredUrl? x, ExploredUrl? y) =>
            ReferenceEquals(x, y) ? 0
            : x is null ? -1
            : y is null ? 1
            : FirstNonZero(
                CompareTimestamps(EffectiveUpdatedAt(x), EffectiveUpdatedAt(y)),
                CompareTimestamps(x.LastSeenAt, y.LastSeenAt),
                StringComparer.Ordinal.Compare(x.RecheckPolicy, y.RecheckPolicy),
                StringComparer.Ordinal.Compare(x.Verdict, y.Verdict),
                StringComparer.Ordinal.Compare(x.Reason, y.Reason),
                StringComparer.Ordinal.Compare(x.RawUrl, y.RawUrl),
                StringComparer.Ordinal.Compare(x.Host, y.Host),
                StringComparer.Ordinal.Compare(x.SourceId, y.SourceId),
                CompareTimestamps(x.NextCheckAt, y.NextCheckAt),
                StringComparer.Ordinal.Compare(x.Etag, y.Etag),
                StringComparer.Ordinal.Compare(x.ContentHash, y.ContentHash),
                StringComparer.Ordinal.Compare(x.NotePath, y.NotePath),
                CompareTimestamps(x.FirstSeenAt, y.FirstSeenAt),
                x.VisitCount.CompareTo(y.VisitCount),
                StringComparer.Ordinal.Compare(x.NormalizedUrl, y.NormalizedUrl));
    }
}
