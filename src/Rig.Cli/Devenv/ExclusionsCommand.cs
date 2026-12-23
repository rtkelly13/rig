using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Devenv;

/// <summary><c>rig devenv exclusions</c>: audit and configure OS churn exclusions (read-only by default).</summary>
[CliCommand(Name = "exclusions", Description = "Audit and configure OS churn exclusions (Spotlight, Time Machine, Defender, inotify). Read-only by default.")]
internal sealed class ExclusionsCommand(ICliHandler<ExclusionsCommand> handler)
{
    [CliOption(Name = "--apply", Description = "Apply supported exclusions. Without this flag the command is read-only.")]
    public bool Apply { get; set; }

    [CliOption(Name = "--dry-run", Description = "Run read-only and print the plan without writing anything (the default).")]
    public bool DryRun { get; set; }

    [CliOption(Name = "--json", Description = "Emit the exclusion audit and plan as JSON.")]
    public bool AsJson { get; set; }

    [CliOption(Name = "--home", Required = false, Description = "Home folder to audit (default: yours).")]
    public string? Home { get; set; }

    [CliOption(Name = "--processes", Description = "Windows: also audit/configure Defender process exclusions (dotnet.exe, msbuild.exe, VBCSCompiler.exe, node.exe, git.exe, uv.exe).")]
    public bool Processes { get; set; }

    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
}
