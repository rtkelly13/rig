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
            foreach (Match match in InlineHttpUrl().Matches(content))
            {
                var candidate = TrimInlineUrl(match.Value);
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

    private static string TrimInlineUrl(string raw)
    {
        var end = raw.Length;
        while (end > 0)
        {
            var ch = raw[end - 1];
            if (ch is '.' or ',' or ';' or ':' or '>' or '"' or '\'' or ']')
            {
                end--;
                continue;
            }

            if (ch == ')')
            {
                // Keep balanced parentheses inside URLs (for example Wikipedia links) while stripping Markdown closers.
                var opens = 0;
                var closes = 0;
                for (var i = 0; i < end; i++)
                {
                    if (raw[i] == '(')
                    {
                        opens++;
                    }
                    else if (raw[i] == ')')
                    {
                        closes++;
                    }
                }

                if (closes > opens)
                {
                    end--;
                    continue;
                }
            }

            break;
        }

        return raw[..end];
    }

    [GeneratedRegex(@"https?://[^\s<>""'`]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineHttpUrl();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex RepoSlug();
}
