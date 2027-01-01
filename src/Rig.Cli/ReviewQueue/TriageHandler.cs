using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text.Json;
using DotMake.CommandLine;
using Microsoft.Data.Sqlite;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Core.GitHub;
using Rig.Core.ReviewQueue;

namespace Rig.Cli.ReviewQueue;

/// <summary>Explicit local paths for triage's database, transient projection, managed registry, and Chrome tab host.</summary>
/// <param name="Database">Shared rig SQLite file.</param>
/// <param name="Queue">Transient queue Markdown, outside the vault.</param>
/// <param name="Registry">Default managed-projects file.</param>
/// <param name="Tabs">Optional Chrome tab triage host wiring; null disables live Chrome actions.</param>
internal sealed record TriageHost(string Database, string Queue, string Registry, TabTriageHost? Tabs = null);

/// <summary>Executes <see cref="TriageCommand"/> and its subcommands.</summary>
internal sealed class TriageHandler(TriageHost host, IQueueSource source, TextWriter output, TextWriter error)
    : ICliHandler<TriageCommand>,
      ICliHandler<TriageCommand.RefreshCommand>,
      ICliHandler<TriageCommand.VerifyCommand>
{
    /// <summary>The complete triage CLI.</summary>
    public static Command Build(TriageHost host, IQueueSource source, TextWriter output, TextWriter error)
    {
        var handler = new TriageHandler(host, source, output, error);
        var tabs = new TabTriageHandler(host, output, error);
        return DeclarativeCommand.Build<TriageCommand>(new CliServices()
            .Handle<TriageCommand>(handler)
            .Handle<TriageCommand.RefreshCommand>(handler)
            .Handle<TriageCommand.VerifyCommand>(handler)
            .Handle<TriageCommand.TabsCommand>(tabs)
            .Handle<TriageCommand.TabsCommand.TabsRefreshCommand>(tabs)
            .Handle<TriageCommand.TabsCommand.TabsVaultCommand>(tabs)
            .Handle<TriageCommand.TabsCommand.TabsListCommand>(tabs)
            .Handle<TriageCommand.TabsCommand.TabsPlanCommand>(tabs)
            .Handle<TriageCommand.TabsCommand.TabsApplyCommand>(tabs)
            .Handle<TriageCommand.TabsCommand.TabsRulesCommand>(tabs));
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(TriageCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public async Task<int> HandleAsync(TriageCommand.RefreshCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        var db = command.Database ?? host.Database;
        var queue = command.Queue ?? host.Queue;
        try
        {
            using var service = new QueueService(new QueueStore(db), source, queue);
            var refreshed = await service.RefreshAsync(command.Registry ?? host.Registry, cancellationToken).ConfigureAwait(false);
            foreach (var repo in refreshed.Skipped)
            {
                await error.WriteLineAsync($"Skipped {repo}: not found on GitHub (deleted, renamed or not visible); its items are out of scope.".AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            await output.WriteLineAsync($"Tracked {refreshed.Entries.Count} items; queue: {queue}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or FormatException or JsonException or SqliteException or GhException
            || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            await error.WriteLineAsync($"Triage refresh failed: {e.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }
    }

    /// <inheritdoc />
    public async Task<int> HandleAsync(TriageCommand.VerifyCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        // System.CommandLine accepts an unmatched option as a positional string.
        var hasDoubleDash = context.Result.ParseResult.Tokens.Any(token => token.Type == TokenType.DoubleDash);
        if (command.Path?.StartsWith('-', StringComparison.Ordinal) == true && !hasDoubleDash)
        {
            await error.WriteAsync($"rig: Unrecognized command or argument '{command.Path}'.\nRun 'rig --help' for the commands.\n".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var path = command.Path ?? host.Queue;
        try
        {
            QueueMarkdown.Verify(QueueProjection.Read(path));
            await output.WriteAsync($"Valid triage queue: {path}\n".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            await error.WriteAsync($"Invalid triage queue: {e.Message}\n".AsMemory(), cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Drift;
        }
    }
}
