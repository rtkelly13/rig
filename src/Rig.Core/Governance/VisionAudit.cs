using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Rig.Core.Roots;
using Rig.Core.Text;

namespace Rig.Core.Governance;

/// <summary>How a caller should treat a VISION.md / opening-hook audit finding.</summary>
public enum VisionSeverity
{
    /// <summary>Fails the audit.</summary>
    Error,

    /// <summary>Fails only a strict audit.</summary>
    Warn,

    /// <summary>Reported, never failing.</summary>
    Info,
}

/// <summary>One finding from auditing a repository's <c>VISION.md</c> and shared opening hook paragraph.</summary>
/// <param name="Check">The stable check identifier, such as <c>vision-missing</c> or <c>readme-hook-drift</c>.</param>
/// <param name="Severity">How it is treated.</param>
/// <param name="Path">The repo-relative file it is about, with forward slashes.</param>
/// <param name="Message">What is wrong and how to fix it.</param>
/// <param name="Line">The 1-based starting line of the offending block, when applicable.</param>
public sealed record VisionFinding(string Check, VisionSeverity Severity, string Path, string Message, int? Line = null)
{
    /// <summary>The finding as the <c>--json</c> report prints it.</summary>
    public JsonObject ToJson() => new()
    {
        ["check"] = Check,
        ["severity"] = VisionAudit.SeverityName(Severity),
        ["path"] = Path,
        ["message"] = Message,
        ["line"] = Line,
    };
}

/// <summary>The normalized opening hook paragraph extracted from a markdown document.</summary>
/// <param name="Text">The paragraph with blockquote prefixes stripped and whitespace collapsed to single spaces.</param>
/// <param name="Line">The 1-based line where the paragraph begins.</param>
public sealed record VisionHook(string Text, int Line);

/// <summary>Everything one repository's vision and opening-hook audit produced.</summary>
/// <param name="Repo">The repository's folder name.</param>
/// <param name="Hook">The canonical opening hook paragraph extracted from <c>VISION.md</c>, or null when absent.</param>
/// <param name="DocsOverview">The repo-relative path of the docs overview checked, or null when none exists.</param>
/// <param name="Findings">All findings discovered, in check order.</param>
public sealed record VisionAuditResult(
    string Repo,
    string? Hook,
    string? DocsOverview,
    IReadOnlyList<VisionFinding> Findings)
{
    /// <summary>True when any finding is an error.</summary>
    public bool Failed => Findings.Any(finding => finding.Severity == VisionSeverity.Error);

    /// <summary>True when any finding is a warning.</summary>
    public bool HasWarnings => Findings.Any(finding => finding.Severity == VisionSeverity.Warn);

    /// <summary>The result as the <c>--json</c> report prints it.</summary>
    public JsonObject ToJson() => new()
    {
        ["repo"] = Repo,
        ["hook"] = Hook,
        ["docs_overview"] = DocsOverview,
        ["findings"] = new JsonArray([.. Findings.Select(JsonNode (f) => f.ToJson())]),
    };
}

/// <summary>
/// Audits that a repository has a root <c>VISION.md</c> with a canonical opening hook paragraph and that
/// <c>README.md</c> (and any docs overview page such as <c>docs/01-overview.md</c> or <c>docs/README.md</c>) opens
/// with that same hook paragraph, modeled on Proofmark's shared-hook convention.
/// </summary>
public static partial class VisionAudit
{
    /// <summary>The root vision document.</summary>
    public const string VisionFileName = "VISION.md";

    /// <summary>The root README document.</summary>
    public const string ReadmeFileName = "README.md";

    /// <summary>
    /// Candidate docs overview files, checked in priority order; the first existing file is audited for hook alignment.
    /// </summary>
    public static readonly IReadOnlyList<string> DocsOverviewCandidates =
    [
        "docs/01-overview.md",
        "docs/overview.md",
        "docs/README.md",
        "docs/index.md",
    ];

    /// <summary>All check identifiers emitted by <see cref="Audit"/>.</summary>
    public static readonly IReadOnlyList<string> Checks =
    [
        "vision-missing",
        "vision-hook-missing",
        "readme-missing",
        "readme-hook-missing",
        "readme-hook-drift",
        "readme-vision-link",
        "docs-overview-hook-missing",
        "docs-overview-hook-drift",
        "docs-overview-vision-link",
    ];

    /// <summary>A severity as the JSON report names it.</summary>
    public static string SeverityName(VisionSeverity severity) => severity switch
    {
        VisionSeverity.Error => "error",
        VisionSeverity.Warn => "warn",
        _ => "info",
    };

    /// <summary>
    /// Audits <paramref name="repoPath"/> for a root <c>VISION.md</c>, its opening hook paragraph, and alignment with
    /// <c>README.md</c> and the docs overview (when present).
    /// </summary>
    public static VisionAuditResult Audit(string repoPath)
    {
        ArgumentNullException.ThrowIfNull(repoPath);
        var repo = PathResolution.Resolve(repoPath);
        var name = Path.GetFileName(repo.TrimEnd(Path.DirectorySeparatorChar));
        var findings = new List<VisionFinding>();

        var visionPath = Path.Join(repo, VisionFileName);
        var readmePath = Path.Join(repo, ReadmeFileName);
        var docsOverview = FindDocsOverview(repo);

        VisionHook? visionHook = null;
        if (!DocsTree.IsFile(visionPath))
        {
            findings.Add(new(
                "vision-missing",
                VisionSeverity.Error,
                VisionFileName,
                "No root VISION.md. Add VISION.md with a concise opening hook paragraph stating what this project is and why it exists."));
        }
        else
        {
            visionHook = ExtractOpeningHook(DocsTree.ReadText(visionPath));
            if (visionHook is null)
            {
                findings.Add(new(
                    "vision-hook-missing",
                    VisionSeverity.Error,
                    VisionFileName,
                    "No opening hook paragraph found in VISION.md. Place the shared hook paragraph (as a blockquote or opening paragraph) immediately after the top-level heading."));
            }
        }

        if (!DocsTree.IsFile(readmePath))
        {
            findings.Add(new(
                "readme-missing",
                VisionSeverity.Error,
                ReadmeFileName,
                "No root README.md. Add README.md opening with the shared hook paragraph from VISION.md."));
        }
        else
        {
            var readmeText = DocsTree.ReadText(readmePath);
            var readmeHook = ExtractOpeningHook(readmeText);
            if (readmeHook is null)
            {
                findings.Add(new(
                    "readme-hook-missing",
                    VisionSeverity.Error,
                    ReadmeFileName,
                    "No opening hook paragraph found in README.md. Open README.md with the shared hook paragraph from VISION.md."));
            }
            else if (visionHook is not null && !MatchesHook(readmeHook.Text, visionHook.Text))
            {
                findings.Add(new(
                    "readme-hook-drift",
                    VisionSeverity.Error,
                    ReadmeFileName,
                    "Opening hook paragraph in README.md drifts from VISION.md. Keep the opening hook aligned with VISION.md (a trailing pointer sentence linking to VISION.md is allowed).",
                    readmeHook.Line));
            }

            if (!LinksToVision(readmeText, ReadmeFileName))
            {
                findings.Add(new(
                    "readme-vision-link",
                    VisionSeverity.Warn,
                    ReadmeFileName,
                    "README.md does not link to VISION.md. Link to [VISION.md](VISION.md) from the opening hook or intro."));
            }
        }

        if (docsOverview is not null)
        {
            var overviewPath = Path.Join(repo, docsOverview.Replace('/', Path.DirectorySeparatorChar));
            var overviewText = DocsTree.ReadText(overviewPath);
            var overviewHook = ExtractOpeningHook(overviewText);
            if (overviewHook is null)
            {
                findings.Add(new(
                    "docs-overview-hook-missing",
                    VisionSeverity.Error,
                    docsOverview,
                    $"No opening hook paragraph found in {docsOverview}. Open it with the shared hook paragraph from VISION.md."));
            }
            else if (visionHook is not null && !MatchesHook(overviewHook.Text, visionHook.Text))
            {
                findings.Add(new(
                    "docs-overview-hook-drift",
                    VisionSeverity.Error,
                    docsOverview,
                    $"Opening hook paragraph in {docsOverview} drifts from VISION.md. Keep the opening hook aligned with VISION.md (a trailing pointer sentence linking to ../VISION.md is allowed).",
                    overviewHook.Line));
            }

            if (!LinksToVision(overviewText, docsOverview))
            {
                findings.Add(new(
                    "docs-overview-vision-link",
                    VisionSeverity.Warn,
                    docsOverview,
                    $"{docsOverview} does not link to ../VISION.md. Link to [Vision](../VISION.md) from the opening hook or intro."));
            }
        }

        return new(name, visionHook?.Text, docsOverview, findings);
    }

    /// <summary>
    /// Extracts the normalized opening hook paragraph from <paramref name="markdown"/>: skips YAML frontmatter,
    /// HTML comments, badges, images, pure-HTML preamble lines, GitHub alert callouts, and the top-level H1 heading,
    /// then reads the first prose or blockquote paragraph before any subheading or non-prose block.
    /// </summary>
    public static VisionHook? ExtractOpeningHook(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = UnicodeText.SplitLines(normalized);
        var index = SkipFrontmatter(lines);

        while (index < lines.Count)
        {
            var trimmed = lines[index].Trim();
            if (trimmed.Length == 0 || IsSkippablePreamble(trimmed))
            {
                index++;
                continue;
            }

            if (trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                index = SkipHtmlComment(lines, index);
                continue;
            }

            if (IsSectionBoundaryOrNonProse(trimmed))
            {
                return null;
            }

            if (trimmed.StartsWith('>', StringComparison.Ordinal))
            {
                var quoteBody = StripQuoteMarker(trimmed);
                if (AlertMarker().IsMatch(quoteBody))
                {
                    index = SkipBlockquote(lines, index);
                    continue;
                }

                return ReadBlockquoteParagraph(lines, index);
            }

            return ReadPlainParagraph(lines, index);
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="candidate"/> matches <paramref name="expected"/>: either identical, or starting verbatim
    /// with <paramref name="expected"/> followed by whitespace (allowing a trailing pointer sentence such as
    /// <c>[VISION.md](VISION.md) says what it is for.</c>).
    /// </summary>
    public static bool MatchesHook(string candidate, string expected)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(expected);
        if (expected.Length == 0)
        {
            return false;
        }

        if (string.Equals(candidate, expected, StringComparison.Ordinal))
        {
            return true;
        }

        return candidate.StartsWith(expected, StringComparison.Ordinal)
            && candidate.Length > expected.Length
            && char.IsWhiteSpace(candidate[expected.Length]);
    }

    /// <summary>
    /// Whether <paramref name="markdown"/> (at repo-relative <paramref name="sourceRelativePath"/>) contains a markdown
    /// link resolving to the root <c>VISION.md</c>, ignoring links inside fenced or inline code.
    /// </summary>
    public static bool LinksToVision(string markdown, string sourceRelativePath)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(sourceRelativePath);

        var sourceDir = Path.GetDirectoryName(sourceRelativePath.Replace('\\', '/'))?.Replace('\\', '/') ?? string.Empty;
        foreach (Match match in MdLink().Matches(AgentsMdAudit.StripCode(markdown)))
        {
            var rawTarget = match.Groups[1].Value.Split('#', 2)[0].Trim();
            if (rawTarget.Length == 0
                || rawTarget.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || rawTarget.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || rawTarget.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                || rawTarget.StartsWith('#', StringComparison.Ordinal))
            {
                continue;
            }

            var resolved = NormalizeRelativePath(sourceDir, Uri.UnescapeDataString(rawTarget));
            if (string.Equals(resolved, VisionFileName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? FindDocsOverview(string repo) =>
        DocsOverviewCandidates.FirstOrDefault(candidate =>
            DocsTree.IsFile(Path.Join(repo, candidate.Replace('/', Path.DirectorySeparatorChar))));

    private static int SkipFrontmatter(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0 || lines[0].Trim() != "---")
        {
            return 0;
        }

        for (var i = 1; i < lines.Count; i++)
        {
            if (lines[i].Trim() is "---" or "...")
            {
                return i + 1;
            }
        }

        return 0;
    }

    private static int SkipHtmlComment(IReadOnlyList<string> lines, int start)
    {
        for (var i = start; i < lines.Count; i++)
        {
            if (lines[i].Contains("-->", StringComparison.Ordinal))
            {
                return i + 1;
            }
        }

        return lines.Count;
    }

    private static int SkipBlockquote(IReadOnlyList<string> lines, int start)
    {
        var i = start;
        while (i < lines.Count && lines[i].TrimStart().StartsWith('>', StringComparison.Ordinal))
        {
            i++;
        }

        return i;
    }

    private static VisionHook? ReadBlockquoteParagraph(IReadOnlyList<string> lines, int start)
    {
        var parts = new List<string>();
        var firstContentLine = -1;
        for (var i = start; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (!trimmed.StartsWith('>', StringComparison.Ordinal))
            {
                break;
            }

            var body = StripQuoteMarker(trimmed).Trim();
            if (body.Length == 0)
            {
                if (parts.Count > 0)
                {
                    break;
                }

                continue;
            }

            if (firstContentLine < 0)
            {
                firstContentLine = i + 1;
            }

            parts.Add(body);
        }

        var text = CollapseWhitespace(string.Join(' ', parts));
        return text.Length > 0 ? new(text, firstContentLine) : null;
    }

    private static VisionHook? ReadPlainParagraph(IReadOnlyList<string> lines, int start)
    {
        var parts = new List<string>();
        for (var i = start; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || IsSectionBoundaryOrNonProse(trimmed) || trimmed.StartsWith('>', StringComparison.Ordinal))
            {
                break;
            }

            parts.Add(trimmed);
        }

        var text = CollapseWhitespace(string.Join(' ', parts));
        return text.Length > 0 ? new(text, start + 1) : null;
    }

    private static bool IsSkippablePreamble(string trimmed) =>
        H1Heading().IsMatch(trimmed)
        || BadgeOrImageLine().IsMatch(trimmed)
        || HtmlPreambleLine().IsMatch(trimmed);

    private static bool IsSectionBoundaryOrNonProse(string trimmed) =>
        SubHeading().IsMatch(trimmed)
        || Fence().IsMatch(trimmed)
        || HorizontalRule().IsMatch(trimmed)
        || ListItem().IsMatch(trimmed)
        || trimmed.StartsWith('|', StringComparison.Ordinal);

    private static string StripQuoteMarker(string trimmed)
    {
        var after = trimmed[1..];
        return after.StartsWith(' ', StringComparison.Ordinal) ? after[1..] : after;
    }

    private static string CollapseWhitespace(string text) =>
        WhitespaceRun().Replace(text, " ").Trim();

    private static string? NormalizeRelativePath(string baseDir, string target)
    {
        var normalizedTarget = target.Replace('\\', '/');
        if (normalizedTarget.StartsWith('/', StringComparison.Ordinal))
        {
            return null;
        }

        var combined = string.IsNullOrEmpty(baseDir) ? normalizedTarget : $"{baseDir}/{normalizedTarget}";
        var stack = new List<string>();
        foreach (var segment in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (stack.Count == 0)
                {
                    return null;
                }

                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            stack.Add(segment);
        }

        return string.Join('/', stack);
    }

    [GeneratedRegex(@"^#\s+\S")]
    private static partial Regex H1Heading();

    [GeneratedRegex(@"^#{2,6}\s+")]
    private static partial Regex SubHeading();

    [GeneratedRegex(@"^(?:```|~~~)")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^(?:[-*_]\s*){3,}$")]
    private static partial Regex HorizontalRule();

    [GeneratedRegex(@"^(?:\d+\.|[-*+])\s+\S")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^\[!(?:NOTE|TIP|IMPORTANT|WARNING|CAUTION)\]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex AlertMarker();

    [GeneratedRegex(@"^(?:(?:\[!\[[^\]]*\]\([^)]+\)\]\([^)]+\)|!\[[^\]]*\]\([^)]+\))\s*)+$")]
    private static partial Regex BadgeOrImageLine();

    [GeneratedRegex(@"^</?(?:p|div|img|a|br|picture|source|h1)\b[^>]*>(?:.*</(?:p|div|a|picture|h1)>)?$", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlPreambleLine();

    [GeneratedRegex(@"\[[^\]]*\]\(([^)]+)\)")]
    private static partial Regex MdLink();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();
}
