using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Text;

namespace Rig.Core.Workspace;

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

    /// <summary>
    /// <c>tools.gate.build_slots</c> in <paramref name="path"/>: how many agent builds and test runs this machine runs at
    /// once, since an 8 GB laptop and a 64 GB desktop differ; null when unset, or when it is not a whole number of at least 1.
    /// </summary>
    public static int? BuildSlots(string path) =>
        (JsonFile.TryParse(path) as JsonObject)?["tools"] is JsonObject tools
        && tools["gate"] is JsonObject gate
        && gate["build_slots"] is JsonValue value
        && value.TryGetValue<int>(out var slots)
        && slots >= 1
            ? slots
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
