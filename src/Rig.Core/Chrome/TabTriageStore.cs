using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rig.Core.Storage;

namespace Rig.Core.Chrome;

/// <summary>An event in a tab's triage history.</summary>
/// <param name="Id">Row identifier.</param>
/// <param name="TabKey">The tab this event belongs to.</param>
/// <param name="At">When the event happened (ISO-8601 UTC).</param>
/// <param name="Action">Event verb (<c>observed</c>, <c>closed</c>, <c>kept</c>, <c>snoozed</c>, <c>vault_queued</c>, <c>dropped</c>, <c>resumed</c>).</param>
/// <param name="Note">Optional human note or close detail.</param>
public sealed record TabTriageEvent(long Id, string TabKey, string At, string Action, string Note);

/// <summary>Persisted tab triage state returned to the CLI and web UI.</summary>
/// <param name="Tabs">Open tabs and recently triaged/closed tabs.</param>
/// <param name="Summary">Counts and memory totals over open tabs.</param>
/// <param name="LastRefreshedAt">Most recent snapshot timestamp, or null before the first refresh.</param>
/// <param name="EventsByKey">Recent decision/close events grouped by tab key.</param>
public sealed record TabTriageSnapshot(
    IReadOnlyList<TriagedTab> Tabs,
    TabTriageSummary Summary,
    string? LastRefreshedAt,
    IReadOnlyDictionary<string, IReadOnlyList<TabTriageEvent>> EventsByKey);

/// <summary>
/// Persists Chrome tab observations, open/idle timestamps, and local triage decisions in rig's SQLite database
/// (<c>tab_triage_items</c> and <c>tab_triage_events</c>).
/// </summary>
/// <param name="dbPath">Path to <c>rig.db</c>.</param>
/// <param name="clock">Clock for timestamps; defaults to <see cref="TimeProvider.System"/>.</param>
public sealed class TabTriageStore(string dbPath, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Reads prior observation timestamps and latest explicit user decisions for open or previously seen tabs.</summary>
    public IReadOnlyDictionary<string, TabPriorState> ReadPriorStates()
    {
        var result = new Dictionary<string, TabPriorState>(StringComparer.Ordinal);
        if (!File.Exists(dbPath))
        {
            return result;
        }

        using var connection = OpenReadOnly(dbPath);
        if (connection is null || !TableExists(connection, "tab_triage_items"))
        {
            return result;
        }

        var folderOverrides = ReadMetaPrefixed(connection, "folder:");
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT tab_key, first_seen_at, last_active_at, last_loaded_at, disposition, open_now,
                   profile, window_handle, runtime_id, normalized_url, suggested_folder
            FROM tab_triage_items
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var key = reader.GetString(0);
            var openNow = reader.GetInt32(5) != 0;
            var firstSeen = ParseTime(reader.GetString(1)) ?? _clock.GetUtcNow();
            var lastActive = reader.IsDBNull(2) ? null : ParseTime(reader.GetString(2));
            var lastLoaded = reader.IsDBNull(3) ? null : ParseTime(reader.GetString(3));
            var disposition = reader.GetString(4);
            var profile = reader.GetString(6);
            var windowHandle = reader.GetInt64(7);
            var runtimeId = reader.GetString(8);
            var normalizedUrl = reader.GetString(9);
            var storedFolder = reader.IsDBNull(10) ? null : reader.GetString(10);
            var explicitFolder = folderOverrides.TryGetValue(key, out var overrideFolder)
                ? overrideFolder
                : disposition == TabDispositions.VaultQueued ? storedFolder : null;
            string? userDecision = disposition is TabDispositions.Kept or TabDispositions.Snoozed or TabDispositions.VaultQueued or TabDispositions.Dropped
                ? disposition
                : null;
            // Only carry open/active timestamps forward when the tab was still open on the previous snapshot;
            // a re-opened tab starts a fresh open timer while remembering explicit user dispositions (e.g. vault_queued/kept).
            if (openNow)
            {
                result[key] = new TabPriorState(
                    key,
                    firstSeen,
                    lastActive,
                    lastLoaded,
                    userDecision,
                    Profile: profile,
                    WindowHandle: windowHandle,
                    RuntimeIdText: runtimeId,
                    NormalizedUrl: normalizedUrl,
                    SuggestedFolder: explicitFolder,
                    OpenNow: true);
            }
            else if (userDecision is not null || explicitFolder is not null)
            {
                result[key] = new TabPriorState(
                    key,
                    _clock.GetUtcNow(),
                    null,
                    null,
                    userDecision,
                    Profile: profile,
                    WindowHandle: 0,
                    RuntimeIdText: null,
                    NormalizedUrl: normalizedUrl,
                    SuggestedFolder: explicitFolder,
                    OpenNow: false);
            }
        }

        return result;
    }

    /// <summary>
    /// Reads normalized GitHub PR/issue URLs currently open in <c>triage_items</c> in the same SQLite database,
    /// without coupling to <c>Rig.Core.ReviewQueue</c>.
    /// </summary>
    public IReadOnlySet<string> ReadTrackedGitHubUrls()
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(dbPath))
        {
            return urls;
        }

        using var connection = OpenReadOnly(dbPath);
        if (connection is null || !TableExists(connection, "triage_items"))
        {
            return urls;
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT repo, number, payload FROM triage_items";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var repo = reader.GetString(0).ToLowerInvariant();
            var number = reader.GetInt32(1);
            var payload = reader.GetString(2);
            try
            {
                using var doc = JsonDocument.Parse(payload);
                var root = doc.RootElement;
                var state = root.TryGetProperty("state", out var stateEl) && stateEl.ValueKind == JsonValueKind.String
                    ? stateEl.GetString()
                    : null;
                var inScope = !root.TryGetProperty("in_scope", out var scopeEl) || scopeEl.ValueKind != JsonValueKind.False;
                if (!inScope || !string.Equals(state, "OPEN", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var kind = root.TryGetProperty("kind", out var kindEl) && kindEl.ValueKind == JsonValueKind.String
                    ? kindEl.GetString()
                    : "pr";
                var segment = string.Equals(kind, "issue", StringComparison.OrdinalIgnoreCase) ? "issues" : "pull";
                urls.Add($"https://github.com/{repo}/{segment}/{number.ToString(CultureInfo.InvariantCulture)}");
            }
            catch (JsonException)
            {
                // Skip malformed legacy rows without blocking tab triage.
            }
        }

        return urls;
    }

    /// <summary>
    /// Resolves a user-supplied profile filter (profile key, directory name, or display name) to all matching stored
    /// profile keys in <c>rig.db</c>, without migrating or mutating the database.
    /// </summary>
    public IReadOnlySet<string> ResolveProfileKeys(string? profileFilter)
    {
        var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(profileFilter))
        {
            return matches;
        }

        var wanted = profileFilter.Trim();
        matches.Add(wanted);
        if (!File.Exists(dbPath))
        {
            return matches;
        }

        using var connection = OpenReadOnly(dbPath);
        if (connection is null)
        {
            return matches;
        }

        var aliases = ReadMetaPrefixed(connection, "profile_alias:");
        foreach (var (profileKey, rawAliases) in aliases)
        {
            if (string.Equals(profileKey, wanted, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(profileKey);
                continue;
            }

            foreach (var alias in rawAliases.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (string.Equals(alias, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(profileKey);
                    break;
                }
            }
        }

        if (TableExists(connection, "tab_triage_items"))
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT profile FROM tab_triage_items";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var profile = reader.GetString(0);
                if (string.Equals(profile, wanted, StringComparison.OrdinalIgnoreCase)
                    || profile.EndsWith("/" + wanted, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(profile);
                }
            }
        }

        return matches;
    }

    /// <summary>Saves a freshly classified snapshot, marking absent tabs as closed if they were open.</summary>
    public void SaveSnapshot(
        IReadOnlyList<TriagedTab> tabs,
        DateTimeOffset now,
        string? profileFilter = null,
        IReadOnlyList<(string ProfileKey, string? ProfileDir, string? ProfileName)>? profileAliases = null,
        IReadOnlyCollection<string>? scopedProfileKeys = null)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        var nowText = FormatTime(now);
        using var connection = RigDatabase.Open(dbPath, _clock);
        using var transaction = connection.BeginTransaction(deferred: false);

        EnsureMetaTable(connection, transaction);
        WriteMeta(connection, transaction, "last_refreshed_at", nowText);

        if (profileAliases is not null)
        {
            foreach (var group in profileAliases.GroupBy(item => item.ProfileKey, StringComparer.OrdinalIgnoreCase))
            {
                var parts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { group.Key };
                foreach (var (_, dir, name) in group)
                {
                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        parts.Add(dir.Trim());
                    }

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        parts.Add(name.Trim());
                    }
                }

                WriteMeta(connection, transaction, $"profile_alias:{group.Key}", string.Join('\n', parts.Order(StringComparer.OrdinalIgnoreCase)));
            }
        }

        // Resolve profile filter against live scopes and stored aliases so disappeared tabs in `--profile Work`
        // or Linux `google-chrome/Profile 4` are marked closed accurately.
        var scopeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(profileFilter))
        {
            scopeKeys.Add(profileFilter.Trim());
            if (scopedProfileKeys is not null)
            {
                foreach (var key in scopedProfileKeys)
                {
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        scopeKeys.Add(key.Trim());
                    }
                }
            }

            foreach (var tab in tabs)
            {
                scopeKeys.Add(tab.Profile);
            }

            foreach (var (profileKey, rawAliases) in ReadMetaPrefixed(connection, "profile_alias:", transaction))
            {
                if (string.Equals(profileKey, profileFilter.Trim(), StringComparison.OrdinalIgnoreCase)
                    || rawAliases.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Any(alias => string.Equals(alias, profileFilter.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    scopeKeys.Add(profileKey);
                }
            }
        }

        // Mark previously open tabs (within the refreshed profile scope) that are no longer open.
        using (var markClosed = connection.CreateCommand())
        {
            markClosed.Transaction = transaction;
            if (string.IsNullOrWhiteSpace(profileFilter))
            {
                markClosed.CommandText = "UPDATE tab_triage_items SET open_now = 0 WHERE open_now = 1";
            }
            else
            {
                var orderedScopes = scopeKeys.Order(StringComparer.OrdinalIgnoreCase).ToList();
                var marks = new List<string>(orderedScopes.Count);
                for (var index = 0; index < orderedScopes.Count; index++)
                {
                    marks.Add($"lower($p{index})");
                    markClosed.Parameters.AddWithValue($"$p{index}", orderedScopes[index]);
                }

#pragma warning disable CA2100 // Only generated parameter placeholders are interpolated.
                markClosed.CommandText = $"UPDATE tab_triage_items SET open_now = 0 WHERE open_now = 1 AND lower(profile) IN ({string.Join(", ", marks)})";
#pragma warning restore CA2100
            }

            markClosed.ExecuteNonQuery();
        }

        // Detect previously recovered/discarded tabs that the user reopened in Chrome for self-improving rule telemetry.
        var previouslyClosedTerminal = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var readReopen = connection.CreateCommand())
        {
            readReopen.Transaction = transaction;
            readReopen.CommandText = "SELECT tab_key, disposition FROM tab_triage_items WHERE open_now = 0 AND disposition IN ('recovered', 'dropped')";
            using var reader = readReopen.ExecuteReader();
            while (reader.Read())
            {
                previouslyClosedTerminal[reader.GetString(0)] = reader.GetString(1);
            }
        }

        foreach (var tab in tabs)
        {
            if (previouslyClosedTerminal.TryGetValue(tab.TabKey, out var priorDisposition))
            {
                using var reopenEvent = connection.CreateCommand();
                reopenEvent.Transaction = transaction;
                reopenEvent.CommandText = """
                    INSERT INTO tab_triage_events(tab_key, at, action, note, source_key)
                    VALUES ($key, $at, 'reopened', $note, $source_key)
                    """;
                reopenEvent.Parameters.AddWithValue("$key", tab.TabKey);
                reopenEvent.Parameters.AddWithValue("$at", nowText);
                reopenEvent.Parameters.AddWithValue("$note", $"Reopened after {priorDisposition}");
                reopenEvent.Parameters.AddWithValue("$source_key", LocalMachine.NextEventKey(connection, transaction));
                reopenEvent.ExecuteNonQuery();
            }

            using var upsert = connection.CreateCommand();
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO tab_triage_items(
                    tab_key, profile, window_handle, window_number, tab_index, runtime_id,
                    url, normalized_url, title, tab_group, pinned, audible, loaded, selected, minimized, memory_mb,
                    first_seen_at, last_seen_at, last_active_at, last_loaded_at, last_visit_at, visit_count,
                    open_now, category, bucket, disposition, reason, vault_note, bookmark_folder, starred,
                    suggested_folder, idle_minutes, open_minutes, idle_source, score, signals_json
                ) VALUES (
                    $tab_key, $profile, $window_handle, $window_number, $tab_index, $runtime_id,
                    $url, $normalized_url, $title, $tab_group, $pinned, $audible, $loaded, $selected, $minimized, $memory_mb,
                    $first_seen_at, $last_seen_at, $last_active_at, $last_loaded_at, $last_visit_at, $visit_count,
                    1, $category, $bucket, $disposition, $reason, $vault_note, $bookmark_folder, $starred,
                    $suggested_folder, $idle_minutes, $open_minutes, $idle_source, $score, $signals_json
                )
                ON CONFLICT(tab_key) DO UPDATE SET
                    profile = excluded.profile,
                    window_handle = excluded.window_handle,
                    window_number = excluded.window_number,
                    tab_index = excluded.tab_index,
                    runtime_id = excluded.runtime_id,
                    url = excluded.url,
                    normalized_url = excluded.normalized_url,
                    title = excluded.title,
                    tab_group = excluded.tab_group,
                    pinned = excluded.pinned,
                    audible = excluded.audible,
                    loaded = excluded.loaded,
                    selected = excluded.selected,
                    minimized = excluded.minimized,
                    memory_mb = excluded.memory_mb,
                    first_seen_at = excluded.first_seen_at,
                    last_seen_at = excluded.last_seen_at,
                    last_active_at = excluded.last_active_at,
                    last_loaded_at = excluded.last_loaded_at,
                    last_visit_at = excluded.last_visit_at,
                    visit_count = excluded.visit_count,
                    open_now = 1,
                    category = CASE
                        WHEN EXISTS (SELECT 1 FROM tab_triage_meta WHERE key = 'decision_at:' || tab_triage_items.tab_key AND value > excluded.last_seen_at)
                        THEN tab_triage_items.category
                        WHEN tab_triage_items.disposition IN ('kept', 'snoozed') AND excluded.disposition = 'open' AND excluded.bucket != 'protected'
                        THEN 'user-override'
                        ELSE excluded.category
                    END,
                    bucket = CASE
                        WHEN EXISTS (SELECT 1 FROM tab_triage_meta WHERE key = 'decision_at:' || tab_triage_items.tab_key AND value > excluded.last_seen_at)
                        THEN tab_triage_items.bucket
                        WHEN tab_triage_items.disposition IN ('kept', 'snoozed') AND excluded.disposition = 'open' AND excluded.bucket != 'protected'
                        THEN 'review'
                        ELSE excluded.bucket
                    END,
                    disposition = CASE
                        WHEN EXISTS (SELECT 1 FROM tab_triage_meta WHERE key = 'decision_at:' || tab_triage_items.tab_key AND value > excluded.last_seen_at)
                        THEN tab_triage_items.disposition
                        WHEN tab_triage_items.disposition IN ('kept', 'snoozed', 'vault_queued', 'dropped') AND excluded.disposition = 'open'
                        THEN tab_triage_items.disposition
                        ELSE excluded.disposition
                    END,
                    reason = CASE
                        WHEN EXISTS (SELECT 1 FROM tab_triage_meta WHERE key = 'decision_at:' || tab_triage_items.tab_key AND value > excluded.last_seen_at)
                        THEN tab_triage_items.reason
                        WHEN tab_triage_items.disposition = 'kept' AND excluded.disposition = 'open' AND excluded.bucket != 'protected'
                        THEN 'Kept by user'
                        WHEN tab_triage_items.disposition = 'snoozed' AND excluded.disposition = 'open' AND excluded.bucket != 'protected'
                        THEN 'Snoozed by user'
                        ELSE excluded.reason
                    END,
                    vault_note = excluded.vault_note,
                    bookmark_folder = excluded.bookmark_folder,
                    starred = excluded.starred,
                    suggested_folder = CASE
                        WHEN EXISTS (SELECT 1 FROM tab_triage_meta WHERE key = 'folder:' || tab_triage_items.tab_key)
                        THEN tab_triage_items.suggested_folder
                        ELSE excluded.suggested_folder
                    END,
                    idle_minutes = excluded.idle_minutes,
                    open_minutes = excluded.open_minutes,
                    idle_source = excluded.idle_source,
                    score = excluded.score,
                    signals_json = excluded.signals_json
                """;
            BindTab(upsert, tab, nowText);
            upsert.ExecuteNonQuery();
        }

        // Update disposition to closed on any tab that disappeared and had no vault_queued/dropped terminal label.
        using (var markDisp = connection.CreateCommand())
        {
            markDisp.Transaction = transaction;
            markDisp.CommandText = """
                UPDATE tab_triage_items
                SET disposition = 'closed'
                WHERE open_now = 0 AND disposition IN ('open', 'kept', 'snoozed')
                """;
            markDisp.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>
    /// Persists a synthetic <c>vault_queued</c> candidate (for example a URL-only plan action whose link is not in Chrome
    /// or <c>rig.db</c> yet) so subsequent ledger exports always include it.
    /// </summary>
    public void UpsertQueuedCandidate(TriagedTab record, string note = "")
    {
        ArgumentNullException.ThrowIfNull(record);
        var nowText = FormatTime(_clock.GetUtcNow());
        using var connection = RigDatabase.Open(dbPath, _clock);
        using var transaction = connection.BeginTransaction(deferred: false);
        EnsureMetaTable(connection, transaction);

        using (var upsert = connection.CreateCommand())
        {
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO tab_triage_items(
                    tab_key, profile, window_handle, window_number, tab_index, runtime_id,
                    url, normalized_url, title, tab_group, pinned, audible, loaded, selected, minimized, memory_mb,
                    first_seen_at, last_seen_at, last_active_at, last_loaded_at, last_visit_at, visit_count,
                    open_now, category, bucket, disposition, reason, vault_note, bookmark_folder, starred,
                    suggested_folder, idle_minutes, open_minutes, idle_source, score, signals_json
                ) VALUES (
                    $tab_key, $profile, $window_handle, $window_number, $tab_index, $runtime_id,
                    $url, $normalized_url, $title, $tab_group, $pinned, $audible, $loaded, $selected, $minimized, $memory_mb,
                    $first_seen_at, $last_seen_at, $last_active_at, $last_loaded_at, $last_visit_at, $visit_count,
                    0, $category, $bucket, 'vault_queued', $reason, $vault_note, $bookmark_folder, $starred,
                    $suggested_folder, $idle_minutes, $open_minutes, $idle_source, $score, $signals_json
                )
                ON CONFLICT(tab_key) DO UPDATE SET
                    url = excluded.url,
                    normalized_url = excluded.normalized_url,
                    title = excluded.title,
                    last_seen_at = excluded.last_seen_at,
                    category = excluded.category,
                    bucket = 'vault_candidate',
                    disposition = 'vault_queued',
                    reason = excluded.reason,
                    suggested_folder = COALESCE(excluded.suggested_folder, tab_triage_items.suggested_folder)
                """;
            BindTab(upsert, record, nowText);
            upsert.ExecuteNonQuery();
        }

        if (!string.IsNullOrWhiteSpace(record.SuggestedFolder))
        {
            WriteMeta(connection, transaction, $"folder:{record.TabKey}", record.SuggestedFolder.Trim());
        }

        using (var insertEvent = connection.CreateCommand())
        {
            insertEvent.Transaction = transaction;
            insertEvent.CommandText = """
                INSERT INTO tab_triage_events(tab_key, at, action, note, source_key)
                VALUES ($key, $at, $action, $note, $source_key)
                """;
            insertEvent.Parameters.AddWithValue("$key", record.TabKey);
            insertEvent.Parameters.AddWithValue("$at", nowText);
            insertEvent.Parameters.AddWithValue("$action", TabDispositions.VaultQueued);
            insertEvent.Parameters.AddWithValue("$note", note);
            insertEvent.Parameters.AddWithValue("$source_key", LocalMachine.NextEventKey(connection, transaction));
            insertEvent.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Records an action (<c>kept</c>, <c>snoozed</c>, <c>vault_queued</c>, <c>dropped</c>, <c>closed</c>, <c>resumed</c>) for a tab.</summary>
    public bool RecordAction(
        string tabKey,
        string action,
        string note = "",
        bool markClosed = false,
        string? suggestedFolder = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(tabKey);
        ArgumentException.ThrowIfNullOrEmpty(action);
        var nowText = FormatTime(_clock.GetUtcNow());
        using var connection = RigDatabase.Open(dbPath, _clock);
        using var transaction = connection.BeginTransaction(deferred: false);
        EnsureMetaTable(connection, transaction);

        string existingDisposition;
        string existingBucket;
        string existingCategory;
        string existingReason;
        using (var readExisting = connection.CreateCommand())
        {
            readExisting.Transaction = transaction;
            readExisting.CommandText = "SELECT disposition, bucket, category, reason FROM tab_triage_items WHERE tab_key = $key";
            readExisting.Parameters.AddWithValue("$key", tabKey);
            using var reader = readExisting.ExecuteReader();
            if (!reader.Read())
            {
                transaction.Rollback();
                return false;
            }

            existingDisposition = reader.GetString(0);
            existingBucket = reader.GetString(1);
            existingCategory = reader.GetString(2);
            existingReason = reader.GetString(3);
        }

        var eventAction = action switch
        {
            "keep" or TabDispositions.Kept => TabDispositions.Kept,
            "snooze" or TabDispositions.Snoozed => TabDispositions.Snoozed,
            "vault_queue" or "vault_queue_and_close" or TabDispositions.VaultQueued => TabDispositions.VaultQueued,
            "recover" or TabDispositions.Recovered => TabDispositions.Recovered,
            "discard" or "discarded" or "drop" or TabDispositions.Dropped => TabDispositions.Dropped,
            "close" or TabDispositions.Closed => TabDispositions.Closed,
            "resume" or "resumed" => TabDispositions.Open,
            _ => throw new ArgumentException($"Unsupported tab triage action: {action}", nameof(action)),
        };

        // Preserve vault_queued or recovered when a subsequent plain close closes the tab.
        var storedDisposition = eventAction == TabDispositions.Closed && existingDisposition is TabDispositions.VaultQueued or TabDispositions.Recovered
            ? existingDisposition
            : eventAction;

        var nextBucket = existingBucket;
        var nextCategory = existingCategory;
        var nextReason = existingReason;
        if (eventAction is TabDispositions.Kept or TabDispositions.Snoozed && existingBucket != TabBuckets.Protected)
        {
            nextBucket = TabBuckets.Review;
            nextCategory = "user-override";
            nextReason = eventAction == TabDispositions.Kept ? "Kept by user" : "Snoozed by user";
        }
        else if (eventAction == TabDispositions.Dropped && existingBucket == TabBuckets.VaultCandidate)
        {
            nextBucket = TabBuckets.Review;
            nextReason = "Dropped by user";
        }
        else if (eventAction == TabDispositions.VaultQueued)
        {
            if (existingBucket != TabBuckets.Protected)
            {
                nextBucket = TabBuckets.VaultCandidate;
            }

            if (!string.IsNullOrWhiteSpace(note))
            {
                nextReason = note.Trim();
            }
        }
        else if (eventAction == TabDispositions.Open && existingCategory == "user-override")
        {
            nextCategory = "general";
            nextReason = "Resumed by user";
        }

        var hasFolder = !string.IsNullOrWhiteSpace(suggestedFolder);
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            if (markClosed && hasFolder)
            {
                update.CommandText = """
                    UPDATE tab_triage_items
                    SET disposition = $disposition, bucket = $bucket, category = $category, reason = $reason, open_now = 0, suggested_folder = $folder
                    WHERE tab_key = $key
                    """;
            }
            else if (markClosed)
            {
                update.CommandText = """
                    UPDATE tab_triage_items
                    SET disposition = $disposition, bucket = $bucket, category = $category, reason = $reason, open_now = 0
                    WHERE tab_key = $key
                    """;
            }
            else if (hasFolder)
            {
                update.CommandText = """
                    UPDATE tab_triage_items
                    SET disposition = $disposition, bucket = $bucket, category = $category, reason = $reason, suggested_folder = $folder
                    WHERE tab_key = $key
                    """;
            }
            else
            {
                update.CommandText = """
                    UPDATE tab_triage_items
                    SET disposition = $disposition, bucket = $bucket, category = $category, reason = $reason
                    WHERE tab_key = $key
                    """;
            }

            update.Parameters.AddWithValue("$disposition", storedDisposition);
            update.Parameters.AddWithValue("$bucket", nextBucket);
            update.Parameters.AddWithValue("$category", nextCategory);
            update.Parameters.AddWithValue("$reason", nextReason);
            update.Parameters.AddWithValue("$key", tabKey);
            if (hasFolder)
            {
                update.Parameters.AddWithValue("$folder", suggestedFolder!.Trim());
            }

            update.ExecuteNonQuery();
        }

        WriteMeta(connection, transaction, $"decision_at:{tabKey}", nowText);
        if (hasFolder)
        {
            WriteMeta(connection, transaction, $"folder:{tabKey}", suggestedFolder!.Trim());
        }

        using (var insertEvent = connection.CreateCommand())
        {
            insertEvent.Transaction = transaction;
            insertEvent.CommandText = """
                INSERT INTO tab_triage_events(tab_key, at, action, note, source_key)
                VALUES ($key, $at, $action, $note, $source_key)
                """;
            insertEvent.Parameters.AddWithValue("$key", tabKey);
            insertEvent.Parameters.AddWithValue("$at", nowText);
            insertEvent.Parameters.AddWithValue("$action", eventAction);
            insertEvent.Parameters.AddWithValue("$note", note);
            insertEvent.Parameters.AddWithValue("$source_key", LocalMachine.NextEventKey(connection, transaction));
            insertEvent.ExecuteNonQuery();
        }

        transaction.Commit();
        return true;
    }

    /// <summary>Reads all stored tabs and their events, ordered for deterministic CLI and UI rendering.</summary>
    public TabTriageSnapshot ReadSnapshot(int idleThresholdMinutes = 60)
    {
        if (!File.Exists(dbPath))
        {
            return new TabTriageSnapshot([], TabTriageClassifier.Summarise([], idleThresholdMinutes), null, new Dictionary<string, IReadOnlyList<TabTriageEvent>>(StringComparer.Ordinal));
        }

        using var connection = OpenReadOnly(dbPath);
        if (connection is null || !TableExists(connection, "tab_triage_items"))
        {
            return new TabTriageSnapshot([], TabTriageClassifier.Summarise([], idleThresholdMinutes), null, new Dictionary<string, IReadOnlyList<TabTriageEvent>>(StringComparer.Ordinal));
        }

        var tabs = new List<TriagedTab>();
        var latestSeen = ReadMetaValue(connection, "last_refreshed_at");

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT
                    tab_key, profile, window_handle, window_number, tab_index, runtime_id,
                    url, normalized_url, title, tab_group, pinned, audible, loaded, selected, minimized, memory_mb,
                    first_seen_at, last_seen_at, last_active_at, last_loaded_at, last_visit_at, visit_count,
                    open_now, category, bucket, disposition, reason, vault_note, bookmark_folder, starred,
                    suggested_folder, idle_minutes, open_minutes, idle_source, score, signals_json
                FROM tab_triage_items
                ORDER BY open_now DESC, score DESC, idle_minutes DESC, profile ASC, window_number ASC, tab_index ASC
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var lastSeenText = reader.GetString(17);
                if (latestSeen is null || string.CompareOrdinal(lastSeenText, latestSeen) > 0)
                {
                    latestSeen = lastSeenText;
                }

                var signals = DecodeSignals(reader.GetString(35));
                tabs.Add(new TriagedTab(
                    TabKey: reader.GetString(0),
                    LiveTab: null,
                    Profile: reader.GetString(1),
                    WindowHandle: reader.GetInt64(2),
                    WindowNumber: reader.GetInt32(3),
                    TabIndex: reader.GetInt32(4),
                    RuntimeIdText: reader.GetString(5),
                    Url: reader.GetString(6),
                    NormalizedUrl: reader.GetString(7),
                    Title: reader.GetString(8),
                    TabGroup: reader.GetString(9),
                    Pinned: reader.GetInt32(10) != 0,
                    Audible: reader.GetInt32(11) != 0,
                    Loaded: reader.GetInt32(12) != 0,
                    Selected: reader.GetInt32(13) != 0,
                    Minimized: reader.GetInt32(14) != 0,
                    MemoryMb: reader.GetDouble(15),
                    FirstSeenAt: ParseTime(reader.GetString(16)) ?? _clock.GetUtcNow(),
                    LastSeenAt: ParseTime(lastSeenText) ?? _clock.GetUtcNow(),
                    LastActiveAt: reader.IsDBNull(18) ? null : ParseTime(reader.GetString(18)),
                    LastLoadedAt: reader.IsDBNull(19) ? null : ParseTime(reader.GetString(19)),
                    LastVisitAt: reader.IsDBNull(20) ? null : ParseTime(reader.GetString(20)),
                    VisitCount: reader.GetInt32(21),
                    OpenNow: reader.GetInt32(22) != 0,
                    Category: reader.GetString(23),
                    Bucket: reader.GetString(24),
                    Disposition: reader.GetString(25),
                    Reason: reader.GetString(26),
                    VaultNote: reader.IsDBNull(27) ? null : reader.GetString(27),
                    BookmarkFolder: reader.IsDBNull(28) ? null : reader.GetString(28),
                    Starred: reader.GetInt32(29) != 0,
                    SuggestedFolder: reader.IsDBNull(30) ? null : reader.GetString(30),
                    IdleMinutes: reader.GetInt32(31),
                    OpenMinutes: reader.GetInt32(32),
                    IdleSource: reader.GetString(33),
                    Score: reader.GetInt32(34),
                    Signals: signals));
            }
        }

        var eventsByKey = new Dictionary<string, List<TabTriageEvent>>(StringComparer.Ordinal);
        if (TableExists(connection, "tab_triage_events"))
        {
            using var evCommand = connection.CreateCommand();
            evCommand.CommandText = "SELECT id, tab_key, at, action, note FROM tab_triage_events ORDER BY id ASC";
            using var reader = evCommand.ExecuteReader();
            while (reader.Read())
            {
                var key = reader.GetString(1);
                if (!eventsByKey.TryGetValue(key, out var list))
                {
                    eventsByKey[key] = list = [];
                }

                list.Add(new TabTriageEvent(
                    reader.GetInt64(0),
                    key,
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4)));
            }
        }

        var readonlyEvents = eventsByKey.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<TabTriageEvent>)pair.Value,
            StringComparer.Ordinal);

        var evaluated = TabTriageClassifier.ReevaluateForThreshold(tabs, idleThresholdMinutes);
        return new TabTriageSnapshot(evaluated, TabTriageClassifier.Summarise(evaluated, idleThresholdMinutes), latestSeen, readonlyEvents);
    }

    private static SqliteConnection? OpenReadOnly(string path)
    {
        try
        {
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                    DefaultTimeout = 5,
                }.ToString());
            connection.Open();
            return connection;
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name";
            command.Parameters.AddWithValue("$name", tableName);
            return command.ExecuteScalar() is not null;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private static void EnsureMetaTable(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "CREATE TABLE IF NOT EXISTS tab_triage_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL)";
        command.ExecuteNonQuery();
    }

    private static void WriteMeta(SqliteConnection connection, SqliteTransaction transaction, string key, string value)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO tab_triage_meta(key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private static string? ReadMetaValue(SqliteConnection connection, string key)
    {
        if (!TableExists(connection, "tab_triage_meta"))
        {
            return null;
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM tab_triage_meta WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    private static Dictionary<string, string> ReadMetaPrefixed(
        SqliteConnection connection,
        string prefix,
        SqliteTransaction? transaction = null)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!TableExists(connection, "tab_triage_meta"))
        {
            return result;
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT key, value FROM tab_triage_meta WHERE key LIKE $prefix";
        command.Parameters.AddWithValue("$prefix", prefix + "%");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var fullKey = reader.GetString(0);
            if (fullKey.StartsWith(prefix, StringComparison.Ordinal))
            {
                result[fullKey[prefix.Length..]] = reader.GetString(1);
            }
        }

        return result;
    }

    private static void BindTab(SqliteCommand command, TriagedTab tab, string nowText)
    {
        command.Parameters.AddWithValue("$tab_key", tab.TabKey);
        command.Parameters.AddWithValue("$profile", tab.Profile);
        command.Parameters.AddWithValue("$window_handle", tab.WindowHandle);
        command.Parameters.AddWithValue("$window_number", tab.WindowNumber);
        command.Parameters.AddWithValue("$tab_index", tab.TabIndex);
        command.Parameters.AddWithValue("$runtime_id", tab.RuntimeIdText);
        command.Parameters.AddWithValue("$url", tab.Url);
        command.Parameters.AddWithValue("$normalized_url", tab.NormalizedUrl);
        command.Parameters.AddWithValue("$title", tab.Title);
        command.Parameters.AddWithValue("$tab_group", tab.TabGroup);
        command.Parameters.AddWithValue("$pinned", tab.Pinned ? 1 : 0);
        command.Parameters.AddWithValue("$audible", tab.Audible ? 1 : 0);
        command.Parameters.AddWithValue("$loaded", tab.Loaded ? 1 : 0);
        command.Parameters.AddWithValue("$selected", tab.Selected ? 1 : 0);
        command.Parameters.AddWithValue("$minimized", tab.Minimized ? 1 : 0);
        command.Parameters.AddWithValue("$memory_mb", tab.MemoryMb);
        command.Parameters.AddWithValue("$first_seen_at", FormatTime(tab.FirstSeenAt));
        command.Parameters.AddWithValue("$last_seen_at", nowText);
        command.Parameters.AddWithValue("$last_active_at", tab.LastActiveAt is { } active ? FormatTime(active) : DBNull.Value);
        command.Parameters.AddWithValue("$last_loaded_at", tab.LastLoadedAt is { } loaded ? FormatTime(loaded) : DBNull.Value);
        command.Parameters.AddWithValue("$last_visit_at", tab.LastVisitAt is { } visit ? FormatTime(visit) : DBNull.Value);
        command.Parameters.AddWithValue("$visit_count", tab.VisitCount);
        command.Parameters.AddWithValue("$category", tab.Category);
        command.Parameters.AddWithValue("$bucket", tab.Bucket);
        command.Parameters.AddWithValue("$disposition", tab.Disposition);
        command.Parameters.AddWithValue("$reason", tab.Reason);
        command.Parameters.AddWithValue("$vault_note", (object?)tab.VaultNote ?? DBNull.Value);
        command.Parameters.AddWithValue("$bookmark_folder", (object?)tab.BookmarkFolder ?? DBNull.Value);
        command.Parameters.AddWithValue("$starred", tab.Starred ? 1 : 0);
        command.Parameters.AddWithValue("$suggested_folder", (object?)tab.SuggestedFolder ?? DBNull.Value);
        command.Parameters.AddWithValue("$idle_minutes", tab.IdleMinutes);
        command.Parameters.AddWithValue("$open_minutes", tab.OpenMinutes);
        command.Parameters.AddWithValue("$idle_source", tab.IdleSource);
        command.Parameters.AddWithValue("$score", tab.Score);
        command.Parameters.AddWithValue("$signals_json", JsonSerializer.Serialize(tab.Signals));
    }

    private static string[] DecodeSignals(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string FormatTime(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseTime(string value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
}
