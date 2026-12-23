using System.Globalization;
using System.Text;
using Rig.Core.Text;

namespace Rig.Core.Chrome;

/// <summary>
/// Exports Chrome tab vault candidates into a TSV ledger compatible with the <c>vault-capture</c> and
/// <c>vault-triage</c> skills. Deduplicates by normalized URL so repeated exports stay clean and idempotent.
/// </summary>
public static class TabTriageLedger
{
    /// <summary>The TSV header row.</summary>
    public const string Header = "date\turl\ttitle\tsuggested_folder\tcategory\treason";

    /// <summary>Renders <paramref name="tabs"/> as a <c>vault-triage</c>-compatible TSV string.</summary>
    public static string RenderTsv(IEnumerable<TriagedTab> tabs, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        var date = now.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var builder = new StringBuilder();
        builder.Append(Header).Append('\n');
        foreach (var tab in tabs)
        {
            if (string.IsNullOrWhiteSpace(tab.Url))
            {
                continue;
            }

            var key = string.IsNullOrEmpty(tab.NormalizedUrl) ? UrlNormalization.TryNormalize(tab.Url) : tab.NormalizedUrl;
            if (key.Length == 0 || !UrlNormalization.IsHttp(key) || !seen.Add(key))
            {
                continue;
            }

            var cleanUrl = UrlNormalization.Clean(tab.Url);
            builder
                .Append(date).Append('\t')
                .Append(SanitizeCell(cleanUrl)).Append('\t')
                .Append(SanitizeCell(tab.Title)).Append('\t')
                .Append(SanitizeCell(tab.SuggestedFolder ?? "Resources/Inbox/")).Append('\t')
                .Append(SanitizeCell(tab.Category)).Append('\t')
                .Append(SanitizeCell(tab.Reason))
                .Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Writes the rendered TSV to <paramref name="path"/>, creating parent folders if needed.</summary>
    public static int WriteTsv(string path, IEnumerable<TriagedTab> tabs, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(tabs);
        var list = tabs.ToList();
        var content = RenderTsv(list, now);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return content.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1;
    }

    private static string SanitizeCell(string value) =>
        value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
}
