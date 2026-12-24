using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Image;

/// <summary>
/// <c>rig image synth</c>: runs a built-in deterministic parametric brand generator (<see cref="Rig.Image.Synthesis.BrandPresets"/>)
/// and writes all four canonical vector cuts (plus optional <c>.obj</c> mesh and QA contact sheet) into an output folder.
/// Never modifies <c>assets/</c> or <c>builder_assets/</c>; promotion remains gated by <c>promote</c>.
/// </summary>
[CliCommand(Parent = typeof(ImageCommand), Name = "synth", Description = "Synthesize deterministic parametric brand SVGs (master, transparent, favicon, monochrome, .obj) to an output folder.")]
internal sealed class SynthCommand(ICliHandler<SynthCommand> handler)
{
    /// <summary>Built-in preset name to generate.</summary>
    [CliOption(Name = "--preset", Aliases = ["-p"], Required = false, Description = "Preset name (use --list to see available presets).")]
    public string? Preset { get; set; }

    /// <summary>List available built-in synthesis presets.</summary>
    [CliOption(Name = "--list", Required = false, Description = "List available built-in synthesis presets and exit.")]
    public bool List { get; set; }

    /// <summary>Destination directory for the generated files.</summary>
    [CliOption(Name = "--out-dir", Aliases = ["-o"], Required = false, Description = "Output directory. Defaults to temp/synth/<preset> inside the repo.")]
    public string? OutDir { get; set; }

    /// <summary>Also render a multi-surface QA PNG sheet alongside the generated SVGs.</summary>
    [CliOption(Name = "--qa-sheet", Required = false, Description = "Render a multi-surface visual QA PNG sheet alongside the generated SVGs.")]
    public bool RenderQaSheet { get; set; }

    /// <summary>Runs the preset synthesis, writes files, and returns the exit code.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
}
