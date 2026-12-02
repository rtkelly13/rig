using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Work;

/// <summary><c>rig work</c>: work items joining branches, worktrees, PRs and Claude sessions. Read-only.</summary>
[CliCommand(Name = "work", Description = "Work items: one row per (repo, branch), with its worktrees, PR and Claude sessions.")]
internal sealed class WorkCommand(ICliHandler<WorkCommand> handler)
{
    /// <summary>A group named without its verb is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

    /// <summary><c>rig work list</c>: branches across the estate joined with PRs and Claude sessions.</summary>
    [CliCommand(Name = "list", Description = "List work items: branches across the estate joined with PRs and Claude sessions.")]
    internal sealed class ListCommand(ICliHandler<ListCommand> handler)
    {
        /// <summary>Only repos whose name contains this text.</summary>
        [CliOption(Name = "--repo", Required = false, Description = "Only repos whose name contains this text.")]
        public string? Repo { get; set; }

        /// <summary>Only these states.</summary>
        [CliOption(Name = "--state", Required = false, Description = "Only these states (repeatable): active, merged, closed, stale, trunk, unattached.")]
        public string[]? State { get; set; }

        /// <summary>Only items active since this moment.</summary>
        [CliOption(Name = "--since", Required = false, Description = "Only items active since: 7d, 24h, 2w or an ISO date.")]
        public string? Since { get; set; }

        /// <summary>Include quiet trunk items.</summary>
        [CliOption(Name = "--all", Description = "Include quiet trunk items (clean default branch, no sessions).")]
        public bool All { get; set; }

        /// <summary>Machine-readable output.</summary>
        [CliOption(Name = "--json", Description = "Machine-readable output (schema in docs/desktop-manager/work-items.md).")]
        public bool Json { get; set; }

        /// <summary>List each item's sessions under it.</summary>
        [CliOption(Name = "--sessions", Description = "List each item's sessions under it.")]
        public bool Sessions { get; set; }

        /// <summary>Skip GitHub.</summary>
        [CliOption(Name = "--offline", Description = "Skip GitHub; PR columns read '-'.")]
        public bool Offline { get; set; }

        /// <summary>Bypass the caches.</summary>
        [CliOption(Name = "--refresh", Description = "Bypass the PR and clone-list caches.")]
        public bool Refresh { get; set; }

        /// <summary>Skip git status per checkout.</summary>
        [CliOption(Name = "--no-status", Description = "Skip git status per checkout (faster; dirty reads unknown).")]
        public bool NoStatus { get; set; }

        /// <summary>Days without activity before an item is stale.</summary>
        [CliOption(Name = "--stale-days", Description = "Days without activity before 'stale'.")]
        public int StaleDays { get; set; } = 14;

        /// <summary>How far back to read Claude sessions.</summary>
        [CliOption(Name = "--session-days", Description = "How far back to read Claude sessions.")]
        public int SessionDays { get; set; } = 30;

        /// <summary>Code root holding every clone.</summary>
        [CliOption(Name = "--root", Required = false, Description = "Code root holding every clone.")]
        public string? Root { get; set; }

        /// <summary>Print seconds per phase.</summary>
        [CliOption(Name = "--timings", Description = "Print seconds per phase to stderr.")]
        public bool Timings { get; set; }

        /// <summary>Collects the estate and writes the filtered list.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
