#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Rig.Cli.Rendering;
using Rig.Core;
using Rig.Core.Orca;
using Rig.Core.Packages;
using Rig.Core.Processes;
using Rig.Core.Roots;
using Rig.Core.Storage;
using Rig.Core.Text;
using Rig.Core.Workspace;

namespace Rig.Cli.Workspace;

/// <summary>How <c>rig workspace orca</c> reaches Orca.</summary>
/// <param name="Locations">Where the instance keeps its files.</param>
/// <param name="Exchange">Talks to the running Orca's runtime socket.</param>
/// <param name="Error">Where the not-running notice goes.</param>
internal sealed record OrcaHost(OrcaLocations Locations, IOrcaExchange Exchange, TextWriter Error)
{
    /// <summary>This machine's Orca, over its real socket.</summary>
    public static OrcaHost Current { get; } = new(OrcaLocations.Current, new SocketOrcaExchange(), Console.Error);
}

/// <summary>
/// <c>rig workspace orca</c>: audit and sync the Orca install against <c>config/orca.json</c>.
/// </summary>
/// <param name="host">Where the estate and its registry are.</param>
/// <param name="orca">How Orca is reached.</param>
/// <param name="proc">Runs the <c>orca</c> CLI.</param>
/// <param name="time">The clock a settings copy is aged by.</param>
/// <param name="output">Where reports go.</param>
internal sealed class OrcaCommand(WorkspaceHost host, OrcaHost orca, IProc proc, TimeProvider time, TextWriter output)
{
    /// <summary>The exit code when Orca is not running; the scheduled sync retries it.</summary>
    public const int Unavailable = 3;

    private const string OrcaDataHelp =
        "Orca's user-data folder, e.g. %APPDATA%/orca (default: the Orca that launched this terminal, else the platform's)";

    /// <summary>The <c>orca</c> group.</summary>
    public Command Build()
    {
        var group = new Command("orca", "Manage Orca workspace configuration (agent flags, repos, hooks, base refs, colors, automations).");
        group.Subcommands.Add(Automations());
        group.Subcommands.Add(Doctor());
        group.Subcommands.Add(Sync());
        group.Subcommands.Add(LostTabs());
        return group;
    }

    private static Option<string?> ConfigOption() => new("--config", "-c") { Description = "Path to orca.json" };

    private static Option<string?> RootOption() => new("--root") { Description = "Estate root holding the managed projects" };

    private static Option<string?> OrcaDataOption() => new("--orca-data") { Description = OrcaDataHelp };

    private Command Automations()
    {
        var apply = new Option<bool>("--apply") { Description = "Apply planned changes (default is dry-run)" };
        var dir = new Option<string?>("--dir") { Description = "Path to automations Markdown directory (default: config/automations)" };
        var root = RootOption();
        var role = new Option<string?>("--role") { Description = "Override machine role (personal or factory); defaults to rig.db" };
        var os = new Option<string?>("--os") { Description = "Override target OS (macos, linux, or windows); defaults to current host OS" };
        var name = new Option<string?>("--name") { Description = "Sync only the named automation" };
        var environment = new Option<string?>("--environment") { Description = "Paired remote Orca selector (e.g. 100.66.13.122)" };
        var orcaData = OrcaDataOption();
        var json = new Option<bool>("--json") { Description = "Output actions as JSON" };
        var automations = new Command(
            "automations",
            "Reconcile Orca scheduled automations against source-controlled Markdown files in config/automations/*.md. "
            + "Exits 3 when Orca is not running, 1 on any error or invalid spec.")
        {
            apply, dir, root, role, os, name, environment, orcaData, json,
        };
        automations.SetAction((parsed, cancellationToken) => AutomationsAsync(
            new AutomationsArgs(
                parsed.GetValue(apply),
                parsed.GetValue(dir),
                parsed.GetValue(root),
                parsed.GetValue(role),
                parsed.GetValue(os),
                parsed.GetValue(name),
                parsed.GetValue(environment),
                parsed.GetValue(orcaData),
                parsed.GetValue(json)),
            cancellationToken));
        return automations;
    }

    private Command Doctor()
    {
        var config = ConfigOption();
        var root = RootOption();
        var orcaData = OrcaDataOption();
        var json = new Option<bool>("--json") { Description = "Output findings as JSON" };
        var doctor = new Command("doctor", "Compare Orca's saved settings and live repos with config/orca.json. Read-only; exits 1 on any failure.")
        {
            config, root, orcaData, json,
        };
        doctor.SetAction((parsed, cancellationToken) =>
            DoctorAsync(parsed.GetValue(config), parsed.GetValue(root), parsed.GetValue(orcaData), parsed.GetValue(json), cancellationToken));
        return doctor;
    }

    private Command Sync()
    {
        var apply = new Option<bool>("--apply") { Description = "Apply planned changes (default is dry-run)" };
        var config = ConfigOption();
        var repo = new Option<string?>("--repo", "-r") { Description = "Sync only the named repo" };
        var root = RootOption();
        var orcaData = OrcaDataOption();
        var json = new Option<bool>("--json") { Description = "Output actions as JSON" };
        var sync = new Command(
            "sync",
            "Sync Orca's repos to config/orca.json (registration, colors, icons, scripts, refs). Each agent's launch line is sent through "
            + "Orca's runtime; agent sleep is listed as a manual step. Exits 3 when Orca is not running, 1 when any change failed.")
        {
            apply, config, repo, root, orcaData, json,
        };
        sync.SetAction((parsed, cancellationToken) => SyncAsync(
            new SyncArgs(parsed.GetValue(apply), parsed.GetValue(config), parsed.GetValue(repo), parsed.GetValue(root), parsed.GetValue(orcaData), parsed.GetValue(json)),
            cancellationToken));
        return sync;
    }

    private Command LostTabs()
    {
        var orcaData = OrcaDataOption();
        var before = new Option<string?>("--before") { Description = "Backup database to compare from (default: the newest saved before this Orca started)" };
        var json = new Option<bool>("--json") { Description = "Output the report as JSON" };
        var lostTabs = new Command("lost-tabs", "List the agent tabs Orca lost across a restart, with the orca terminal create line that reopens each. Read-only.") { orcaData, before, json };
        lostTabs.SetAction(parsed => LostTabs(parsed.GetValue(orcaData), parsed.GetValue(before), parsed.GetValue(json)));
        return lostTabs;
    }

    private int LostTabs(string? orcaData, string? before, bool json)
    {
        try
        {
            var report = OrcaLostTabs.Find(orca.Locations, orcaData, before);
            output.Write(json ? report.ToJson() + "\n" : report.ToText());
            return 0;
        }
        catch (Exception e) when (e is InvalidOperationException or SqliteException or IOException)
        {
            orca.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private async Task<int> DoctorAsync(string? config, string? root, string? orcaData, bool json, CancellationToken cancellationToken)
    {
        var policyPath = PolicyPath(config);
        var userData = orca.Locations.UserData(orcaData);
        var (snapshot, _) = await SnapshotAsync(userData, cancellationToken).ConfigureAwait(false);
        var managed = Projects().Where(spec => spec.Enabled).Select(spec => spec.Name).ToList();
        var policy = OrcaPolicy.Load(policyPath, PolicyOverlay(config));
        var paths = Paths(root);
        var localBase = await LocalBaseAsync(policy, snapshot, paths, cancellationToken).ConfigureAwait(false);
        var findings = OrcaDoctor.Diagnose(policy, snapshot, paths, managed, time.GetUtcNow(), localBase);

        if (json)
        {
            var rows = new JsonArray([.. findings.Select(f => (JsonNode)new JsonObject
            {
                ["subject"] = f.Subject,
                ["check"] = f.Check,
                ["status"] = f.Status.Label(),
                ["detail"] = f.Detail,
                ["fix"] = f.Fix,
            })]);
            await output.WriteLineAsync(rows.ToJsonString(JsonOutputOptions.Indented), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var table = new TextTable($"Orca vs {Path.GetFileName(policyPath)}", [("Subject", false), ("Check", false), ("Status", false), ("Detail", false)]);
            var last = string.Empty;
            foreach (var f in findings)
            {
                _ = table.Add(f.Subject != last ? f.Subject : string.Empty, f.Check, f.Status.Label(), f.Detail);
                last = f.Subject;
                if (f.Fix.Length > 0)
                {
                    _ = table.Add(string.Empty, string.Empty, string.Empty, "fix: " + f.Fix);
                }
            }

            await output.WriteAsync(table.Render(), cancellationToken).ConfigureAwait(false);
        }

        return findings.Any(f => f.Status == CheckStatus.Fail) ? 1 : 0;
    }

    private async Task<int> SyncAsync(SyncArgs args, CancellationToken cancellationToken)
    {
        var policyPath = PolicyPath(args.Config);
        var policy = OrcaPolicy.Load(policyPath, PolicyOverlay(args.Config));
        var userData = orca.Locations.UserData(args.OrcaData);
        var (snapshot, live) = await SnapshotAsync(userData, cancellationToken).ConfigureAwait(false);
        if (snapshot.LaunchArgs is null)
        {
            await orca.Error.WriteLineAsync("Orca is not running, so there is nothing to sync; retry once it starts.", cancellationToken).ConfigureAwait(false);
            return Unavailable;
        }

        // Read before anything is applied: a project list that cannot be read must leave Orca as it was.
        var retired = Projects().Where(spec => !spec.Enabled).Select(spec => spec.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<SyncAction> actions = [];
        if (args.Repo is null)
        {
            actions.AddRange(OrcaSync.SettingsManualActions(policy, snapshot));
            actions.AddRange(await OrcaSync.SyncAgentLaunchAsync(policy, snapshot, args.Apply, live, cancellationToken).ConfigureAwait(false));
        }

        var cli = new OrcaCliRunner(proc, userData);
        actions.AddRange(await OrcaSync.SyncReposAsync(
            policy, snapshot, Paths(args.Root), args.Apply, args.Repo, cli, live, retired, cancellationToken).ConfigureAwait(false));

        if (args.Repo is null)
        {
            var automationsDir = Path.Join(Path.GetDirectoryName(policyPath) ?? string.Empty, OrcaAutomationsLoader.DirectoryName);
            if (Directory.Exists(automationsDir))
            {
                try
                {
                    var specs = OrcaAutomationsLoader.LoadDirectory(automationsDir);
                    actions.AddRange(await OrcaAutomationsSync.SyncAsync(
                        specs,
                        AutomationsCodeRoot(args.Root, remote: false),
                        CurrentMachineRole(),
                        OrcaAutomationsSync.OsName(orca.Locations.Os),
                        args.Apply,
                        cli,
                        cancellationToken).ConfigureAwait(false));
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    actions.Add(new SyncAction("automations", "error", "config", string.Empty, string.Empty, false, e.Message));
                }
            }
        }

        if (args.Json)
        {
            await WriteActionsJsonAsync(actions, cancellationToken).ConfigureAwait(false);
        }
        else if (actions.Count == 0)
        {
            await output.WriteLineAsync("All Orca repositories are in sync with policy.", cancellationToken).ConfigureAwait(false);
            return 0;
        }
        else
        {
            var mode = args.Apply ? "APPLIED" : "DRY-RUN (pass --apply to execute)";
            await WriteActionsTableAsync($"Orca Sync vs {Path.GetFileName(policyPath)} ({mode})", "Repo", actions, cancellationToken).ConfigureAwait(false);
        }

        return actions.Any(a => a.Action == "error") ? 1 : 0;
    }

    private async Task<int> AutomationsAsync(AutomationsArgs args, CancellationToken cancellationToken)
    {
        if (!TryParseRoleOverride(args.Role, out var roleOverride))
        {
            await orca.Error.WriteLineAsync($"Invalid --role \"{args.Role}\": expected personal or factory.", cancellationToken).ConfigureAwait(false);
            return 1;
        }

        if (!TryParseOsOverride(args.Os, out var osOverride))
        {
            await orca.Error.WriteLineAsync($"Invalid --os \"{args.Os}\": expected macos, linux, or windows.", cancellationToken).ConfigureAwait(false);
            return 1;
        }

        var automationsDir = string.IsNullOrWhiteSpace(args.Dir)
            ? Path.Join(Path.GetDirectoryName(host.ManagedProjectsFile) ?? string.Empty, OrcaAutomationsLoader.DirectoryName)
            : Path.GetFullPath(args.Dir);

        IReadOnlyList<OrcaAutomationSpec> specs;
        try
        {
            specs = OrcaAutomationsLoader.LoadDirectory(automationsDir);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await orca.Error.WriteLineAsync(e.Message, cancellationToken).ConfigureAwait(false);
            return 1;
        }

        var userData = orca.Locations.UserData(args.OrcaData);
        var remote = !string.IsNullOrWhiteSpace(args.Environment);
        if (!remote)
        {
            var live = new OrcaLive(OrcaLive.TryConnect(orca.Locations.RuntimeMetadata(userData), orca.Exchange));
            if (await live.LaunchArgsAsync(cancellationToken).ConfigureAwait(false) is null)
            {
                await orca.Error.WriteLineAsync("Orca is not running, so there is nothing to sync; retry once it starts.", cancellationToken).ConfigureAwait(false);
                return Unavailable;
            }
        }

        var machineRole = roleOverride ?? CurrentMachineRole();
        var currentOs = osOverride ?? OrcaAutomationsSync.OsName(orca.Locations.Os);
        var actions = await OrcaAutomationsSync.SyncAsync(
            specs,
            AutomationsCodeRoot(args.Root, remote),
            machineRole,
            currentOs,
            args.Apply,
            new OrcaCliRunner(proc, userData),
            cancellationToken,
            args.Name,
            args.Environment).ConfigureAwait(false);

        if (args.Json)
        {
            await WriteActionsJsonAsync(actions, cancellationToken).ConfigureAwait(false);
        }
        else if (actions.Count == 0)
        {
            await output.WriteLineAsync("All Orca automations are in sync.", cancellationToken).ConfigureAwait(false);
            return 0;
        }
        else
        {
            var mode = args.Apply ? "APPLIED" : "DRY-RUN (pass --apply to execute)";
            await WriteActionsTableAsync($"Orca Automations vs {Path.GetFileName(automationsDir)} ({mode})", "Automation", actions, cancellationToken).ConfigureAwait(false);
        }

        return actions.Any(a => a.Action == "error") ? 1 : 0;
    }

    private Task WriteActionsJsonAsync(IReadOnlyList<SyncAction> actions, CancellationToken cancellationToken)
    {
        var rows = new JsonArray([.. actions.Select(a => (JsonNode)new JsonObject
        {
            ["repo"] = a.Repo,
            ["action"] = a.Action,
            ["field"] = a.Field,
            ["old_value"] = a.OldValue,
            ["new_value"] = a.NewValue,
            ["applied"] = a.Applied,
            ["detail"] = a.Detail,
        })]);
        return output.WriteLineAsync(rows.ToJsonString(JsonOutputOptions.Indented), cancellationToken);
    }

    private Task WriteActionsTableAsync(string title, string subjectHeader, IReadOnlyList<SyncAction> actions, CancellationToken cancellationToken)
    {
        var table = new TextTable(
            title,
            [(subjectHeader, false), ("Action", false), ("Field", false), ("Current", false), ("Target", false), ("Status", false)]);
        foreach (var a in actions)
        {
            _ = table.Add(a.Repo, a.Action, a.Field, OrNone(a.OldValue), OrNone(a.NewValue), StatusOf(a));
            if (a.Detail.Length > 0 && !a.Applied && a.Detail != "planned")
            {
                _ = table.Add(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, a.Detail);
            }
        }

        return output.WriteAsync(table.Render(), cancellationToken);
    }

    private MachineRole CurrentMachineRole() =>
        LocalMachine.Effective(host.DbPath, MachineConfig.Load(host.Home, host.MachineConfigFile).Role, migrate: false);

    private static bool TryParseRoleOverride(string? value, out MachineRole? role)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            role = null;
            return true;
        }

        if (value.Equals("personal", StringComparison.OrdinalIgnoreCase))
        {
            role = MachineRole.Personal;
            return true;
        }

        if (value.Equals("factory", StringComparison.OrdinalIgnoreCase))
        {
            role = MachineRole.Factory;
            return true;
        }

        role = null;
        return false;
    }

    private static bool TryParseOsOverride(string? value, out string? os)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            os = null;
            return true;
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (normalized is "macos" or "linux" or "windows")
        {
            os = normalized;
            return true;
        }

        os = null;
        return false;
    }

    private string AutomationsCodeRoot(string? root, bool remote)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            var personal = PathResolution.Resolve(host.PersonalDir);
            return Path.GetDirectoryName(personal) ?? personal;
        }

        var isPosixRoot = root.Length > 0 && root[0] == '/' && !root.StartsWith("//", StringComparison.Ordinal);
        var isDriveRoot = root.Length >= 2 && char.IsAsciiLetter(root[0]) && root[1] == ':';
        if ((remote && (isPosixRoot || isDriveRoot)) || (!OperatingSystem.IsWindows() && isDriveRoot))
        {
            var posix = OrcaPaths.Posix(root);
            var slash = posix.AsSpan().LastIndexOf('/');
            return slash > 0 ? posix[..slash] : isPosixRoot ? "/" : posix;
        }

        var estate = PathResolution.Resolve(root);
        return Path.GetDirectoryName(estate) ?? estate;
    }

    private static string StatusOf(SyncAction action) =>
        action.Applied ? "applied" : action.Action is "error" or "manual" ? action.Action : "planned";

    private static string OrNone(string value) => value.Length > 0 ? value : "(none)";

    // The policy beside the registry: <checkout>/config/orca.json.
    private string PolicyPath(string? config) =>
        string.IsNullOrEmpty(config)
            ? Path.Join(Path.GetDirectoryName(host.ManagedProjectsFile) ?? string.Empty, OrcaPolicy.FileName)
            : Path.GetFullPath(config);

    // A --config is the whole policy: nothing is laid over it.
    private string? PolicyOverlay(string? config) => string.IsNullOrEmpty(config) ? host.Overlay?.FileFor(OrcaPolicy.FileName) : null;

    private IReadOnlyList<ManagedRepoSpec> Projects() => ManagedProjects.Load(host.ManagedProjectsFile, host.ManagedProjectsOverlayFile);

    /// <summary>
    /// Each policy repo with a <c>base_ref</c>, read against its registered checkout, so the doctor can warn when the
    /// local branch Orca would otherwise start from is behind the remote-tracking ref.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, LocalBaseState>> LocalBaseAsync(
        OrcaPolicy policy, OrcaSnapshot snapshot, OrcaPaths paths, CancellationToken cancellationToken)
    {
        var byName = new Dictionary<string, OrcaRepo>(StringComparer.Ordinal);
        foreach (var repo in snapshot.Repos ?? [])
        {
            byName[repo.DisplayName] = repo;
        }

        var repos = policy.Repos
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value.BaseRef))
            .Select(pair => (
                Name: pair.Key,
                Path: byName.TryGetValue(pair.Key, out var repo)
                    ? repo.Path
                    : pair.Value.Path is { } path ? paths.RepoPath(path) : OrcaPaths.Posix(Path.Join(paths.EstateRoot, pair.Key)),
                BaseRef: pair.Value.BaseRef!))
            .ToList();
        return await OrcaBaseRef.InspectAsync(
            CodeGit, repos, cancellationToken, Math.Clamp(Environment.ProcessorCount, 1, 8)).ConfigureAwait(false);
    }

    // Git hardened under the configured code root (the personal folder's parent), never one derived from --root.
    private Git CodeGit => new(proc, Path.GetDirectoryName(PathResolution.Resolve(host.PersonalDir)) ?? host.PersonalDir);

    private OrcaPaths Paths(string? root)
    {
        var personal = PathResolution.Resolve(host.PersonalDir);
        var estate = PathResolution.Resolve(string.IsNullOrEmpty(root) ? personal : root);
        return new OrcaPaths(estate, Path.GetDirectoryName(personal) ?? personal, host.Home);
    }

    private async Task<(OrcaSnapshot Snapshot, OrcaLive Live)> SnapshotAsync(string? userData, CancellationToken cancellationToken)
    {
        var live = new OrcaLive(OrcaLive.TryConnect(orca.Locations.RuntimeMetadata(userData), orca.Exchange));
        var launch = await live.LaunchArgsAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = await OrcaProfile.SnapshotAsync(orca.Locations.ProfileDir(userData), new OrcaCliRunner(proc, userData), launch, cancellationToken).ConfigureAwait(false);
        return (snapshot, live);
    }

    private sealed record SyncArgs(bool Apply, string? Config, string? Repo, string? Root, string? OrcaData, bool Json);

    private sealed record AutomationsArgs(
        bool Apply,
        string? Dir,
        string? Root,
        string? Role,
        string? Os,
        string? Name,
        string? Environment,
        string? OrcaData,
        bool Json);
}
