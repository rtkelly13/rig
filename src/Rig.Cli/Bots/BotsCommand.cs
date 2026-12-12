using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Bots;

/// <summary>
/// <c>rig bots</c>: evaluate bot policies against frozen packets, run bounded autonomous refinement loops,
/// and inspect the append-only refinement ledger.
/// </summary>
[CliCommand(Name = "bots", Description = "Evaluate and autonomously refine bot policies against frozen dev and held-out packets.")]
internal sealed class BotsCommand(ICliHandler<BotsCommand> handler)
{
    /// <summary>A group named without one of its verbs prints the usage error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

    /// <summary><c>rig bots eval</c>.</summary>
    [CliCommand(Name = "eval", Description = "Evaluate a policy file against a frozen packet suite (dev and held-out).")]
    internal sealed class EvalCommand(ICliHandler<EvalCommand> handler)
    {
        /// <summary>Directory containing <c>dev/*.json</c> and optional <c>held-out/*.json</c>.</summary>
        [CliOption(Name = "--suite", Required = true, Description = "Path to evaluation suite directory")]
        public string Suite { get; set; } = null!;

        /// <summary>Policy file whose content is evaluated.</summary>
        [CliOption(Name = "--policy", Required = true, Description = "Path to bot policy file")]
        public string Policy { get; set; } = null!;

        /// <summary>Executable command invoked per packet (receives packet+policy JSON on stdin).</summary>
        [CliOption(Name = "--runner", Required = true, Description = "Runner executable (pass extra args via --runner-arg)")]
        public string Runner { get; set; } = null!;

        /// <summary>Optional arguments forwarded to the runner executable.</summary>
        [CliOption(Name = "--runner-arg", Required = false, Description = "Additional argument passed to --runner (repeatable)")]
        public string[] RunnerArgs { get; set; } = [];

        /// <summary>Emit machine-readable JSON.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
        public bool Json { get; set; }

        /// <summary>Runs the suite evaluation.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig bots refine</c>.</summary>
    [CliCommand(Name = "refine", Description = "Run a bounded autonomous refinement loop with held-out overfitting protection.")]
    internal sealed class RefineCommand(ICliHandler<RefineCommand> handler)
    {
        /// <summary>Bot identifier recorded in ledger entries (for example <c>triage</c>).</summary>
        [CliOption(Name = "--bot", Required = true, Description = "Bot id being refined")]
        public string Bot { get; set; } = null!;

        /// <summary>Directory containing <c>dev/*.json</c> and optional <c>held-out/*.json</c>.</summary>
        [CliOption(Name = "--suite", Required = true, Description = "Path to evaluation suite directory")]
        public string Suite { get; set; } = null!;

        /// <summary>Policy file being refined.</summary>
        [CliOption(Name = "--policy", Required = true, Description = "Path to bot policy file")]
        public string Policy { get; set; } = null!;

        /// <summary>Repository-relative policy path checked against constitution and soft-path rules.</summary>
        [CliOption(Name = "--policy-rel", Required = false, Description = "Repository-relative path of the policy file (defaults to --policy)")]
        public string? PolicyRelativePath { get; set; }

        /// <summary>Append-only NDJSON hypothesis ledger path.</summary>
        [CliOption(Name = "--ledger", Required = true, Description = "Path to append-only NDJSON refinement ledger")]
        public string Ledger { get; set; } = null!;

        /// <summary>Executable command invoked per packet.</summary>
        [CliOption(Name = "--runner", Required = true, Description = "Runner executable")]
        public string Runner { get; set; } = null!;

        /// <summary>Optional arguments forwarded to the runner executable.</summary>
        [CliOption(Name = "--runner-arg", Required = false, Description = "Additional argument passed to --runner (repeatable)")]
        public string[] RunnerArgs { get; set; } = [];

        /// <summary>Executable command invoked to propose a candidate mutation from dev packets only.</summary>
        [CliOption(Name = "--proposer", Required = true, Description = "Candidate proposer executable")]
        public string Proposer { get; set; } = null!;

        /// <summary>Optional arguments forwarded to the proposer executable.</summary>
        [CliOption(Name = "--proposer-arg", Required = false, Description = "Additional argument passed to --proposer (repeatable)")]
        public string[] ProposerArgs { get; set; } = [];

        /// <summary>Maximum candidate iterations to try in this run.</summary>
        [CliOption(Name = "--max-iterations", Required = false, Description = "Maximum refinement iterations (default 3)")]
        public int MaxIterations { get; set; } = 3;

        /// <summary>Write the winning soft-policy update to disk and append attempts to the ledger. Dry-run by default.</summary>
        [CliOption(Name = "--apply", Required = false, Description = "Apply a winning soft-policy update and record attempts to the ledger")]
        public bool Apply { get; set; }

        /// <summary>Emit machine-readable JSON.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
        public bool Json { get; set; }

        /// <summary>Runs the refinement loop.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig bots ledger</c>.</summary>
    [CliCommand(Name = "ledger", Description = "Show recorded refinement hypotheses and outcomes from the NDJSON ledger.")]
    internal sealed class LedgerCommand(ICliHandler<LedgerCommand> handler)
    {
        /// <summary>Append-only NDJSON hypothesis ledger path.</summary>
        [CliOption(Name = "--ledger", Required = true, Description = "Path to NDJSON refinement ledger")]
        public string Ledger { get; set; } = null!;

        /// <summary>Optional bot filter.</summary>
        [CliOption(Name = "--bot", Required = false, Description = "Filter entries to one bot id")]
        public string? Bot { get; set; }

        /// <summary>Emit machine-readable JSON.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
        public bool Json { get; set; }

        /// <summary>Prints the ledger.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig bots doctor</c>.</summary>
    [CliCommand(Name = "doctor", Description = "Validate factory module trust zones, isolation rules, and anti-sycophancy caps.")]
    internal sealed class DoctorCommand(ICliHandler<DoctorCommand> handler)
    {
        /// <summary>Path to the factory modules manifest JSON file.</summary>
        [CliOption(Name = "--manifest", Required = true, Description = "Path to factory-modules.json manifest")]
        public string Manifest { get; set; } = null!;

        /// <summary>Emit machine-readable JSON.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
        public bool Json { get; set; }

        /// <summary>Runs the doctor checks.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig bots review</c>.</summary>
    [CliCommand(Name = "review", Description = "Run silent-collector quorum review with decision-model correlation and bounded 1-round dissent.")]
    internal sealed class ReviewCommand(ICliHandler<ReviewCommand> handler)
    {
        /// <summary>Path to the factory modules manifest JSON file.</summary>
        [CliOption(Name = "--manifest", Required = true, Description = "Path to factory-modules.json manifest")]
        public string Manifest { get; set; } = null!;

        /// <summary>Repository slug (for example <c>rtkelly-labs/Lake.NET</c>).</summary>
        [CliOption(Name = "--repo", Required = true, Description = "Repository slug")]
        public string Repo { get; set; } = null!;

        /// <summary>Git ref or PR identifier being reviewed.</summary>
        [CliOption(Name = "--ref", Required = true, Description = "Git ref, SHA, or PR id")]
        public string Ref { get; set; } = null!;

        /// <summary>Optional path to a unified diff file handed to collectors.</summary>
        [CliOption(Name = "--diff", Required = false, Description = "Optional path to diff file")]
        public string? DiffPath { get; set; }

        /// <summary>Optional SQLite DB path to persist published/split clusters for <c>rig bots brief</c>.</summary>
        [CliOption(Name = "--db", Required = false, Description = "Optional SQLite DB path to persist clusters")]
        public string? DbPath { get; set; }

        /// <summary>Emit machine-readable JSON.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
        public bool Json { get; set; }

        /// <summary>Runs the quorum review pipeline.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig bots brief</c>.</summary>
    [CliCommand(Name = "brief", Description = "Show the capped Daily Top-N escalation brief and Tricorder collector noise health.")]
    internal sealed class BriefCommand(ICliHandler<BriefCommand> handler)
    {
        /// <summary>Optional primary SQLite DB path (defaults to rig.db).</summary>
        [CliOption(Name = "--db", Required = false, Description = "Primary SQLite database path")]
        public string? DbPath { get; set; }

        /// <summary>Optional offline read-only replica path (forces read-only mode).</summary>
        [CliOption(Name = "--replica", Required = false, Description = "Read-only offline replica SQLite path")]
        public string? ReplicaPath { get; set; }

        /// <summary>Maximum non-P0 items shown (default 5).</summary>
        [CliOption(Name = "--max", Required = false, Description = "Maximum daily brief items (default 5)")]
        public int MaxItems { get; set; } = 5;

        /// <summary>Emit machine-readable JSON.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
        public bool Json { get; set; }

        /// <summary>Prints the brief.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig bots feedback</c>.</summary>
    [CliCommand(Name = "feedback", Description = "Record Tricorder Accept/Reject/Snooze feedback for a surfaced cluster.")]
    internal sealed class FeedbackCommand(ICliHandler<FeedbackCommand> handler)
    {
        /// <summary>Cluster id from <c>rig bots brief</c>.</summary>
        [CliOption(Name = "--cluster", Required = true, Description = "Cluster id")]
        public string ClusterId { get; set; } = null!;

        /// <summary>Verdict: accept, reject, or snooze.</summary>
        [CliOption(Name = "--verdict", Required = true, Description = "accept, reject, or snooze")]
        public string Verdict { get; set; } = null!;

        /// <summary>Optional short rationale.</summary>
        [CliOption(Name = "--note", Required = false, Description = "Optional feedback note")]
        public string? Note { get; set; }

        /// <summary>Optional SQLite DB path (defaults to rig.db).</summary>
        [CliOption(Name = "--db", Required = false, Description = "SQLite database path")]
        public string? DbPath { get; set; }

        /// <summary>Emit machine-readable JSON.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
        public bool Json { get; set; }

        /// <summary>Records the feedback.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig bots memory</c>: query and update the dedicated disposable git-backed estate memory store.</summary>
    [CliCommand(Name = "memory", Description = "Query and mutate the dedicated disposable git-backed estate memory graph (Beads / beads_rust / hash-ID git).")]
    internal sealed class MemoryCommand(ICliHandler<MemoryCommand> handler)
    {
        /// <summary>Requires one of ready, add, claim, or close.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

        /// <summary><c>rig bots memory ready</c>.</summary>
        [CliCommand(Name = "ready", Description = "List unblocked work items from the estate memory graph (or all items with --all).")]
        internal sealed class ReadyCommand(ICliHandler<ReadyCommand> handler)
        {
            /// <summary>Path to the factory modules manifest JSON file.</summary>
            [CliOption(Name = "--manifest", Required = true, Description = "Path to factory-modules.json manifest")]
            public string Manifest { get; set; } = null!;

            /// <summary>Optional repository slug filter (for example <c>rtkelly-labs/Diffra</c>).</summary>
            [CliOption(Name = "--repo", Required = false, Description = "Filter items to one repository slug")]
            public string? Repo { get; set; }

            /// <summary>Include blocked, in-progress, and closed items instead of strictly ready items.</summary>
            [CliOption(Name = "--all", Required = false, Description = "List all items instead of strictly unblocked ready work")]
            public bool All { get; set; }

            /// <summary>Maximum number of items to return (default 20).</summary>
            [CliOption(Name = "--limit", Required = false, Description = "Maximum items to return (default 20)")]
            public int Limit { get; set; } = 20;

            /// <summary>Optional override path for the disposable memory git repo.</summary>
            [CliOption(Name = "--repo-dir", Required = false, Description = "Override path for the disposable estate memory git repo")]
            public string? RepoDir { get; set; }

            /// <summary>Emit machine-readable JSON.</summary>
            [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
            public bool Json { get; set; }

            /// <summary>Lists matching items.</summary>
            public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
        }

        /// <summary><c>rig bots memory add</c>.</summary>
        [CliCommand(Name = "add", Description = "Add a cross-repo work item, hypothesis, or dependency to the disposable git memory store.")]
        internal sealed class AddCommand(ICliHandler<AddCommand> handler)
        {
            /// <summary>Path to the factory modules manifest JSON file.</summary>
            [CliOption(Name = "--manifest", Required = true, Description = "Path to factory-modules.json manifest")]
            public string Manifest { get; set; } = null!;

            /// <summary>Estate repository slug this item belongs to.</summary>
            [CliOption(Name = "--repo", Required = true, Description = "Repository slug (or 'estate')")]
            public string Repo { get; set; } = null!;

            /// <summary>Short summary title.</summary>
            [CliOption(Name = "--title", Required = true, Description = "Item title")]
            public string Title { get; set; } = null!;

            /// <summary>Priority: P0, P1, P2, or P3 (default P2).</summary>
            [CliOption(Name = "--priority", Required = false, Description = "Priority P0..P3 (default P2)")]
            public string Priority { get; set; } = "P2";

            /// <summary>Optional repeatable tags.</summary>
            [CliOption(Name = "--tag", Required = false, Description = "Tag label (repeatable)")]
            public string[] Tags { get; set; } = [];

            /// <summary>Optional target item ids blocked by this item.</summary>
            [CliOption(Name = "--blocks", Required = false, Description = "Target item id blocked by this item (repeatable)")]
            public string[] Blocks { get; set; } = [];

            /// <summary>Optional predecessor item ids that block this item.</summary>
            [CliOption(Name = "--blocked-by", Required = false, Description = "Predecessor item id blocking this item (repeatable)")]
            public string[] BlockedBy { get; set; } = [];

            /// <summary>Optional provenance item ids this item was discovered from.</summary>
            [CliOption(Name = "--discovered-from", Required = false, Description = "Provenance item id (repeatable)")]
            public string[] DiscoveredFrom { get; set; } = [];

            /// <summary>Optional notes or experiment hypothesis.</summary>
            [CliOption(Name = "--notes", Required = false, Description = "Optional notes")]
            public string? Notes { get; set; }

            /// <summary>Optional override path for the disposable memory git repo.</summary>
            [CliOption(Name = "--repo-dir", Required = false, Description = "Override path for the disposable estate memory git repo")]
            public string? RepoDir { get; set; }

            /// <summary>Emit machine-readable JSON.</summary>
            [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
            public bool Json { get; set; }

            /// <summary>Creates the item.</summary>
            public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
        }

        /// <summary><c>rig bots memory claim</c>.</summary>
        [CliCommand(Name = "claim", Description = "Atomically claim an open estate memory item for a worker or agent.")]
        internal sealed class ClaimCommand(ICliHandler<ClaimCommand> handler)
        {
            /// <summary>Path to the factory modules manifest JSON file.</summary>
            [CliOption(Name = "--manifest", Required = true, Description = "Path to factory-modules.json manifest")]
            public string Manifest { get; set; } = null!;

            /// <summary>Hash id of the item to claim.</summary>
            [CliOption(Name = "--id", Required = true, Description = "Memory item id")]
            public string Id { get; set; } = null!;

            /// <summary>Worker or agent identifier claiming the item.</summary>
            [CliOption(Name = "--worker", Required = true, Description = "Worker id claiming this item")]
            public string Worker { get; set; } = null!;

            /// <summary>Optional override path for the disposable memory git repo.</summary>
            [CliOption(Name = "--repo-dir", Required = false, Description = "Override path for the disposable estate memory git repo")]
            public string? RepoDir { get; set; }

            /// <summary>Emit machine-readable JSON.</summary>
            [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
            public bool Json { get; set; }

            /// <summary>Claims the item.</summary>
            public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
        }

        /// <summary><c>rig bots memory close</c>.</summary>
        [CliCommand(Name = "close", Description = "Mark an estate memory item closed and unblock downstream DAG items.")]
        internal sealed class CloseCommand(ICliHandler<CloseCommand> handler)
        {
            /// <summary>Path to the factory modules manifest JSON file.</summary>
            [CliOption(Name = "--manifest", Required = true, Description = "Path to factory-modules.json manifest")]
            public string Manifest { get; set; } = null!;

            /// <summary>Hash id of the item to close.</summary>
            [CliOption(Name = "--id", Required = true, Description = "Memory item id")]
            public string Id { get; set; } = null!;

            /// <summary>Optional resolution summary.</summary>
            [CliOption(Name = "--resolution", Required = false, Description = "Optional resolution summary")]
            public string? Resolution { get; set; }

            /// <summary>Optional override path for the disposable memory git repo.</summary>
            [CliOption(Name = "--repo-dir", Required = false, Description = "Override path for the disposable estate memory git repo")]
            public string? RepoDir { get; set; }

            /// <summary>Emit machine-readable JSON.</summary>
            [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON")]
            public bool Json { get; set; }

            /// <summary>Closes the item.</summary>
            public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
        }
    }
}
