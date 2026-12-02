using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Image;

/// <summary>
/// <c>rig image cross-check</c>: renders the project masters with Chromium and Svg.Skia and reports how far they diverge
/// (ADR 0024, #321). Exit codes: 0 within thresholds, 1 a threshold broken or a promotion verdict flipped, 2 a renderer
/// could not start.
/// </summary>
[CliCommand(Name = "image", Description = "Image pipeline tools: render SVGs, score them against references and check the renderers agree.")]
internal sealed class ImageCommand(ICliHandler<ImageCommand> handler)
{
    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

    /// <summary><c>rig image cross-check</c>: Chromium against Svg.Skia on the real masters.</summary>
    [CliCommand(Name = "cross-check", Description = "Render the masters with Chromium and Svg.Skia and report how far they diverge from each other.")]
    internal sealed class CrossCheckCommand(ICliHandler<CrossCheckCommand> handler)
    {
        /// <summary>A folder of candidate SVGs named <c>project.candidate.svg</c>.</summary>
        [CliOption(Name = "--candidates", Required = false, Description = "A folder of candidate SVGs named <project>.<candidate>.svg; without it promotion verdicts are not compared.")]
        public string? Candidates { get; set; }

        /// <summary>A browser executable to use instead of the one Playwright installed.</summary>
        [CliOption(Name = "--chromium", Required = false, Description = "A Chromium executable to use instead of the one Playwright installed.")]
        public string? Chromium { get; set; }

        /// <summary>Where to write the JSON report.</summary>
        [CliOption(Name = "--report", Required = false, Description = "Write the report as JSON to this file.")]
        public string? Report { get; set; }

        /// <summary>Renders, compares, prints and returns the exit code.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
