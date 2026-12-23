using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Rig.Core.Markup;
using Rig.Core.Roots;
using Rig.Core.Text;

namespace Rig.Core.Skills;

/// <summary>One configured skill library root and whether it currently exists on disk.</summary>
/// <param name="Name">The root's display label, used as each discovered skill's <c>source</c>.</param>
/// <param name="Path">The folder path, rendered with forward slashes.</param>
/// <param name="Exists">Whether the folder exists on disk.</param>
public sealed record SkillLibraryRoot(string Name, string Path, bool Exists);

/// <summary>Compact metadata for one skill in the library, returned by <c>list_skills</c>.</summary>
/// <param name="Name">The skill's declared name (or folder name when undeclared).</param>
/// <param name="Description">The skill's one-line description.</param>
/// <param name="Source">The configured root label that supplied this skill.</param>
/// <param name="Tags">Optional tags declared in frontmatter.</param>
/// <param name="ReferenceCount">How many companion reference files live beside <c>SKILL.md</c>.</param>
public sealed record SkillSummary(
    string Name,
    string Description,
    string Source,
    IReadOnlyList<string> Tags,
    int ReferenceCount);

/// <summary>The result of listing skills across configured library roots.</summary>
/// <param name="Roots">Every configured root and whether it exists.</param>
/// <param name="Skills">Discovered skills, ordered by name.</param>
public sealed record SkillListResult(
    IReadOnlyList<SkillLibraryRoot> Roots,
    IReadOnlyList<SkillSummary> Skills);

/// <summary>One ranked match returned by <c>search_skills</c>.</summary>
/// <param name="Name">The matching skill's name.</param>
/// <param name="Description">The skill's description.</param>
/// <param name="Source">The configured root label that supplied this skill.</param>
/// <param name="Tags">Optional tags declared in frontmatter.</param>
/// <param name="MatchedIn">Which fields matched: <c>name</c>, <c>tags</c>, <c>description</c>, or <c>body</c>.</param>
/// <param name="Snippet">A short excerpt around the first body match, or null when only metadata matched.</param>
public sealed record SkillSearchMatch(
    string Name,
    string Description,
    string Source,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> MatchedIn,
    string? Snippet);

/// <summary>The result of searching skills across configured library roots.</summary>
/// <param name="Query">The normalized search query.</param>
/// <param name="TotalMatches">Total number of skills that matched before <c>limit</c>.</param>
/// <param name="Matches">Top ranked matches, up to the requested limit.</param>
public sealed record SkillSearchResult(
    string Query,
    int TotalMatches,
    IReadOnlyList<SkillSearchMatch> Matches);

/// <summary>A skill's <c>SKILL.md</c> content and the relative paths of its companion reference files.</summary>
/// <param name="Name">The skill's name.</param>
/// <param name="Description">The skill's description.</param>
/// <param name="Source">The configured root label that supplied this skill.</param>
/// <param name="Path">The resolved path to <c>SKILL.md</c>, rendered with forward slashes.</param>
/// <param name="Tags">Optional tags declared in frontmatter.</param>
/// <param name="Content">The full UTF-8 content of <c>SKILL.md</c> with LF line endings.</param>
/// <param name="References">Relative forward-slash paths of companion files inside the skill's folder.</param>
public sealed record SkillDocument(
    string Name,
    string Description,
    string Source,
    string Path,
    IReadOnlyList<string> Tags,
    string Content,
    IReadOnlyList<string> References);

/// <summary>One companion reference file read from inside a skill's folder.</summary>
/// <param name="Name">The owning skill's name.</param>
/// <param name="Source">The configured root label that supplied this skill.</param>
/// <param name="Reference">The normalized relative path inside the skill's folder.</param>
/// <param name="Path">The resolved file path, rendered with forward slashes.</param>
/// <param name="Content">The UTF-8 text content with LF line endings.</param>
public sealed record SkillReferenceDocument(
    string Name,
    string Source,
    string Reference,
    string Path,
    string Content);

/// <summary>
/// Resolves which folders the native skill-discovery library scans: explicit CLI/settings overrides first, then
/// <see cref="EnvironmentVariable"/>, then the vault's <c>.agents/skills</c> library under the personal code root.
/// </summary>
public static class SkillLibraryRoots
{
    /// <summary>Environment variable overriding skill library folders (separated by <see cref="Path.PathSeparator"/>).</summary>
    public const string EnvironmentVariable = "RIG_SKILLS_DIRS";

    /// <summary>The default vault skill library folder under <paramref name="personal"/>.</summary>
    public static string DefaultVaultSkillsDir(string personal)
    {
        ArgumentNullException.ThrowIfNull(personal);
        return Path.Join(personal, "obsidian-vault", ".agents", "skills");
    }

    /// <summary>
    /// Resolves the ordered list of folders to scan: non-empty <paramref name="configured"/> paths win, else
    /// <see cref="EnvironmentVariable"/> split on <see cref="Path.PathSeparator"/>, else
    /// <see cref="DefaultVaultSkillsDir"/>. Leading <c>~</c> expands against <paramref name="home"/> and duplicates
    /// are dropped while preserving order.
    /// </summary>
    public static IReadOnlyList<string> Resolve(
        IReadOnlyList<string>? configured,
        Func<string, string?> environment,
        string home,
        string personal)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(personal);

        var explicitPaths = Clean(configured, home);
        if (explicitPaths.Count > 0)
        {
            return explicitPaths;
        }

        var fromEnv = environment(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            var envPaths = Clean(fromEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries), home);
            if (envPaths.Count > 0)
            {
                return envPaths;
            }
        }

        return [DefaultVaultSkillsDir(personal)];
    }

    /// <summary>Expands a leading <c>~</c> to <paramref name="home"/>.</summary>
    public static string ExpandHome(string path, string home)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(home);
        if (path == "~")
        {
            return home;
        }

        return path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal)
            ? Path.Combine(home, path[2..])
            : path;
    }

    /// <summary>Assigns each folder a short unique label, using the repo name for <c>&lt;repo&gt;/.agents/skills</c>.</summary>
    public static IReadOnlyList<SkillSource> Label(IReadOnlyList<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<SkillSource>(folders.Count);
        foreach (var folder in folders)
        {
            var baseLabel = DeriveLabel(folder);
            var label = baseLabel;
            if (used.TryGetValue(baseLabel, out var count))
            {
                count++;
                used[baseLabel] = count;
                label = string.Create(CultureInfo.InvariantCulture, $"{baseLabel}-{count}");
            }
            else
            {
                used[baseLabel] = 1;
            }

            sources.Add(new SkillSource(label, folder));
        }

        return sources;
    }

    private static List<string> Clean(IReadOnlyList<string>? raw, string home)
    {
        var result = new List<string>();
        if (raw is null)
        {
            return result;
        }

        var seen = new HashSet<string>(PathResolution.Comparer);
        foreach (var item in raw)
        {
            var trimmed = item?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            var expanded = Path.TrimEndingDirectorySeparator(ExpandHome(trimmed, home));
            var key = Path.GetFullPath(expanded);
            if (seen.Add(key))
            {
                result.Add(expanded);
            }
        }

        return result;
    }

    private static string DeriveLabel(string folder)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var name = Path.GetFileName(trimmed);
        var parent = Path.GetDirectoryName(trimmed);
        if (string.Equals(name, "skills", StringComparison.OrdinalIgnoreCase)
            && parent is not null
            && string.Equals(Path.GetFileName(parent), ".agents", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(parent) is { } repo
            && Path.GetFileName(repo) is { Length: > 0 } repoName)
        {
            return repoName;
        }

        return string.IsNullOrEmpty(name) ? "skills" : name;
    }
}

/// <summary>
/// Native .NET skill-discovery service over one or more configurable folders. Discovers <c>SKILL.md</c> documents and
/// their companion reference files directly from disk on demand — zero background watchers, zero Node processes, and
/// zero resident cache overhead.
/// </summary>
public sealed partial class SkillLibrary
{
    /// <summary>Default maximum results returned by <see cref="Search"/>.</summary>
    public const int DefaultSearchLimit = 20;

    /// <summary>Upper bound on <see cref="Search"/> result counts.</summary>
    public const int MaxSearchLimit = 100;

    /// <summary>Maximum size in bytes of a <c>SKILL.md</c> or reference file that <see cref="Read"/> will load.</summary>
    public const long MaxFileBytes = 1024 * 1024;

    private const int SnippetLength = 160;

    private static readonly UTF8Encoding Utf8Lossy = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private readonly IReadOnlyList<SkillSource> _sources;
    private readonly bool _windows;

    /// <summary>Builds a skill library over the given priority-ordered <paramref name="sources"/>.</summary>
    public SkillLibrary(IReadOnlyList<SkillSource> sources, bool windows = false)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _sources = sources;
        _windows = windows;
    }

    /// <summary>The configured sources in priority order.</summary>
    public IReadOnlyList<SkillSource> Sources => _sources;

    /// <summary>Builds a skill library from an ordered list of folder paths.</summary>
    public static SkillLibrary FromFolders(IReadOnlyList<string> folders, bool windows = false) =>
        new(SkillLibraryRoots.Label(folders), windows);

    /// <summary>Lists discovered skills across configured roots, optionally filtered to one <paramref name="source"/> label.</summary>
    public SkillListResult List(string? source = null)
    {
        var filter = string.IsNullOrWhiteSpace(source) ? null : source.Trim();
        var roots = BuildRootViews();
        var skills = DiscoverAll()
            .Where(entry => filter is null || string.Equals(entry.Source, filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.Name, StringComparer.Ordinal)
            .Select(entry => new SkillSummary(entry.Name, entry.Description, entry.Source, entry.Tags, entry.References.Count))
            .ToList();
        return new SkillListResult(roots, skills);
    }

    /// <summary>Searches skills by space-separated keywords across name, tags, description, and body text.</summary>
    /// <exception cref="ArgumentException"><paramref name="query"/> is empty or whitespace.</exception>
    public SkillSearchResult Search(string query, int limit = DefaultSearchLimit)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("Search query must not be empty; use list_skills to list all skills.", nameof(query));
        }

        var normalized = CollapseWhitespace(query);
        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var capped = Math.Clamp(limit, 1, MaxSearchLimit);
        var scored = new List<(int Score, SkillSearchMatch Match)>();

        foreach (var entry in DiscoverAll())
        {
            var score = Score(entry, normalized, tokens, out var matchedIn, out var snippet);
            if (score > 0)
            {
                scored.Add((score, new SkillSearchMatch(entry.Name, entry.Description, entry.Source, entry.Tags, matchedIn, snippet)));
            }
        }

        var ordered = scored
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Match.Name, StringComparer.Ordinal)
            .Select(item => item.Match)
            .ToList();

        return new SkillSearchResult(normalized, ordered.Count, [.. ordered.Take(capped)]);
    }

    /// <summary>Reads a skill's <c>SKILL.md</c> and lists its companion reference files.</summary>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or not a plain skill name.</exception>
    /// <exception cref="KeyNotFoundException">No discovered skill has that name.</exception>
    /// <exception cref="InvalidOperationException">The skill file exceeds <see cref="MaxFileBytes"/> or is binary.</exception>
    public SkillDocument Read(string name)
    {
        var entry = FindSkill(name);
        var content = ReadSafeText(entry.SkillMdPath);
        return new SkillDocument(
            entry.Name,
            entry.Description,
            entry.Source,
            ForwardSlashes(entry.SkillMdPath),
            entry.Tags,
            content,
            entry.References);
    }

    /// <summary>Reads one companion reference file inside a skill's folder, refusing traversal or symlink escapes.</summary>
    /// <exception cref="ArgumentException"><paramref name="name"/> or <paramref name="reference"/> is invalid or escapes the skill folder.</exception>
    /// <exception cref="KeyNotFoundException">The skill or reference file does not exist.</exception>
    /// <exception cref="InvalidOperationException">The reference file exceeds <see cref="MaxFileBytes"/> or is binary.</exception>
    public SkillReferenceDocument ReadReference(string name, string reference)
    {
        var entry = FindSkill(name);
        var normalized = NormalizeReferencePath(reference);
        var candidate = Path.GetFullPath(Path.Join(entry.Folder, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(candidate))
        {
            throw new KeyNotFoundException($"No reference '{normalized}' in skill '{entry.Name}'.");
        }

        if (DirectoryLinks.IsLink(candidate))
        {
            throw new ArgumentException($"Reference path '{reference}' is a symbolic link and cannot be read.", nameof(reference));
        }

        var canonicalFolder = PathResolution.Resolve(entry.Folder);
        var resolvedFile = PathResolution.Resolve(candidate);
        if (!PathResolution.IsUnder(resolvedFile, canonicalFolder) || PathResolution.Same(resolvedFile, canonicalFolder))
        {
            throw new ArgumentException($"Reference path '{reference}' escapes the skill folder.", nameof(reference));
        }

        var content = ReadSafeText(resolvedFile);
        return new SkillReferenceDocument(entry.Name, entry.Source, normalized, ForwardSlashes(resolvedFile), content);
    }

    private List<SkillLibraryRoot> BuildRootViews() =>
    [
        .. _sources.Select(s => new SkillLibraryRoot(s.Name, ForwardSlashes(Path.GetFullPath(s.Path)), Directory.Exists(s.Path))),
    ];

    private DiscoveredSkill FindSkill(string name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (!SkillCatalog.IsPlainName(trimmed))
        {
            throw new ArgumentException($"Invalid skill name '{name}'.", nameof(name));
        }

        var all = DiscoverAll();
        return all.FirstOrDefault(s => string.Equals(s.Name, trimmed, StringComparison.Ordinal))
            ?? all.FirstOrDefault(s => string.Equals(s.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"No skill named '{trimmed}'.");
    }

    private List<DiscoveredSkill> DiscoverAll()
    {
        var results = new List<DiscoveredSkill>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenFiles = new HashSet<string>(PathResolution.Comparer);

        foreach (var source in _sources)
        {
            if (!Directory.Exists(source.Path))
            {
                continue;
            }

            foreach (var skillMd in FindSkillFiles(source.Path))
            {
                var resolvedFile = PathResolution.Resolve(skillMd);
                if (!seenFiles.Add(resolvedFile))
                {
                    continue;
                }

                var folder = Path.GetDirectoryName(resolvedFile)!;
                var parsed = ParseSkillFile(resolvedFile, folder);
                if (!SkillCatalog.IsPlainName(parsed.Name) || !seenNames.Add(parsed.Name))
                {
                    continue;
                }

                var references = FindReferences(folder);
                results.Add(new DiscoveredSkill(
                    parsed.Name,
                    parsed.Description,
                    source.Name,
                    folder,
                    resolvedFile,
                    parsed.Tags,
                    parsed.Body,
                    references));
            }
        }

        return results;
    }

    // Walks the configured root, plus the conventional <root>/.agents/skills directory when the caller passed a repo root.
    private List<string> FindSkillFiles(string root)
    {
        var found = new List<string>(SkillCatalog.Find(root, _windows));
        var agentSkills = Path.Join(root, ".agents", "skills");
        if (Directory.Exists(agentSkills) && !DirectoryLinks.IsLink(Path.Join(root, ".agents")) && !DirectoryLinks.IsLink(agentSkills))
        {
            foreach (var extra in SkillCatalog.Find(agentSkills, _windows))
            {
                found.Add(extra);
            }
        }

        return found;
    }

    private List<string> FindReferences(string skillFolder)
    {
        var references = new List<string>();
        WalkReferences(skillFolder, skillFolder, references);
        references.Sort(StringComparer.Ordinal);
        return references;
    }

    private void WalkReferences(string skillRoot, string current, List<string> references)
    {
        var comparison = _windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var entry in Directory.EnumerateFileSystemEntries(current))
        {
            var entryName = Path.GetFileName(entry);
            if (entryName.StartsWith('.', StringComparison.Ordinal)
                || SkillCatalog.Ignored.Contains(entryName)
                || DirectoryLinks.IsLink(entry))
            {
                continue;
            }

            if (Directory.Exists(entry))
            {
                // Do not claim files belonging to a nested skill as references of the outer skill.
                if (HasSkillMd(entry, comparison))
                {
                    continue;
                }

                WalkReferences(skillRoot, entry, references);
            }
            else if (File.Exists(entry))
            {
                if (current == skillRoot && entryName.Equals("SKILL.md", comparison))
                {
                    continue;
                }

                references.Add(ForwardSlashes(Path.GetRelativePath(skillRoot, entry)));
            }
        }
    }

    private static bool HasSkillMd(string folder, StringComparison comparison) =>
        Directory.EnumerateFiles(folder).Any(file => Path.GetFileName(file).Equals("SKILL.md", comparison));

    private static string NormalizeReferencePath(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            throw new ArgumentException("Reference path must not be empty.", nameof(reference));
        }

        var normalized = reference.Trim().Replace('\\', '/');
        if (normalized.StartsWith('/', StringComparison.Ordinal) || Path.IsPathRooted(normalized) || normalized.Contains(':', StringComparison.Ordinal))
        {
            throw new ArgumentException($"Invalid reference path '{reference}': must be a relative path inside the skill folder.", nameof(reference));
        }

        var segments = normalized.Split('/');
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment)
                || segment is "." or ".."
                || segment.StartsWith('.', StringComparison.Ordinal)
                || SkillCatalog.Ignored.Contains(segment))
            {
                throw new ArgumentException($"Invalid reference path '{reference}'.", nameof(reference));
            }
        }

        return string.Join('/', segments);
    }

    private static string ReadSafeText(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes)
        {
            throw new InvalidOperationException($"File '{Path.GetFileName(path)}' exceeds the {MaxFileBytes.ToString(CultureInfo.InvariantCulture)}-byte read limit.");
        }

        var bytes = File.ReadAllBytes(path);
        if (bytes.AsSpan().IndexOf((byte)0) >= 0)
        {
            throw new InvalidOperationException($"File '{Path.GetFileName(path)}' appears to be binary and cannot be read as text.");
        }

        return Utf8Lossy.GetString(bytes).ReplaceLineEndings("\n");
    }

    private static ParsedSkill ParseSkillFile(string skillMdPath, string folder)
    {
        var fallbackName = Path.GetFileName(folder);
        string text;
        try
        {
            var info = new FileInfo(skillMdPath);
            if (info.Length > MaxFileBytes)
            {
                return new ParsedSkill(fallbackName, string.Empty, [], string.Empty);
            }

            text = Utf8Lossy.GetString(File.ReadAllBytes(skillMdPath)).ReplaceLineEndings("\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new ParsedSkill(fallbackName, string.Empty, [], string.Empty);
        }

        var (yaml, body) = SplitFrontmatter(text);
        if (yaml is null)
        {
            return new ParsedSkill(fallbackName, string.Empty, [], body);
        }

        try
        {
            if (VaultYaml.Load(yaml) is not YamlMap fields)
            {
                return new ParsedSkill(fallbackName, string.Empty, [], body);
            }

            var rawName = ScalarField(fields, "name");
            var name = !string.IsNullOrWhiteSpace(rawName)
                ? UnicodeText.Strip(UnicodeText.Strip(rawName), "'\"")
                : fallbackName;
            var rawDesc = ScalarField(fields, "description");
            var description = !string.IsNullOrWhiteSpace(rawDesc) ? CollapseWhitespace(rawDesc) : string.Empty;
            var tags = ReadTags(fields);
            return new ParsedSkill(name, description, tags, body);
        }
        catch (VaultYamlException)
        {
            return new ParsedSkill(fallbackName, string.Empty, [], body);
        }
    }

    private static (string? Yaml, string Body) SplitFrontmatter(string text)
    {
        var trimmed = text.TrimStart('\uFEFF');
        var first = FrontmatterRule().Match(trimmed);
        if (!first.Success || first.Index != 0)
        {
            return (null, trimmed);
        }

        var second = first.NextMatch();
        if (!second.Success)
        {
            return (null, trimmed);
        }

        var yaml = trimmed[(first.Index + first.Length)..second.Index];
        var body = trimmed[(second.Index + second.Length)..].TrimStart('\n');
        return (yaml, body);
    }

    private static string? ScalarField(YamlMap fields, string key) =>
        fields.Entries.FirstOrDefault(e => e.Key is YamlString { Text: var k } && k == key).Value switch
        {
            YamlString { Text: var text } => text,
            YamlScalar { Rendered: var text } => text,
            _ => null,
        };

    private static List<string> ReadTags(YamlMap fields)
    {
        var value = fields.Entries.FirstOrDefault(e => e.Key is YamlString { Text: var k } && k == "tags").Value;
        IEnumerable<string> raw = value switch
        {
            YamlList list => list.Items.Select(item => item switch
            {
                YamlString { Text: var text } => text,
                YamlScalar { Rendered: var text } => text,
                _ => string.Empty,
            }),
            YamlString { Text: var text } => text.Split(',', StringSplitOptions.RemoveEmptyEntries),
            _ => [],
        };

        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in raw)
        {
            var tag = item.Trim();
            if (tag.Length > 0 && seen.Add(tag))
            {
                tags.Add(tag);
            }
        }

        return tags;
    }

    private static int Score(
        DiscoveredSkill skill,
        string normalizedQuery,
        string[] tokens,
        out IReadOnlyList<string> matchedIn,
        out string? snippet)
    {
        var score = 0;
        var fields = new List<string>(4);
        var nameMatched = false;
        var tagsMatched = false;
        var descMatched = false;
        var bodyMatched = false;

        if (skill.Name.Equals(normalizedQuery, StringComparison.OrdinalIgnoreCase))
        {
            score += 100;
            nameMatched = true;
        }
        else if (skill.Name.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))
        {
            score += 50;
            nameMatched = true;
        }

        var matchedTokens = 0;
        foreach (var token in tokens)
        {
            var tokenHit = false;
            if (skill.Name.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                score += 20;
                nameMatched = true;
                tokenHit = true;
            }

            if (skill.Tags.Any(tag => tag.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                score += 15;
                tagsMatched = true;
                tokenHit = true;
            }

            if (skill.Description.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                score += 10;
                descMatched = true;
                tokenHit = true;
            }

            if (skill.Body.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                score += 3;
                bodyMatched = true;
                tokenHit = true;
            }

            if (tokenHit)
            {
                matchedTokens++;
            }
        }

        if (score > 0 && matchedTokens == tokens.Length)
        {
            score += 30;
        }

        if (nameMatched)
        {
            fields.Add("name");
        }

        if (tagsMatched)
        {
            fields.Add("tags");
        }

        if (descMatched)
        {
            fields.Add("description");
        }

        if (bodyMatched)
        {
            fields.Add("body");
        }

        matchedIn = fields;
        snippet = bodyMatched ? ExtractSnippet(skill.Body, tokens) : null;
        return score;
    }

    private static string? ExtractSnippet(string body, string[] tokens)
    {
        foreach (var line in body.Split('\n'))
        {
            var trimmed = CollapseWhitespace(line);
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (tokens.Any(token => trimmed.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                return trimmed.Length <= SnippetLength ? trimmed : trimmed[..(SnippetLength - 1)].TrimEnd() + "…";
            }
        }

        return null;
    }

    private static string CollapseWhitespace(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in text)
        {
            if (!UnicodeText.IsSpace(c))
            {
                _ = word.Append(c);
            }
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                _ = word.Clear();
            }
        }

        if (word.Length > 0)
        {
            words.Add(word.ToString());
        }

        return string.Join(' ', words);
    }

    private static string ForwardSlashes(string path) => path.Replace('\\', '/');

    [GeneratedRegex(@"^-{3,}[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex FrontmatterRule();

    private sealed record ParsedSkill(string Name, string Description, IReadOnlyList<string> Tags, string Body);

    private sealed record DiscoveredSkill(
        string Name,
        string Description,
        string Source,
        string Folder,
        string SkillMdPath,
        IReadOnlyList<string> Tags,
        string Body,
        IReadOnlyList<string> References);
}
