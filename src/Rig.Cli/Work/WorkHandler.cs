using System.CommandLine;
using System.Globalization;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Cli.Rendering;
using Rig.Core;
using Rig.Core.WorkItems;

namespace Rig.Cli.Work;

/// <summary>Where the work list looks when the caller names no root, and whose home a <c>~</c> stands for.</summary>
/// <param name="CodeRoot">The code root holding every clone.</param>
/// <param name="Home">The user's home folder.</param>
internal sealed record WorkHost(string CodeRoot, string Home);

/// <summary>Collects the estate's work items; the real one reads git, GitHub and Claude's session files.</summary>
/// <param name="options">What to collect and how.</param>
/// <param name="cancellationToken">Stops the collection.</param>
internal delegate Task<Collected> CollectWork(WorkCollectOptions options, CancellationToken cancellationToken);

/// <summary>Executes <see cref="WorkCommand"/> and its subcommands.</summary>
internal sealed class WorkHandler(WorkHost host, CollectWork collect, TimeProvider time, TextWriter output, TextWriter error)
    : ICliHandler<WorkCommand>,
      ICliHandler<WorkCommand.ListCommand>
{
    private static readonly Dictionary<string, WorkState> States =
        Enum.GetValues<WorkState>().ToDictionary(state => state.Wire(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The complete work CLI.</summary>
    public static Command Build(WorkHost host, CollectWork collect, TimeProvider time, TextWriter output, TextWriter error)
    {
        var handler = new WorkHandler(host, collect, time, output, error);
        return DeclarativeCommand.Build<WorkCommand>(new CliServices()
            .Handle<WorkCommand>(handler)
            .Handle<WorkCommand.ListCommand>(handler));
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(WorkCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public async Task<int> HandleAsync(WorkCommand.ListCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        // Refused before anything is collected: a typo should not cost a walk of the estate.
        if (Filter(command) is not { } filter)
        {
            return (int)ExitCode.Error;
        }

        var options = new WorkCollectOptions(Path.GetFullPath(Expand(command.Root ?? host.CodeRoot)))
        {
            SessionWindow = TimeSpan.FromDays(command.SessionDays),
            StaleAfter = TimeSpan.FromDays(command.StaleDays),
            Offline = command.Offline,
            Refresh = command.Refresh,
            Probe = !command.NoStatus,
        };
        var collected = await collect(options, cancellationToken).ConfigureAwait(false);
        var report = collected.Report;
        var items = WorkJoin.FilterItems(report.Items, filter);
        if (command.Json)
        {
            await output.WriteAsync((WorkJson.Render(report, items) + "\n").AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await output.WriteAsync((Table(report, items, command.Sessions) + WorkText.Summary(report.Items.Count, items) + "\n").AsMemory(), cancellationToken).ConfigureAwait(false);
            foreach (var warning in report.Warnings)
            {
                await error.WriteAsync($"warning: {Line(warning)}\n".AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        if (command.Timings)
        {
            var phases = string.Join("  ", collected.Timings.Phases.Select(phase => string.Create(CultureInfo.InvariantCulture, $"{phase.Key}={phase.Value:F2}s")));
            await error.WriteAsync(string.Create(CultureInfo.InvariantCulture, $"timings: {phases}  wall={collected.Total:F2}s\n").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return (int)ExitCode.Clean;
    }

    // A cell is one line: a session title or a branch name can carry a newline or an escape sequence.
    private static string Line(string text) =>
        string.Concat(TextSanitizer.StripAnsi(text).Select(character => char.IsControl(character) ? ' ' : character));

    private static string Table(WorkReport report, IReadOnlyList<WorkItem> items, bool includeSessions)
    {
        var table = new TextTable(null, [.. WorkText.Columns.Select(heading => (heading, false))]);
        foreach (var item in items)
        {
            table.Add([.. WorkText.Cells(item, report.GeneratedAt).Select(Line)]);
            foreach (var session in includeSessions ? item.Sessions : [])
            {
                table.Add([.. WorkText.SessionCells(session, report.GeneratedAt).Select(Line)]);
            }
        }

        return table.Render();
    }

    private ItemFilter? Filter(WorkCommand.ListCommand command)
    {
        var states = new HashSet<WorkState>();
        foreach (var name in command.State ?? [])
        {
            if (!States.TryGetValue(name, out var state))
            {
                error.Write($"rig work list: --state: '{name}' is not one of {string.Join(", ", States.Keys)}.\n");
                return null;
            }

            states.Add(state);
        }

        DateTimeOffset? since = null;
        if (command.Since is { Length: > 0 } text)
        {
            try
            {
                since = WorkText.ParseSince(text, time.GetUtcNow());
            }
            catch (FormatException e)
            {
                error.Write($"rig work list: --since: {e.Message}\n");
                return null;
            }
        }

        return new ItemFilter { Repo = command.Repo, States = states, Since = since, IncludeQuietTrunk = command.All };
    }

    private string Expand(string path) =>
        path == "~" ? host.Home
        : path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal) ? Path.Join(host.Home, path[2..])
        : path;
}
