using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.ReviewQueue;

/// <summary><c>rig triage</c>: refresh the persistent queue, verify its Markdown, or triage open Chrome tabs.</summary>
[CliCommand(Name = "triage", Description = "Persistent PR, issue, and Chrome tab triage queue.")]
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

    /// <summary><c>rig triage tabs</c>: snapshot, auto-close recoverable tabs, and rank Obsidian vault candidates.</summary>
    [CliCommand(Name = "tabs", Description = "Triage open Chrome tabs: detect idle/recoverable tabs, auto-close easy ones, and rank Obsidian vault candidates.")]
    internal sealed class TabsCommand(ICliHandler<TabsCommand> handler)
    {
        /// <summary>A group named without one of its verbs is the parser's error.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

        /// <summary><c>rig triage tabs refresh</c>: snapshot Chrome tabs and update idle/open tracking in SQLite.</summary>
        [CliCommand(Name = "refresh", Description = "Read open Chrome tabs, track open/idle age in SQLite, and classify them for triage.")]
        internal sealed class TabsRefreshCommand(ICliHandler<TabsRefreshCommand> handler)
        {
            /// <summary>Rig SQLite database override.</summary>
            [CliOption(Name = "--db", Required = false, Description = "Rig SQLite database override.")]
            public string? Database { get; set; }

            /// <summary>Obsidian vault folder override.</summary>
            [CliOption(Name = "--vault", Required = false, Description = "Obsidian vault folder override.")]
            public string? Vault { get; set; }

            /// <summary>Only this Chrome profile directory or display name.</summary>
            [CliOption(Name = "--profile", Required = false, Description = "Only this Chrome profile directory or display name.")]
            public string? Profile { get; set; }

            /// <summary>Minutes a recoverable tab must be idle before auto-closing (default 60).</summary>
            [CliOption(Name = "--idle-minutes", Required = false, Description = "Minutes a recoverable tab must be idle before qualifying for auto-close (default 60).")]
            public int IdleMinutes { get; set; } = 60;

            /// <summary>Skip GitHub PR lookups.</summary>
            [CliOption(Name = "--no-github", Required = false, Description = "Skip GitHub PR state lookups.")]
            public bool NoGitHub { get; set; }

            /// <summary>Emit machine-readable JSON.</summary>
            [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON.")]
            public bool Json { get; set; }

            /// <summary>Refreshes the Chrome tab triage snapshot.</summary>
            public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
        }

        /// <summary><c>rig triage tabs vault</c>: rank Obsidian vault candidates and optionally export a capture ledger.</summary>
        [CliCommand(Name = "vault", Description = "Rank open tabs worth saving to the Obsidian vault and optionally export a vault-triage TSV ledger.")]
        internal sealed class TabsVaultCommand(ICliHandler<TabsVaultCommand> handler)
        {
            /// <summary>Write a vault-triage-compatible TSV ledger to this path.</summary>
            [CliOption(Name = "--export", Required = false, Description = "Write a vault-triage-compatible TSV ledger to this path.")]
            public string? ExportPath { get; set; }

            /// <summary>Publish candidates to ~/.rig/feeds/tab-triage.json (and the default TSV ledger).</summary>
            [CliOption(Name = "--write", Required = false, Description = "Publish candidates to ~/.rig/feeds/tab-triage.json (and the default TSV ledger).")]
            public bool WriteDefault { get; set; }

            /// <summary>Only include tabs already explicitly queued for the vault.</summary>
            [CliOption(Name = "--queued-only", Required = false, Description = "Only include tabs explicitly queued for the vault.")]
            public bool QueuedOnly { get; set; }

            /// <summary>Read the persisted SQLite snapshot instead of opening Chrome.</summary>
            [CliOption(Name = "--no-refresh", Required = false, Description = "Use the saved triage snapshot without reading live Chrome.")]
            public bool NoRefresh { get; set; }

            /// <summary>Only this Chrome profile directory or display name.</summary>
            [CliOption(Name = "--profile", Required = false, Description = "Only this Chrome profile directory or display name.")]
            public string? Profile { get; set; }

            /// <summary>Minutes a recoverable tab must be idle (default 60).</summary>
            [CliOption(Name = "--idle-minutes", Required = false, Description = "Idle threshold in minutes (default 60).")]
            public int IdleMinutes { get; set; } = 60;

            /// <summary>Skip GitHub PR lookups.</summary>
            [CliOption(Name = "--no-github", Required = false, Description = "Skip GitHub PR state lookups.")]
            public bool NoGitHub { get; set; }

            /// <summary>Emit machine-readable JSON.</summary>
            [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON.")]
            public bool Json { get; set; }

            /// <summary>Rig SQLite database override.</summary>
            [CliOption(Name = "--db", Required = false, Description = "Rig SQLite database override.")]
            public string? Database { get; set; }

            /// <summary>Obsidian vault folder override.</summary>
            [CliOption(Name = "--vault", Required = false, Description = "Obsidian vault folder override.")]
            public string? Vault { get; set; }

            /// <summary>Lists and optionally exports Obsidian vault candidates.</summary>
            public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
        }

        /// <summary><c>rig triage tabs list</c>: inspect triaged Chrome tabs by bucket or idle status.</summary>
        [CliCommand(Name = "list", Description = "List triaged Chrome tabs filtered by bucket or idle state.")]
        internal sealed class TabsListCommand(ICliHandler<TabsListCommand> handler)
        {
            /// <summary>Filter bucket: all, auto_close, vault_candidate, review, protected, queued, recovered, or closed.</summary>
            [CliOption(Name = "--bucket", Required = false, Description = "Filter bucket: all, auto_close, vault_candidate, review, protected, queued, recovered, or closed.")]
            public string Bucket { get; set; } = "all";

            /// <summary>Show only idle or discarded tabs.</summary>
            [CliOption(Name = "--idle-only", Required = false, Description = "Only show idle or discarded tabs.")]
            public bool IdleOnly { get; set; }

            /// <summary>Refresh from live Chrome before listing.</summary>
            [CliOption(Name = "--refresh", Required = false, Description = "Refresh from live Chrome before listing.")]
            public bool Refresh { get; set; }

            /// <summary>Only this Chrome profile directory or display name.</summary>
            [CliOption(Name = "--profile", Required = false, Description = "Only this Chrome profile directory or display name.")]
            public string? Profile { get; set; }

            /// <summary>Idle threshold in minutes (default 60).</summary>
            [CliOption(Name = "--idle-minutes", Required = false, Description = "Idle threshold in minutes (default 60).")]
            public int IdleMinutes { get; set; } = 60;

            /// <summary>Skip GitHub PR lookups when refreshing.</summary>
            [CliOption(Name = "--no-github", Required = false, Description = "Skip GitHub PR state lookups when refreshing.")]
            public bool NoGitHub { get; set; }

            /// <summary>Emit machine-readable JSON.</summary>
            [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON.")]
            public bool Json { get; set; }

            /// <summary>Rig SQLite database override.</summary>
            [CliOption(Name = "--db", Required = false, Description = "Rig SQLite database override.")]
            public string? Database { get; set; }

            /// <summary>Obsidian vault folder override.</summary>
            [CliOption(Name = "--vault", Required = false, Description = "Obsidian vault folder override.")]
            public string? Vault { get; set; }

            /// <summary>Lists triaged tabs.</summary>
            public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
        }

        /// <summary><c>rig triage tabs plan</c>: emit a versioned structured JSON triage plan without mutating Chrome or SQLite.</summary>
        [CliCommand(Name = "plan", Description = "Build a structured JSON triage plan for review or agent editing (read-only; pass to `triage tabs apply`).")]
        internal sealed class TabsPlanCommand(ICliHandler<TabsPlanCommand> handler)
        {
            /// <summary>Write the JSON plan to this file path (for example <c>temp/triage/tab-plan.json</c>).</summary>
            [CliOption(Name = "--output", Required = false, Description = "Write the structured JSON plan to this file.")]
            public string? OutputPath { get; set; }

            /// <summary>Emit the structured JSON plan to stdout.</summary>
            [CliOption(Name = "--json", Required = false, Description = "Emit the structured JSON plan to stdout.")]
            public bool Json { get; set; }

            /// <summary>Minutes a recoverable tab must be idle before proposing close (default 60).</summary>
            [CliOption(Name = "--idle-minutes", Required = false, Description = "Idle threshold in minutes (default 60).")]
            public int IdleMinutes { get; set; } = 60;

            /// <summary>Also propose closing idle non-vault review tabs beyond --idle-minutes.</summary>
            [CliOption(Name = "--include-stale-review", Required = false, Description = "Also propose closing idle non-vault review tabs.")]
            public bool IncludeStaleReview { get; set; }

            /// <summary>Pre-fill vault_queue as the action for Obsidian vault candidates (otherwise left as review with suggested_action=vault_queue).</summary>
            [CliOption(Name = "--propose-vault", Required = false, Description = "Set action=vault_queue for vault candidates (default leaves them as review with suggested_action).")]
            public bool ProposeVault { get; set; }

            /// <summary>Only emit entries with an executable action (omit undecided review entries).</summary>
            [CliOption(Name = "--actionable-only", Required = false, Description = "Only emit entries whose action is not `review`.")]
            public bool ActionableOnly { get; set; }

            /// <summary>Only this Chrome profile directory or display name.</summary>
            [CliOption(Name = "--profile", Required = false, Description = "Only this Chrome profile directory or display name.")]
            public string? Profile { get; set; }

            /// <summary>Skip GitHub PR lookups.</summary>
            [CliOption(Name = "--no-github", Required = false, Description = "Skip GitHub PR state lookups.")]
            public bool NoGitHub { get; set; }

            /// <summary>Rig SQLite database override.</summary>
            [CliOption(Name = "--db", Required = false, Description = "Rig SQLite database override.")]
            public string? Database { get; set; }

            /// <summary>Obsidian vault folder override.</summary>
            [CliOption(Name = "--vault", Required = false, Description = "Obsidian vault folder override.")]
            public string? Vault { get; set; }

            /// <summary>Generates the structured Chrome tab triage plan.</summary>
            public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
        }

        /// <summary><c>rig triage tabs apply</c>: validate and execute a structured JSON triage plan from a file or stdin.</summary>
        [CliCommand(Name = "apply", Description = "Apply a structured JSON triage plan (full plan, JSON array, or jq/NDJSON stream) from a file or stdin.")]
        internal sealed class TabsApplyCommand(ICliHandler<TabsApplyCommand> handler)
        {
            /// <summary>Path to the JSON plan file, or <c>-</c> (default) to read JSON from stdin (for jq/agent pipelines).</summary>
            [CliArgument(Name = "plan", Required = false, Arity = CliArgumentArity.ZeroOrOne, Description = "Path to the structured JSON plan file, or `-` (default) to read from stdin.")]
            public string PlanPath { get; set; } = "-";

            /// <summary>Validate and preview outcomes without closing tabs, mutating SQLite, or writing the vault ledger.</summary>
            [CliOption(Name = "--dry-run", Required = false, Description = "Validate and preview outcomes without mutating Chrome, SQLite, or the vault ledger.")]
            public bool DryRun { get; set; }

            /// <summary>Allow closing tabs currently marked protected (active, pinned, audible, call).</summary>
            [CliOption(Name = "--force-protected", Required = false, Description = "Allow closing protected tabs explicitly listed in the plan.")]
            public bool ForceProtected { get; set; }

            /// <summary>Override path for the vault-triage TSV ledger when any entry queues a tab for Obsidian.</summary>
            [CliOption(Name = "--export", Required = false, Description = "Override path for the vault-triage TSV ledger.")]
            public string? ExportPath { get; set; }

            /// <summary>Emit machine-readable JSON apply outcomes.</summary>
            [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON apply outcomes.")]
            public bool Json { get; set; }

            /// <summary>Rig SQLite database override.</summary>
            [CliOption(Name = "--db", Required = false, Description = "Rig SQLite database override.")]
            public string? Database { get; set; }

            /// <summary>Obsidian vault folder override.</summary>
            [CliOption(Name = "--vault", Required = false, Description = "Obsidian vault folder override.")]
            public string? Vault { get; set; }

            /// <summary>Applies the structured Chrome tab triage plan.</summary>
            public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
        }

        /// <summary><c>rig triage tabs rules</c>: inspect URL triage rules and suggest or apply self-improving updates from triage history.</summary>
        [CliCommand(Name = "rules", Description = "Inspect URL triage rules (Keep/Recover/Discard) and suggest or apply self-improving rule updates from history.")]
        internal sealed class TabsRulesCommand(ICliHandler<TabsRulesCommand> handler)
        {
            /// <summary>Also suggest new or updated URL rules from triage history and reopened tabs.</summary>
            [CliOption(Name = "--suggest", Required = false, Description = "Suggest new or updated URL rules from triage history and reopened tabs.")]
            public bool Suggest { get; set; }

            /// <summary>Apply suggested rules to the active rules config file.</summary>
            [CliOption(Name = "--apply", Required = false, Description = "Merge suggested rules into the rules config file.")]
            public bool Apply { get; set; }

            /// <summary>Minimum supporting triage decisions required before suggesting a rule (default 2).</summary>
            [CliOption(Name = "--min-evidence", Required = false, Description = "Minimum supporting decisions before suggesting a rule (default 2).")]
            public int MinEvidence { get; set; } = 2;

            /// <summary>Override path to chrome-tab-triage.json.</summary>
            [CliOption(Name = "--config", Required = false, Description = "Override path to chrome-tab-triage.json.")]
            public string? ConfigPath { get; set; }

            /// <summary>Emit machine-readable JSON.</summary>
            [CliOption(Name = "--json", Required = false, Description = "Emit machine-readable JSON.")]
            public bool Json { get; set; }

            /// <summary>Rig SQLite database override.</summary>
            [CliOption(Name = "--db", Required = false, Description = "Rig SQLite database override.")]
            public string? Database { get; set; }

            /// <summary>Inspects, suggests, or applies URL triage rules.</summary>
            public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
        }
    }
}
