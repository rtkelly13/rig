using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Exploration;

/// <summary>
/// <c>rig explore</c>: manage configured exploration websites, per-source schedules, and indexed visited-URL history
/// in <c>rig.db</c>.
/// </summary>
[CliCommand(Name = "explore", Description = "Manage online exploration websites, schedules, and indexed visited-URL tracking.")]
internal sealed class ExploreCommand(ICliHandler<ExploreCommand> handler)
{
    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

    /// <summary><c>rig explore sources</c>.</summary>
    [CliCommand(Name = "sources", Description = "List configured exploration sources with schedule and due status.")]
    internal sealed class SourcesCommand(ICliHandler<SourcesCommand> handler)
    {
        /// <summary>Show only enabled sources.</summary>
        [CliOption(Name = "--enabled", Required = false, Description = "Show only enabled sources.")]
        public bool Enabled { get; set; }

        /// <summary>Show only disabled sources.</summary>
        [CliOption(Name = "--disabled", Required = false, Description = "Show only disabled sources.")]
        public bool Disabled { get; set; }

        /// <summary>Show only sources currently due to be checked.</summary>
        [CliOption(Name = "--due", Required = false, Description = "Show only sources currently due to be checked.")]
        public bool Due { get; set; }

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit sources as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Lists matching exploration sources.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore seed</c>.</summary>
    [CliCommand(Name = "seed", Description = "Idempotently seed default exploration sources from config/exploration-sources.json.")]
    internal sealed class SeedCommand(ICliHandler<SeedCommand> handler)
    {
        /// <summary>Optional path to a custom catalog JSON file.</summary>
        [CliOption(Name = "--config", Required = false, Description = "Catalog JSON file (defaults to config/exploration-sources.json).")]
        public string? ConfigPath { get; set; }

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit seed counts as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Seeds default sources without clobbering existing entries.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore check</c>.</summary>
    [CliCommand(Name = "check", Description = "Check whether a URL is due to visit or should be skipped (DB + Vault index).")]
    internal sealed class CheckCommand(ICliHandler<CheckCommand> handler)
    {
        /// <summary>The URL to check.</summary>
        [CliArgument(Name = "url", Description = "URL to normalize and check against explored_urls and the Obsidian vault.")]
        public string Url { get; set; } = null!;

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit the check result as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Checks whether the URL should be visited or skipped.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore record</c>.</summary>
    [CliCommand(Name = "record", Description = "Record a visit to a URL in explored_urls and update its matching source schedule.")]
    internal sealed class RecordCommand(ICliHandler<RecordCommand> handler)
    {
        /// <summary>The URL that was visited.</summary>
        [CliArgument(Name = "url", Description = "URL that was visited.")]
        public string Url { get; set; } = null!;

        /// <summary>Recheck policy (once, daily, weekly, monthly, always).</summary>
        [CliOption(Name = "--policy", Required = false, Description = "Recheck policy: once, daily, weekly, monthly, or always.")]
        public string? Policy { get; set; }

        /// <summary>Verdict (kept, watchlist, dropped, feed, reference).</summary>
        [CliOption(Name = "--verdict", Required = false, Description = "Verdict: kept, watchlist, dropped, feed, or reference.")]
        public string? Verdict { get; set; }

        /// <summary>Associated exploration source id.</summary>
        [CliOption(Name = "--source", Required = false, Description = "Source id associated with this visit.")]
        public string? Source { get; set; }

        /// <summary>Short note explaining the verdict or outcome.</summary>
        [CliOption(Name = "--reason", Required = false, Description = "Short explanation or reason for the verdict.")]
        public string? Reason { get; set; }

        /// <summary>Vault note path if saved to the Obsidian vault.</summary>
        [CliOption(Name = "--note-path", Required = false, Description = "Vault-relative note path if promoted to the vault.")]
        public string? NotePath { get; set; }

        /// <summary>Optional HTTP ETag observed.</summary>
        [CliOption(Name = "--etag", Required = false, Description = "HTTP ETag observed on fetch.")]
        public string? Etag { get; set; }

        /// <summary>Optional content hash observed.</summary>
        [CliOption(Name = "--content-hash", Required = false, Description = "Content hash observed on fetch.")]
        public string? ContentHash { get; set; }

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit the recorded URL row as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Records the visit.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore add</c>.</summary>
    [CliCommand(Name = "add", Description = "Add or update an exploration website with its schedule.")]
    internal sealed class AddCommand(ICliHandler<AddCommand> handler)
    {
        /// <summary>Optional explicit id (defaults to a slug of the name).</summary>
        [CliOption(Name = "--id", Required = false, Description = "Unique source id (defaults to slug of --name).")]
        public string? Id { get; set; }

        /// <summary>Display name of the website.</summary>
        [CliOption(Name = "--name", Required = true, Description = "Display name of the website.")]
        public string Name { get; set; } = null!;

        /// <summary>Website URL.</summary>
        [CliOption(Name = "--url", Required = true, Description = "Website URL (normalized before saving).")]
        public string Url { get; set; } = null!;

        /// <summary>Optional machine-readable RSS/Atom/API URL; used by agents when provided instead of --url.</summary>
        [CliOption(Name = "--machine-url", Required = false, Description = "Optional machine-readable RSS/Atom/API URL; used by agents when provided instead of --url.")]
        public string? MachineUrl { get; set; }

        /// <summary>Source kind (feed, releases, changelog, blog, docs).</summary>
        [CliOption(Name = "--kind", Required = false, Description = "Kind: feed, releases, changelog, blog, or docs.")]
        public string Kind { get; set; } = "blog";

        /// <summary>Built-in cadence preset.</summary>
        [CliOption(Name = "--cadence", Required = false, Description = "Cadence preset: hourly, every-6h, daily, weekdays, weekly, monthly, or manual.")]
        public string Cadence { get; set; } = "weekly";

        /// <summary>Optional 5-field cron expression overriding cadence.</summary>
        [CliOption(Name = "--cron", Required = false, Description = "Optional 5-field cron expression overriding --cadence.")]
        public string? Cron { get; set; }

        /// <summary>IANA timezone for schedule evaluation.</summary>
        [CliOption(Name = "--timezone", Required = false, Description = "IANA timezone (defaults to Europe/London; falls back to UTC if invalid).")]
        public string? Timezone { get; set; }

        /// <summary>Priority (high, normal, low).</summary>
        [CliOption(Name = "--priority", Required = false, Description = "Priority: high, normal, or low.")]
        public string? Priority { get; set; }

        /// <summary>Maximum items to inspect per run.</summary>
        [CliOption(Name = "--max-items", Required = false, Description = "Maximum items to inspect per run (1-500, default 10).")]
        public int? MaxItems { get; set; }

        /// <summary>Comma-separated topic tags.</summary>
        [CliOption(Name = "--topics", Required = false, Description = "Comma-separated topics.")]
        public string? Topics { get; set; }

        /// <summary>Freeform notes.</summary>
        [CliOption(Name = "--notes", Required = false, Description = "Freeform notes.")]
        public string? Notes { get; set; }

        /// <summary>Create the source disabled.</summary>
        [CliOption(Name = "--disabled", Required = false, Description = "Create the source in a disabled state.")]
        public bool Disabled { get; set; }

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit the saved source as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Adds or updates the source.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore update</c>.</summary>
    [CliCommand(Name = "update", Description = "Update schedule or metadata fields on an existing exploration source.")]
    internal sealed class UpdateCommand(ICliHandler<UpdateCommand> handler)
    {
        /// <summary>Source id to update.</summary>
        [CliArgument(Name = "id", Description = "Source id to update.")]
        public string Id { get; set; } = null!;

        /// <summary>Updated display name.</summary>
        [CliOption(Name = "--name", Required = false, Description = "Updated display name.")]
        public string? Name { get; set; }

        /// <summary>Updated website URL.</summary>
        [CliOption(Name = "--url", Required = false, Description = "Updated website URL.")]
        public string? Url { get; set; }

        /// <summary>Updated machine-readable RSS/Atom/API URL.</summary>
        [CliOption(Name = "--machine-url", Required = false, Description = "Set a machine-readable RSS/Atom/API URL used by agents instead of --url.")]
        public string? MachineUrl { get; set; }

        /// <summary>Clear machine_url so agents fetch --url directly.</summary>
        [CliOption(Name = "--clear-machine-url", Required = false, Description = "Clear machine_url so agents fetch --url directly.")]
        public bool ClearMachineUrl { get; set; }

        /// <summary>Updated source kind.</summary>
        [CliOption(Name = "--kind", Required = false, Description = "Updated kind: feed, releases, changelog, blog, or docs.")]
        public string? Kind { get; set; }

        /// <summary>Updated cadence preset.</summary>
        [CliOption(Name = "--cadence", Required = false, Description = "Updated cadence: hourly, every-6h, daily, weekdays, weekly, monthly, or manual.")]
        public string? Cadence { get; set; }

        /// <summary>Updated 5-field cron expression.</summary>
        [CliOption(Name = "--cron", Required = false, Description = "Set a 5-field cron expression overriding cadence.")]
        public string? Cron { get; set; }

        /// <summary>Clear any custom cron expression and revert to cadence preset.</summary>
        [CliOption(Name = "--clear-cron", Required = false, Description = "Clear schedule_cron so cadence preset applies.")]
        public bool ClearCron { get; set; }

        /// <summary>Updated timezone.</summary>
        [CliOption(Name = "--timezone", Required = false, Description = "Updated timezone.")]
        public string? Timezone { get; set; }

        /// <summary>Updated priority.</summary>
        [CliOption(Name = "--priority", Required = false, Description = "Updated priority: high, normal, or low.")]
        public string? Priority { get; set; }

        /// <summary>Updated max items per run.</summary>
        [CliOption(Name = "--max-items", Required = false, Description = "Updated max items per run (1-500).")]
        public int? MaxItems { get; set; }

        /// <summary>Updated comma-separated topics.</summary>
        [CliOption(Name = "--topics", Required = false, Description = "Updated comma-separated topics.")]
        public string? Topics { get; set; }

        /// <summary>Updated notes.</summary>
        [CliOption(Name = "--notes", Required = false, Description = "Updated notes.")]
        public string? Notes { get; set; }

        /// <summary>Clear next_check_at so the source is immediately due.</summary>
        [CliOption(Name = "--reset-due", Required = false, Description = "Clear next_check_at so the source is due immediately.")]
        public bool ResetDue { get; set; }

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit the updated source as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Updates the source.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore enable</c>.</summary>
    [CliCommand(Name = "enable", Description = "Enable an exploration source.")]
    internal sealed class EnableCommand(ICliHandler<EnableCommand> handler)
    {
        /// <summary>Source id to enable.</summary>
        [CliArgument(Name = "id", Description = "Source id to enable.")]
        public string Id { get; set; } = null!;

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit the updated source as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Enables the source.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore disable</c>.</summary>
    [CliCommand(Name = "disable", Description = "Disable an exploration source.")]
    internal sealed class DisableCommand(ICliHandler<DisableCommand> handler)
    {
        /// <summary>Source id to disable.</summary>
        [CliArgument(Name = "id", Description = "Source id to disable.")]
        public string Id { get; set; } = null!;

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit the updated source as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Disables the source.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore remove</c>.</summary>
    [CliCommand(Name = "remove", Description = "Remove an exploration source from rig.db.")]
    internal sealed class RemoveCommand(ICliHandler<RemoveCommand> handler)
    {
        /// <summary>Source id to remove.</summary>
        [CliArgument(Name = "id", Description = "Source id to remove.")]
        public string Id { get; set; } = null!;

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit the removal result as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Removes the source.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore urls</c>.</summary>
    [CliCommand(Name = "urls", Description = "Search and list tracked visited URLs in explored_urls.")]
    internal sealed class UrlsCommand(ICliHandler<UrlsCommand> handler)
    {
        /// <summary>Substring filter across URL, host, reason, and note path.</summary>
        [CliOption(Name = "--query", Required = false, Description = "Substring filter across URL, host, reason, and note path.")]
        public string? Query { get; set; }

        /// <summary>Filter to one host.</summary>
        [CliOption(Name = "--host", Required = false, Description = "Filter to an exact host name.")]
        public string? Host { get; set; }

        /// <summary>Filter by recheck policy.</summary>
        [CliOption(Name = "--policy", Required = false, Description = "Filter by recheck policy: once, daily, weekly, monthly, or always.")]
        public string? Policy { get; set; }

        /// <summary>Maximum rows to return.</summary>
        [CliOption(Name = "--limit", Required = false, Description = "Maximum URLs to list (1-1000, default 50).")]
        public int Limit { get; set; } = 50;

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit tracked URLs as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Lists matching tracked URLs.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore sync</c>.</summary>
    [CliCommand(Name = "sync", Description = "Bidirectionally sync exploration sources and visited URLs with a peer rig-web instance.")]
    internal sealed class SyncCommand(ICliHandler<SyncCommand> handler)
    {
        /// <summary>Peer rig-web base URL to sync with.</summary>
        [CliOption(Name = "--peer", Required = false, Description = "Peer rig-web base URL (e.g. http://dev-linux:8090 or https://dev-linux.ts.net).")]
        public string? Peer { get; set; }

        /// <summary>Save --peer as the default sync peer in rig.db.</summary>
        [CliOption(Name = "--save", Required = false, Description = "Persist --peer in rig.db as the default sync peer before syncing.")]
        public bool Save { get; set; }

        /// <summary>Clear the saved sync peer in rig.db and exit.</summary>
        [CliOption(Name = "--clear-peer", Required = false, Description = "Clear the saved sync peer in rig.db and exit.")]
        public bool ClearPeer { get; set; }

        /// <summary>Exit 0 cleanly when no sync peer is configured.</summary>
        [CliOption(Name = "--if-configured", Required = false, Description = "Exit 0 with skipped=true when no sync peer is configured.")]
        public bool IfConfigured { get; set; }

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit sync result as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Runs peer sync.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig explore discover</c>.</summary>
    [CliCommand(Name = "discover", Description = "Discover candidate exploration sources from an Obsidian vault, explored URLs, or a blogroll page.")]
    internal sealed class DiscoverCommand(ICliHandler<DiscoverCommand> handler)
    {
        /// <summary>Local Obsidian vault root directory to scan.</summary>
        [CliOption(Name = "--vault", Required = false, Description = "Scan a local Obsidian vault directory for recurring external hosts.")]
        public string? VaultPath { get; set; }

        /// <summary>Mine explored_urls in rig.db.</summary>
        [CliOption(Name = "--from-explored", Required = false, Description = "Mine explored_urls in rig.db for recurring hosts (default when no source flag is passed).")]
        public bool FromExplored { get; set; }

        /// <summary>Mine external links from a blogroll or aggregator URL.</summary>
        [CliOption(Name = "--from-url", Required = false, Description = "Fetch an HTML blogroll or aggregator page and rank external hosts.")]
        public string? FromUrl { get; set; }

        /// <summary>Minimum mentions per host.</summary>
        [CliOption(Name = "--min-mentions", Required = false, Description = "Minimum mentions per host (default 2 for vault, 1 for explored/url).")]
        public int? MinMentions { get; set; }

        /// <summary>Maximum candidates to return.</summary>
        [CliOption(Name = "--limit", Required = false, Description = "Maximum candidates to return (1-200, default 20).")]
        public int Limit { get; set; } = 20;

        /// <summary>Probe each returned candidate for RSS/Atom feeds.</summary>
        [CliOption(Name = "--probe-feeds", Required = false, Description = "Probe each returned candidate for RSS or Atom feeds.")]
        public bool ProbeFeeds { get; set; }

        /// <summary>Insert top candidates into rig.db as paused (disabled) sources for human review.</summary>
        [CliOption(Name = "--propose", Required = false, Description = "Insert up to --max-propose candidates into rig.db as paused (disabled) sources.")]
        public bool Propose { get; set; }

        /// <summary>Maximum candidates to insert when --propose is set.</summary>
        [CliOption(Name = "--max-propose", Required = false, Description = "Maximum candidates to propose when --propose is set (1-100, default 5).")]
        public int MaxPropose { get; set; } = 5;

        /// <summary>Backfill vault frontmatter source: URLs into explored_urls (requires --vault).</summary>
        [CliOption(Name = "--import-visited", Required = false, Description = "Requires --vault. Backfill vault frontmatter source: URLs into explored_urls without overwriting existing rows.")]
        public bool ImportVisited { get; set; }

        /// <summary>Include generic platform/noise hosts.</summary>
        [CliOption(Name = "--include-platforms", Required = false, Description = "Include generic platform hosts (GitHub, X, YouTube, Medium, etc.).")]
        public bool IncludePlatforms { get; set; }

        /// <summary>Emit JSON output.</summary>
        [CliOption(Name = "--json", Required = false, Description = "Emit discovery results as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Runs source discovery.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
