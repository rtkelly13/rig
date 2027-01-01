using System.Globalization;
using System.Text;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Image;
using Rig.Image.Synthesis;

namespace Rig.Cli.Image;

/// <summary>Executes <see cref="QaSheetCommand"/>.</summary>
internal sealed class QaSheetHandler(ImageHost host, TextWriter output, TextWriter error)
    : ICliHandler<QaSheetCommand>
{
    /// <inheritdoc />
    public async Task<int> HandleAsync(QaSheetCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        var svgPaths = command.Svgs
            .SelectMany(raw => raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(Path.GetFullPath)
            .ToList();

        if (svgPaths.Count == 0)
        {
            await error.WriteLineAsync("Error: expected at least one --svg path, found none".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        string? faviconPath = null;
        if (command.Favicon is not null)
        {
            if (svgPaths.Count != 1)
            {
                await error.WriteLineAsync("Error: --favicon can only be paired with a single --svg input".AsMemory(), CancellationToken.None).ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            faviconPath = Path.GetFullPath(command.Favicon);
            if (!File.Exists(faviconPath))
            {
                await error.WriteLineAsync($"Error: expected a favicon SVG at {faviconPath}, found none".AsMemory(), CancellationToken.None).ConfigureAwait(false);
                return (int)ExitCode.Error;
            }
        }

        var items = new List<QaSheetItem>(svgPaths.Count);
        var totalIssues = 0;
        var summary = new StringBuilder();

        async Task AuditAsync(string path)
        {
            var content = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var audit = SvgAudit.Inspect(content, command.ExpectTransparent);
            totalIssues += audit.Issues.Count;
            summary.AppendLine(CultureInfo.InvariantCulture, $"SVG_AUDIT: {Path.GetFileName(path)}  elements={audit.ElementCount}  viewBox={(audit.HasViewBox ? "ok" : "missing")}  status={(audit.Passed ? "pass" : $"{audit.Issues.Count} issue(s)")}");
            foreach (var issue in audit.Issues)
            {
                summary.AppendLine(CultureInfo.InvariantCulture, $"  - [{issue.Code}] {issue.Message}");
            }
        }

        foreach (var svgPath in svgPaths)
        {
            if (!File.Exists(svgPath))
            {
                await error.WriteLineAsync($"Error: expected an SVG file at {svgPath}, found none".AsMemory(), CancellationToken.None).ConfigureAwait(false);
                return (int)ExitCode.Error;
            }

            await AuditAsync(svgPath).ConfigureAwait(false);
            items.Add(new QaSheetItem(svgPath, faviconPath));
        }

        if (faviconPath is not null && !string.Equals(faviconPath, svgPaths[0], StringComparison.Ordinal))
        {
            await AuditAsync(faviconPath).ConfigureAwait(false);
        }

        var useAuthoritative = command.Authoritative || command.Chromium is not null;
        Raster sheet;
        string rendererName;
        try
        {
            var renderer = useAuthoritative
                ? await host.LaunchAuthoritative(command.Chromium).ConfigureAwait(false)
                : host.CreateFast();
            await using (renderer.ConfigureAwait(false))
            {
                rendererName = renderer.Name;
                sheet = await QaSheet.RenderAsync(renderer, items, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is RendererUnavailableException or InvalidDataException)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var outPath = command.Out is not null
            ? Path.GetFullPath(command.Out)
            : Path.Combine(host.RepoRoot, "temp", "qa-sheet.png");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        var png = RasterPipeline.EncodePng(sheet);
        await File.WriteAllBytesAsync(outPath, png, cancellationToken).ConfigureAwait(false);

        summary.AppendLine(CultureInfo.InvariantCulture, $"Wrote QA sheet ({sheet.Width}x{sheet.Height}, {rendererName}) to {outPath}");
        await output.WriteAsync(summary.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);

        return command.Strict && totalIssues > 0 ? (int)ExitCode.Drift : (int)ExitCode.Clean;
    }
}
