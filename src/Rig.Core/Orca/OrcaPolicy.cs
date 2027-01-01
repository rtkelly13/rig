using System.Text.Json.Nodes;
using Rig.Core.Text;

namespace Rig.Core.Orca;

/// <summary>What <c>config/orca.json</c> declares for one repo. Fields left null are not checked.</summary>
/// <param name="Path">Where its clone is, written <c>~/code/&lt;group&gt;/&lt;name&gt;</c>; null for the estate root's.</param>
/// <param name="Setup">The setup script its <c>orca.yaml</c> should declare.</param>
/// <param name="Archive">The archive script its <c>orca.yaml</c> should declare.</param>
/// <param name="ExternalWorktreeVisibility"><c>show</c>, <c>hide</c> or <c>inherit</c>.</param>
/// <param name="BaseRef">The base ref for new worktrees.</param>
/// <param name="WorktreeBasePath">Orca's per-repo worktree location; <c>""</c> is the global workspace folder.</param>
/// <param name="Color">The hex badge colour.</param>
/// <param name="Icon">A lucide name from Orca's picker, <c>emoji:…</c>, or an image URL.</param>
public sealed record RepoPolicy(
    string? Path = null,
    string? Setup = null,
    string? Archive = null,
    string? ExternalWorktreeVisibility = null,
    string? BaseRef = null,
    string? WorktreeBasePath = null,
    string? Color = null,
    string? Icon = null);

/// <summary>Orca's experimental Agent sleep: stop idle agent terminals, resume them when opened.</summary>
/// <param name="Enabled">Whether it is on.</param>
/// <param name="IdleMinutes">The idle window; Orca accepts 1 minute to 24 hours.</param>
/// <param name="Platforms">The platforms it is checked on (<c>linux</c>, <c>macos</c>, <c>windows</c>), or null for all.</param>
public sealed record AgentSleepPolicy(bool Enabled, int IdleMinutes = AgentSleepPolicy.DefaultMinutes, IReadOnlyList<string>? Platforms = null)
{
    /// <summary>Orca's default idle window, used for a missing or out-of-range value.</summary>
    public const int DefaultMinutes = 30;

    /// <summary>The platform names <see cref="Platforms"/> may hold.</summary>
    public static readonly IReadOnlyCollection<string> PlatformNames = ["linux", "macos", "windows"];

    /// <summary>This machine's platform name.</summary>
    public static string CurrentPlatform =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    /// <summary>Whether the policy is checked on <paramref name="platform"/>.</summary>
    public bool AppliesOn(string platform) => Platforms is null || Platforms.Contains(platform, StringComparer.Ordinal);
}

/// <summary>
/// The permission mode Orca should launch each agent with. Agents not named take <see cref="Default"/>, or
/// <see cref="Fallback"/> when Orca offers them no such mode (only Claude, Claude agent teams and Codex have Auto).
/// </summary>
/// <param name="Default">The mode for agents <see cref="Agents"/> leaves out.</param>
/// <param name="Agents">Each named agent's mode.</param>
/// <param name="Fallback">The mode for unnamed agents <see cref="Default"/> has no flags for, or null to use the default anyway.</param>
public sealed record AgentPermissionsPolicy(string Default, IReadOnlyDictionary<string, string> Agents, string? Fallback = null)
{
    /// <summary>The mode <paramref name="agent"/> should launch in.</summary>
    public string Wanted(string agent) =>
        Agents.TryGetValue(agent, out var mode) ? mode
        : Fallback is { } fallback && !AgentPermissions.Offers(Default, agent) ? fallback
        : Default;
}

/// <summary>What <c>config/orca.json</c> declares. Agents and repos it leaves out are not checked.</summary>
/// <param name="AgentArgs">Each agent's custom launch arguments.</param>
/// <param name="AgentPermissions">Each agent's permission mode, or null to check none.</param>
/// <param name="WorkspaceDir">Where Orca creates worktrees (<c>~</c> expands).</param>
/// <param name="AgentSleep">Agent sleep, or null to leave it unchecked.</param>
/// <param name="Repos">Each repo's settings, by Orca display name.</param>
public sealed record OrcaPolicy(
    IReadOnlyDictionary<string, string> AgentArgs,
    AgentPermissionsPolicy? AgentPermissions,
    string? WorkspaceDir,
    AgentSleepPolicy? AgentSleep,
    IReadOnlyDictionary<string, RepoPolicy> Repos)
{
    /// <summary>The policy file's path under a rig checkout.</summary>
    public static readonly string RelativePath = System.IO.Path.Join("config", FileName);

    /// <summary>Agent sleep as checked on <paramref name="platform"/>: null when unset or not for that platform.</summary>
    public AgentSleepPolicy? AgentSleepOn(string platform) => AgentSleep is { } sleep && sleep.AppliesOn(platform) ? sleep : null;

    /// <summary>A policy that declares nothing.</summary>
    public static readonly OrcaPolicy Empty = new(new Dictionary<string, string>(), null, null, null, new Dictionary<string, RepoPolicy>());

    private static readonly string[] Visibilities = ["show", "hide", "inherit"];

    /// <summary>The policy file's name.</summary>
    public const string FileName = "orca.json";

    /// <summary>
    /// Reads the policy file at <paramref name="path"/>. When <paramref name="overlayPath"/> exists, each repo it
    /// declares replaces the one of that name; how agents launch is not a machine's to change, so it may declare nothing else.
    /// </summary>
    /// <exception cref="InvalidDataException">A file is malformed, or the overlay declares more than <c>repos</c>.</exception>
    public static OrcaPolicy Load(string path, string? overlayPath = null)
    {
        var policy = Parse(File.ReadAllText(path), path);
        return policy with { Repos = Layer(policy.Repos, OverlayRepos(overlayPath)) };
    }

    /// <summary>Decodes a policy document.</summary>
    /// <exception cref="InvalidDataException">It is malformed: not JSON, a field of the wrong type, or an unknown mode.</exception>
    public static OrcaPolicy Parse(string text, string source = "agent policy") => OrcaJson.Run(source, () => Decode(text, source));

    /// <summary>The repos the overlay's policy file at <paramref name="path"/> declares, none when there is no such file.</summary>
    /// <exception cref="InvalidDataException">The file is unreadable or malformed, or declares more than <c>repos</c>.</exception>
    public static IReadOnlyDictionary<string, RepoPolicy> OverlayRepos(string? path)
    {
        if (path is null || JsonFile.ReadIfPresent(path) is not { } text)
        {
            return Empty.Repos;
        }

        var stray = OrcaJson.Run(path, () => OrcaJson.Object(text, path)).Select(field => field.Key).FirstOrDefault(key => key is not ("repos" or "$schema"));
        return stray is null
            ? Parse(text, path).Repos
            : throw new InvalidDataException($"{path}: {JsonProblem.Child("$", stray)}: an overlay may only declare repos");
    }

    private static SortedDictionary<string, RepoPolicy> Layer(IReadOnlyDictionary<string, RepoPolicy> declared, IReadOnlyDictionary<string, RepoPolicy> overlay) =>
        new SortedDictionary<string, RepoPolicy>(
            declared.ExceptBy(overlay.Keys, repo => repo.Key, StringComparer.Ordinal).Concat(overlay).ToDictionary(StringComparer.Ordinal),
            StringComparer.Ordinal);

    private static OrcaPolicy Decode(string text, string source)
    {
        var root = OrcaJson.Object(text, source);
        var repos = new SortedDictionary<string, RepoPolicy>(StringComparer.Ordinal);
        var repoNodes = OrcaJson.Object(root, "repos") ?? [];
        foreach (var (name, _) in repoNodes)
        {
            repos[name] = Repo(OrcaJson.Object(repoNodes, name) ?? throw OrcaJson.Reject(JsonProblem.Expected(JsonProblem.Child(repoNodes.GetPath(), name), "an object", "null")));
        }

        return new(
            OrcaJson.StringMap(root, "agent_args") ?? [],
            OrcaJson.Object(root, "agent_permissions") is { } permissions ? Permissions(permissions) : null,
            OrcaJson.String(root, "workspace_dir"),
            OrcaJson.Object(root, "agent_sleep") is { } sleep ? Sleep(sleep) : null,
            repos);
    }

    private static RepoPolicy Repo(JsonObject repo) => new(
        OrcaJson.String(repo, "path"),
        OrcaJson.String(repo, "setup"),
        OrcaJson.String(repo, "archive"),
        OrcaJson.OneOf(repo, "external_worktree_visibility", Visibilities),
        OrcaJson.String(repo, "base_ref"),
        OrcaJson.String(repo, "worktree_base_path"),
        OrcaJson.String(repo, "color"),
        OrcaJson.String(repo, "icon"));

    private static AgentPermissionsPolicy Permissions(JsonObject permissions)
    {
        var agents = OrcaJson.StringMap(permissions, "agents") ?? [];
        foreach (var (agent, mode) in agents)
        {
            Mode($"agents.{agent}", mode);
        }

        return new(
            Mode("default", OrcaJson.String(permissions, "default") ?? "own"),
            agents,
            OrcaJson.String(permissions, "fallback") is { } fallback ? Mode("fallback", fallback) : null);
    }

    private static string Mode(string key, string mode) =>
        Orca.AgentPermissions.Modes.Contains(mode) ? mode : throw new InvalidDataException($"agent_permissions.{key}: \"{mode}\" is not a permission mode");

    private static AgentSleepPolicy Sleep(JsonObject sleep)
    {
        var enabled = OrcaJson.Bool(sleep, "enabled") ?? throw new InvalidDataException("agent_sleep.enabled: required");
        var minutes = OrcaJson.Integer(sleep, "idle_minutes") ?? AgentSleepPolicy.DefaultMinutes;
        if (minutes is < 1 or > 24 * 60)
        {
            throw new InvalidDataException("agent_sleep.idle_minutes: must be 1 to 1440");
        }

        List<string>? platforms = null;
        if (OrcaJson.Array(sleep, "platforms") is { } items)
        {
            platforms = [];
            foreach (var item in items)
            {
                var name = item?.GetValueKind() == System.Text.Json.JsonValueKind.String ? item.GetValue<string>() : null;
                platforms.Add(name is not null && AgentSleepPolicy.PlatformNames.Contains(name)
                    ? name
                    : throw new InvalidDataException($"agent_sleep.platforms: \"{item?.ToJsonString()}\" is not linux, macos or windows"));
            }
        }

        return new(enabled, (int)minutes, platforms);
    }
}
