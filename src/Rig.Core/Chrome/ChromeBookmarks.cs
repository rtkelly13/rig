using System.Text.Json;
using Rig.Core.Text;

namespace Rig.Core.Chrome;

/// <summary>
/// Reads Chrome's per-profile <c>Bookmarks</c> JSON file into a lookup of normalized URL to bookmark folder path.
/// Missing or unreadable files return an empty map so triage degrades gracefully.
/// </summary>
public static class ChromeBookmarks
{
    /// <summary>
    /// Reads all bookmarked URLs from <paramref name="path"/>. Keys are normalized URLs via
    /// <see cref="UrlNormalization.TryNormalize"/>; values are the slash-separated folder path (for example
    /// <c>Bookmarks Bar/Reading</c>).
    /// </summary>
    public static IReadOnlyDictionary<string, string> ReadByUrl(string? path)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return result;
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (!document.RootElement.TryGetProperty("roots", out var roots) || roots.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var root in roots.EnumerateObject())
            {
                if (root.Value.ValueKind == JsonValueKind.Object)
                {
                    Walk(root.Value, string.Empty, result);
                }
            }
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        return result;
    }

    private static void Walk(JsonElement node, string parentFolder, Dictionary<string, string> result)
    {
        var type = node.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
            ? typeEl.GetString()
            : null;
        var name = node.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
            ? nameEl.GetString() ?? string.Empty
            : string.Empty;

        if (string.Equals(type, "url", StringComparison.OrdinalIgnoreCase))
        {
            if (node.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String)
            {
                var normalized = UrlNormalization.TryNormalizeWithPort(urlEl.GetString());
                if (normalized.Length > 0 && UrlNormalization.IsHttp(normalized))
                {
                    result.TryAdd(normalized, string.IsNullOrEmpty(parentFolder) ? "Bookmarks" : parentFolder);
                }
            }

            return;
        }

        var folder = string.IsNullOrEmpty(name)
            ? parentFolder
            : string.IsNullOrEmpty(parentFolder) ? name : $"{parentFolder}/{name}";

        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in children.EnumerateArray())
            {
                if (child.ValueKind == JsonValueKind.Object)
                {
                    Walk(child, folder, result);
                }
            }
        }
    }
}
