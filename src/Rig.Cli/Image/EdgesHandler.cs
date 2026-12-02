using System.Globalization;
using System.Text;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Image;
using Rig.Image.Pathways;

namespace Rig.Cli.Image;

/// <summary>Executes <see cref="EdgesCommand"/>.</summary>
internal sealed class EdgesHandler(ImageHost host, TextWriter output, TextWriter error)
    : ICliHandler<EdgesCommand>
{
    /// <inheritdoc />
    public async Task<int> HandleAsync(EdgesCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        ImageProject project;
        IReadOnlyList<double> axes;
        try
        {
            project = ImageProjects.Resolve(host.RepoRoot, command.Project);
            axes = ImageOptions.ParseAxes(command.Axes);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var target = command.Svg is null ? project.Svg : Path.GetFullPath(command.Svg);
        if (!File.Exists(target))
        {
            await error.WriteLineAsync($"Error: expected an SVG file at {target}, found none".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var source = await File.ReadAllTextAsync(target, cancellationToken).ConfigureAwait(false);
        var report = EdgeRegularity.Analyze(source, axes, angleTol: command.AngleTol, minSegment: command.MinSegment);
        await output.WriteAsync(Table(command, target, axes, report).AsMemory(), cancellationToken).ConfigureAwait(false);

        if (command.MinConformance is { } floor && report.AxisConformancePct < floor)
        {
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"\nAxis conformance {report.AxisConformancePct:0.00}% is below the required {floor:0.00}%.").AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }

        if (command.Fix is null)
        {
            return (int)ExitCode.Clean;
        }

        var fixedText = EdgeRegularity.RegularizeSvg(source, axes, command.AngleTol, command.MinSegment);
        var destination = Path.GetFullPath(command.Fix);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllTextAsync(destination, fixedText, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        var after = EdgeRegularity.Analyze(fixedText, axes, angleTol: command.AngleTol, minSegment: command.MinSegment);
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"\nWrote regularized SVG to {destination}");
        text.AppendLine(CultureInfo.InvariantCulture, $"  Axis conformance: {report.AxisConformancePct:0.0}% -> {after.AxisConformancePct:0.0}%");
        text.AppendLine(CultureInfo.InvariantCulture, $"  Micro segments:   {report.Count(DefectKind.MicroSegment)} -> {after.Count(DefectKind.MicroSegment)}");
        text.AppendLine(CultureInfo.InvariantCulture, $"  Off-axis edges:   {report.Count(DefectKind.OffAxis)} -> {after.Count(DefectKind.OffAxis)}");
        await output.WriteAsync(text.ToString().AsMemory(), CancellationToken.None).ConfigureAwait(false);
        await ScoreFixAsync(project, source, fixedText, cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync("\nNothing was promoted. Review, then use `promote` if you want this to become the master.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        return (int)ExitCode.Clean;
    }

    private static string Table(EdgesCommand command, string target, IReadOnlyList<double> axes, EdgeReport report)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"EDGE_REGULARITY: {Path.GetFileName(target)}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"Axis conformance",-18} {report.AxisConformancePct,8:0.0}%  edge length lying on {string.Join('/', axes.Select(a => a.ToString("0.######", CultureInfo.InvariantCulture) + "deg"))}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"Total edges",-18} {report.TotalEdges,9}  polygon segments examined");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"Micro segments",-18} {report.Count(DefectKind.MicroSegment),9}  shorter than {command.MinSegment:0.######}px, tracer stepping");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"Off-axis edges",-18} {report.Count(DefectKind.OffAxis),9}  within {command.AngleTol:0.######} degrees of an axis but not on it");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"Staircase runs",-18} {report.Count(DefectKind.Staircase),9}  short alternating jogs along one line");
        if (report.Defects.Count > 0 && command.Limit > 0)
        {
            text.AppendLine("\nWorst offenders (by deviation, then length):");
            foreach (var defect in report.Defects.OrderBy(d => -Math.Abs(d.Deviation)).ThenBy(d => -d.Length).Take(command.Limit))
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"  - {defect.Describe()}");
            }
        }

        return text.ToString();
    }

    private async Task ScoreFixAsync(ImageProject project, string before, string after, CancellationToken cancellationToken)
    {
        try
        {
            var renderer = await host.LaunchAuthoritative(null).ConfigureAwait(false);
            await using (renderer.ConfigureAwait(false))
            {
                var scorer = new ImageScorer(renderer, project, Path.Join(host.Scratch, "edges"));
                var first = await scorer.ScoreAsync(before, "before", cancellationToken).ConfigureAwait(false);
                var second = await scorer.ScoreAsync(after, "after", cancellationToken).ConfigureAwait(false);
                await output.WriteLineAsync(
                    string.Create(CultureInfo.InvariantCulture, $"  Drift vs reference: SSIM {first.Drift.Ssim:0.0000} -> {second.Drift.Ssim:0.0000}, composite {first.Score.CompositePct:0.000}% -> {second.Score.CompositePct:0.000}%").AsMemory(), cancellationToken).ConfigureAwait(false);
                if (second.Drift.Ssim < first.Drift.Ssim)
                {
                    await output.WriteLineAsync("  Fidelity fell. The reference raster's own edges are not exactly on-axis, so geometric correctness and reference fidelity pull apart here. Judge by eye, not by SSIM.".AsMemory(), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (RendererUnavailableException exception)
        {
            await output.WriteLineAsync($"  Drift not scored: {exception.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }
}
