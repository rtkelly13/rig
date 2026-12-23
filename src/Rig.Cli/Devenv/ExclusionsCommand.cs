using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Devenv;

/// <summary>
/// <c>rig devenv exclusions</c>: audit and configure OS churn exclusions across macOS, Windows, and Linux.
/// Read-only by default; pass <c>--apply</c> to configure supported exclusions.
/// </summary>
[CliCommand(
    Name = "exclusions",
    Description = "Audit and configure OS churn exclusions (Spotlight, Time Machine, Defender, inotify, Linux indexers). Read-only by default.")]
internal sealed class ExclusionsCommand(ICliHandler<ExclusionsCommand> handler)
{
    /// <summary>Apply supported exclusions instead of reporting drift only.</summary>
    [CliOption(Name = "--apply", Description = "Apply supported exclusions. Without this flag the command is read-only.")]
    public bool Apply { get; set; }

    /// <summary>Explicitly run read-only; cannot be combined with <c>--apply</c>.</summary>
    [CliOption(Name = "--dry-run", Description = "Run read-only and print the plan without writing anything (the default).")]
    public bool DryRun { get; set; }

    /// <summary>Emit the exclusion plan as JSON.</summary>
    [CliOption(Name = "--json", Description = "Emit the exclusion audit and plan as JSON.")]
    public bool AsJson { get; set; }

    /// <summary>Home folder to audit (defaults to the host's home).</summary>
    [CliOption(Name = "--home", Required = false, Description = "Home folder to audit (default: yours).")]
    public string? Home { get; set; }

    /// <summary>Windows only: also include optional Defender compiler/tooling process exclusions.</summary>
    [CliOption(Name = "--processes", Description = "Windows: also audit/configure Defender process exclusions (dotnet.exe, msbuild.exe, VBCSCompiler.exe, node.exe, git.exe, uv.exe).")]
    public bool Processes { get; set; }

    /// <summary>Runs the exclusion audit or apply.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
}
