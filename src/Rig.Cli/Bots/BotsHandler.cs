using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Core.Bots;
using Rig.Core.Bots.Machines;
using Rig.Core.Processes;

namespace Rig.Cli.Bots;

/// <summary>Dependencies injected into <see cref="BotsHandler"/> from the composition root.</summary>
/// <param name="DefaultMachinesDocPath">Default path to <c>docs/factory/machines.md</c>.</param>
/// <param name="DefaultBotsConfigPath">Default path to <c>config/bots.json</c>.</param>
/// <param name="DbPath">Path to <c>rig.db</c> hosting <c>factory_events</c> and <c>factory_leases</c>.</param>
/// <param name="DefaultMemoryRepoPath">Default path to the <c>rtkelly-labs/estate-memory</c> Beads checkout.</param>
/// <param name="Proc">Process runner for Beads, GitHub, and Podman adapters.</param>
/// <param name="Clock">Clock used for ledger timestamps and lease expiry.</param>
/// <param name="GitHubOverride">Optional injected GitHub port for tests.</param>
/// <param name="SandboxOverride">Optional injected sandbox port for tests.</param>
/// <param name="MemoryOverride">Optional injected memory store for tests.</param>
/// <param name="FindExecutable">Optional PATH resolver for <c>bd</c> discovery.</param>
internal sealed record BotsHost(
    string DefaultMachinesDocPath,
    string DefaultBotsConfigPath,
    string DbPath,
    string? DefaultMemoryRepoPath,
    IProc Proc,
    TimeProvider Clock,
    IShepherdGitHubPort? GitHubOverride = null,
    IShepherdSandboxPort? SandboxOverride = null,
    IMemoryStore? MemoryOverride = null,
    Func<string, string?>? FindExecutable = null);

/// <summary>Executes <see cref="BotsCommand"/> and its subcommands.</summary>
internal sealed class BotsHandler(BotsHost host, TextWriter output, TextWriter error)
    : ICliHandler<BotsCommand>,
      ICliHandler<BotsCommand.DiagramCommand>,
      ICliHandler<BotsCommand.DoctorCommand>,
      ICliHandler<BotsCommand.RunCommand>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The <c>bots</c> command tree.</summary>
    public static Command Build(BotsHost host, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var handler = new BotsHandler(host, output, error);
        return DeclarativeCommand.Build<BotsCommand>(new CliServices()
            .Handle<BotsCommand>(handler)
            .Handle<BotsCommand.DiagramCommand>(handler)
            .Handle<BotsCommand.DoctorCommand>(handler)
            .Handle<BotsCommand.RunCommand>(handler));
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(BotsCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.DiagramCommand command, CliContext context)
    {
        if (!command.Check)
        {
            await output.WriteAsync((WorkMachineDiagram.Render() + "\n").AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }

        var path = string.IsNullOrWhiteSpace(command.Path) ? host.DefaultMachinesDocPath : command.Path;
        if (!File.Exists(path))
        {
            await error.WriteAsync($"rig bots diagram: file not found: {path.Replace('\\', '/')}\n".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }

        var markdown = await File.ReadAllTextAsync(path, context.CancellationToken).ConfigureAwait(false);
        var check = WorkMachineDiagram.CheckDocument(markdown);
        if (check.IsMatch)
        {
            await output.WriteAsync($"{check.Message}\n".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }

        await error.WriteAsync($"{check.Message}\n".AsMemory(), context.CancellationToken).ConfigureAwait(false);
        return (int)ExitCode.Drift;
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.DoctorCommand command, CliContext context)
    {
        var configPath = string.IsNullOrWhiteSpace(command.ConfigPath) ? host.DefaultBotsConfigPath : command.ConfigPath;
        if (!File.Exists(configPath))
        {
            await error.WriteAsync($"rig bots doctor: config file not found: {configPath.Replace('\\', '/')}\n".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }

        BotFleetDoctorReport report;
        try
        {
            report = BotFleetDoctor.ValidateFile(configPath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            await error.WriteAsync($"rig bots doctor: invalid config: {ex.Message}\n".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }

        if (command.AsJson)
        {
            var payload = new DoctorJsonRow(report.IsHealthy, report.Bots.Count, report.Findings);
            await output.WriteAsync((JsonSerializer.Serialize(payload, JsonOptions) + "\n").AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return report.IsHealthy ? (int)ExitCode.Clean : (int)ExitCode.Drift;
        }

        if (report.IsHealthy)
        {
            await output.WriteAsync(
                string.Create(CultureInfo.InvariantCulture, $"bots doctor: OK ({report.Bots.Count} bot(s) validated, 0 findings)\n").AsMemory(),
                context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }

        foreach (var finding in report.Findings)
        {
            var botLabel = finding.BotId ?? "fleet";
            await error.WriteAsync(
                $"[{finding.Severity}] {finding.Code} ({botLabel}): {finding.Message}\n".AsMemory(),
                context.CancellationToken).ConfigureAwait(false);
        }

        return (int)ExitCode.Drift;
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(BotsCommand.RunCommand command, CliContext context)
    {
        var configPath = string.IsNullOrWhiteSpace(command.ConfigPath) ? host.DefaultBotsConfigPath : command.ConfigPath;
        if (!File.Exists(configPath))
        {
            await error.WriteAsync($"rig bots run: config file not found: {configPath.Replace('\\', '/')}\n".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }

        BotFleetConfig fleetConfig;
        try
        {
            fleetConfig = BotFleetConfig.Load(configPath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            await error.WriteAsync($"rig bots run: invalid config: {ex.Message}\n".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }

        var memoryRepo = string.IsNullOrWhiteSpace(command.MemoryRepo) ? host.DefaultMemoryRepoPath : command.MemoryRepo;
        var memory = host.MemoryOverride ?? MemoryStoreFactory.Resolve(host.Proc, memoryRepo, host.DbPath, host.FindExecutable, clock: host.Clock);
        var github = host.GitHubOverride ?? new GhShepherdGitHubPort(host.Proc);
        var sandbox = host.SandboxOverride ?? new PodmanShepherdSandbox(host.Proc);
        var ledger = new FactoryEventLedger(host.DbPath, host.Clock);
        var leases = new FactoryLeaseStore(host.DbPath, host.Clock);
        var runner = new FactoryHostRunner(ledger, leases, github, sandbox, memory, host.Clock);

        var repoRoot = InferRepoRoot(configPath);
        FactoryRunResult result;
        try
        {
            result = await runner.RunAsync(
                fleetConfig,
                command.Bot,
                command.Target,
                new FactoryHostRunOptions(DryRun: command.DryRun, RepoRoot: repoRoot),
                context.CancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            await error.WriteAsync($"rig bots run: {ex.Message}\n".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        if (command.AsJson)
        {
            await output.WriteAsync((JsonSerializer.Serialize(result, JsonOptions) + "\n").AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return result.ExitCode;
        }

        var targetWriter = result.ExitCode == 0 ? output : error;
        await targetWriter.WriteAsync(
            $"bots run [{result.Status}] bot={result.BotId} target={result.Target} phase={result.FinalPhase} memory={result.MemoryBackend}: {result.Detail}\n".AsMemory(),
            context.CancellationToken).ConfigureAwait(false);
        return result.ExitCode;
    }

    private static string? InferRepoRoot(string configPath)
    {
        var full = Path.GetFullPath(configPath);
        var dir = Path.GetDirectoryName(full);
        if (dir is null)
        {
            return null;
        }

        var parent = Directory.GetParent(dir);
        return Path.GetFileName(dir).Equals("config", StringComparison.OrdinalIgnoreCase) && parent is not null
            ? parent.FullName
            : dir;
    }

    private sealed record DoctorJsonRow(bool Healthy, int BotCount, IReadOnlyList<BotDoctorFinding> Findings);
}
