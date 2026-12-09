using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Image;

namespace Rig.Cli.Image;

/// <summary>Executes <see cref="CutsCommand"/>.</summary>
internal sealed class CutsHandler(ImageHost host, TextWriter output, TextWriter error)
    : ICliHandler<CutsCommand>
{
    /// <inheritdoc />
    public async Task<int> HandleAsync(CutsCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        try
        {
            var project = ImageProjects.Resolve(host.RepoRoot, command.Project);
            var csv = Path.Join(project.Cuts, ProductionCuts.CsvName);
            if (!File.Exists(csv))
            {
                throw new FileNotFoundException($"expected {ProductionCuts.CsvName} at {csv}, found none", csv);
            }

            var cuts = ProductionCuts.Read(csv, await File.ReadAllTextAsync(csv, cancellationToken).ConfigureAwait(false));
            var target = command.OutputDir is null ? project.Cuts : Path.GetFullPath(command.OutputDir);
            IReadOnlyList<string> written;
            var renderer = await host.LaunchAuthoritative(command.Chromium).ConfigureAwait(false);
            await using (renderer.ConfigureAwait(false))
            {
                written = await ProductionCuts.ExportAsync(cuts, target, project.Svg, project.Favicon, renderer, cancellationToken).ConfigureAwait(false);
            }

            await output.WriteLineAsync($"Exported {written.Count} {project.Name} cuts to {target}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or FileNotFoundException or RendererUnavailableException)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }
}
