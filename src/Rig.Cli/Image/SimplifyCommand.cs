using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Image;

/// <summary>
/// <c>rig image simplify</c> (Chromium unless <c>--fast</c>; ADR 0024): multi-pass SVG simplification (geometric decimation, scour-style scrubbing, coordinate
/// quantisation) gated on visual drift against the unsimplified render. Exit codes: 0 gate met, 1 gate not met, 2 an
/// input, renderer or document could not be handled.
/// </summary>
[CliCommand(Parent = typeof(ImageCommand), Name = "simplify", Description = "Simplify an SVG (geometric decimation, scrubbing, quantisation) and keep only a result that stays within the visual drift budget.")]
internal sealed class SimplifyCommand(ICliHandler<SimplifyCommand> handler)
{
    /// <summary>The SVG to simplify.</summary>
    [CliArgument(Name = "svg", Description = "Path to the SVG file to simplify.")]
    public string Svg { get; set; } = string.Empty;

    /// <summary>Where to write the result.</summary>
    [CliOption(Name = "--output", Aliases = ["-o"], Required = false, Description = "Where to write the simplified SVG (default: <name>.optimized.svg beside the input).")]
    public string? Output { get; set; }

    /// <summary>The geometric tolerance, in the SVG's own units.</summary>
    [CliOption(Name = "--tolerance", Aliases = ["-t"], Required = false, Description = "Geometric error tolerance for line and Bezier decimation.")]
    public double Tolerance { get; set; } = 0.5;

    /// <summary>The lowest acceptable SSIM against the unsimplified render.</summary>
    [CliOption(Name = "--min-ssim", Required = false, Description = "Minimum SSIM against the unsimplified render.")]
    public double MinSsim { get; set; } = 0.995;

    /// <summary>The highest acceptable RMSE against the unsimplified render.</summary>
    [CliOption(Name = "--max-rmse", Required = false, Description = "Maximum RMSE percentage against the unsimplified render.")]
    public double MaxRmse { get; set; } = 1.0;

    /// <summary>Overwrite the input.</summary>
    [CliOption(Name = "--in-place", Aliases = ["-i"], Required = false, Description = "Overwrite the input with the simplified SVG.")]
    public bool InPlace { get; set; }

    /// <summary>A browser executable to use instead of Playwright's Chromium.</summary>
    [CliOption(Name = "--chromium", Required = false, Description = "Render with this Chromium executable instead of the one Playwright installed.")]
    public string? Chromium { get; set; }

    /// <summary>Renders with Svg.Skia, which is not authoritative, so the result cannot overwrite the input.</summary>
    [CliOption(Name = "--fast", Required = false, Description = "Render with Svg.Skia instead of Chromium, for previews; cannot be combined with --in-place or --chromium.")]
    public bool Fast { get; set; }

    /// <summary>Simplifies, prints and returns the exit code.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
}
