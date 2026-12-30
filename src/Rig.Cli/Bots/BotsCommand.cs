using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Bots;

/// <summary><c>rig bots</c>: software factory work-machine definitions, fleet doctor, and host runner.</summary>
[CliCommand(Name = "bots", Description = "Software factory work-machine definitions, fleet doctor, and host runner.")]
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

    /// <summary><c>rig bots doctor</c>.</summary>
    [CliCommand(Name = "doctor", Description = "Validate config/bots.json trust zones, scopes, mounts, MCP servers, and thresholds.")]
    internal sealed class DoctorCommand(ICliHandler<DoctorCommand> handler)
    {
        /// <summary>Override the path to <c>bots.json</c>.</summary>
        [CliOption(Name = "--config", Required = false, Description = "Path to bots.json (defaults to config/bots.json in this checkout).")]
        public string? ConfigPath { get; set; }

        /// <summary>Emit machine-readable JSON.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON output.")]
        public bool AsJson { get; set; }

        /// <summary>Validates the declarative bot fleet configuration.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig bots run</c>.</summary>
    [CliCommand(Name = "run", Description = "Run one factory bot work item through the event ledger and WorkMachine.")]
    internal sealed class RunCommand(ICliHandler<RunCommand> handler)
    {
        /// <summary>Bot identifier declared in <c>config/bots.json</c>.</summary>
        [CliArgument(Description = "Bot id declared in config/bots.json (for example, shepherd).")]
        public string Bot { get; set; } = string.Empty;

        /// <summary>Target specification (<c>owner/repo@pr/42</c> or <c>owner/repo@ref</c>).</summary>
        [CliOption(Name = "--target", Required = true, Description = "Target reference (for example, rtkelly-labs/Diffra@pr/42).")]
        public string Target { get; set; } = string.Empty;

        /// <summary>Validate and plan without running containers or mutating GitHub.</summary>
        [CliOption(Name = "--dry-run", Required = false, Description = "Validate and plan without running containers or mutating GitHub.")]
        public bool DryRun { get; set; }

        /// <summary>Override the path to <c>bots.json</c>.</summary>
        [CliOption(Name = "--config", Required = false, Description = "Path to bots.json (defaults to config/bots.json in this checkout).")]
        public string? ConfigPath { get; set; }

        /// <summary>Override the path to the Beads estate-memory clone.</summary>
        [CliOption(Name = "--memory-repo", Required = false, Description = "Path to the Beads estate-memory checkout (falls back to local SQLite when bd is unavailable).")]
        public string? MemoryRepo { get; set; }

        /// <summary>Emit machine-readable JSON.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON output.")]
        public bool AsJson { get; set; }

        /// <summary>Executes or dry-runs one factory bot pass.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
