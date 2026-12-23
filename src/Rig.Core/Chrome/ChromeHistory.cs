using Microsoft.Data.Sqlite;
using Rig.Core.Text;

namespace Rig.Core.Chrome;

/// <summary>Visit recency and frequency read from Chrome's <c>History</c> database for one normalized URL.</summary>
/// <param name="LastVisitAt">When Chrome last recorded a navigation to this URL (UTC).</param>
/// <param name="VisitCount">Total visits recorded for this URL in the profile.</param>
public sealed record ChromeVisit(DateTimeOffset LastVisitAt, int VisitCount);

/// <summary>
/// Where a tab's title came from and when its URL was last visited, looked up in the profile's Chrome history. UI
/// Automation shows a tab's title but never its URL, and some sites title their pages with nothing but the page's own
/// name. The profile's <c>History</c> database records the URL and visit timestamps of every page it has seen. Chrome
/// keeps the database open; it is read in place, read-only and immutable, so a lookup can miss the newest visits but
/// never disturbs Chrome.
/// </summary>
public static class ChromeHistory
{
    private const int MaxTitlesPerQuery = 500;
    private static readonly DateTimeOffset ChromeEpoch = new(1601, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// <paramref name="profileDir"/>'s <c>History</c> under <c>%LOCALAPPDATA%</c>, or null when
    /// <paramref name="environment"/> has no <c>LOCALAPPDATA</c>.
    /// </summary>
    public static string? HistoryPath(Func<string, string?> environment, string profileDir)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment("LOCALAPPDATA") is { Length: > 0 } local
            ? Path.Join(local, "Google", "Chrome", "User Data", profileDir, "History")
            : null;
    }

    /// <summary>
    /// Locates a per-profile Chrome file (<c>History</c>, <c>Bookmarks</c>) on macOS, Windows, or Linux.
    /// Returns null when <paramref name="profileDir"/> is empty or the platform's profile root is unavailable.
    /// </summary>
    public static string? ProfileFilePath(
        Func<string, string?> environment,
        string home,
        string? profileDir,
        string fileName,
        bool? isMacOs = null,
        bool? isWindows = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        if (string.IsNullOrWhiteSpace(profileDir))
        {
            return null;
        }

        var windows = isWindows ?? OperatingSystem.IsWindows();
        var macOs = isMacOs ?? OperatingSystem.IsMacOS();
        if (windows)
        {
            return environment("LOCALAPPDATA") is { Length: > 0 } local
                ? Path.Join(local, "Google", "Chrome", "User Data", profileDir, fileName)
                : null;
        }

        if (macOs)
        {
            return Path.Join(home, "Library", "Application Support", "Google", "Chrome", profileDir, fileName);
        }

        var configHome = environment("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg : Path.Join(home, ".config");
        return Path.Join(configHome, "google-chrome", profileDir, fileName);
    }

    /// <summary>Converts a Chrome WebKit timestamp (microseconds since 1601-01-01 UTC) to UTC, or null if invalid.</summary>
    public static DateTimeOffset? FromChromeTimestamp(long microseconds)
    {
        if (microseconds <= 0)
        {
            return null;
        }

        // Guard against extreme values overflowing Int64 multiplication or DateTimeOffset.MaxValue.
        const long maxTicks = 2650467743999999999L; // ~9999-12-31 relative to 1601-01-01
        if (microseconds > maxTicks / 10L)
        {
            return null;
        }

        var ticks = microseconds * 10L;
        return ChromeEpoch.AddTicks(ticks);
    }

    /// <summary>Converts a UTC timestamp to Chrome's WebKit microsecond representation (for tests and fixtures).</summary>
    public static long ToChromeTimestamp(DateTimeOffset timestamp) =>
        Math.Max(0L, (timestamp.ToUniversalTime() - ChromeEpoch).Ticks / 10L);

    /// <summary>
    /// Looks up the latest visit timestamp and visit count for each requested URL in the profile's <c>History</c> DB,
    /// keyed by normalized URL. Missing or unreadable history returns an empty dictionary.
    /// </summary>
    public static IReadOnlyDictionary<string, ChromeVisit> VisitsByUrl(string? path, IEnumerable<string> urls)
    {
        ArgumentNullException.ThrowIfNull(urls);
        var rawWanted = new HashSet<string>(StringComparer.Ordinal);
        var normalizedWanted = new HashSet<string>(StringComparer.Ordinal);
        var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in urls)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            rawWanted.Add(raw);
            var norm = UrlNormalization.TryNormalizeWithPort(raw);
            if (norm.Length > 0)
            {
                normalizedWanted.Add(norm);
                rawWanted.Add(norm);
                rawWanted.Add(norm + "/");
                if (UrlNormalization.TryHttp(norm, out var uri))
                {
                    var authority = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
                    var wwwAuthority = uri.IsDefaultPort ? $"www.{uri.Host}" : $"www.{uri.Host}:{uri.Port}";
                    var pathNoQuery = uri.AbsolutePath.TrimEnd('/');
                    // Exact www. / trailing-slash variants go in the fast IN query; LIKE prefixes match only
                    // query/fragment variants (? / /? / #) so descendant paths never bloat the scan.
                    rawWanted.Add($"{uri.Scheme}://{wwwAuthority}{pathNoQuery}");
                    rawWanted.Add($"{uri.Scheme}://{wwwAuthority}{pathNoQuery}/");
                    prefixes.Add($"{uri.Scheme}://{authority}{pathNoQuery}?%");
                    prefixes.Add($"{uri.Scheme}://{authority}{pathNoQuery}/?%");
                    prefixes.Add($"{uri.Scheme}://{authority}{pathNoQuery}#%");
                    prefixes.Add($"{uri.Scheme}://{wwwAuthority}{pathNoQuery}?%");
                    prefixes.Add($"{uri.Scheme}://{wwwAuthority}{pathNoQuery}/?%");
                    prefixes.Add($"{uri.Scheme}://{wwwAuthority}{pathNoQuery}#%");
                }
            }
        }

        if (path is null || !File.Exists(path) || rawWanted.Count == 0)
        {
            return new Dictionary<string, ChromeVisit>(StringComparer.Ordinal);
        }

        var result = new Dictionary<string, ChromeVisit>(StringComparer.Ordinal);
        try
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = new Uri(Path.GetFullPath(path)).AbsoluteUri + "?mode=ro&immutable=1",
                    Pooling = false,
                }.ToString());
            connection.Open();
            foreach (var chunk in rawWanted.Order(StringComparer.Ordinal).Chunk(MaxTitlesPerQuery))
            {
                using var command = connection.CreateCommand();
                var marks = new List<string>(chunk.Length);
                for (var index = 0; index < chunk.Length; index++)
                {
                    marks.Add($"$u{index}");
                    command.Parameters.AddWithValue($"$u{index}", chunk[index]);
                }

#pragma warning disable CA2100 // Only the generated parameter names are interpolated.
                command.CommandText = $"select url, last_visit_time, visit_count from urls where url in ({string.Join(", ", marks)})";
#pragma warning restore CA2100
                ReadVisits(command, normalizedWanted, result);
            }

            // Also search URL variants (www., tracking query params, trailing slash) for all wanted URLs so we
            // always merge the true latest visit timestamp across variants even when an older exact row matched.
            if (prefixes.Count > 0)
            {
                foreach (var chunk in prefixes.Order(StringComparer.OrdinalIgnoreCase).Chunk(100))
                {
                    using var command = connection.CreateCommand();
                    var clauses = new List<string>(chunk.Length);
                    for (var index = 0; index < chunk.Length; index++)
                    {
                        clauses.Add($"url like $p{index}");
                        command.Parameters.AddWithValue($"$p{index}", chunk[index]);
                    }

#pragma warning disable CA2100 // Only the generated parameter names are interpolated.
                    command.CommandText = $"select url, last_visit_time, visit_count from urls where {string.Join(" or ", clauses)}";
#pragma warning restore CA2100
                    ReadVisits(command, normalizedWanted, result);
                }
            }
        }
        catch (SqliteException)
        {
            return new Dictionary<string, ChromeVisit>(StringComparer.Ordinal);
        }

        return result;
    }

    private static void ReadVisits(
        SqliteCommand command,
        HashSet<string> normalizedWanted,
        Dictionary<string, ChromeVisit> result)
    {
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetValue(0) is not string url || reader.IsDBNull(1))
            {
                continue;
            }

            var lastVisit = FromChromeTimestamp(reader.GetInt64(1));
            if (lastVisit is null)
            {
                continue;
            }

            var visits = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
            var key = UrlNormalization.TryNormalizeWithPort(url);
            if (key.Length == 0 || !normalizedWanted.Contains(key))
            {
                continue;
            }

            if (!result.TryGetValue(key, out var existing) || lastVisit.Value > existing.LastVisitAt)
            {
                result[key] = new ChromeVisit(lastVisit.Value, Math.Max(visits, existing?.VisitCount ?? 0));
            }
            else if (visits > existing.VisitCount)
            {
                result[key] = existing with { VisitCount = visits };
            }
        }
    }

    /// <summary>
    /// The host each of <paramref name="titles"/> was visited on, for the titles the history at
    /// <paramref name="path"/> ties to a single host. A missing or unreadable history finds nothing.
    /// </summary>
    public static IReadOnlyDictionary<string, string> HostsByTitle(string? path, IEnumerable<string> titles)
    {
        ArgumentNullException.ThrowIfNull(titles);
        var wanted = titles.Where(title => title.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList();
        if (path is null || !File.Exists(path) || wanted.Count == 0)
        {
            return new Dictionary<string, string>();
        }

        Dictionary<string, HashSet<string>> seen = [];
        try
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = new Uri(Path.GetFullPath(path)).AbsoluteUri + "?mode=ro&immutable=1",
                    Pooling = false,
                }.ToString());
            connection.Open();
            foreach (var chunk in wanted.Chunk(MaxTitlesPerQuery))
            {
                using var command = connection.CreateCommand();
                var marks = new List<string>();
                for (var index = 0; index < chunk.Length; index++)
                {
                    marks.Add($"$t{index}");
                    command.Parameters.AddWithValue($"$t{index}", chunk[index]);
                }

#pragma warning disable CA2100 // Only the generated parameter names are interpolated.
                command.CommandText = $"select title, url from urls where title in ({string.Join(", ", marks)})";
#pragma warning restore CA2100
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (reader.GetValue(0) is string title
                        && reader.GetValue(1) is string url
                        && Uri.TryCreate(url, UriKind.Absolute, out var parsed)
                        && parsed.Host.Length > 0)
                    {
                        if (!seen.TryGetValue(title, out var hosts))
                        {
                            seen[title] = hosts = [];
                        }

                        hosts.Add(parsed.Host.ToLowerInvariant());
                    }
                }
            }
        }
        catch (SqliteException)
        {
            return new Dictionary<string, string>();
        }

        return seen.Where(pair => pair.Value.Count == 1).ToDictionary(pair => pair.Key, pair => pair.Value.Single());
    }
}
