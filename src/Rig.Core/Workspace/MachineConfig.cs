using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Text;

namespace Rig.Core.Workspace;

/// <summary>The GitHub App a machine mints factory installation tokens with.</summary>
/// <param name="AppId">The GitHub App's numeric id, the <c>iss</c> of its JWT.</param>
/// <param name="KeyPath">Where this machine keeps that app's private key. The key itself is never read here.</param>
public sealed record FactoryApp(string AppId, string KeyPath);

/// <summary>
/// This machine's <c>~/.workspace/config.json</c>: settings that differ between machines. A missing or malformed
/// file, or a setting of the wrong type, reads as unset.
/// </summary>
public static class MachineConfig
{
    /// <summary>
    /// <c>tools.estate.skip_repos</c> in <paramref name="path"/>: the managed-project names this machine never clones or
    /// registers, while other machines still get them. Blank names are dropped.
    /// </summary>
    public static IReadOnlySet<string> SkipRepos(string path) => new HashSet<string>(EstateNames(path, "skip_repos"), StringComparer.Ordinal);

    /// <summary>
    /// <c>tools.estate.work_dirs</c> in <paramref name="path"/>: this machine's work folders. A name resolves under
    /// <paramref name="codeRoot"/>; an absolute path, or one starting <c>~</c>, stands as written.
    /// </summary>
    /// <param name="path">The machine config file.</param>
    /// <param name="codeRoot">The code root a bare name sits in.</param>
    /// <param name="home">What a leading <c>~</c> stands for.</param>
    public static IReadOnlyList<string> WorkDirs(string path, string codeRoot, string home) =>
        [.. EstateNames(path, "work_dirs").Select(entry => Path.Combine(codeRoot, ExpandHome(entry, home)))];

    /// <summary>
    /// <c>tools.estate.workspace_repo</c> in <paramref name="path"/>: this machine's work workspace checkout, resolved as a
    /// work folder is; null when it is unset, blank or not text.
    /// </summary>
    /// <param name="path">The machine config file.</param>
    /// <param name="codeRoot">The code root a bare name sits in.</param>
    /// <param name="home">What a leading <c>~</c> stands for.</param>
    public static string? WorkspaceRepo(string path, string codeRoot, string home) =>
        (JsonFile.TryParse(path) as JsonObject)?["tools"] is JsonObject tools
        && tools["estate"] is JsonObject estate
        && estate["workspace_repo"] is JsonValue value
        && value.GetValueKind() == JsonValueKind.String
        && value.GetValue<string>().Trim() is { Length: > 0 } configured
            ? Path.Combine(codeRoot, ExpandHome(configured, home))
            : null;

    /// <summary>
    /// <c>tools.factory</c> in <paramref name="path"/>: the GitHub App this machine mints installation tokens with.
    /// Null unless both <c>app_id</c> (digits) and <c>key_path</c> are text. A <c>~</c> in the key path is
    /// <paramref name="home"/>; a relative path sits under home. The key file is not opened.
    /// </summary>
    public static FactoryApp? Factory(string path, string home)
    {
        if (JsonFile.TryParse(path) is not JsonObject root
            || root["tools"] is not JsonObject tools
            || tools["factory"] is not JsonObject factory
            || Text(factory, "app_id") is not { } appId
            || !appId.All(char.IsAsciiDigit)
            || Text(factory, "key_path") is not { } keyPath)
        {
            return null;
        }

        var expanded = ExpandHome(keyPath, home);
        return new FactoryApp(appId, Path.IsPathRooted(expanded) ? expanded : Path.Join(home, expanded));
    }

    /// <summary>
    /// <c>tools.desktop.aliases</c> in <paramref name="path"/>: this machine's desktop plan aliases, applied over the
    /// plan's own. Names are trimmed and blank ones dropped; empty when any value is not text.
    /// </summary>
    public static IReadOnlyDictionary<string, string> DesktopAliases(string path)
    {
        var aliases = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        if (JsonFile.TryParse(path) is JsonObject root
            && root["tools"] is JsonObject tools
            && tools["desktop"] is JsonObject desktop
            && desktop["aliases"] is JsonObject map
            && map.All(item => item.Value?.GetValueKind() == JsonValueKind.String))
        {
            foreach (var (name, value) in map)
            {
                if (name.Trim() is { Length: > 0 } trimmed)
                {
                    aliases[trimmed] = value!.GetValue<string>();
                }
            }
        }

        return aliases;
    }

    private static string? Text(JsonObject obj, string key) =>
        obj[key] is JsonValue value
        && value.GetValueKind() == JsonValueKind.String
        && value.GetValue<string>().Trim() is { Length: > 0 } text
            ? text
            : null;

    private static string ExpandHome(string entry, string home) =>
        entry == "~" ? home
        : entry.StartsWith("~/", StringComparison.Ordinal) || entry.StartsWith("~\\", StringComparison.Ordinal) ? Path.Join(home, entry[2..])
        : entry;

    // A string list under tools.estate, trimmed with blanks dropped; empty when the file, the key or any item is not as expected.
    private static IEnumerable<string> EstateNames(string path, string key)
    {
        return (JsonFile.TryParse(path) as JsonObject)?["tools"] is JsonObject tools
            && tools["estate"] is JsonObject estate
            && estate[key] is JsonArray list
            && list.All(item => item?.GetValueKind() == JsonValueKind.String)
                ? [.. list.Select(item => item!.GetValue<string>().Trim()).Where(name => name.Length > 0)]
                : [];
    }
}
