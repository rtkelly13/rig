using System.CommandLine;
using System.Text.Json;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Core.Devenv;
using Rig.Core.Processes;
using Rig.Core.Reconciliation;
using Rig.Core.Text;

namespace Rig.Cli.Devenv;

/// <summary>Executes <see cref="ExclusionsCommand"/> using <see cref="ChurnExclusionReconciler"/>.</summary>
internal sealed class ExclusionsHandler(DevenvHost host, IProc proc, TextWriter output, TextWriter error)
    : ICliHandler<ExclusionsCommand>
{
    /// <summary>Builds the declarative <c>exclusions</c> subcommand.</summary>
    public static Command Build(DevenvHost host, IProc proc, TextWriter output, TextWriter error)
    {
        var handler = new ExclusionsHandler(host, proc, output, error);
        return DeclarativeCommand.Build<ExclusionsCommand>(new CliServices().Handle<ExclusionsCommand>(handler));
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(ExclusionsCommand command, CliContext context)
    {
        ReconciliationOptions options;
        try
        {
            options = ReconciliationOptions.FromFlags(command.DryRun, command.Apply, command.AsJson);
        }
        catch (ArgumentException ex)
        {
            await error.WriteLineAsync($"rig devenv exclusions: {ex.Message}").ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var platform = host.Windows ? ExclusionPlatform.Windows
            : host.MacOS ? ExclusionPlatform.MacOs
            : ExclusionPlatform.Linux;
        var home = string.IsNullOrWhiteSpace(command.Home) ? host.Home : command.Home;
        var ownHome = string.Equals(home, host.Home, StringComparison.Ordinal);
        var codeRoot = ownHome ? host.CodeRoot : host.LayoutFor(home).CodeRoot;
        var localAppData = ownHome ? host.LocalAppData : null;
        var xdgDataHome = ownHome ? host.XdgDataHome : null;
        var xdgCacheHome = ownHome ? host.XdgCacheHome : null;
        var xdgConfigHome = ownHome ? host.ConfigHome : null;

        var target = new ExclusionTarget(
            platform,
            home,
            codeRoot,
            localAppData,
            xdgDataHome,
            xdgCacheHome,
            IncludeProcesses: command.Processes);

        var port = host.ExclusionsPort ?? new SystemChurnExclusionPort(
            proc,
            host.Find,
            home: home,
            xdgConfigHome: xdgConfigHome);
        var reconciler = new ChurnExclusionReconciler(port);
        var run = await reconciler.RunAsync(target, options.Apply, CancellationToken.None).ConfigureAwait(false);

        var rendered = options.Json
            ? JsonSerializer.Serialize(ExclusionsJsonReport.From(run), JsonOutputOptions.SnakeCaseIndented) + "\n"
            : ExclusionsText.Render(run);
        await output.WriteAsync(rendered).ConfigureAwait(false);
        return (int)run.ExitCode;
    }
}

/// <summary>JSON payload emitted by <c>rig devenv exclusions --json</c>.</summary>
internal sealed record ExclusionsJsonReport(
    string Platform,
    bool Applied,
    bool IsAdmin,
    bool HasDrift,
    int ExitCode,
    IReadOnlyList<ExclusionsJsonChange> Changes,
    IReadOnlyList<string> ElevatedCommands,
    IReadOnlyList<string> Hints,
    IReadOnlyList<string> Errors)
{
    public static ExclusionsJsonReport From(ExclusionRun run) => new(
        ExclusionsText.PlatformName(run.Plan.Platform),
        run.Applied,
        run.Plan.IsAdmin,
        run.Plan.HasPendingDrift,
        (int)run.ExitCode,
        [.. run.Plan.Changes.Select(c => new ExclusionsJsonChange(
            ExclusionsText.CategoryName(c.Category),
            c.Subject,
            ReconciliationRunner.Name(c.Kind),
            c.Detail,
            c.RequiresElevation,
            c.ManualCommand))],
        run.Plan.ElevatedCommands,
        run.Plan.Hints,
        run.Plan.Errors);
}

/// <summary>One exclusion row inside <see cref="ExclusionsJsonReport"/>.</summary>
internal sealed record ExclusionsJsonChange(
    string Category,
    string Subject,
    string Kind,
    string Detail,
    bool RequiresElevation,
    string? ManualCommand);
