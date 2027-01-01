using System.Globalization;
using System.Text;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Image.Lineage;

namespace Rig.Cli.Image;

/// <summary>Executes <see cref="LineageCommand"/> and its subcommands.</summary>
internal sealed class LineageHandler(TextWriter output, TextWriter error)
    : ICliHandler<LineageCommand>,
      ICliHandler<LineageCommand.InitCommand>,
      ICliHandler<LineageCommand.AddCommand>,
      ICliHandler<LineageCommand.DecideCommand>,
      ICliHandler<LineageCommand.RenderCommand>,
      ICliHandler<LineageCommand.MermaidCommand>,
      ICliHandler<LineageCommand.ShowCommand>
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <inheritdoc />
    public Task<int> HandleAsync(LineageCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public async Task<int> HandleAsync(LineageCommand.InitCommand command, CliContext context)
    {
        var path = Path.GetFullPath(command.File);
        var graph = LineageGraph.Create(command.Project, command.Goal);
        try
        {
            await WriteAtomicallyAsync(path, graph.ToJson(), overwrite: false, context.CancellationToken).ConfigureAwait(false);
        }
        catch (IOException) when (Path.Exists(path))
        {
            await error.WriteLineAsync($"Error: {path} already exists; init never replaces a recorded lineage".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        await output.WriteLineAsync($"Initialized lineage graph for '{graph.Project}' at {path}".AsMemory(), context.CancellationToken).ConfigureAwait(false);
        return (int)ExitCode.Clean;
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(LineageCommand.AddCommand command, CliContext context)
    {
        var path = Path.GetFullPath(command.File);
        if (!File.Exists(path))
        {
            await error.WriteLineAsync($"Error: expected a lineage JSON file at {path}, found none".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var graph = LineageGraph.FromJson(await File.ReadAllTextAsync(path, context.CancellationToken).ConfigureAwait(false));
            var status = ParseStatus(command.Status);
            var scores = ParseScores(command.Scores);
            var parameters = ParseParams(command.Params);
            var parents = command.Parents
                .SelectMany(p => p.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .ToList();
            var incoming = parents.Select(p => new LineageEdge(p, command.Id, command.Action, command.Delta)).ToList();

            var node = new LineageNode(
                command.Id,
                command.Label,
                command.Generator,
                command.Asset,
                status,
                command.Reason,
                scores.Count > 0 ? scores : null,
                parameters.Count > 0 ? parameters : null,
                DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));

            var updated = graph.WithNode(node, incoming);
            await WriteAtomicallyAsync(path, updated.ToJson(), overwrite: true, context.CancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"Added node '{node.Id}' ({node.Status}) to {path}".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidDataException)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(LineageCommand.DecideCommand command, CliContext context)
    {
        var path = Path.GetFullPath(command.File);
        if (!File.Exists(path))
        {
            await error.WriteLineAsync($"Error: expected a lineage JSON file at {path}, found none".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var graph = LineageGraph.FromJson(await File.ReadAllTextAsync(path, context.CancellationToken).ConfigureAwait(false));
            var status = ParseStatus(command.Status);
            var scores = ParseScores(command.Scores);
            var updated = graph.WithDecision(command.Id, status, command.Reason, scores.Count > 0 ? scores : null);
            await WriteAtomicallyAsync(path, updated.ToJson(), overwrite: true, context.CancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"Updated node '{command.Id}' -> {status}".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidDataException or KeyNotFoundException)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(LineageCommand.RenderCommand command, CliContext context)
    {
        var path = Path.GetFullPath(command.File);
        if (!File.Exists(path))
        {
            await error.WriteLineAsync($"Error: expected a lineage JSON file at {path}, found none".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var graph = LineageGraph.FromJson(await File.ReadAllTextAsync(path, context.CancellationToken).ConfigureAwait(false));
            var outPath = command.Out is not null
                ? Path.GetFullPath(command.Out)
                : Path.ChangeExtension(path, ".html");
            RequireDistinctOutput(path, outPath);
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            var html = LineageVisualizer.RenderHtml(graph);
            await File.WriteAllTextAsync(outPath, html, Utf8NoBom, context.CancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"Rendered RL lineage visualization ({graph.Nodes.Count} nodes, {graph.Edges.Count} edges) to {outPath}".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }
        catch (InvalidDataException exception)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(LineageCommand.MermaidCommand command, CliContext context)
    {
        var path = Path.GetFullPath(command.File);
        if (!File.Exists(path))
        {
            await error.WriteLineAsync($"Error: expected a lineage JSON file at {path}, found none".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var graph = LineageGraph.FromJson(await File.ReadAllTextAsync(path, context.CancellationToken).ConfigureAwait(false));
            var mermaid = graph.ExportMermaid();
            if (command.Out is not null)
            {
                var outPath = Path.GetFullPath(command.Out);
                RequireDistinctOutput(path, outPath);
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                await File.WriteAllTextAsync(outPath, mermaid, Utf8NoBom, context.CancellationToken).ConfigureAwait(false);
                await output.WriteLineAsync($"Wrote Mermaid lineage diagram to {outPath}".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                await output.WriteAsync(mermaid.AsMemory(), context.CancellationToken).ConfigureAwait(false);
            }

            return (int)ExitCode.Clean;
        }
        catch (InvalidDataException exception)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(LineageCommand.ShowCommand command, CliContext context)
    {
        var path = Path.GetFullPath(command.File);
        if (!File.Exists(path))
        {
            await error.WriteLineAsync($"Error: expected a lineage JSON file at {path}, found none".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        try
        {
            var graph = LineageGraph.FromJson(await File.ReadAllTextAsync(path, context.CancellationToken).ConfigureAwait(false));
            var layers = graph.ComputeLayers();
            var sb = new StringBuilder();
            sb.AppendLine(CultureInfo.InvariantCulture, $"LINEAGE: {graph.Project} ({graph.Nodes.Count} nodes, {graph.Edges.Count} edges)");
            if (!string.IsNullOrWhiteSpace(graph.Goal))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Goal: {graph.Goal}");
            }

            if (command.Node is not null)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"\nAncestor trajectory to '{command.Node}':");
                foreach (var n in graph.AncestorLineage(command.Node))
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  [L{layers[n.Id]}] {n.Id,-24} {n.Status,-10} {n.Label}{(string.IsNullOrWhiteSpace(n.DecisionReason) ? string.Empty : $" — {n.DecisionReason}")}");
                }
            }
            else
            {
                sb.AppendLine("\nRollout layers:");
                foreach (var n in graph.Nodes.OrderBy(x => layers[x.Id]))
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  [L{layers[n.Id]}] {n.Id,-24} {n.Status,-10} {n.Label}{(string.IsNullOrWhiteSpace(n.DecisionReason) ? string.Empty : $" — {n.DecisionReason}")}");
                }

                var discarded = graph.DiscardedNodes();
                if (discarded.Count > 0)
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"\nDiscarded dead-end memory ({discarded.Count}):");
                    foreach (var d in discarded)
                    {
                        sb.AppendLine(CultureInfo.InvariantCulture, $"  - {d.Id}: {d.DecisionReason ?? "(no reason recorded)"}");
                    }
                }
            }

            await output.WriteAsync(sb.ToString().AsMemory(), context.CancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }
        catch (Exception exception) when (exception is InvalidDataException or KeyNotFoundException)
        {
            await error.WriteLineAsync($"Error: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }

    /// <summary>Writes a sibling staging file and moves it into place, so an interrupted write never truncates the recorded history.</summary>
    private static async Task WriteAtomicallyAsync(string path, string text, bool overwrite, CancellationToken cancellationToken)
    {
        var target = ResolveLink(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var staging = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(staging, text, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            File.Move(staging, target, overwrite);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    private static void RequireDistinctOutput(string input, string outPath)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.Equals(ResolveLink(input), ResolveLink(outPath), comparison))
        {
            throw new InvalidDataException($"expected an output path other than the lineage file, found {outPath}; pass a different --out");
        }
    }

    private static string ResolveLink(string path) =>
        new FileInfo(path).LinkTarget is null ? path : File.ResolveLinkTarget(path, returnFinalTarget: true)!.FullName;

    private static NodeStatus ParseStatus(string raw)
    {
        if (Enum.TryParse<NodeStatus>(raw, ignoreCase: true, out var status) && Enum.IsDefined(status))
        {
            return status;
        }

        throw new ArgumentException($"expected status from {string.Join(", ", Enum.GetNames<NodeStatus>())}, found '{raw}'", nameof(raw));
    }

    private static Dictionary<string, double> ParseScores(string[] items)
    {
        var dict = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var idx = item.IndexOf('=', StringComparison.Ordinal);
            if (idx <= 0 || idx == item.Length - 1)
            {
                throw new FormatException($"expected score as key=number, found '{item}'");
            }

            var key = item[..idx].Trim();
            var val = double.Parse(item[(idx + 1)..].Trim(), CultureInfo.InvariantCulture);
            dict[key] = val;
        }

        return dict;
    }

    private static Dictionary<string, string> ParseParams(string[] items)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var idx = item.IndexOf('=', StringComparison.Ordinal);
            if (idx <= 0)
            {
                throw new FormatException($"expected param as key=value, found '{item}'");
            }

            dict[item[..idx].Trim()] = item[(idx + 1)..].Trim();
        }

        return dict;
    }
}
