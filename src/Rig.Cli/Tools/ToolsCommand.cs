#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rig.Core.Processes;
using Rig.Core.Storage;
using Rig.Core.Text;
using Rig.Core.Tools;

namespace Rig.Cli.Tools;

/// <summary>Where <c>rig tools db</c> reads and writes the shared SQLite database.</summary>
/// <param name="DbPath">The shared <c>rig.db</c>.</param>
/// <param name="BackupDir">Where <c>db backup</c> writes its copies, normally <c>&lt;app data&gt;/backups</c>.</param>
/// <param name="Clock">The clock a backup's timestamp comes from.</param>
/// <param name="Http">Optional HTTP client override used by <c>db pull</c> in tests.</param>
internal sealed record DatabaseToolHost(string DbPath, string BackupDir, TimeProvider Clock, HttpClient? Http = null);

/// <summary>
/// <c>rig tools</c>: the background service lifecycle (<c>install</c>, <c>ensure</c>, <c>uninstall</c>, <c>status</c>) for
/// the web dashboard, MCP server, desktop restore and OTel collector, plus the shared SQLite database's
/// <c>status</c>, <c>migrate</c> and <c>backup</c>. The <c>rig web</c> subcommands are aliases here.
/// </summary>
/// <param name="services">Installs and reports services on this machine's platform.</param>
/// <param name="database">Where the shared database and its backups live.</param>
/// <param name="output">Where reports go.</param>
/// <param name="error">Where failures go.</param>
internal sealed class ToolsCommand(ServiceHost services, DatabaseToolHost database, TextWriter output, TextWriter error)
{
    /// <summary>An unknown target or an unusable option exits with this.</summary>
    public const int UsageExit = 2;

    /// <summary>A failed install, ensure, uninstall or database operation exits with this.</summary>
    public const int FailureExit = 1;

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The <c>tools</c> command.</summary>
    public Command Build()
    {
        var target = new Argument<string>("target")
        {
            Description = $"Service to act on: {Targets}.",
        };
        var installPreview = PreviewOption();
        var installPort = PortOption();
        var installLauncher = LauncherOption();
        var installPythonw = PythonwOption();
        var install = new Command("install", "Register and start a background service: a LaunchAgent, a logon task or a systemd user unit.")
        {
            target, installPreview, installPort, installLauncher, installPythonw,
        };
        install.SetAction((parsed, cancellationToken) => InstallAsync(
            parsed.GetRequiredValue(target),
            parsed.GetValue(installPreview),
            parsed.GetValue(installPort),
            Launching(parsed.GetRequiredValue(installLauncher), parsed.GetValue(installPythonw)),
            cancellationToken));

        var ensureTarget = new Argument<string>("target")
        {
            Description = $"Service to leave answering: {Targets}.",
        };
        var ensurePort = PortOption();
        var ensureTimeout = TimeoutOption();
        var ensureLauncher = LauncherOption();
        var ensurePythonw = PythonwOption();
        var ensure = new Command("ensure", "Start a service only when its port is not answering, then wait until it is.")
        {
            ensureTarget, ensurePort, ensureTimeout, ensureLauncher, ensurePythonw,
        };
        ensure.SetAction((parsed, cancellationToken) => EnsureAsync(
            parsed.GetRequiredValue(ensureTarget),
            parsed.GetValue(ensurePort),
            parsed.GetValue(ensureTimeout),
            Launching(parsed.GetRequiredValue(ensureLauncher), parsed.GetValue(ensurePythonw)),
            cancellationToken));

        var uninstallTarget = new Argument<string>("target")
        {
            Description = $"Service to remove: {Targets}.",
        };
        var uninstallPreview = PreviewOption();
        var uninstall = new Command("uninstall", "Unload and remove a service's plist, task or systemd unit.") { uninstallTarget, uninstallPreview };
        uninstall.SetAction((parsed, cancellationToken) => UninstallAsync(
            parsed.GetRequiredValue(uninstallTarget), parsed.GetValue(uninstallPreview), cancellationToken));

        var statusTarget = new Argument<string?>("target")
        {
            Description = "Service to inspect. Default: every service.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var status = new Command("status", "Whether each service is installed, running and listening on its port.") { statusTarget };
        status.SetAction((parsed, cancellationToken) => StatusAsync(parsed.GetValue(statusTarget), cancellationToken));

        return new Command("tools", "Background service lifecycle and shared SQLite database maintenance.")
        {
            install,
            ensure,
            uninstall,
            status,
            Database(),
        };
    }

    /// <summary>The <c>rig web install|ensure|uninstall|backup|migrate|db-status</c> aliases.</summary>
    public IReadOnlyList<Command> BuildWebAliases()
    {
        var installPreview = PreviewOption();
        var installPort = PortOption();
        var installLauncher = LauncherOption();
        var installPythonw = PythonwOption();
        var install = new Command("install", "Register and start the web dashboard (alias for `rig tools install web`).")
        {
            installPreview, installPort, installLauncher, installPythonw,
        };
        install.SetAction((parsed, cancellationToken) => InstallFixedAsync(
            ServiceTarget.Web,
            parsed.GetValue(installPreview),
            parsed.GetValue(installPort),
            Launching(parsed.GetRequiredValue(installLauncher), parsed.GetValue(installPythonw)),
            cancellationToken));

        var ensurePort = PortOption();
        var ensureTimeout = TimeoutOption();
        var ensureLauncher = LauncherOption();
        var ensurePythonw = PythonwOption();
        var ensure = new Command("ensure", "Start the web dashboard only when nothing answers, then wait (alias for `rig tools ensure web`).")
        {
            ensurePort, ensureTimeout, ensureLauncher, ensurePythonw,
        };
        ensure.SetAction((parsed, cancellationToken) => EnsureFixedAsync(
            ServiceTarget.Web,
            parsed.GetValue(ensurePort),
            parsed.GetValue(ensureTimeout),
            Launching(parsed.GetRequiredValue(ensureLauncher), parsed.GetValue(ensurePythonw)),
            cancellationToken));

        var uninstallPreview = PreviewOption();
        var uninstall = new Command("uninstall", "Unload and remove the web dashboard service (alias for `rig tools uninstall web`).") { uninstallPreview };
        uninstall.SetAction((parsed, cancellationToken) => UninstallFixedAsync(
            ServiceTarget.Web, parsed.GetValue(uninstallPreview), cancellationToken));

        var backup = new Command("backup", "Back up the shared SQLite database (alias for `rig tools db backup`).");
        backup.SetAction((_, cancellationToken) => BackupAsync(cancellationToken));
        var migrate = new Command("migrate", "Apply pending SQLite migrations (alias for `rig tools db migrate`).");
        migrate.SetAction((_, cancellationToken) => MigrateAsync(cancellationToken));
        var dbStatus = new Command("db-status", "Report the SQLite schema version and applied migrations (alias for `rig tools db status`).");
        dbStatus.SetAction((_, cancellationToken) => DatabaseStatusAsync(cancellationToken));
        return [install, ensure, uninstall, backup, migrate, dbStatus];
    }

    private Command Database()
    {
        var status = new Command("status", "Print the database path, its schema version and every applied migration.");
        status.SetAction((_, cancellationToken) => DatabaseStatusAsync(cancellationToken));
        var migrate = new Command("migrate", "Apply every pending SQLite migration.");
        migrate.SetAction((_, cancellationToken) => MigrateAsync(cancellationToken));
        var backup = new Command("backup", "Copy the database into backups/ with an ISO-8601 timestamp.");
        backup.SetAction((_, cancellationToken) => BackupAsync(cancellationToken));

        var remoteOpt = new Option<string>("--remote") { Description = "Base URL or snapshot URL of the remote rig web server.", Required = true };
        var replicaOpt = new Option<string?>("--replica") { Description = "Local read-only replica path (default: <db dir>/replica/rig-remote.db)." };
        var backupDirOpt = new Option<string?>("--backup-dir") { Description = "Optional directory (e.g. Google Drive) to copy verified snapshots into." };
        var jsonOpt = new Option<bool>("--json") { Description = "Emit machine-readable JSON." };
        var pull = new Command("pull", "Pull an ETag-gated online snapshot from a remote rig web server into a local read-only replica.")
        {
            remoteOpt,
            replicaOpt,
            backupDirOpt,
            jsonOpt,
        };
        pull.SetAction((parsed, cancellationToken) => PullReplicaAsync(
            parsed.GetRequiredValue(remoteOpt),
            parsed.GetValue(replicaOpt),
            parsed.GetValue(backupDirOpt),
            parsed.GetValue(jsonOpt),
            cancellationToken));

        return new Command("db", "The shared SQLite database: status, pending migrations, backups, and remote replica pulls.")
        {
            status,
            migrate,
            backup,
            pull,
        };
    }

    private static string Targets => string.Join(", ", ServiceTarget.All.Select(t => t.Name));

    private static Option<bool> PreviewOption() =>
        new("--preview") { Description = "Use the preview environment and its port." };

    private static Option<int?> PortOption() =>
        new("--port", "-p") { Description = "Port override for the service." };

    private static Option<string> LauncherOption()
    {
        var option = new Option<string>("--launcher")
        {
            Description = "Windows: how the logon task starts rig. pythonw opens no window; direct needs no Python but flashes a console briefly.",
            DefaultValueFactory = _ => "pythonw",
        };
        option.AcceptOnlyFromAmong("pythonw", "direct");
        return option;
    }

    private static Option<string?> PythonwOption() =>
        new("--pythonw") { Description = "Windows: the pythonw.exe that starts rig. Default: uv's managed Python." };

    // The services as this install starts them: through the named pythonw, uv's (the host's default), or rig directly.
    private ServiceHost Launching(string launcher, string? pythonw) => launcher == "direct"
        ? services with { Pythonw = null }
        : pythonw is null ? services : services with { Pythonw = _ => Task.FromResult<string?>(pythonw) };

    private static Option<double> TimeoutOption() =>
        new("--timeout") { Description = "Seconds to wait for the service to answer.", DefaultValueFactory = _ => DefaultTimeout.TotalSeconds };

    private async Task<int> InstallAsync(string name, bool preview, int? port, ServiceHost launching, CancellationToken cancellationToken)
    {
        if (Target(name) is not { } target)
        {
            return Unknown(name);
        }

        return await InstallFixedAsync(target, preview, port, launching, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> EnsureAsync(string name, int? port, double timeout, ServiceHost launching, CancellationToken cancellationToken)
    {
        if (Target(name) is not { } target)
        {
            return Unknown(name);
        }

        return await EnsureFixedAsync(target, port, timeout, launching, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> UninstallAsync(string name, bool preview, CancellationToken cancellationToken)
    {
        if (Target(name) is not { } target)
        {
            return Unknown(name);
        }

        return await UninstallFixedAsync(target, preview, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> InstallFixedAsync(ServiceTarget target, bool preview, int? port, ServiceHost launching, CancellationToken cancellationToken)
    {
        try
        {
            var result = await new ServiceManager(launching).InstallAsync(target, preview, port, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync(result.Message, cancellationToken).ConfigureAwait(false);
            return 0;
        }
        catch (Exception e) when (e is ProcException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await error.WriteLineAsync($"rig tools install {target.Name}: {e.Message}", cancellationToken).ConfigureAwait(false);
            return FailureExit;
        }
    }

    private async Task<int> EnsureFixedAsync(ServiceTarget target, int? port, double timeout, ServiceHost launching, CancellationToken cancellationToken)
    {
        var wait = TimeSpan.FromSeconds(timeout);
        try
        {
            var answering = await new ServiceManager(launching).EnsureAsync(target, port, wait, cancellationToken).ConfigureAwait(false);
            var effectivePort = target.Port(preview: false, port);
            if (!answering)
            {
                await error.WriteLineAsync(
                    $"{target.DisplayName} did not answer on port {effectivePort?.ToString(CultureInfo.InvariantCulture) ?? "?"} within {timeout.ToString("g", CultureInfo.InvariantCulture)}s.", cancellationToken)
                    .ConfigureAwait(false);
                return FailureExit;
            }

            await output.WriteLineAsync(effectivePort is { } listening
                ? $"{target.DisplayName} answering on http://127.0.0.1:{listening.ToString(CultureInfo.InvariantCulture)}"
                : $"{target.DisplayName} started.", cancellationToken).ConfigureAwait(false);
            return 0;
        }
        catch (Exception e) when (e is ProcException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await error.WriteLineAsync($"rig tools ensure {target.Name}: {e.Message}", cancellationToken).ConfigureAwait(false);
            return FailureExit;
        }
    }

    private async Task<int> UninstallFixedAsync(ServiceTarget target, bool preview, CancellationToken cancellationToken)
    {
        try
        {
            var result = await new ServiceManager(services).UninstallAsync(target, preview, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync(result.Message, cancellationToken).ConfigureAwait(false);
            return 0;
        }
        catch (Exception e) when (e is ProcException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await error.WriteLineAsync($"rig tools uninstall {target.Name}: {e.Message}", cancellationToken).ConfigureAwait(false);
            return FailureExit;
        }
    }

    private async Task<int> StatusAsync(string? name, CancellationToken cancellationToken)
    {
        ServiceTarget[] targets;
        if (name is null)
        {
            targets = [.. ServiceTarget.All];
        }
        else if (Target(name) is { } target)
        {
            targets = [target];
        }
        else
        {
            return Unknown(name);
        }

        var manager = new ServiceManager(services);
        foreach (var target in targets)
        {
            try
            {
                var status = await manager.StatusAsync(target, preview: false, port: null, cancellationToken).ConfigureAwait(false);
                var installed = status.Installed ? "installed" : "not installed";
                var running = status.Running ? "running" : "stopped";
                var listening = status.Listening is { } open
                    ? open
                        ? $", listening on {status.Port?.ToString(CultureInfo.InvariantCulture)}"
                        : $", not listening on {status.Port?.ToString(CultureInfo.InvariantCulture)}"
                    : string.Empty;
                await output.WriteLineAsync($"{target.Name}: {installed}, {running}{listening}", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is ProcException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                await error.WriteLineAsync($"rig tools status {target.Name}: {e.Message}", cancellationToken).ConfigureAwait(false);
                return FailureExit;
            }
        }

        return 0;
    }

    private async Task<int> DatabaseStatusAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var state = RigDatabase.Inspect(database.DbPath);
            await output.WriteLineAsync($"Database Path: {database.DbPath}", cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"Current Schema Version: {state.Version.ToString(CultureInfo.InvariantCulture)}", cancellationToken).ConfigureAwait(false);
            if (state.Applied.Count == 0)
            {
                await output.WriteLineAsync("No migrations have been recorded yet.", cancellationToken).ConfigureAwait(false);
                return 0;
            }

            await output.WriteLineAsync("Applied Schema Migrations", cancellationToken).ConfigureAwait(false);
            var rows = state.Applied.Select(m => (Version: m.Version.ToString(CultureInfo.InvariantCulture), m.Name, m.AppliedAt)).ToArray();
            var versionWidth = Math.Max("Version".Length, rows.Max(r => r.Version.Length));
            var nameWidth = Math.Max("Name".Length, rows.Max(r => r.Name.Length));
            await output.WriteLineAsync($"{Pad("Version", versionWidth)}  {Pad("Name", nameWidth)}  Applied At", cancellationToken).ConfigureAwait(false);
            foreach (var (version, migrationName, appliedAt) in rows)
            {
                await output.WriteLineAsync($"{Pad(version, versionWidth)}  {Pad(migrationName, nameWidth)}  {appliedAt}", cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or SqliteException)
        {
            await error.WriteLineAsync($"rig tools db status: {e.Message}", cancellationToken).ConfigureAwait(false);
            return FailureExit;
        }
    }

    private async Task<int> MigrateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var applied = RigDatabase.Migrate(database.DbPath, database.Clock);
            await output.WriteLineAsync($"Migrations applied: {applied.ToString(CultureInfo.InvariantCulture)} on {database.DbPath}", cancellationToken).ConfigureAwait(false);
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or SqliteException)
        {
            await error.WriteLineAsync($"rig tools db migrate: {e.Message}", cancellationToken).ConfigureAwait(false);
            return FailureExit;
        }
    }

    private async Task<int> BackupAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var path = RigDatabase.Backup(database.DbPath, database.BackupDir, database.Clock);
            await output.WriteLineAsync($"Database backup created: {path}", cancellationToken).ConfigureAwait(false);
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            await error.WriteLineAsync($"rig tools db backup: {e.Message}", cancellationToken).ConfigureAwait(false);
            return FailureExit;
        }
    }

    private async Task<int> PullReplicaAsync(
        string remote,
        string? replicaOverride,
        string? backupDir,
        bool json,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(remote, UriKind.Absolute, out var baseUri) || baseUri.Scheme is not ("http" or "https"))
        {
            await error.WriteLineAsync($"rig tools db pull: invalid --remote URL '{remote}'.", cancellationToken).ConfigureAwait(false);
            return UsageExit;
        }

        var snapshotUri = baseUri.AbsolutePath.EndsWith("/api/db/snapshot", StringComparison.OrdinalIgnoreCase)
            ? baseUri
            : new Uri(baseUri.ToString().TrimEnd('/') + "/api/db/snapshot", UriKind.Absolute);
        var replicaPath = replicaOverride ?? Path.Join(Path.GetDirectoryName(Path.GetFullPath(database.DbPath))!, "replica", "rig-remote.db");

        HttpClient? owned = null;
        try
        {
            var client = database.Http ?? (owned = new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
            var result = await ReplicaSync.PullAsync(client, snapshotUri, replicaPath, backupDir, database.Clock, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (json)
            {
                await output.WriteAsync((JsonSerializer.Serialize(result, JsonOutputOptions.SnakeCaseIndented) + "\n").AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            else if (!result.Updated)
            {
                await output.WriteLineAsync($"Replica up to date ({result.ReplicaPath}, synced {result.SyncedAt}).", cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var backupNote = result.BackupCopyPath is not null ? $" · backup: {result.BackupCopyPath}" : string.Empty;
                await output.WriteLineAsync($"Replica updated: {result.ReplicaPath} ({result.Bytes.ToString(CultureInfo.InvariantCulture)} bytes){backupNote}", cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException)
        {
            await error.WriteLineAsync($"rig tools db pull: {e.Message}", cancellationToken).ConfigureAwait(false);
            return FailureExit;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    private static ServiceTarget? Target(string name) => ServiceTarget.Find(name);

    private int Unknown(string name)
    {
        error.WriteLine($"Unknown target '{name}'. Choose {Targets}.");
        return UsageExit;
    }

    private static string Pad(string value, int width) => value.PadRight(width, ' ');
}
