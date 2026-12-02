using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Image;

/// <summary>
/// <c>rig image pathways</c>: builds the mark by every pathway and compares them on edge quality and, when Chromium is available, drift. Exit codes: 0 reported,
/// 2 an input could not be handled. Nothing is promoted.
/// </summary>
[CliCommand(Parent = typeof(ImageCommand), Name = "pathways", Description = "Build the mark by every available pathway and compare them on edge quality and drift.")]
internal sealed class PathwaysCommand(ICliHandler<PathwaysCommand> handler)
{
    /// <summary>The target project brand.</summary>
    [CliOption(Name = "--project", Aliases = ["-p"], Required = false, Description = "Target project brand.")]
    public string Project { get; set; } = ImageProjects.Default;

    /// <summary>Pathway keys to build.</summary>
    [CliOption(Name = "--only", Required = false, Description = "Comma-separated pathway keys. Defaults to all.")]
    public string? Only { get; set; }

    /// <summary>The canonical edge angles.</summary>
    [CliOption(Name = "--axes", Required = false, Description = "Canonical edge angles, comma-separated.")]
    public string Axes { get; set; } = "0,30,60,90,120,150";

    /// <summary>Where to write each pathway's SVG.</summary>
    [CliOption(Name = "--out-dir", Required = false, Description = "Write each pathway's SVG here for inspection.")]
    public string? OutDir { get; set; }

    /// <summary>A browser executable to use instead of Playwright's Chromium.</summary>
    [CliOption(Name = "--chromium", Required = false, Description = "Score with this Chromium executable instead of the one Playwright installed.")]
    public string? Chromium { get; set; }

    /// <summary>Builds, prints and returns the exit code.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
}
