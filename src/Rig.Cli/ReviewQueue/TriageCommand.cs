using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.ReviewQueue;

/// <summary><c>rig triage</c>: refresh the persistent queue or verify its Markdown without changing it.</summary>
[CliCommand(Name = "triage", Description = "Persistent PR and issue triage queue.")]
internal sealed class TriageCommand(ICliHandler<TriageCommand> handler)
{
    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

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
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig triage verify</c>: the Markdown as it stands, never written.</summary>
    [CliCommand(Name = "verify", Description = "Check local Markdown structure and deterministic order. Never update any file or DB.")]
    internal sealed class VerifyCommand(ICliHandler<VerifyCommand> handler)
    {
        /// <summary>Queue Markdown; defaults to rig's local transient queue.</summary>
        [CliArgument(Name = "path", Required = false, Arity = CliArgumentArity.ZeroOrOne, Description = "Queue Markdown; defaults to rig's local transient queue.")]
        public string? Path { get; set; }

        /// <summary>Verifies the queue and says whether it is valid.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
