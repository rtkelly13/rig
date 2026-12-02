using System.CommandLine;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Cli.Rendering;
using Rig.Core;
using Rig.Core.Flags;

namespace Rig.Cli.Flags;

/// <summary>Executes <see cref="FlagsCommand"/> and its subcommands.</summary>
internal sealed class FlagsHandler(FlagStore store, TextWriter output, TextWriter error)
    : ICliHandler<FlagsCommand>,
      ICliHandler<FlagsCommand.ListCommand>,
      ICliHandler<FlagsCommand.EnableCommand>,
      ICliHandler<FlagsCommand.DisableCommand>,
      ICliHandler<FlagsCommand.ResetCommand>
{
    /// <summary>A flag name that is not declared exits with this.</summary>
    public const int UnknownExit = 1;

    /// <summary>The <c>flags</c> command.</summary>
    public static Command Build(FlagStore store, TextWriter output, TextWriter error)
    {
        var handler = new FlagsHandler(store, output, error);
        return DeclarativeCommand.Build<FlagsCommand>(new CliServices()
            .Handle<FlagsCommand>(handler)
            .Handle<FlagsCommand.ListCommand>(handler)
            .Handle<FlagsCommand.EnableCommand>(handler)
            .Handle<FlagsCommand.DisableCommand>(handler)
            .Handle<FlagsCommand.ResetCommand>(handler));
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(FlagsCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public async Task<int> HandleAsync(FlagsCommand.ListCommand command, CliContext context)
    {
        var table = new TextTable(
            null,
            [("Flag", false), ("Effective", false), ("Default", false), ("Override", false), ("Description", false)]);
        foreach (var state in store.States())
        {
            table.Add(
                state.Flag.Name,
                OnOff(state.Enabled),
                OnOff(state.Flag.Default),
                state.Override is { } on ? OnOff(on) : "-",
                state.Flag.Description);
        }

        await output.WriteAsync(table.Render().AsMemory(), context.CancellationToken).ConfigureAwait(false);
        return (int)ExitCode.Clean;
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(FlagsCommand.EnableCommand command, CliContext context) =>
        Task.FromResult(Report(command.Name, name =>
        {
            store.Set(name, true);
            return $"{name}: on (stored override)";
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(FlagsCommand.DisableCommand command, CliContext context) =>
        Task.FromResult(Report(command.Name, name =>
        {
            store.Set(name, false);
            return $"{name}: off (stored override)";
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(FlagsCommand.ResetCommand command, CliContext context) =>
        Task.FromResult(Report(command.Name, name =>
            $"{name}: {(store.Clear(name) ? "override removed" : "no override stored")}"));

    private static string OnOff(bool value) => value ? "on" : "off";

    private int Report(string name, Func<string, string> run)
    {
        try
        {
            output.Write(run(name) + "\n");
            return (int)ExitCode.Clean;
        }
        catch (UnknownFlagException e)
        {
            output.Write(e.Message + "\n");
            return UnknownExit;
        }
    }
}
