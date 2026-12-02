using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Image;

/// <summary>
/// <c>rig image edges</c>: how well a mark's edges conform to its canonical axes, and optionally a regularized copy. Exit codes: 0 reported, 1 conformance below
/// <c>--min-conformance</c>, 2 an input could not be handled. Nothing is promoted.
/// </summary>
[CliCommand(Parent = typeof(ImageCommand), Name = "edges", Description = "Report how well a mark's edges conform to its canonical axes; --fix writes a regularized copy and scores it.")]
internal sealed class EdgesCommand(ICliHandler<EdgesCommand> handler)
{
    /// <summary>The target project brand.</summary>
    [CliOption(Name = "--project", Aliases = ["-p"], Required = false, Description = "Target project brand.")]
    public string Project { get; set; } = ImageProjects.Default;

    /// <summary>An SVG to analyse instead of the project master.</summary>
    [CliOption(Name = "--svg", Aliases = ["-s"], Required = false, Description = "SVG to analyse. Defaults to the project master.")]
    public string? Svg { get; set; }

    /// <summary>The canonical edge angles.</summary>
    [CliOption(Name = "--axes", Required = false, Description = "Comma-separated canonical edge angles. Default is the pointy-top hexagonal lattice.")]
    public string Axes { get; set; } = "0,30,60,90,120,150";

    /// <summary>How far off an axis still counts as jitter.</summary>
    [CliOption(Name = "--angle-tol", Required = false, Description = "Max degrees off-axis still treated as jitter to snap.")]
    public double AngleTol { get; set; } = 6.0;

    /// <summary>The shortest segment that is not a stepping artefact.</summary>
    [CliOption(Name = "--min-segment", Required = false, Description = "Segments shorter than this are stepping artefacts.")]
    public double MinSegment { get; set; } = 5.0;

    /// <summary>How many defects to list.</summary>
    [CliOption(Name = "--limit", Required = false, Description = "How many individual defects to list.")]
    public int Limit { get; set; } = 10;

    /// <summary>The conformance floor, for use as a CI ratchet.</summary>
    [CliOption(Name = "--min-conformance", Required = false, Description = "Exit non-zero if axis conformance falls below this percentage.")]
    public double? MinConformance { get; set; }

    /// <summary>Where to write a regularized copy.</summary>
    [CliOption(Name = "--fix", Required = false, Description = "Write a regularized copy to this path and score it.")]
    public string? Fix { get; set; }

    /// <summary>Analyses, prints and returns the exit code.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
}
