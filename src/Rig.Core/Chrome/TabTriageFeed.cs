using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rig.Core.Text;

namespace Rig.Core.Chrome;

/// <summary>
/// A single append-only NDJSON outbox event emitted to <c>~/.rig/feeds/tab-triage/outbox.ndjson</c> when a tab is
/// queued or published. Self-contained and consumer-agnostic so any downstream reader can tail or poll independently.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URLs are serialized as plain JSON strings.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "URLs are serialized as plain JSON strings.")]
public sealed record TabTriageFeedEvent(
    [property: JsonPropertyName("schema")] string Schema,
    [property: JsonPropertyName("event_id")] string EventId,
    [property: JsonPropertyName("idempotency_key")] string IdempotencyKey,
    [property: JsonPropertyName("event_type")] string EventType,
    [property: JsonPropertyName("occurred_at")] string OccurredAt,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("tab_key")] string TabKey,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("canonical_url")] string CanonicalUrl,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("suggested_folder")] string SuggestedFolder,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("note")] string? Note,
    [property: JsonPropertyName("profile")] string Profile,
    [property: JsonPropertyName("starred")] bool Starred,
    [property: JsonPropertyName("disposition")] string Disposition,
    [property: JsonPropertyName("closed_in_browser")] bool ClosedInBrowser);

/// <summary>One item in the atomic latest snapshot at <c>~/.rig/feeds/tab-triage/queued.json</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URLs are serialized as plain JSON strings.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "URLs are serialized as plain JSON strings.")]
public sealed record TabTriageFeedItem(
    [property: JsonPropertyName("idempotency_key")] string IdempotencyKey,
    [property: JsonPropertyName("tab_key")] string TabKey,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("canonical_url")] string CanonicalUrl,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("suggested_folder")] string SuggestedFolder,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("profile")] string Profile,
    [property: JsonPropertyName("starred")] bool Starred,
    [property: JsonPropertyName("disposition")] string Disposition,
    [property: JsonPropertyName("closed_in_browser")] bool ClosedInBrowser,
    [property: JsonPropertyName("first_seen_at")] string FirstSeenAt,
    [property: JsonPropertyName("last_seen_at")] string LastSeenAt);

/// <summary>Atomic point-in-time feed snapshot written to <c>~/.rig/feeds/tab-triage/queued.json</c>.</summary>
public sealed record TabTriageFeedSnapshot(
    [property: JsonPropertyName("schema")] string Schema,
    [property: JsonPropertyName("published_at")] string PublishedAt,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("items")] IReadOnlyList<TabTriageFeedItem> Items);

/// <summary>Paths and counts produced when publishing tab triage outputs to the feed directory.</summary>
/// <param name="Directory">Feed directory (for example <c>~/.rig/feeds/tab-triage</c>).</param>
/// <param name="OutboxPath">Append-only NDJSON event stream (<c>outbox.ndjson</c>).</param>
/// <param name="SnapshotPath">Atomic latest JSON snapshot (<c>queued.json</c>).</param>
/// <param name="LedgerPath">Atomic TSV ledger (<c>vault-candidates.tsv</c>, or custom export path).</param>
/// <param name="SnapshotCount">Number of items in the atomic snapshot and TSV ledger.</param>
/// <param name="EventsAppended">Number of new events appended to <c>outbox.ndjson</c>.</param>
public sealed record TabTriagePublishResult(
    string Directory,
    string OutboxPath,
    string SnapshotPath,
    string LedgerPath,
    int SnapshotCount,
    int EventsAppended);

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TabTriageFeedEvent))]
internal sealed partial class TabTriageFeedEventJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TabTriageFeedSnapshot))]
internal sealed partial class TabTriageFeedSnapshotJsonContext : JsonSerializerContext;

/// <summary>
/// Decoupled file-based publish mechanism under <c>~/.rig/feeds/tab-triage/</c> on every platform:
/// <list type="bullet">
///   <item><description><c>outbox.ndjson</c> — append-only NDJSON event stream (<c>rig.tab-triage.event/1</c>) consumers can tail or poll with their own cursor.</description></item>
///   <item><description><c>queued.json</c> — atomically replaced point-in-time JSON snapshot (<c>rig.tab-triage.feed/1</c>).</description></item>
///   <item><description><c>vault-candidates.tsv</c> — atomically replaced TSV ledger for text/CLI workflows.</description></item>
/// </list>
/// </summary>
public static class TabTriageFeed
{
    /// <summary>Schema identifier for append-only outbox events.</summary>
    public const string EventSchema = "rig.tab-triage.event/1";

    /// <summary>Schema identifier for the atomic latest JSON snapshot.</summary>
    public const string SnapshotSchema = "rig.tab-triage.feed/1";

    /// <summary>Producer identifier carried on emitted events and snapshots.</summary>
    public const string ProducerSource = "rig.triage.tabs";

    /// <summary>Feed directory name under <c>~/.rig/feeds/</c>.</summary>
    public const string FeedName = "tab-triage";

    /// <summary>Append-only NDJSON outbox filename.</summary>
    public const string OutboxFileName = "outbox.ndjson";

    /// <summary>Atomic latest JSON snapshot filename.</summary>
    public const string SnapshotFileName = "queued.json";

    /// <summary>Atomic TSV ledger filename.</summary>
    public const string LedgerFileName = "vault-candidates.tsv";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Standard cross-platform feed directory: <c>~/.rig/feeds/tab-triage</c> under <paramref name="home"/>,
    /// or <paramref name="feedsRootOverride"/>/<c>tab-triage</c> when <c>RIG_FEEDS_DIR</c> is set.
    /// </summary>
    public static string DefaultDirectory(string home, string? feedsRootOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        var root = !string.IsNullOrWhiteSpace(feedsRootOverride)
            ? feedsRootOverride.Trim()
            : Path.Join(home, ".rig", "feeds");
        return Path.Join(root, FeedName);
    }

    /// <summary>Default TSV ledger path inside <paramref name="feedDirectory"/>.</summary>
    public static string DefaultLedgerPath(string feedDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feedDirectory);
        return Path.Join(feedDirectory, LedgerFileName);
    }

    /// <summary>Outbox NDJSON path inside <paramref name="feedDirectory"/>.</summary>
    public static string OutboxPath(string feedDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feedDirectory);
        return Path.Join(feedDirectory, OutboxFileName);
    }

    /// <summary>Atomic JSON snapshot path inside <paramref name="feedDirectory"/>.</summary>
    public static string SnapshotPath(string feedDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feedDirectory);
        return Path.Join(feedDirectory, SnapshotFileName);
    }

    /// <summary>
    /// Publishes <paramref name="snapshotTabs"/> atomically to <c>queued.json</c> and <paramref name="ledgerPath"/>,
    /// and appends any new or updated <paramref name="outboxTabs"/> events to <c>outbox.ndjson</c>.
    /// </summary>
    /// <param name="feedDirectory">Target feed directory (created if absent).</param>
    /// <param name="snapshotTabs">All tabs representing the current published snapshot (deduplicated by canonical URL).</param>
    /// <param name="outboxTabs">Tabs newly queued or explicitly published in this operation; appended to <c>outbox.ndjson</c> when their state has not already been emitted.</param>
    /// <param name="now">UTC publication timestamp.</param>
    /// <param name="ledgerPath">Optional custom TSV output path; defaults to <c>&lt;feedDirectory&gt;/vault-candidates.tsv</c>.</param>
    /// <param name="note">Optional default operator/agent note attached to newly emitted outbox events.</param>
    /// <param name="notesByTabKey">Optional per-tab notes keyed by <see cref="TriagedTab.TabKey"/>, taking precedence over <paramref name="note"/>.</param>
    public static TabTriagePublishResult Publish(
        string feedDirectory,
        IEnumerable<TriagedTab> snapshotTabs,
        IEnumerable<TriagedTab> outboxTabs,
        DateTimeOffset now,
        string? ledgerPath = null,
        string? note = null,
        IReadOnlyDictionary<string, string>? notesByTabKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feedDirectory);
        ArgumentNullException.ThrowIfNull(snapshotTabs);
        ArgumentNullException.ThrowIfNull(outboxTabs);

        var fullDir = Path.GetFullPath(feedDirectory);
        _ = Directory.CreateDirectory(fullDir);

        var outboxFile = OutboxPath(fullDir);
        var snapshotFile = SnapshotPath(fullDir);
        var tsvFile = string.IsNullOrWhiteSpace(ledgerPath) ? DefaultLedgerPath(fullDir) : ledgerPath;

        var dedupedSnapshot = DeduplicateHttp(snapshotTabs);
        var nowText = now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        // 1. Atomic JSON snapshot (queued.json).
        var items = dedupedSnapshot.Select(pair => ToFeedItem(pair.Tab, pair.CleanUrl, pair.CanonicalUrl)).ToList();
        var snapshot = new TabTriageFeedSnapshot(SnapshotSchema, nowText, ProducerSource, items.Count, items);
        var snapshotJson = JsonSerializer.Serialize(snapshot, TabTriageFeedSnapshotJsonContext.Default.TabTriageFeedSnapshot) + "\n";
        WriteAtomic(snapshotFile, snapshotJson);

        // 2. Atomic TSV ledger (vault-candidates.tsv or explicit override).
        var tsvCount = TabTriageLedger.WriteTsv(tsvFile, dedupedSnapshot.Select(pair => pair.Tab), now);

        // 3. Append-only NDJSON outbox (outbox.ndjson), skipping exact duplicate consecutive states for the same URL.
        var lastStateByCanonical = ReadLatestStates(outboxFile);
        var appended = 0;
        var lines = new StringBuilder();
        var defaultNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        foreach (var (tab, cleanUrl, canonicalUrl) in DeduplicateHttp(outboxTabs))
        {
            var folder = tab.SuggestedFolder ?? "Resources/Inbox/";
            var eventType = tab.Disposition == TabDispositions.VaultQueued ? "tab.queued" : "tab.candidate";
            var itemNote = notesByTabKey is not null && notesByTabKey.TryGetValue(tab.TabKey, out var perTabNote) && !string.IsNullOrWhiteSpace(perTabNote)
                ? perTabNote.Trim()
                : defaultNote;
            var core = CoreFingerprint(eventType, canonicalUrl, folder, tab.Disposition, !tab.OpenNow);
            if (lastStateByCanonical.TryGetValue(canonicalUrl, out var prior)
                && prior.Core == core
                && (itemNote is null || string.Equals(prior.Note, itemNote, StringComparison.Ordinal)))
            {
                continue;
            }

            var fingerprint = $"{core}|{itemNote ?? string.Empty}";
            var idempotencyKey = $"tab-triage:{canonicalUrl}";
            var eventId = ComputeEventId(eventType, canonicalUrl, nowText, fingerprint);
            var ev = new TabTriageFeedEvent(
                Schema: EventSchema,
                EventId: eventId,
                IdempotencyKey: idempotencyKey,
                EventType: eventType,
                OccurredAt: nowText,
                Source: ProducerSource,
                TabKey: tab.TabKey,
                Url: cleanUrl,
                CanonicalUrl: canonicalUrl,
                Title: tab.Title,
                SuggestedFolder: folder,
                Category: tab.Category,
                Reason: tab.Reason,
                Note: itemNote,
                Profile: tab.Profile,
                Starred: tab.Starred,
                Disposition: tab.Disposition,
                ClosedInBrowser: !tab.OpenNow);
            lines.Append(JsonSerializer.Serialize(ev, TabTriageFeedEventJsonContext.Default.TabTriageFeedEvent)).Append('\n');
            lastStateByCanonical[canonicalUrl] = (core, itemNote);
            appended++;
        }

        if (lines.Length > 0)
        {
            File.AppendAllText(outboxFile, lines.ToString(), Utf8NoBom);
        }

        return new TabTriagePublishResult(fullDir, outboxFile, snapshotFile, tsvFile, tsvCount, appended);
    }

    /// <summary>Reads all valid events from <paramref name="outboxPath"/> (for verification and consumer helpers).</summary>
    public static IReadOnlyList<TabTriageFeedEvent> ReadOutbox(string outboxPath)
    {
        if (string.IsNullOrWhiteSpace(outboxPath) || !File.Exists(outboxPath))
        {
            return [];
        }

        var events = new List<TabTriageFeedEvent>();
        foreach (var line in File.ReadLines(outboxPath, Utf8NoBom))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var ev = JsonSerializer.Deserialize(line, TabTriageFeedEventJsonContext.Default.TabTriageFeedEvent);
                if (ev is not null && ev.Schema == EventSchema)
                {
                    events.Add(ev);
                }
            }
            catch (JsonException)
            {
                // Ignore a partially written trailing line rather than breaking readers.
            }
        }

        return events;
    }

    private static List<(TriagedTab Tab, string CleanUrl, string CanonicalUrl)> DeduplicateHttp(IEnumerable<TriagedTab> tabs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<(TriagedTab, string, string)>();
        foreach (var tab in tabs)
        {
            if (string.IsNullOrWhiteSpace(tab.Url))
            {
                continue;
            }

            var canonical = string.IsNullOrEmpty(tab.NormalizedUrl)
                ? UrlNormalization.TryNormalizeWithPort(tab.Url)
                : tab.NormalizedUrl;
            if (canonical.Length == 0 || !UrlNormalization.IsHttp(canonical) || !seen.Add(canonical))
            {
                continue;
            }

            list.Add((tab, UrlNormalization.Clean(tab.Url), canonical));
        }

        return list;
    }

    private static TabTriageFeedItem ToFeedItem(TriagedTab tab, string cleanUrl, string canonicalUrl) =>
        new(
            IdempotencyKey: $"tab-triage:{canonicalUrl}",
            TabKey: tab.TabKey,
            Url: cleanUrl,
            CanonicalUrl: canonicalUrl,
            Title: tab.Title,
            SuggestedFolder: tab.SuggestedFolder ?? "Resources/Inbox/",
            Category: tab.Category,
            Reason: tab.Reason,
            Profile: tab.Profile,
            Starred: tab.Starred,
            Disposition: tab.Disposition,
            ClosedInBrowser: !tab.OpenNow,
            FirstSeenAt: tab.FirstSeenAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            LastSeenAt: tab.LastSeenAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    private static Dictionary<string, (string Core, string? Note)> ReadLatestStates(string outboxFile)
    {
        var map = new Dictionary<string, (string Core, string? Note)>(StringComparer.Ordinal);
        foreach (var ev in ReadOutbox(outboxFile))
        {
            map[ev.CanonicalUrl] = (
                CoreFingerprint(ev.EventType, ev.CanonicalUrl, ev.SuggestedFolder, ev.Disposition, ev.ClosedInBrowser),
                ev.Note);
        }

        return map;
    }

    private static string CoreFingerprint(
        string eventType,
        string canonicalUrl,
        string folder,
        string disposition,
        bool closedInBrowser) =>
        $"{eventType}|{canonicalUrl}|{folder}|{disposition}|{(closedInBrowser ? "1" : "0")}";

    private static string ComputeEventId(string eventType, string canonicalUrl, string occurredAt, string fingerprint)
    {
        var bytes = SHA256.HashData(Utf8NoBom.GetBytes($"{eventType}|{canonicalUrl}|{occurredAt}|{fingerprint}"));
        return "evt_" + Convert.ToHexStringLower(bytes)[..16];
    }

    private static void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }

        var tempPath = $"{path}.{Guid.NewGuid().ToString("N")[..8]}.tmp";
        File.WriteAllText(tempPath, content, Utf8NoBom);
        File.Move(tempPath, path, overwrite: true);
    }
}
