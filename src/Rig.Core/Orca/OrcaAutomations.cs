using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Rig.Core.Markup;
using Rig.Core.Storage;

namespace Rig.Core.Orca;

/// <summary>One source-controlled Orca automation declared in <c>config/automations/*.md</c>.</summary>
/// <param name="SourcePath">The Markdown file this definition was loaded from.</param>
/// <param name="Name">Unique automation name; the reconciliation key matched against Orca's <c>automation.name</c>.</param>
/// <param name="Enabled">Whether the automation is enabled.</param>
/// <param name="Role">Target machine role: <c>personal</c>, <c>factory</c>, or <c>any</c>.</param>
/// <param name="Os">Target operating systems (<c>macos</c>, <c>linux</c>, <c>windows</c>); empty means every OS.</param>
/// <param name="Provider">Orca agent provider identifier (e.g. <c>antigravity</c>, <c>claude</c>, <c>codex</c>).</param>
/// <param name="Schedule">5-field cron expression or RRULE matching Orca's <c>rrule</c> field.</param>
/// <param name="Timezone">IANA timezone name.</param>
/// <param name="Repo">Relative repository path under this machine's code root (e.g. <c>personal/rig</c>).</param>
/// <param name="WorkspaceMode">Workspace mode: <c>existing</c> or <c>new-per-run</c>.</param>
/// <param name="Setup">Optional setup policy (<c>skip</c>, <c>run</c>, or <c>inherit</c>); only valid with <c>new-per-run</c>.</param>
/// <param name="Precheck">Optional shell command run before launching the automation.</param>
/// <param name="PrecheckTimeout">Optional positive timeout in seconds for <paramref name="Precheck"/>.</param>
/// <param name="MissedRunGraceMinutes">Optional positive missed-run grace window in minutes.</param>
/// <param name="ReuseSession">Whether to reuse an existing live session.</param>
/// <param name="Prompt">Trimmed prompt text with LF line endings.</param>
public sealed record OrcaAutomationSpec(
    string SourcePath,
    string Name,
    bool Enabled,
    string Role,
    IReadOnlyList<string> Os,
    string Provider,
    string Schedule,
    string Timezone,
    string Repo,
    string WorkspaceMode,
    string? Setup,
    string? Precheck,
    int? PrecheckTimeout,
    int? MissedRunGraceMinutes,
    bool ReuseSession,
    string Prompt)
{
    /// <summary>Whether this automation targets <paramref name="currentOs"/>.</summary>
    public bool MatchesOs(string currentOs)
    {
        ArgumentNullException.ThrowIfNull(currentOs);
        return Os.Count == 0 || Os.Contains(currentOs, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether this automation targets <paramref name="machineRole"/>.</summary>
    public bool MatchesRole(MachineRole machineRole) => Role switch
    {
        "any" => true,
        "personal" => machineRole == MachineRole.Personal,
        "factory" => machineRole == MachineRole.Factory,
        _ => false,
    };

    /// <summary>Whether this automation targets both <paramref name="machineRole"/> and <paramref name="currentOs"/>.</summary>
    public bool Matches(MachineRole machineRole, string currentOs) => MatchesRole(machineRole) && MatchesOs(currentOs);
}

/// <summary>One live Orca automation as returned by <c>orca automations list --json</c>.</summary>
/// <param name="Id">Orca's automation identifier.</param>
/// <param name="Name">Automation display name.</param>
/// <param name="Provider">Agent provider identifier (<c>agentId</c>).</param>
/// <param name="Schedule">Cron expression or RRULE (<c>rrule</c>).</param>
/// <param name="Timezone">IANA timezone name.</param>
/// <param name="Enabled">Whether the automation is enabled.</param>
/// <param name="WorkspaceMode">Normalized workspace mode (<c>existing</c> or <c>new-per-run</c>).</param>
/// <param name="Path">Resolved repository or worktree path (<c>runContext.path</c>).</param>
/// <param name="Precheck">Precheck command, or null when unset.</param>
/// <param name="PrecheckTimeout">Precheck timeout in seconds, or null when unset.</param>
/// <param name="MissedRunGraceMinutes">Missed-run grace window in minutes, or null when unset.</param>
/// <param name="ReuseSession">Whether session reuse is enabled.</param>
/// <param name="Prompt">Normalized prompt text.</param>
/// <param name="Setup">Setup policy (<c>setupDecision</c>: <c>run</c>, <c>skip</c>, or <c>inherit</c>), or null when unset.</param>
public sealed record OrcaAutomationLive(
    string Id,
    string Name,
    string Provider,
    string Schedule,
    string Timezone,
    bool Enabled,
    string WorkspaceMode,
    string Path,
    string? Precheck,
    int? PrecheckTimeout,
    int? MissedRunGraceMinutes,
    bool ReuseSession,
    string Prompt,
    string? Setup = null);

/// <summary>Loads and validates source-controlled Orca automation Markdown files from a directory.</summary>
public static class OrcaAutomationsLoader
{
    /// <summary>The default timezone when frontmatter omits <c>timezone</c>.</summary>
    public const string DefaultTimezone = "Europe/London";

    /// <summary>The directory name under <c>config/</c> holding automation Markdown files.</summary>
    public const string DirectoryName = "automations";

    private static readonly HashSet<string> AllowedRoles = new(["personal", "factory", "any"], StringComparer.Ordinal);
    private static readonly HashSet<string> AllowedOs = new(["macos", "linux", "windows"], StringComparer.Ordinal);
    private static readonly HashSet<string> AllowedWorkspaceModes = new(["existing", "new-per-run"], StringComparer.Ordinal);
    private static readonly HashSet<string> AllowedSetups = new(["skip", "run", "inherit"], StringComparer.Ordinal);
    private static readonly HashSet<string> KnownFields = new(
    [
        "name",
        "enabled",
        "role",
        "os",
        "provider",
        "schedule",
        "timezone",
        "repo",
        "workspace_mode",
        "setup",
        "precheck",
        "precheck_timeout",
        "missed_run_grace_minutes",
        "reuse_session",
    ],
    StringComparer.Ordinal);

    /// <summary>
    /// Loads every <c>*.md</c> file in <paramref name="directory"/> sorted by filename, skipping <c>README.md</c>
    /// (case-insensitive), and validates uniqueness of <c>name</c>.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException"><paramref name="directory"/> does not exist.</exception>
    /// <exception cref="InvalidDataException">Any file has malformed frontmatter, invalid fields, duplicate name, or an empty prompt.</exception>
    public static IReadOnlyList<OrcaAutomationSpec> LoadDirectory(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Automations directory not found: {directory}");
        }

        var files = Directory.EnumerateFiles(directory, "*.md", SearchOption.TopDirectoryOnly)
            .Where(path => !string.Equals(Path.GetFileName(path), "README.md", StringComparison.OrdinalIgnoreCase))
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToList();

        var specs = new List<OrcaAutomationSpec>(files.Count);
        var seenNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var spec = ParseFile(file);
            if (!seenNames.TryAdd(spec.Name, file))
            {
                throw Fail(file, "name", $"duplicate automation name \"{spec.Name}\" (already declared in {seenNames[spec.Name]})");
            }

            specs.Add(spec);
        }

        return specs;
    }

    /// <summary>Reads and parses one automation Markdown file from disk.</summary>
    /// <exception cref="InvalidDataException">The file is malformed or violates schema rules.</exception>
    public static OrcaAutomationSpec ParseFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Parse(File.ReadAllText(path), path);
    }

    /// <summary>Parses one automation Markdown document.</summary>
    /// <exception cref="InvalidDataException">The document is malformed or violates schema rules.</exception>
    public static OrcaAutomationSpec Parse(string text, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(sourcePath);

        var (yamlText, body) = SplitFrontmatter(text, sourcePath);
        var fields = ParseFrontmatterMap(yamlText, sourcePath);

        var name = RequiredString(fields, "name", sourcePath);
        var enabled = OptionalBool(fields, "enabled", sourcePath) ?? true;
        var role = RequiredOneOf(fields, "role", AllowedRoles, sourcePath);
        var os = OptionalOsList(fields, "os", sourcePath);
        var provider = RequiredString(fields, "provider", sourcePath);
        var schedule = RequiredString(fields, "schedule", sourcePath);
        var timezone = OptionalString(fields, "timezone", sourcePath) ?? DefaultTimezone;
        var repo = ValidateRepo(RequiredString(fields, "repo", sourcePath), sourcePath);
        var workspaceMode = RequiredOneOf(fields, "workspace_mode", AllowedWorkspaceModes, sourcePath);
        var setup = OptionalOneOf(fields, "setup", AllowedSetups, sourcePath);
        if (setup is not null && workspaceMode == "existing")
        {
            throw Fail(sourcePath, "setup", "cannot be combined with workspace_mode \"existing\"");
        }

        var precheck = OptionalString(fields, "precheck", sourcePath);
        var precheckTimeout = OptionalPositiveInt(fields, "precheck_timeout", sourcePath);
        if (precheckTimeout is not null && precheck is null)
        {
            throw Fail(sourcePath, "precheck_timeout", "cannot be set without \"precheck\"");
        }

        var missedRunGraceMinutes = OptionalPositiveInt(fields, "missed_run_grace_minutes", sourcePath);
        var reuseSession = OptionalBool(fields, "reuse_session", sourcePath) ?? false;

        var prompt = NormalizePrompt(body);
        if (prompt.Length == 0)
        {
            throw Fail(sourcePath, "prompt", "prompt body after closing '---' must not be empty");
        }

        return new OrcaAutomationSpec(
            sourcePath,
            name,
            enabled,
            role,
            os,
            provider,
            schedule,
            timezone,
            repo,
            workspaceMode,
            setup,
            precheck,
            precheckTimeout,
            missedRunGraceMinutes,
            reuseSession,
            prompt);
    }

    internal static string NormalizePrompt(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();

    private static (string Yaml, string Body) SplitFrontmatter(string text, string sourcePath)
    {
        var normalized = text.TrimStart('\uFEFF')
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        var firstBreak = normalized.IndexOf('\n', StringComparison.Ordinal);
        var firstLine = firstBreak < 0 ? normalized : normalized[..firstBreak];
        if (firstLine.TrimEnd(' ', '\t') != "---")
        {
            throw Fail(sourcePath, "frontmatter", "file must start with a YAML frontmatter '---' line");
        }

        if (firstBreak < 0)
        {
            throw Fail(sourcePath, "frontmatter", "missing closing YAML frontmatter '---' line");
        }

        var index = firstBreak + 1;
        while (index <= normalized.Length)
        {
            var rel = normalized.AsSpan(index).IndexOf('\n');
            var nextBreak = rel < 0 ? -1 : index + rel;
            var line = nextBreak < 0 ? normalized[index..] : normalized[index..nextBreak];
            if (line.TrimEnd(' ', '\t') == "---")
            {
                var yaml = normalized[(firstBreak + 1)..index];
                var body = nextBreak < 0 ? string.Empty : normalized[(nextBreak + 1)..];
                return (yaml, body);
            }

            if (nextBreak < 0)
            {
                break;
            }

            index = nextBreak + 1;
        }

        throw Fail(sourcePath, "frontmatter", "missing closing YAML frontmatter '---' line");
    }

    private static Dictionary<string, YamlValue> ParseFrontmatterMap(string yamlText, string sourcePath)
    {
        YamlValue? loaded;
        try
        {
            loaded = VaultYaml.Load(yamlText, rejectDuplicateKeys: true);
        }
        catch (VaultYamlException exception)
        {
            throw new InvalidDataException($"{sourcePath}: malformed YAML frontmatter: {exception.Message}", exception);
        }

        if (loaded is not YamlMap map)
        {
            throw Fail(sourcePath, "frontmatter", "YAML frontmatter must be a mapping");
        }

        var fields = new Dictionary<string, YamlValue>(StringComparer.Ordinal);
        foreach (var (key, value) in map.Entries)
        {
            if (key is not YamlString { Text: var name })
            {
                throw Fail(sourcePath, "frontmatter", "frontmatter keys must be strings");
            }

            if (!KnownFields.Contains(name))
            {
                throw Fail(sourcePath, name, "unknown frontmatter field");
            }

            fields[name] = value;
        }

        return fields;
    }

    private static string RequiredString(Dictionary<string, YamlValue> fields, string key, string sourcePath) =>
        OptionalString(fields, key, sourcePath) ?? throw Fail(sourcePath, key, "required non-empty string");

    private static string? OptionalString(Dictionary<string, YamlValue> fields, string key, string sourcePath)
    {
        if (!fields.TryGetValue(key, out var raw) || raw is YamlNull)
        {
            return null;
        }

        if (raw is not YamlString { Text: var value })
        {
            throw Fail(sourcePath, key, "expected a string");
        }

        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string RequiredOneOf(Dictionary<string, YamlValue> fields, string key, HashSet<string> allowed, string sourcePath)
    {
        var value = RequiredString(fields, key, sourcePath);
        return allowed.Contains(value)
            ? value
            : throw Fail(sourcePath, key, $"expected one of {string.Join(", ", allowed.Order(StringComparer.Ordinal))}, got \"{value}\"");
    }

    private static string? OptionalOneOf(Dictionary<string, YamlValue> fields, string key, HashSet<string> allowed, string sourcePath)
    {
        var value = OptionalString(fields, key, sourcePath);
        if (value is null)
        {
            return null;
        }

        return allowed.Contains(value)
            ? value
            : throw Fail(sourcePath, key, $"expected one of {string.Join(", ", allowed.Order(StringComparer.Ordinal))}, got \"{value}\"");
    }

    private static bool? OptionalBool(Dictionary<string, YamlValue> fields, string key, string sourcePath)
    {
        if (!fields.TryGetValue(key, out var raw) || raw is YamlNull)
        {
            return null;
        }

        return raw switch
        {
            YamlScalar { Rendered: "True" } => true,
            YamlScalar { Rendered: "False" } => false,
            _ => throw Fail(sourcePath, key, "expected a boolean (true or false)"),
        };
    }

    private static int? OptionalPositiveInt(Dictionary<string, YamlValue> fields, string key, string sourcePath)
    {
        if (!fields.TryGetValue(key, out var raw) || raw is YamlNull)
        {
            return null;
        }

        if (raw is not YamlScalar { Rendered: var text }
            || !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            || parsed <= 0)
        {
            throw Fail(sourcePath, key, "expected a positive integer");
        }

        return parsed;
    }

    private static List<string> OptionalOsList(Dictionary<string, YamlValue> fields, string key, string sourcePath)
    {
        if (!fields.TryGetValue(key, out var raw) || raw is YamlNull)
        {
            return [];
        }

        List<string> values = [];
        switch (raw)
        {
            case YamlString { Text: var single }:
                var trimmed = single.Trim();
                if (trimmed.Length > 0)
                {
                    values.Add(ValidateOs(trimmed, sourcePath));
                }

                break;

            case YamlList list:
                foreach (var item in list.Items)
                {
                    if (item is not YamlString { Text: var entry } || string.IsNullOrWhiteSpace(entry))
                    {
                        throw Fail(sourcePath, key, "each os entry must be a non-empty string");
                    }

                    var validated = ValidateOs(entry.Trim(), sourcePath);
                    if (!values.Contains(validated, StringComparer.Ordinal))
                    {
                        values.Add(validated);
                    }
                }

                break;

            default:
                throw Fail(sourcePath, key, "expected an OS string or list of OS strings");
        }

        return values;
    }

    private static string ValidateOs(string value, string sourcePath) =>
        AllowedOs.Contains(value)
            ? value
            : throw Fail(sourcePath, "os", $"expected one of {string.Join(", ", AllowedOs.Order(StringComparer.Ordinal))}, got \"{value}\"");

    private static string ValidateRepo(string repo, string sourcePath)
    {
        if (Path.IsPathRooted(repo)
            || repo[0] is '/' or '\\' or '~'
            || (repo.Length >= 2 && char.IsAsciiLetter(repo[0]) && repo[1] == ':'))
        {
            throw Fail(sourcePath, "repo", $"must be a relative path under the code root, got \"{repo}\"");
        }

        var segments = repo.Split(['/', '\\']);
        if (segments.Any(segment => segment.Length == 0 || segment is "." or ".."))
        {
            throw Fail(sourcePath, "repo", $"must not contain empty, '.', or '..' path segments, got \"{repo}\"");
        }

        return string.Join('/', segments);
    }

    private static InvalidDataException Fail(string sourcePath, string field, string reason) =>
        new($"{sourcePath}: field '{field}': {reason}");
}

/// <summary>Parses live automation state from <c>orca automations list --json</c>.</summary>
public static class OrcaAutomationsParser
{
    /// <summary>Parses <c>orca automations list --json</c>, or returns null when the output is empty or invalid.</summary>
    public static IReadOnlyList<OrcaAutomationLive>? ParseListJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var root = OrcaJson.Object(json, "orca automations list");
            if (OrcaJson.Bool(root, "ok") == false)
            {
                return null;
            }

            if (OrcaJson.Object(root, "result") is not { } result
                || OrcaJson.Array(result, "automations") is not { } automations)
            {
                return null;
            }

            return [.. OrcaJson.Objects(automations).Select(FromJson)];
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    internal static string NormalizeWorkspaceMode(string? mode) => mode switch
    {
        "new_per_run" => "new-per-run",
        "new-per-run" => "new-per-run",
        "existing" => "existing",
        null => string.Empty,
        _ => mode,
    };

    private static OrcaAutomationLive FromJson(JsonObject json)
    {
        var runContext = OrcaJson.Object(json, "runContext");
        var precheck = OrcaJson.Object(json, "precheck");
        var precheckCommand = precheck is null ? null : OrcaJson.String(precheck, "command");
        var precheckTimeout = precheck is null ? null : (int?)OrcaJson.Integer(precheck, "timeoutSeconds");
        return new OrcaAutomationLive(
            OrcaJson.Required(json, "id"),
            OrcaJson.Required(json, "name"),
            OrcaJson.String(json, "agentId") ?? string.Empty,
            OrcaJson.String(json, "rrule") ?? string.Empty,
            OrcaJson.String(json, "timezone") ?? string.Empty,
            OrcaJson.Bool(json, "enabled") ?? false,
            NormalizeWorkspaceMode(OrcaJson.String(json, "workspaceMode")),
            runContext is null ? string.Empty : OrcaJson.String(runContext, "path") ?? string.Empty,
            string.IsNullOrWhiteSpace(precheckCommand) ? null : precheckCommand,
            precheckTimeout,
            (int?)OrcaJson.Integer(json, "missedRunGraceMinutes"),
            OrcaJson.Bool(json, "reuseSession") ?? false,
            OrcaAutomationsLoader.NormalizePrompt(OrcaJson.String(json, "prompt") ?? string.Empty),
            OrcaJson.String(json, "setupDecision"));
    }
}

/// <summary>
/// Desired → plan → apply reconciler for Orca automations (<c>rig workspace orca automations</c> and
/// <c>rig workspace orca sync</c>). Creates missing automations, edits only drifted fields, and reports unmanaged
/// live automations as <c>manual</c> without ever deleting them.
/// </summary>
public static class OrcaAutomationsSync
{
    /// <summary>Canonical OS name matching the <c>os</c> frontmatter field.</summary>
    public static string OsName(OrcaOs os) => os switch
    {
        OrcaOs.MacOs => "macos",
        OrcaOs.Windows => "windows",
        _ => "linux",
    };

    /// <summary>Concise prompt summary (<c>&lt;len&gt; chars (&lt;sha256-8&gt;)</c>) for readable diff tables.</summary>
    public static string PromptSummary(string prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(prompt));
        var shortHash = Convert.ToHexStringLower(hash.AsSpan(0, 4));
        return string.Create(CultureInfo.InvariantCulture, $"{prompt.Length} chars ({shortHash})");
    }

    /// <summary>
    /// Plans, and when <paramref name="apply"/> is true applies, changes to align live Orca automations with
    /// <paramref name="specs"/> for the given <paramref name="machineRole"/> and <paramref name="currentOs"/>.
    /// </summary>
    public static async Task<IReadOnlyList<SyncAction>> SyncAsync(
        IReadOnlyList<OrcaAutomationSpec> specs,
        string codeRoot,
        MachineRole machineRole,
        string currentOs,
        bool apply,
        IOrcaCli cli,
        CancellationToken cancellationToken,
        string? targetName = null,
        string? environment = null)
    {
        ArgumentNullException.ThrowIfNull(specs);
        ArgumentNullException.ThrowIfNull(codeRoot);
        ArgumentNullException.ThrowIfNull(currentOs);
        ArgumentNullException.ThrowIfNull(cli);

        var os = currentOs.Trim().ToLowerInvariant();
        List<SyncAction> actions = [];

        if (machineRole == MachineRole.Unset
            && specs.Any(spec => (targetName is null || spec.Name == targetName) && spec.Role is "personal" or "factory"))
        {
            actions.Add(new SyncAction(
                "automations",
                "manual",
                "machine_role",
                "unset",
                "personal or factory",
                false,
                "Set machine role with rig factory role personal|factory before syncing role-scoped automations"));
        }

        var listOutput = await cli.RunAsync(ListArgs(environment), cancellationToken).ConfigureAwait(false);
        var liveAutomations = OrcaAutomationsParser.ParseListJson(listOutput);
        if (liveAutomations is null)
        {
            actions.Add(new SyncAction(
                "automations",
                "error",
                "list",
                string.Empty,
                string.Empty,
                false,
                "Orca automations could not be listed (run `orca open` first)"));
            return actions;
        }

        var liveByName = new Dictionary<string, OrcaAutomationLive>(StringComparer.Ordinal);
        foreach (var live in liveAutomations)
        {
            _ = liveByName.TryAdd(live.Name, live);
        }

        var desired = specs
            .Where(spec => spec.Matches(machineRole, os))
            .Where(spec => targetName is null || spec.Name == targetName)
            .OrderBy(spec => spec.Name, StringComparer.Ordinal)
            .ToList();

        var desiredNames = new HashSet<string>(desired.Select(spec => spec.Name), StringComparer.Ordinal);

        foreach (var spec in desired)
        {
            var wantPath = ResolveRepoPath(codeRoot, spec.Repo);
            if (!liveByName.TryGetValue(spec.Name, out var live))
            {
                actions.Add(await CreateAsync(spec, wantPath, apply, cli, environment, cancellationToken).ConfigureAwait(false));
                continue;
            }

            actions.AddRange(await EditIfDriftedAsync(spec, live, wantPath, os, apply, cli, environment, cancellationToken).ConfigureAwait(false));
        }

        if (targetName is null)
        {
            foreach (var live in liveAutomations.OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                if (!desiredNames.Contains(live.Name))
                {
                    actions.Add(new SyncAction(
                        live.Name,
                        "manual",
                        "unmanaged",
                        "present in Orca",
                        "not declared for this machine",
                        false,
                        "Live Orca automation is not declared in config/automations/*.md for this machine"));
                }
            }
        }

        return actions;
    }

    internal static string ResolveRepoPath(string codeRoot, string repo)
    {
        if ((codeRoot.Length > 0 && codeRoot[0] == '/' && !codeRoot.StartsWith("//", StringComparison.Ordinal))
            || (codeRoot.Length >= 2 && char.IsAsciiLetter(codeRoot[0]) && codeRoot[1] == ':'))
        {
            return TrimTrailingSeparator(OrcaPaths.Posix(string.Concat(codeRoot.TrimEnd('/', '\\'), "/", repo.TrimStart('/', '\\'))));
        }

        var full = Path.GetFullPath(Path.Join(codeRoot, repo));
        return TrimTrailingSeparator(full);
    }

    private static List<string> ListArgs(string? environment)
    {
        List<string> args = ["automations", "list"];
        AppendEnvironment(args, environment);
        args.Add("--json");
        return args;
    }

    private static async Task<SyncAction> CreateAsync(
        OrcaAutomationSpec spec,
        string wantPath,
        bool apply,
        IOrcaCli cli,
        string? environment,
        CancellationToken cancellationToken)
    {
        var summary = $"{spec.Schedule} ({spec.WorkspaceMode}, {spec.Repo})";
        if (!apply)
        {
            return new SyncAction(spec.Name, "create", "automation", string.Empty, summary, false, "planned");
        }

        var args = BuildCreateArgs(spec, wantPath, environment);
        var response = await cli.RunAsync(args, cancellationToken).ConfigureAwait(false);
        return IsSuccess(response)
            ? new SyncAction(spec.Name, "create", "automation", string.Empty, summary, true, string.Empty)
            : new SyncAction(spec.Name, "error", "automation", string.Empty, summary, false, "`orca automations create` failed");
    }

    private static List<string> BuildCreateArgs(OrcaAutomationSpec spec, string wantPath, string? environment)
    {
        List<string> args =
        [
            "automations", "create",
            "--name", spec.Name,
            "--provider", spec.Provider,
            "--trigger", spec.Schedule,
            "--timezone", spec.Timezone,
            spec.Enabled ? "--enabled" : "--disabled",
        ];

        AppendWorkspaceArgs(args, spec, wantPath);

        if (spec.Precheck is not null)
        {
            args.Add("--precheck");
            args.Add(spec.Precheck);
            if (spec.PrecheckTimeout is { } timeout)
            {
                args.Add("--precheck-timeout");
                args.Add(timeout.ToString(CultureInfo.InvariantCulture));
            }
        }

        if (spec.MissedRunGraceMinutes is { } grace)
        {
            args.Add("--missed-run-grace-minutes");
            args.Add(grace.ToString(CultureInfo.InvariantCulture));
        }

        args.Add(spec.ReuseSession ? "--reuse-session" : "--fresh-session");
        args.Add("--prompt");
        args.Add(spec.Prompt);
        AppendEnvironment(args, environment);
        args.Add("--json");
        return args;
    }

    private static async Task<List<SyncAction>> EditIfDriftedAsync(
        OrcaAutomationSpec spec,
        OrcaAutomationLive live,
        string wantPath,
        string os,
        bool apply,
        IOrcaCli cli,
        string? environment,
        CancellationToken cancellationToken)
    {
        List<FieldDiff> diffs = [];
        List<string> editFlags = [];

        if (!string.Equals(live.Provider, spec.Provider, StringComparison.Ordinal))
        {
            diffs.Add(new("provider", live.Provider, spec.Provider));
            editFlags.Add("--provider");
            editFlags.Add(spec.Provider);
        }

        if (!string.Equals(live.Schedule, spec.Schedule, StringComparison.Ordinal))
        {
            diffs.Add(new("schedule", live.Schedule, spec.Schedule));
            editFlags.Add("--trigger");
            editFlags.Add(spec.Schedule);
        }

        if (!string.Equals(live.Timezone, spec.Timezone, StringComparison.Ordinal))
        {
            diffs.Add(new("timezone", live.Timezone, spec.Timezone));
            editFlags.Add("--timezone");
            editFlags.Add(spec.Timezone);
        }

        if (live.Enabled != spec.Enabled)
        {
            diffs.Add(new("enabled", BoolText(live.Enabled), BoolText(spec.Enabled)));
            editFlags.Add(spec.Enabled ? "--enabled" : "--disabled");
        }

        var modeDrifted = !string.Equals(live.WorkspaceMode, spec.WorkspaceMode, StringComparison.Ordinal);
        var pathDrifted = !PathsEqual(live.Path, wantPath, os);
        if (modeDrifted)
        {
            diffs.Add(new("workspace_mode", live.WorkspaceMode, spec.WorkspaceMode));
        }

        if (pathDrifted)
        {
            diffs.Add(new("path", NormalizeDisplayPath(live.Path), NormalizeDisplayPath(wantPath)));
        }

        if (modeDrifted || pathDrifted)
        {
            AppendWorkspaceArgs(editFlags, spec, wantPath);
        }

        if (spec.Setup is not null && !string.Equals(live.Setup ?? string.Empty, spec.Setup, StringComparison.Ordinal))
        {
            diffs.Add(new("setup", live.Setup ?? string.Empty, spec.Setup));
            if (!modeDrifted && !pathDrifted)
            {
                editFlags.Add("--setup");
                editFlags.Add(spec.Setup);
            }
        }

        if (!string.Equals(live.Precheck ?? string.Empty, spec.Precheck ?? string.Empty, StringComparison.Ordinal))
        {
            diffs.Add(new("precheck", live.Precheck ?? string.Empty, spec.Precheck ?? string.Empty));
            editFlags.Add("--precheck");
            editFlags.Add(spec.Precheck ?? string.Empty);
        }

        if (spec.Precheck is not null && spec.PrecheckTimeout is { } wantTimeout && live.PrecheckTimeout != wantTimeout)
        {
            diffs.Add(new("precheck_timeout", IntText(live.PrecheckTimeout), IntText(wantTimeout)));
            editFlags.Add("--precheck-timeout");
            editFlags.Add(wantTimeout.ToString(CultureInfo.InvariantCulture));
        }

        if (spec.MissedRunGraceMinutes is { } wantGrace && live.MissedRunGraceMinutes != wantGrace)
        {
            diffs.Add(new("missed_run_grace_minutes", IntText(live.MissedRunGraceMinutes), IntText(wantGrace)));
            editFlags.Add("--missed-run-grace-minutes");
            editFlags.Add(wantGrace.ToString(CultureInfo.InvariantCulture));
        }

        if (live.ReuseSession != spec.ReuseSession)
        {
            diffs.Add(new("reuse_session", BoolText(live.ReuseSession), BoolText(spec.ReuseSession)));
            editFlags.Add(spec.ReuseSession ? "--reuse-session" : "--fresh-session");
        }

        if (!string.Equals(live.Prompt, spec.Prompt, StringComparison.Ordinal))
        {
            diffs.Add(new("prompt", PromptSummary(live.Prompt), PromptSummary(spec.Prompt)));
            editFlags.Add("--prompt");
            editFlags.Add(spec.Prompt);
        }

        if (diffs.Count == 0)
        {
            return [];
        }

        if (!apply)
        {
            return [.. diffs.Select(diff => new SyncAction(spec.Name, "update", diff.Field, diff.Old, diff.New, false, "planned"))];
        }

        List<string> args = ["automations", "edit", "--id", live.Id, .. editFlags];
        AppendEnvironment(args, environment);
        args.Add("--json");
        var ok = IsSuccess(await cli.RunAsync(args, cancellationToken).ConfigureAwait(false));
        return [.. diffs.Select(diff => new SyncAction(spec.Name, ok ? "update" : "error", diff.Field, diff.Old, diff.New, ok, ok ? string.Empty : "`orca automations edit` failed"))];
    }

    private static void AppendWorkspaceArgs(List<string> args, OrcaAutomationSpec spec, string wantPath)
    {
        if (spec.WorkspaceMode == "existing")
        {
            args.Add("--workspace");
            args.Add($"path:{wantPath}");
            args.Add("--workspace-mode");
            args.Add("existing");
            return;
        }

        args.Add("--repo");
        args.Add($"path:{wantPath}");
        args.Add("--workspace-mode");
        args.Add("new-per-run");
        if (spec.Setup is not null)
        {
            args.Add("--setup");
            args.Add(spec.Setup);
        }
    }

    private static void AppendEnvironment(List<string> args, string? environment)
    {
        if (!string.IsNullOrWhiteSpace(environment))
        {
            args.Add("--environment");
            args.Add(environment.Trim());
        }
    }

    private static bool IsSuccess(string? output)
    {
        if (output is null)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            return true;
        }

        try
        {
            return OrcaJson.Bool(OrcaJson.Object(output, "orca automations"), "ok") != false;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool PathsEqual(string left, string right, string os)
    {
        var comparison = os == "windows" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(NormalizeComparePath(left), NormalizeComparePath(right), comparison);
    }

    private static string NormalizeComparePath(string path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : TrimTrailingSeparator(OrcaPaths.Posix(path));

    private static string NormalizeDisplayPath(string path) => NormalizeComparePath(path);

    private static string TrimTrailingSeparator(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        return trimmed.Length == 0 && path.Length > 0 ? path[..1] : trimmed;
    }

    private static string BoolText(bool value) => value ? "true" : "false";

    private static string IntText(int? value) =>
        value is { } number ? number.ToString(CultureInfo.InvariantCulture) : string.Empty;

    private sealed record FieldDiff(string Field, string Old, string New);
}
