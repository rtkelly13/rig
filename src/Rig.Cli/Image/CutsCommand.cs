using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Image;

/// <summary>
/// <c>rig image cuts</c>: writes every production cut a project's <c>production-cuts.csv</c> declares, rendered with
/// Chromium (ADR 0018, ADR 0024). Exit codes: 0 written, 2 a CSV, source SVG or renderer could not be used.
/// </summary>
[CliCommand(Parent = typeof(ImageCommand), Name = "cuts", Description = "Export every production cut declared in the project's production-cuts.csv, rendered with Chromium.")]
internal sealed class CutsCommand(ICliHandler<CutsCommand> handler)
{
    /// <summary>The brand project.</summary>
    [CliOption(Name = "--project", Aliases = ["-p"], Required = false, Description = "Project key or alias (rtkelly-labs, parquet-source-generator).")]
    public string? Project { get; set; }

    /// <summary>Where to write the cuts instead of the project's production-cuts folder.</summary>
    [CliOption(Name = "--output-dir", Aliases = ["-o"], Required = false, Description = "Write the cuts here instead of assets/<project>/production-cuts/.")]
    public string? OutputDir { get; set; }

    /// <summary>A browser executable to use instead of Playwright's Chromium.</summary>
    [CliOption(Name = "--chromium", Required = false, Description = "Render with this Chromium executable instead of the one Playwright installed.")]
    public string? Chromium { get; set; }

    /// <summary>Exports, prints and returns the exit code.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
}
