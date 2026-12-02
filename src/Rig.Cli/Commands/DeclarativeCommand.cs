using System.CommandLine;
using System.CommandLine.Invocation;
using DotMake.CommandLine;
using Rig.Core;

namespace Rig.Cli.Commands;

/// <summary>
/// Turns one DotMake declaration (ADR 0023) into the command rig composes. rig's root is still stitched in
/// <see cref="RigApp"/> by hand, so a declaration is built as one named sub-command — never a process root, which would
/// take its name from the executable — and wired to its services via DotMake's built-in DI.
/// </summary>
internal static class DeclarativeCommand
{
    // Registration is global to DotMake, and tests build their commands in parallel.
    private static readonly Lock Gate = new();

    /// <summary>
    /// The command <typeparamref name="T"/> and all of its nested subcommands, resolved through DotMake's built-in DI
    /// against the shallow <paramref name="services"/> map when invoked.
    /// </summary>
    /// <typeparam name="T">The declaration: a class carrying <see cref="CliCommandAttribute"/>.</typeparam>
    /// <param name="services">The shallow service map for this command tree.</param>
    /// <returns>The built command, with its nested subcommands attached.</returns>
    internal static Command Build<T>(IServiceProvider services)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(services);
        Command command;
        lock (Gate)
        {
            // Built as a sub-command, not a process root: a root takes its name from the executable, not the attribute.
            CliCommandBuilder.RegisterAsChild(typeof(DeclarativeCommand), typeof(T));

            // DotMake notes each command's name on its parent namer, so the namer is fresh per build: rig builds its
            // tree more than once (once to decide dispatch and once to run) and a shared namer would call the second
            // one a name clash.
            var anchor = new Anchor();
            var context = new CliBindingContext();
            context.NamerMap[anchor] = new CliNamer(
                CliNameAutoGenerate.None,
                CliNameCasingConvention.KebabCase,
                CliNamePrefixConvention.DoubleHyphen,
                CliNameAutoGenerate.None,
                CliNamePrefixConvention.SingleHyphen,
                null);
            command = BuildTree(CliCommandBuilder.Get<T>(), context, anchor);
        }

        ScopeActions(command, services);
        return command;
    }

    private static Command BuildTree(CliCommandBuilder builder, CliBindingContext context, CliCommandBuilder parent)
    {
        var command = builder.BuildWithParent(context, parent);
        foreach (var child in CliCommandBuilder.GetChildren(builder.DefinitionType))
        {
            command.Subcommands.Add(BuildTree(child, context, builder));
        }

        return command;
    }

    private static void ScopeActions(Command command, IServiceProvider services)
    {
        command.Action = command.Action switch
        {
            SynchronousCommandLineAction sync => new ScopedSyncAction(sync, services),
            AsynchronousCommandLineAction async => new ScopedAsyncAction(async, services),
            var other => other,
        };
        foreach (var child in command.Subcommands)
        {
            ScopeActions(child, services);
        }
    }

    private sealed class ScopedSyncAction(SynchronousCommandLineAction inner, IServiceProvider services) : SynchronousCommandLineAction
    {
        public override int Invoke(ParseResult parseResult)
        {
            using var scope = CliServices.Use(services);
            return inner.Invoke(parseResult);
        }
    }

    private sealed class ScopedAsyncAction(AsynchronousCommandLineAction inner, IServiceProvider services) : AsynchronousCommandLineAction
    {
        public override async Task<int> InvokeAsync(ParseResult parseResult, CancellationToken cancellationToken = default)
        {
            using var scope = CliServices.Use(services);
            return await inner.InvokeAsync(parseResult, cancellationToken).ConfigureAwait(false);
        }
    }

    // The anchor only lends its namer to the declaration built under it. Each command gets a fresh one so that two
    // independent builds of the same tree — RigApp builds one to decide dispatch and one to run — never conflict.
    private sealed class Anchor : CliCommandBuilder
    {
        protected override Command DoBuild(CliBindingContext bindingContext) =>
            throw new NotSupportedException("The naming anchor builds no command of its own.");
    }

    /// <summary>
    /// What a command group prints when it is named without one of its subcommands. DotMake always gives a declared
    /// command an action, so a group keeps the parser's own answer — the message, and exit code 2 — in its handler.
    /// </summary>
    /// <param name="error">rig's error writer.</param>
    /// <returns><see cref="ExitCode.Error"/>.</returns>
    internal static int RequireSubcommand(TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(error);
        error.WriteLine("rig: Required command was not provided.");
        error.WriteLine("Run 'rig --help' for the commands.");
        return (int)ExitCode.Error;
    }
}
