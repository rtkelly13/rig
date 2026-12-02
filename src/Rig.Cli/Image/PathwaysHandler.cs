using System.Globalization;
using System.Text;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Image;
using Rig.Image.Pathways;

namespace Rig.Cli.Image;

/// <summary>Executes <see cref="PathwaysCommand"/>.</summary>
internal sealed class PathwaysHandler(ImageHost host, TextWriter output, TextWriter error)
    : ICliHandler<PathwaysCommand>
{
    /// <inheritdoc />
    public async Task<int> HandleAsync(PathwaysCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        ImageProject project;
        IReadOnlyList<double> axes;
        IReadOnlyList<string> keys;
        try
        {
            project = ImageProjects.Resolve(host.RepoRoot, command.Project);
            axes = ImageOptions.ParseAxes(command.Axes);
            keys = command.Only is null ? [.. PathwayCatalog.All.Keys] : [.. command.Only.Split(',').Select(k => k.Trim())];
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var unknown = keys.Where(k => !PathwayCatalog.All.ContainsKey(k)).ToArray();
        if (unknown.Length > 0)
        {
            await error.WriteLineAsync($"Error: expected pathways from {string.Join(", ", PathwayCatalog.All.Keys)}, found {string.Join(", ", unknown)}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        if (!File.Exists(project.Svg))
        {
            await error.WriteLineAsync($"Error: expected the master SVG at {project.Svg}, found none".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        ISvgRenderer? renderer = null;
        try
        {
            try
            {
                renderer = await host.LaunchAuthoritative(command.Chromium).ConfigureAwait(false);
            }
            catch (RendererUnavailableException exception)
            {
                await output.WriteLineAsync($"Chromium unavailable ({exception.Message}): reporting edge quality only; drift columns omitted.".AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            return await BuildAllAsync(command, project, axes, keys, renderer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or VtracerChecksumException or HttpRequestException or FormatException or ParameterOverrideException or PlatformNotSupportedException || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
        finally
        {
            if (renderer is not null)
            {
                await renderer.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task<int> BuildAllAsync(PathwaysCommand command, ImageProject project, IReadOnlyList<double> axes, IReadOnlyList<string> keys, ISvgRenderer? renderer, CancellationToken cancellationToken)
    {
        var scorer = renderer is null ? null : new ImageScorer(renderer, project, Path.Join(host.Scratch, "pathways"));
        var master = await File.ReadAllTextAsync(project.Svg, cancellationToken).ConfigureAwait(false);
        var context = new PathwayContext(master, project.Reference)
        {
            Axes = axes,
            Tracer = host.Tracer,
            Score = scorer is null ? null : async (svg, token) => (await scorer.ScoreAsync(svg, "fit", token).ConfigureAwait(false)).Score.CompositePct,
        };

        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"PATHWAYS: {project.Name}");
        text.Append(CultureInfo.InvariantCulture, $"{"Pathway",-24} {"Conformance",12} {"Edges",7} {"Defects",8}");
        text.AppendLine(renderer is null ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" {"SSIM",8} {"Composite",10}"));
        foreach (var key in keys)
        {
            var pathway = PathwayCatalog.All[key];
            if (pathway.NeedsScoring && renderer is null)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"Skipping '{key}': needs a renderer.");
                continue;
            }

            var svg = await pathway.Generate(context, cancellationToken).ConfigureAwait(false);
            var report = EdgeRegularity.Analyze(svg, axes);
            var defects = report.Count(DefectKind.MicroSegment) + report.Count(DefectKind.OffAxis) + report.Count(DefectKind.Staircase);
            text.Append(CultureInfo.InvariantCulture, $"{pathway.Name,-24} {report.AxisConformancePct,11:0.0}% {report.TotalEdges,7} {defects,8}");
            if (scorer is not null)
            {
                var scored = await scorer.ScoreAsync(svg, $"pathway-{key}", cancellationToken).ConfigureAwait(false);
                text.Append(CultureInfo.InvariantCulture, $" {scored.Drift.Ssim,8:0.0000} {scored.Score.CompositePct,9:0.000}%");
            }

            text.AppendLine();
            if (command.OutDir is not null)
            {
                Directory.CreateDirectory(command.OutDir);
                await File.WriteAllTextAsync(Path.Join(command.OutDir, $"{project.Name}-{key}.svg"), svg, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            }
        }

        if (command.OutDir is not null)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Candidates written to {Path.GetFullPath(command.OutDir)}");
        }

        text.AppendLine("\nNothing promoted. Higher conformance is cleaner geometry; higher SSIM is closer to the reference.");
        await output.WriteAsync(text.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        return (int)ExitCode.Clean;
    }
}
