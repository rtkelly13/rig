using System.CommandLine;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Core.Bots.Machines;

namespace Rig.Cli.Bots;

/// <summary>Executes <see cref="BotsCommand"/> and its subcommands.</summary>
internal sealed class BotsHandler(string defaultMachinesDocPath, TextWriter output, TextWriter error)
    : ICliHandler<BotsCommand>,
      ICliHandler<BotsCommand.DiagramCommand>
{
    /// <summary>The <c>bots</c> command tree.</summary>
    public static Command Build(string defaultMachinesDocPath, TextWriter output, TextWriter error)
    {
        var handler = new BotsHandler(defaultMachinesDocPath, output, error);
        return DeclarativeCommand.Build<BotsCommand>(new CliServices()
            .Handle<BotsCommand>(handler)
            .Handle<BotsCommand.DiagramCommand>(handler));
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

        var path = string.IsNullOrWhiteSpace(command.Path) ? defaultMachinesDocPath : command.Path;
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
}
