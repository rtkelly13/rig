using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Flags;

/// <summary>
/// <c>rig flags</c>: list the feature flags and store overrides in <c>rig.db</c>.
/// Messages, unknown-flag errors included, go to stdout.
/// </summary>
[CliCommand(Name = "flags", Description = "Feature flags shared across the rig stack (defaults in code, overrides in rig.db).")]
internal sealed class FlagsCommand(ICliHandler<FlagsCommand> handler)
{
    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

    /// <summary><c>rig flags list</c>.</summary>
    [CliCommand(Name = "list", Description = "Show every flag, its default, any stored override and the effective state.")]
    internal sealed class ListCommand(ICliHandler<ListCommand> handler)
    {
        /// <summary>The table: one row per declared flag.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig flags enable</c>.</summary>
    [CliCommand(Name = "enable", Description = "Store an override switching the flag on.")]
    internal sealed class EnableCommand(ICliHandler<EnableCommand> handler)
    {
        /// <summary>The declared flag to act on.</summary>
        [CliArgument(Name = "name", Description = "Flag name")]
        public string Name { get; set; } = null!;

        /// <summary>Stores the override and says what it stored.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig flags disable</c>.</summary>
    [CliCommand(Name = "disable", Description = "Store an override switching the flag off.")]
    internal sealed class DisableCommand(ICliHandler<DisableCommand> handler)
    {
        /// <summary>The declared flag to act on.</summary>
        [CliArgument(Name = "name", Description = "Flag name")]
        public string Name { get; set; } = null!;

        /// <summary>Stores the override and says what it stored.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig flags reset</c>.</summary>
    [CliCommand(Name = "reset", Description = "Remove the stored override so the default applies.")]
    internal sealed class ResetCommand(ICliHandler<ResetCommand> handler)
    {
        /// <summary>The declared flag to act on.</summary>
        [CliArgument(Name = "name", Description = "Flag name")]
        public string Name { get; set; } = null!;

        /// <summary>Clears the override and says whether there was one.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
