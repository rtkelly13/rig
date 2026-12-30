using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Bots;

/// <summary><c>rig bots</c>: software factory state machine utilities.</summary>
[CliCommand(Name = "bots", Description = "Software factory work-machine definitions and diagnostics.")]
internal sealed class BotsCommand(ICliHandler<BotsCommand> handler)
{
    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

    /// <summary><c>rig bots diagram</c>.</summary>
    [CliCommand(Name = "diagram", Description = "Render the factory work-machine Mermaid diagram or check docs/factory/machines.md against it.")]
    internal sealed class DiagramCommand(ICliHandler<DiagramCommand> handler)
    {
        /// <summary>Verify that <c>docs/factory/machines.md</c> matches the generated diagram.</summary>
        [CliOption(Name = "--check", Required = false, Description = "Exit 0 when docs/factory/machines.md matches the generated diagram, or 1 when it differs.")]
        public bool Check { get; set; }

        /// <summary>Override the path to <c>machines.md</c>.</summary>
        [CliOption(Name = "--path", Required = false, Description = "Path to machines.md (defaults to docs/factory/machines.md in this checkout).")]
        public string? Path { get; set; }

        /// <summary>Renders or verifies the Mermaid state diagram.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
