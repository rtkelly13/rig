using System.Globalization;
using System.Text;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Core.Roots;
using Rig.Image;
using Rig.Image.Synthesis;

namespace Rig.Cli.Image;

/// <summary>Executes <see cref="SynthCommand"/>.</summary>
internal sealed class SynthHandler(ImageHost host, TextWriter output, TextWriter error)
    : ICliHandler<SynthCommand>
{
    /// <inheritdoc />
    public async Task<int> HandleAsync(SynthCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        if (command.List)
        {
            foreach (var name in BrandPresets.Names)
            {
                await output.WriteLineAsync(name.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        }

        if (string.IsNullOrWhiteSpace(command.Preset))
        {
            await error.WriteLineAsync($"Error: expected --preset <name> (available: {string.Join(", ", BrandPresets.Names)}) or --list".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        SvgSuite suite;
        try
        {
            suite = BrandPresets.Build(command.Preset);
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var presetSlug = command.Preset.ToLowerInvariant();
        var outDir = command.OutDir is not null
            ? Path.GetFullPath(command.OutDir)
            : Path.Combine(host.RepoRoot, "temp", "synth", presetSlug);
        if (ProtectedTree(outDir) is { } protectedTree)
        {
            await error.WriteLineAsync($"Error: expected an --out-dir outside {protectedTree}, found {outDir}; assets change only through promotion".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        Directory.CreateDirectory(outDir);

        var utf8NoBom = new UTF8Encoding(false);
        var masterPath = Path.Combine(outDir, $"{presetSlug}-master.svg");
        var transPath = Path.Combine(outDir, $"{presetSlug}-transparent.svg");
        var favPath = Path.Combine(outDir, $"{presetSlug}-favicon.svg");
        var monoPath = Path.Combine(outDir, $"{presetSlug}-monochrome.svg");

        await File.WriteAllTextAsync(masterPath, suite.MasterSvg, utf8NoBom, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(transPath, suite.TransparentSvg, utf8NoBom, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(favPath, suite.FaviconSvg, utf8NoBom, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(monoPath, suite.MonochromeSvg, utf8NoBom, cancellationToken).ConfigureAwait(false);

        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Synthesized preset '{presetSlug}' to {outDir}:");
        text.AppendLine(CultureInfo.InvariantCulture, $"  - {Path.GetFileName(masterPath)} ({suite.MasterSvg.Length} B)");
        text.AppendLine(CultureInfo.InvariantCulture, $"  - {Path.GetFileName(transPath)} ({suite.TransparentSvg.Length} B)");
        text.AppendLine(CultureInfo.InvariantCulture, $"  - {Path.GetFileName(favPath)} ({suite.FaviconSvg.Length} B)");
        text.AppendLine(CultureInfo.InvariantCulture, $"  - {Path.GetFileName(monoPath)} ({suite.MonochromeSvg.Length} B)");

        if (suite.ObjMesh is not null)
        {
            var objPath = Path.Combine(outDir, $"{presetSlug}.obj");
            await File.WriteAllTextAsync(objPath, suite.ObjMesh, utf8NoBom, cancellationToken).ConfigureAwait(false);
            text.AppendLine(CultureInfo.InvariantCulture, $"  - {Path.GetFileName(objPath)} ({suite.ObjMesh.Length} B)");
        }

        if (command.RenderQaSheet)
        {
            var renderer = host.CreateFast();
            await using (renderer.ConfigureAwait(false))
            {
                var qaRaster = await QaSheet.RenderAsync(renderer, [new QaSheetItem(transPath, favPath)], cancellationToken).ConfigureAwait(false);
                var qaPath = Path.Combine(outDir, $"{presetSlug}-qa-sheet.png");
                await File.WriteAllBytesAsync(qaPath, RasterPipeline.EncodePng(qaRaster), cancellationToken).ConfigureAwait(false);
                text.AppendLine(CultureInfo.InvariantCulture, $"  - {Path.GetFileName(qaPath)} ({qaRaster.Width}x{qaRaster.Height}, {renderer.Name})");
            }
        }

        text.AppendLine("Nothing was promoted into assets/. Review the outputs before promoting.");
        await output.WriteAsync(text.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        return (int)ExitCode.Clean;
    }

    /// <summary>The brand asset tree holding <paramref name="outDir"/>, in the host's checkout or whichever checkout contains the folder; else null.</summary>
    private string? ProtectedTree(string outDir)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string?[] checkouts = [Path.GetFullPath(host.RepoRoot), RigCheckout.FromBuildOutput(outDir)];
        return checkouts
            .OfType<string>()
            .SelectMany(root => new[]
            {
                Path.Join(root, "assets"),
                Path.Join(root, "tools", "image-drift", "src", "image_drift", "builder_assets"),
            })
            .FirstOrDefault(tree => (Path.TrimEndingDirectorySeparator(outDir) + Path.DirectorySeparatorChar)
                .StartsWith(tree + Path.DirectorySeparatorChar, comparison));
    }
}
