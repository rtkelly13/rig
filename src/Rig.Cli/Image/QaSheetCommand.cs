using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Image;

/// <summary>
/// <c>rig image qa-sheet</c>: audits one or more SVGs for deterministic brand hygiene and renders a multi-surface
/// PNG visual QA contact sheet (Midnight Dark, Pure White, Sketch Paper, macOS Squircle, GitHub Circle, 32px and 16px).
/// Exit codes: 0 passed, 1 hygiene violation under <c>--strict</c>, 2 bad input or renderer error.
/// </summary>
[CliCommand(Parent = typeof(ImageCommand), Name = "qa-sheet", Description = "Audit SVGs for vector hygiene and render a multi-surface dark/white/paper/squircle/circle/favicon QA PNG.")]
internal sealed class QaSheetCommand(ICliHandler<QaSheetCommand> handler)
{
    /// <summary>One or more SVG files to inspect and render.</summary>
    [CliOption(Name = "--svg", Aliases = ["-s"], Required = true, Description = "Comma-separated or repeated paths to SVG files to include as columns.")]
    public string[] Svgs { get; set; } = [];

    /// <summary>Optional separate optical favicon SVG used in the 32px and 16px slots when auditing a single mark.</summary>
    [CliOption(Name = "--favicon", Required = false, Description = "Optional separate 32x32 optical favicon SVG (applies when one --svg is given).")]
    public string? Favicon { get; set; }

    /// <summary>Output PNG file path.</summary>
    [CliOption(Name = "--out", Aliases = ["-o"], Required = false, Description = "Output PNG path. Defaults to temp/qa-sheet.png inside the repo.")]
    public string? Out { get; set; }

    /// <summary>Whether the input SVGs are expected to be transparent cuts (flags full-canvas opaque backdrop rects).</summary>
    [CliOption(Name = "--expect-transparent", Required = false, Description = "Flag full-canvas opaque backdrop <rect> elements as hygiene violations.")]
    public bool ExpectTransparent { get; set; }

    /// <summary>Exit with code 1 if any SVG fails deterministic hygiene checks.</summary>
    [CliOption(Name = "--strict", Required = false, Description = "Exit non-zero (1) if any SVG reports a hygiene issue.")]
    public bool Strict { get; set; }

    /// <summary>Optional Chromium executable to use instead of the fast Svg.Skia renderer.</summary>
    [CliOption(Name = "--chromium", Required = false, Description = "Use Chromium instead of Svg.Skia; pass an executable path or empty for Playwright default.")]
    public string? Chromium { get; set; }

    /// <summary>Use Chromium (Playwright default) instead of fast Svg.Skia.</summary>
    [CliOption(Name = "--authoritative", Required = false, Description = "Render via Chromium instead of Svg.Skia.")]
    public bool Authoritative { get; set; }

    /// <summary>Audits, renders the sheet, prints findings and returns the exit code.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
}
