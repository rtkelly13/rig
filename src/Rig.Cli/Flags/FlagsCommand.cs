using System.CommandLine;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Cli.Rendering;
using Rig.Core;
using Rig.Core.Flags;

namespace Rig.Cli.Flags;

/// <summary>
/// <c>rig flags</c>: list the feature flags and store overrides in <c>rig.db</c>.
/// Messages, unknown-flag errors included, go to stdout.
/// </summary>
[CliCommand(Name = "flags", Description = "Feature flags shared across the rig stack (defaults in code, overrides in rig.db).")]
internal sealed class FlagsCommand(ICliHandler<FlagsCommand> handler)
{
    /// <summary>A flag name that is not declared exits with this.</summary>
    public const int UnknownExit = 1;

    /// <summary>The <c>flags</c> command.</summary>
    public static Command Build(FlagStore store, TextWriter output, TextWriter error) =>
        DeclarativeCommand.Build<FlagsCommand>(new CliServices()
            .Handle<FlagsCommand>(_ => DeclarativeCommand.RequireSubcommand(error))
            .Handle<ListCommand>(_ => List(store, output))
            .Handle<EnableCommand>(cmd => Report(output, cmd.Name, name =>
            {
                store.Set(name, true);
                return $"{name}: on (stored override)";
            }))
            .Handle<DisableCommand>(cmd => Report(output, cmd.Name, name =>
            {
                store.Set(name, false);
                return $"{name}: off (stored override)";
            }))
            .Handle<ResetCommand>(cmd => Report(output, cmd.Name, name =>
                $"{name}: {(store.Clear(name) ? "override removed" : "no override stored")}")));

    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);

    private static string OnOff(bool value) => value ? "on" : "off";

    private static int List(FlagStore store, TextWriter output)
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

        output.Write(table.Render());
        return (int)ExitCode.Clean;
    }

    private static int Report(TextWriter output, string name, Func<string, string> run)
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

    /// <summary><c>rig flags list</c>.</summary>
    [CliCommand(Name = "list", Description = "Show every flag, its default, any stored override and the effective state.")]
    internal sealed class ListCommand(ICliHandler<ListCommand> handler)
    {
        /// <summary>The table: one row per declared flag.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);
    }

    /// <summary><c>rig flags enable</c>.</summary>
    [CliCommand(Name = "enable", Description = "Store an override switching the flag on.")]
    internal sealed class EnableCommand(ICliHandler<EnableCommand> handler)
    {
        /// <summary>The declared flag to act on.</summary>
        [CliArgument(Name = "name", Description = "Flag name")]
        public string Name { get; set; } = null!;

        /// <summary>Stores the override and says what it stored.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);
    }

    /// <summary><c>rig flags disable</c>.</summary>
    [CliCommand(Name = "disable", Description = "Store an override switching the flag off.")]
    internal sealed class DisableCommand(ICliHandler<DisableCommand> handler)
    {
        /// <summary>The declared flag to act on.</summary>
        [CliArgument(Name = "name", Description = "Flag name")]
        public string Name { get; set; } = null!;

        /// <summary>Stores the override and says what it stored.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);
    }

    /// <summary><c>rig flags reset</c>.</summary>
    [CliCommand(Name = "reset", Description = "Remove the stored override so the default applies.")]
    internal sealed class ResetCommand(ICliHandler<ResetCommand> handler)
    {
        /// <summary>The declared flag to act on.</summary>
        [CliArgument(Name = "name", Description = "Flag name")]
        public string Name { get; set; } = null!;

        /// <summary>Clears the override and says whether there was one.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);
    }
}
