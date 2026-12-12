using System.Globalization;
using System.Text;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Image;

namespace Rig.Cli.Image;

/// <summary>Where <c>rig image</c> finds the repository's assets and how it gets a renderer.</summary>
/// <param name="RepoRoot">The rig checkout, which holds <c>assets/</c>.</param>
/// <param name="Scratch">A folder for the browser's HTML wrappers.</param>
/// <param name="LaunchAuthoritative">Starts the authoritative renderer; the argument is a browser executable to use instead of Playwright's.</param>
/// <param name="CreateFast">Creates the fast renderer.</param>
/// <param name="Tracer">Runs the pinned VTracer for the autotraced pathway; null makes that pathway an error.</param>
internal sealed record ImageHost(string RepoRoot, string Scratch, Func<string?, Task<ISvgRenderer>> LaunchAuthoritative, Func<ISvgRenderer> CreateFast, Rig.Image.Pathways.IVtracer? Tracer = null);

/// <summary>Executes <see cref="ImageCommand"/> and wires its subcommand handlers.</summary>
internal sealed class ImageHandler(ImageHost host, TextWriter output, TextWriter error)
    : ICliHandler<ImageCommand>,
      ICliHandler<ImageCommand.CrossCheckCommand>
{
    /// <summary>The <c>rig image</c> command group.</summary>
    public static System.CommandLine.Command Build(ImageHost host, TextWriter output, TextWriter error)
    {
        var handler = new ImageHandler(host, output, error);
        var lineage = new LineageHandler(output, error);
        return DeclarativeCommand.Build<ImageCommand>(new CliServices()
            .Handle<ImageCommand>(handler)
            .Handle<ImageCommand.CrossCheckCommand>(handler)
            .Handle(new SimplifyHandler(host, output, error))
            .Handle(new EdgesHandler(host, output, error))
            .Handle(new PathwaysHandler(host, output, error))
            .Handle(new QaSheetHandler(host, output, error))
            .Handle(new SynthHandler(host, output, error))
            .Handle<LineageCommand>(lineage)
            .Handle<LineageCommand.InitCommand>(lineage)
            .Handle<LineageCommand.AddCommand>(lineage)
            .Handle<LineageCommand.DecideCommand>(lineage)
            .Handle<LineageCommand.RenderCommand>(lineage)
            .Handle<LineageCommand.MermaidCommand>(lineage)
            .Handle<LineageCommand.ShowCommand>(lineage));
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(ImageCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public async Task<int> HandleAsync(ImageCommand.CrossCheckCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        CrossCheckReport report;
        try
        {
            var authoritative = await host.LaunchAuthoritative(command.Chromium).ConfigureAwait(false);
            await using (authoritative.ConfigureAwait(false))
            {
                var fast = host.CreateFast();
                await using (fast.ConfigureAwait(false))
                {
                    report = await CrossCheck.RunAsync(authoritative, fast, host.RepoRoot, CrossCheck.Files(), command.Candidates, DivergenceThresholds.Adr, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (RendererUnavailableException exception)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
        catch (InvalidDataException exception)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        await output.WriteAsync(Format(report).AsMemory(), cancellationToken).ConfigureAwait(false);
        if (command.Report is not null)
        {
            var path = Path.GetFullPath(command.Report);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, CrossCheckJson.Write(report), cancellationToken).ConfigureAwait(false);
        }

        return report.Passed ? (int)ExitCode.Clean : (int)ExitCode.Drift;
    }

    private static string Format(CrossCheckReport report)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Cross-check: {report.Authoritative} (authoritative) vs {report.Fast}");
        text.AppendLine(CultureInfo.InvariantCulture, $"{"file",-42} {"mean abs",9} {"differ %",9} {"max abs",8} {"rmse pp",8} {"ssim",8} {"composite pp",13}");
        foreach (var file in report.Files)
        {
            var metrics = file.Metrics;
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"{file.File.Id,-42} {file.MeanAbsDifference,9:0.0000} {file.DifferingPixelFraction * 100,9:0.00} {file.MaxAbsDifference,8} "
                + $"{(metrics is null ? "-" : metrics.RmsePp.ToString("0.0000", CultureInfo.InvariantCulture)),8} "
                + $"{(metrics is null ? "-" : metrics.SsimDifference.ToString("0.00000", CultureInfo.InvariantCulture)),8} "
                + $"{(metrics is null ? "-" : metrics.CompositePp.ToString("0.0000", CultureInfo.InvariantCulture)),13}");
            foreach (var breach in file.Breaches)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"  BREACH {breach}");
            }
        }

        if (!report.VerdictsEvaluated)
        {
            text.AppendLine("Promotion verdicts not evaluated: pass --candidates <folder> to compare them.");
        }

        foreach (var verdict in report.Verdicts)
        {
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"verdict {verdict.Project}.{verdict.Candidate}: {report.Authoritative} {(verdict.AuthoritativePromotable ? "promotes" : "rejects")}, {report.Fast} {(verdict.FastPromotable ? "promotes" : "rejects")}{(verdict.Flipped ? "  FLIPPED" : string.Empty)}");
        }

        text.AppendLine(report.Passed ? "Within thresholds." : "Thresholds broken.");
        return text.ToString();
    }
}
