using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rig.Core.Text;

namespace Rig.Core.Chrome;

/// <summary>One item in the atomic JSON feed at <c>~/.rig/feeds/tab-triage.json</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URLs are serialized as plain JSON strings.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "URLs are serialized as plain JSON strings.")]
public sealed record TabTriageFeedItem(
    [property: JsonPropertyName("id")] string Id,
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

/// <summary>Atomic point-in-time feed written to <c>~/.rig/feeds/tab-triage.json</c>.</summary>
public sealed record TabTriageFeedSnapshot(
    [property: JsonPropertyName("schema")] string Schema,
    [property: JsonPropertyName("published_at")] string PublishedAt,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("items")] IReadOnlyList<TabTriageFeedItem> Items);

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TabTriageFeedSnapshot))]
internal sealed partial class TabTriageFeedJsonContext : JsonSerializerContext;

/// <summary>
/// Publishes queued/candidate Chrome tabs atomically to a single standard JSON feed at
/// <c>~/.rig/feeds/tab-triage.json</c> (overridable via <c>RIG_FEEDS_DIR</c>) so any external consumer can read it
/// directly without rig knowing who reads it.
/// </summary>
public static class TabTriageFeed
{
    /// <summary>Schema identifier for the atomic JSON feed.</summary>
    public const string Schema = "rig.tab-triage.feed/1";

    /// <summary>Producer identifier carried on the feed.</summary>
    public const string ProducerSource = "rig.triage.tabs";

    /// <summary>Feed filename under <c>~/.rig/feeds/</c>.</summary>
    public const string FileName = "tab-triage.json";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Standard cross-platform feed path: <c>~/.rig/feeds/tab-triage.json</c> under <paramref name="home"/>,
    /// or <paramref name="feedsRootOverride"/>/<c>tab-triage.json</c> when <c>RIG_FEEDS_DIR</c> is set.
    /// </summary>
    public static string DefaultPath(string home, string? feedsRootOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        var root = !string.IsNullOrWhiteSpace(feedsRootOverride)
            ? feedsRootOverride.Trim()
            : Path.Join(home, ".rig", "feeds");
        return Path.Join(root, FileName);
    }

    /// <summary>
    /// Atomically writes <paramref name="tabs"/> (deduplicated by canonical HTTP(S) URL) to <paramref name="path"/>
    /// and returns the number of items written.
    /// </summary>
    public static int Write(string path, IEnumerable<TriagedTab> tabs, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(tabs);

        var items = BuildItems(tabs);
        var snapshot = new TabTriageFeedSnapshot(
            Schema,
            now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ProducerSource,
            items.Count,
            items);
        var json = JsonSerializer.Serialize(snapshot, TabTriageFeedJsonContext.Default.TabTriageFeedSnapshot) + "\n";

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }

        var tempPath = $"{fullPath}.{Guid.NewGuid().ToString("N")[..8]}.tmp";
        File.WriteAllText(tempPath, json, Utf8NoBom);
        File.Move(tempPath, fullPath, overwrite: true);
        return items.Count;
    }

    private static List<TabTriageFeedItem> BuildItems(IEnumerable<TriagedTab> tabs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<TabTriageFeedItem>();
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

            items.Add(new TabTriageFeedItem(
                Id: $"tab-triage:{canonical}",
                TabKey: tab.TabKey,
                Url: UrlNormalization.Clean(tab.Url),
                CanonicalUrl: canonical,
                Title: tab.Title,
                SuggestedFolder: tab.SuggestedFolder ?? "Resources/Inbox/",
                Category: tab.Category,
                Reason: tab.Reason,
                Profile: tab.Profile,
                Starred: tab.Starred,
                Disposition: tab.Disposition,
                ClosedInBrowser: !tab.OpenNow,
                FirstSeenAt: tab.FirstSeenAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                LastSeenAt: tab.LastSeenAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
        }

        return items;
    }
}
