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

/// <summary>Explicit local paths for triage's database, transient projection and managed registry.</summary>
/// <param name="Database">Shared rig SQLite file.</param>
/// <param name="Queue">Transient queue Markdown, outside the vault.</param>
/// <param name="Registry">Default managed-projects file.</param>
internal sealed record TriageHost(string Database, string Queue, string Registry);

/// <summary><c>rig triage</c>: refresh the persistent queue or verify its Markdown without changing it.</summary>
[CliCommand(Name = "triage", Description = "Persistent PR and issue triage queue.")]
internal sealed class TriageCommand(ICliHandler<TriageCommand> handler)
{
    /// <summary>The complete triage CLI.</summary>
    public static Command Build(TriageHost host, IQueueSource source, TextWriter output, TextWriter error) =>
        DeclarativeCommand.Build<TriageCommand>(new CliServices()
            .Handle<TriageCommand>(_ => DeclarativeCommand.RequireSubcommand(error))
            .Handle<RefreshCommand>((cmd, ct) => RefreshAsync(host, source, output, error, cmd, ct))
            .Handle<VerifyCommand>(cmd => Verify(host, output, error, cmd)));

    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);

    private static async Task<int> RefreshAsync(
        TriageHost host,
        IQueueSource source,
        TextWriter output,
        TextWriter error,
        RefreshCommand cmd,
        CancellationToken cancellationToken)
    {
        var db = cmd.Database ?? host.Database;
        var queue = cmd.Queue ?? host.Queue;
        try
        {
            using var service = new QueueService(new QueueStore(db), source, queue);
            var refreshed = await service.RefreshAsync(cmd.Registry ?? host.Registry, cancellationToken).ConfigureAwait(false);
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

    private static int Verify(TriageHost host, TextWriter output, TextWriter error, VerifyCommand cmd)
    {
        // System.CommandLine accepts an unmatched option as a positional string.
        if (cmd.Path?.StartsWith('-', StringComparison.Ordinal) == true && !cmd.HasDoubleDash)
        {
            error.Write($"rig: Unrecognized command or argument '{cmd.Path}'.\nRun 'rig --help' for the commands.\n");
            return (int)ExitCode.Error;
        }

        var path = cmd.Path ?? host.Queue;
        try
        {
            QueueMarkdown.Verify(QueueProjection.Read(path));
            output.Write($"Valid triage queue: {path}\n");
            return (int)ExitCode.Clean;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            error.Write($"Invalid triage queue: {e.Message}\n");
            return (int)ExitCode.Drift;
        }
    }

    /// <summary><c>rig triage refresh</c>: fetch tracked items and rewrite the queue.</summary>
    [CliCommand(Name = "refresh", Description = "Refresh managed repositories and update the Markdown projection.")]
    internal sealed class RefreshCommand(ICliHandler<RefreshCommand> handler)
    {
        /// <summary>Rig SQLite database override.</summary>
        [CliOption(Name = "--db", Required = false, Description = "Rig SQLite database override.")]
        public string? Database { get; set; }

        /// <summary>Transient queue Markdown override.</summary>
        [CliOption(Name = "--output", Required = false, Description = "Transient queue Markdown override.")]
        public string? Queue { get; set; }

        /// <summary>Managed project registry override.</summary>
        [CliOption(Name = "--config", Required = false, Description = "Managed project registry override.")]
        public string? Registry { get; set; }

        /// <summary>Refreshes the queue and says how many items it tracked.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);
    }

    /// <summary><c>rig triage verify</c>: the Markdown as it stands, never written.</summary>
    [CliCommand(Name = "verify", Description = "Check local Markdown structure and deterministic order. Never update any file or DB.")]
    internal sealed class VerifyCommand(ICliHandler<VerifyCommand> handler)
    {
        /// <summary>Queue Markdown; defaults to rig's local transient queue.</summary>
        [CliArgument(Name = "path", Required = false, Arity = CliArgumentArity.ZeroOrOne, Description = "Queue Markdown; defaults to rig's local transient queue.")]
        public string? Path { get; set; }

        /// <summary>Whether the caller passed a <c>--</c> separator before <see cref="Path"/>.</summary>
        internal bool HasDoubleDash { get; private set; }

        /// <summary>Verifies the queue and says whether it is valid.</summary>
        public Task<int> RunAsync(CliContext context)
        {
            HasDoubleDash = context.Result.ParseResult.Tokens.Any(token => token.Type == TokenType.DoubleDash);
            return handler.HandleAsync(this, context.CancellationToken);
        }
    }
}
