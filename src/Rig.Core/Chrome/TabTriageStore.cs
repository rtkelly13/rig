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

        using var connection = RigDatabase.Open(dbPath, _clock);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT tab_key, first_seen_at, last_active_at, last_loaded_at, disposition, open_now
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
            string? userDecision = disposition is TabDispositions.Kept or TabDispositions.Snoozed or TabDispositions.VaultQueued or TabDispositions.Dropped
                ? disposition
                : null;
            // Only carry open/active timestamps forward when the tab was still open on the previous snapshot;
            // a re-opened tab starts a fresh open timer while remembering explicit user dispositions (e.g. vault_queued/kept).
            if (openNow)
            {
                result[key] = new TabPriorState(key, firstSeen, lastActive, lastLoaded, userDecision);
            }
            else if (userDecision is not null)
            {
                result[key] = new TabPriorState(key, _clock.GetUtcNow(), null, null, userDecision);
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

        using var connection = RigDatabase.Open(dbPath, _clock);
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

    /// <summary>Saves a freshly classified snapshot, marking absent tabs as closed if they were open.</summary>
    public void SaveSnapshot(IReadOnlyList<TriagedTab> tabs, DateTimeOffset now, string? profileFilter = null)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        var nowText = FormatTime(now);
        using var connection = RigDatabase.Open(dbPath, _clock);
        using var transaction = connection.BeginTransaction(deferred: false);

        var openKeys = tabs.Select(tab => tab.TabKey).ToHashSet(StringComparer.Ordinal);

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
                markClosed.CommandText = "UPDATE tab_triage_items SET open_now = 0 WHERE open_now = 1 AND lower(profile) = lower($profile)";
                markClosed.Parameters.AddWithValue("$profile", profileFilter);
            }

            markClosed.ExecuteNonQuery();
        }

        foreach (var tab in tabs)
        {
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
                    category = excluded.category,
                    bucket = excluded.bucket,
                    disposition = excluded.disposition,
                    reason = excluded.reason,
                    vault_note = excluded.vault_note,
                    bookmark_folder = excluded.bookmark_folder,
                    starred = excluded.starred,
                    suggested_folder = excluded.suggested_folder,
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
        if (openKeys.Count >= 0)
        {
            using var markDisp = connection.CreateCommand();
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

        using (var exists = connection.CreateCommand())
        {
            exists.Transaction = transaction;
            exists.CommandText = "SELECT 1 FROM tab_triage_items WHERE tab_key = $key";
            exists.Parameters.AddWithValue("$key", tabKey);
            if (exists.ExecuteScalar() is null)
            {
                transaction.Rollback();
                return false;
            }
        }

        var disposition = action switch
        {
            "keep" or TabDispositions.Kept => TabDispositions.Kept,
            "snooze" or TabDispositions.Snoozed => TabDispositions.Snoozed,
            "vault_queue" or "vault_queue_and_close" or TabDispositions.VaultQueued => TabDispositions.VaultQueued,
            "drop" or TabDispositions.Dropped => TabDispositions.Dropped,
            "close" or TabDispositions.Closed => TabDispositions.Closed,
            "resume" or "resumed" => TabDispositions.Open,
            _ => throw new ArgumentException($"Unsupported tab triage action: {action}", nameof(action)),
        };

        var hasFolder = !string.IsNullOrWhiteSpace(suggestedFolder);
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            if (markClosed && hasFolder)
            {
                update.CommandText = "UPDATE tab_triage_items SET disposition = $disposition, open_now = 0, suggested_folder = $folder WHERE tab_key = $key";
            }
            else if (markClosed)
            {
                update.CommandText = "UPDATE tab_triage_items SET disposition = $disposition, open_now = 0 WHERE tab_key = $key";
            }
            else if (hasFolder)
            {
                update.CommandText = "UPDATE tab_triage_items SET disposition = $disposition, suggested_folder = $folder WHERE tab_key = $key";
            }
            else
            {
                update.CommandText = "UPDATE tab_triage_items SET disposition = $disposition WHERE tab_key = $key";
            }

            update.Parameters.AddWithValue("$disposition", disposition);
            update.Parameters.AddWithValue("$key", tabKey);
            if (hasFolder)
            {
                update.Parameters.AddWithValue("$folder", suggestedFolder!.Trim());
            }

            update.ExecuteNonQuery();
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
            insertEvent.Parameters.AddWithValue("$action", disposition);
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

        using var connection = RigDatabase.Open(dbPath, _clock);
        var tabs = new List<TriagedTab>();
        string? latestSeen = null;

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
        using (var evCommand = connection.CreateCommand())
        {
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

        return new TabTriageSnapshot(tabs, TabTriageClassifier.Summarise(tabs, idleThresholdMinutes), latestSeen, readonlyEvents);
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
