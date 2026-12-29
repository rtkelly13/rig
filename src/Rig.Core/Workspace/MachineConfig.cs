using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Storage;
using Rig.Core.Text;

namespace Rig.Core.Workspace;

/// <summary>The GitHub App a machine mints factory installation tokens with.</summary>
/// <param name="AppId">The GitHub App's numeric id, the <c>iss</c> of its JWT.</param>
/// <param name="KeyPath">Where this machine keeps that app's private key. The key itself is never read here.</param>
public sealed record FactoryApp(string AppId, string KeyPath);

/// <summary>What this machine has said about itself.</summary>
/// <param name="Role">Personal, factory, or unset.</param>
/// <param name="App">The factory GitHub App, when one is configured. The key file is not opened.</param>
public sealed record MachineView(MachineRole Role, FactoryApp? App);

/// <summary>
/// Settings that differ between machines. Estate, desktop and the other tool blocks stay in
/// <c>~/.workspace/config.json</c>. What the machine is, and the factory app it mints with, are written in
/// <c>~/.rig/machine.json</c> (<see cref="MachineSchema"/>). A missing or malformed file, or a setting of the
/// wrong type, reads as unset.
/// </summary>
public static class MachineConfig
{
    /// <summary>The <c>schema</c> of <c>~/.rig/machine.json</c>. Any other schema is ignored, so a newer file is not misread.</summary>
    public const string MachineSchema = "rig.machine/1";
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

    /// <summary><c>role</c> in <paramref name="path"/>: <c>personal</c> or <c>factory</c>, compared ignoring case. Anything else is <see cref="MachineRole.Unset"/>.</summary>
    public static MachineRole Role(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return JsonFile.TryParse(path) is JsonObject root && Stated(root) is { } role ? role : MachineRole.Unset;
    }

    /// <summary><c>~/.rig/machine.json</c> under <paramref name="home"/>.</summary>
    public static string MachineFile(string home)
    {
        ArgumentNullException.ThrowIfNull(home);
        return Path.Join(home, ".rig", "machine.json");
    }

    /// <summary>
    /// <c>config.json</c> in <paramref name="workspaceHome"/>, or in <c>~/.workspace</c> under <paramref name="home"/>
    /// when <paramref name="workspaceHome"/> is null or empty. A <paramref name="workspaceHome"/> that starts with <c>~</c>
    /// is the rest of that path under <paramref name="home"/>.
    /// </summary>
    public static string WorkspaceFile(string? workspaceHome, string home)
    {
        ArgumentNullException.ThrowIfNull(home);
        var folder = string.IsNullOrEmpty(workspaceHome)
            ? Path.Join(home, ".workspace")
            : workspaceHome.StartsWith('~', StringComparison.Ordinal) ? Path.Join(home, workspaceHome[1..]) : workspaceHome;
        return Path.Join(folder, "config.json");
    }

    /// <summary>
    /// This machine's role and factory app. <see cref="MachineFile"/> is where they are written.
    /// A <c>role</c> stated there wins, including a word that is not personal or factory.
    /// When that file does not state one, <c>role</c> in <paramref name="workspaceConfig"/> applies.
    /// The app is the machine file's <c>factory</c> block, or <c>tools.factory</c> in the workspace file when the machine file has none.
    /// A missing <c>schema</c> is still read. A <c>schema</c> that is present and is not the text
    /// <see cref="MachineSchema"/> — another word, a blank, or a value that is not text — is skipped.
    /// </summary>
    public static MachineView Load(string home, string workspaceConfig)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(workspaceConfig);
        var machine = Accepted(MachineFile(home));
        var role = machine is not null && Stated(machine) is { } stated ? stated : Role(workspaceConfig);
        var app = (machine is null ? null : App(machine["factory"] as JsonObject, home)) ?? Factory(workspaceConfig, home);
        return new MachineView(role, app);
    }

    /// <summary>The config word for <paramref name="role"/>.</summary>
    public static string RoleName(MachineRole role) => role switch
    {
        MachineRole.Personal => "personal",
        MachineRole.Factory => "factory",
        _ => "unset",
    };

    /// <summary>
    /// <c>tools.factory</c> in <paramref name="path"/>: the GitHub App this machine mints installation tokens with.
    /// Null unless both <c>app_id</c> (digits) and <c>key_path</c> are text. A <c>~</c> in the key path is
    /// <paramref name="home"/>; a relative path sits under home. The key file is not opened.
    /// </summary>
    public static FactoryApp? Factory(string path, string home)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(home);
        return JsonFile.TryParse(path) is JsonObject root
            && root["tools"] is JsonObject tools
            && tools["factory"] is JsonObject factory
                ? App(factory, home)
                : null;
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

    // The machine file when it can be read as this schema. A missing file or malformed JSON is not a statement.
    // An absent schema is still this file. A present schema that is not the text rig.machine/1 is not, so a number or a blank cannot select a role.
    private static JsonObject? Accepted(string path)
    {
        if (JsonFile.TryParse(path) is not JsonObject root)
        {
            return null;
        }

        if (!root.ContainsKey("schema"))
        {
            return root;
        }

        return Text(root, "schema") is { } schema && schema.Equals(MachineSchema, StringComparison.Ordinal) ? root : null;
    }

    // Null when role is absent. Unset when the word is present and is neither personal nor factory.
    private static MachineRole? Stated(JsonObject root)
    {
        if (Text(root, "role") is not { } role)
        {
            return null;
        }

        if (role.Equals("personal", StringComparison.OrdinalIgnoreCase))
        {
            return MachineRole.Personal;
        }

        return role.Equals("factory", StringComparison.OrdinalIgnoreCase) ? MachineRole.Factory : MachineRole.Unset;
    }

    private static FactoryApp? App(JsonObject? factory, string home)
    {
        if (factory is null
            || Text(factory, "app_id") is not { } appId
            || !appId.All(char.IsAsciiDigit)
            || Text(factory, "key_path") is not { } keyPath)
        {
            return null;
        }

        var expanded = ExpandHome(keyPath, home);
        return new FactoryApp(appId, Path.IsPathRooted(expanded) ? expanded : Path.Join(home, expanded));
    }

    private static string? Text(JsonObject obj, string key) =>
        obj[key] is JsonValue value
        && value.GetValueKind() == JsonValueKind.String
        && value.GetValue<string>().Trim() is { Length: > 0 } text
            ? text
            : null;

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
