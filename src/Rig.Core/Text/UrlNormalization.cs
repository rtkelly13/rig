using System.Text.RegularExpressions;

namespace Rig.Core.Text;

/// <summary>
/// Canonical URL normalization shared across vault deduplication and Chrome tab triage: drops tracking query
/// parameters, fragments, trailing slashes, <c>www.</c>, userinfo and ports, lowercases scheme and host, and
/// canonicalizes X and Twitter status links to <c>https://x.com/i/status/ID</c>.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "URLs are kept as text; System.Uri reads them.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1055", Justification = "URLs are kept as text; System.Uri reads them.")]
public static partial class UrlNormalization
{
    private static readonly HashSet<string> TrackingParameters = new(StringComparer.Ordinal)
    {
        "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content", "ref", "ref_src", "ref_url", "s", "t",
        "fbclid", "gclid", "msclkid", "mc_cid", "mc_eid", "oai-dm", "source",
    };

    /// <summary>
    /// A stable form of <paramref name="url"/> for spotting duplicates. Tracking parameters, the fragment, a trailing
    /// slash, <c>www.</c>, any user or port are dropped, the scheme and host are lowercased, and X and Twitter status
    /// links become <c>https://x.com/i/status/ID</c>. Text that is not a URL with a host is returned as written.
    /// </summary>
    /// <exception cref="FormatException">The text opens like an http or https URL whose host is not one.</exception>
    public static string Normalize(string? url) => NormalizeCore(url, preservePort: false);

    /// <summary>
    /// Lossless-port variant of <see cref="Normalize"/>: keeps explicit non-default ports (for example <c>:8443</c>)
    /// so distinct services on the same host never collide in Chrome tab triage, bookmarks, or history lookups.
    /// </summary>
    /// <exception cref="FormatException">The text opens like an http or https URL whose host is not one.</exception>
    public static string NormalizeWithPort(string? url) => NormalizeCore(url, preservePort: true);

    private static string NormalizeCore(string? url, bool preservePort)
    {
        if (string.IsNullOrEmpty(url))
        {
            return string.Empty;
        }

        var text = Clean(UnicodeText.Strip(url));
        if (!TryHttp(text, out var uri))
        {
            return BrokenAuthority().IsMatch(text) ? throw new FormatException($"not a URL: {url}") : text;
        }

        var host = uri.Host.StartsWith("www.", StringComparison.Ordinal) ? uri.Host[4..] : uri.Host;
        var authority = preservePort && !uri.IsDefaultPort ? $"{host}:{uri.Port}" : host;
        var normalized = $"{uri.Scheme}://{authority}{uri.AbsolutePath.TrimEnd('/')}{uri.Query}";
        return TwitterStatus().Replace(normalized, "https://x.com/i/status/$1");
    }

    /// <summary>
    /// Safe normalization that returns empty string on malformed URLs instead of throwing.
    /// </summary>
    public static string TryNormalize(string? url)
    {
        try
        {
            return Normalize(url);
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Safe port-preserving normalization that returns empty string on malformed URLs instead of throwing.
    /// </summary>
    public static string TryNormalizeWithPort(string? url)
    {
        try
        {
            return NormalizeWithPort(url);
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    /// <summary>Whether <paramref name="url"/> is an http or https URL; a malformed one is not.</summary>
    public static bool IsHttp(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// <summary><paramref name="url"/> without its tracking parameters or empty ones; everything else is kept as written.</summary>
    public static string Clean(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var at = url.IndexOf('?', StringComparison.Ordinal);
        if (at < 0)
        {
            return url;
        }

        var fragment = url.IndexOf('#', at, StringComparison.Ordinal);
        var query = url[(at + 1)..(fragment < 0 ? url.Length : fragment)];
        var kept = query.Split('&').Where(field =>
            field.IndexOf('=', StringComparison.Ordinal) is > 0 and var equals
            && equals < field.Length - 1
            && !TrackingParameters.Contains(UnicodeText.Lower(Uri.UnescapeDataString(field[..equals])))).ToList();
        return url[..at] + (kept.Count > 0 ? "?" + string.Join('&', kept) : string.Empty) + (fragment < 0 ? string.Empty : url[fragment..]);
    }

    /// <summary>Tries to parse <paramref name="text"/> as an http/https URI with a non-empty host.</summary>
    public static bool TryHttp(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri) =>
        Uri.TryCreate(text, UriKind.Absolute, out uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0;

    [GeneratedRegex(@"^https?://[^/?#]*[\[\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex BrokenAuthority();

    [GeneratedRegex(@"https?://(?:x|twitter)\.com/[^/]+/status/(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TwitterStatus();
}
