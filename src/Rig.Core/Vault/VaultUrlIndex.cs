using System.Text;
using System.Text.RegularExpressions;
using Rig.Core.Text;

namespace Rig.Core.Vault;

/// <summary>URLs already recorded in the Obsidian vault, plus GitHub starred URLs from <c>data/starred.tsv</c>.</summary>
/// <param name="SavedUrls">Normalized URL to vault-relative note path (e.g. <c>Resources/Tools/Ripgrep.md</c>).</param>
/// <param name="StarredUrls">Normalized URLs of repositories starred on GitHub, from <c>data/starred.tsv</c>.</param>
public sealed record VaultUrlSnapshot(
    IReadOnlyDictionary<string, string> SavedUrls,
    IReadOnlySet<string> StarredUrls)
{
    /// <summary>An empty index when no vault is present.</summary>
    public static VaultUrlSnapshot Empty { get; } = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>
/// Indexes every normalized URL already present in the Obsidian vault's notes (frontmatter <c>source</c>/<c>url</c>
/// and inline links) and optional <c>data/starred.tsv</c> beside the vault folder. Read-only; never mutates the vault.
/// </summary>
public static partial class VaultUrlIndex
{
    /// <summary>
    /// Scans <paramref name="vaultPath"/> (skipping <c>.git</c>, <c>.obsidian</c>, and <c>Archive</c>) and an optional
    /// sibling <c>data/starred.tsv</c>. Returns <see cref="VaultUrlSnapshot.Empty"/> when the vault folder does not
    /// exist.
    /// </summary>
    public static VaultUrlSnapshot Read(string? vaultPath)
    {
        if (string.IsNullOrEmpty(vaultPath) || !Directory.Exists(vaultPath))
        {
            return VaultUrlSnapshot.Empty;
        }

        var saved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in VaultWalk.Markdown(vaultPath))
        {
            if (VaultLinter.Excluded(entry.FullPath, ".obsidian") || !File.Exists(entry.FullPath))
            {
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(entry.FullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var relative = entry.Relative.ToString();
            var front = Frontmatter.Read(bytes);
            if (front.Error is null)
            {
                Record(saved, front.Text("source"), relative);
                Record(saved, front.Text("url"), relative);
                Record(saved, front.Text("source_tweet"), relative);
            }

            var content = Encoding.UTF8.GetString(bytes);
            foreach (var candidate in ExtractInlineUrls(content))
            {
                Record(saved, candidate, relative);
            }
        }

        var starred = ReadStarred(vaultPath);
        return new VaultUrlSnapshot(saved, starred);
    }

    private static void Record(Dictionary<string, string> saved, string? rawUrl, string relative)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return;
        }

        var normalized = UrlNormalization.TryNormalize(rawUrl);
        if (normalized.Length > 0 && UrlNormalization.IsHttp(normalized))
        {
            saved.TryAdd(normalized, relative);
        }
    }

    private static HashSet<string> ReadStarred(string vaultPath)
    {
        var starred = new HashSet<string>(StringComparer.Ordinal);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(vaultPath));
        var candidates = new[]
        {
            Path.Join(Path.GetDirectoryName(full) ?? full, "data", "starred.tsv"),
            Path.Join(full, "data", "starred.tsv"),
        };
        foreach (var file in candidates)
        {
            if (!File.Exists(file))
            {
                continue;
            }

            string[] lines;
            try
            {
                lines = File.ReadAllLines(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var line in lines)
            {
                foreach (var field in line.Split('\t'))
                {
                    var trimmed = field.Trim();
                    if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        var normalized = UrlNormalization.TryNormalize(trimmed);
                        if (normalized.Length > 0)
                        {
                            starred.Add(normalized);
                        }
                    }
                    else if (RepoSlug().IsMatch(trimmed))
                    {
                        starred.Add($"https://github.com/{trimmed.ToLowerInvariant()}");
                    }
                }
            }

            break;
        }

        return starred;
    }

    private const string UrlStopChars = "<>\"'`]|";
    private const string TrailingUrlChars = ".,;:*_";

    private static IEnumerable<string> ExtractInlineUrls(string content)
    {
        foreach (Match match in InlineHttpUrl().Matches(content))
        {
            var start = match.Index;
            var depth = 0;
            var i = start;
            while (i < content.Length)
            {
                var ch = content[i];
                if (char.IsWhiteSpace(ch) || UrlStopChars.Contains(ch, StringComparison.Ordinal))
                {
                    break;
                }

                if (ch == '(')
                {
                    depth++;
                }
                else if (ch == ')')
                {
                    if (depth == 0)
                    {
                        break;
                    }

                    depth--;
                }

                i++;
            }

            var end = i;
            while (end > start && TrailingUrlChars.Contains(content[end - 1], StringComparison.Ordinal))
            {
                end--;
            }

            if (end > start)
            {
                yield return content[start..end];
            }
        }
    }

    [GeneratedRegex(@"https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineHttpUrl();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex RepoSlug();
}
