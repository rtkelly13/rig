using System.Diagnostics.CodeAnalysis;
using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Mail;

/// <summary>
/// <c>rig mail</c>: Gmail triage rules as code. Nothing here calls Gmail: filters are
/// imported by hand and sweeps run through the Gmail connector or the exported Apps Script.
/// </summary>
[CliCommand(
    Name = "mail",
    Description = "Gmail triage rules as code. Nothing here calls Gmail: filters are imported by hand and sweeps run through the Gmail connector (see the gmail-triage skill in the vault).")]
internal sealed class MailCommand(ICliHandler<MailCommand> handler)
{
    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

    /// <summary><c>rig mail check</c>: each rule's query, actions and filter.</summary>
    [CliCommand(Name = "check", Description = "Validate the rules file and show each rule's Gmail query.")]
    internal sealed class CheckCommand(ICliHandler<CheckCommand> handler)
    {
        /// <summary>Rules YAML. Defaults to $MAIL_RULES, else ~/code/personal/rig/temp/mail/rules.yaml.</summary>
        [CliOption(Name = "--rules", Required = false, Description = "Rules YAML. Defaults to $MAIL_RULES, else ~/code/personal/rig/temp/mail/rules.yaml.")]
        public FileInfo? Rules { get; set; }

        /// <summary>The table: one row per rule.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig mail filters</c>: the filter XML Gmail imports.</summary>
    [CliCommand(Name = "filters", Description = "Export rules as Gmail filter XML (Settings → Filters → Import filters).")]
    internal sealed class FiltersCommand(ICliHandler<FiltersCommand> handler)
    {
        /// <summary>Rules YAML. Defaults to $MAIL_RULES, else ~/code/personal/rig/temp/mail/rules.yaml.</summary>
        [CliOption(Name = "--rules", Required = false, Description = "Rules YAML. Defaults to $MAIL_RULES, else ~/code/personal/rig/temp/mail/rules.yaml.")]
        public FileInfo? Rules { get; set; }

        /// <summary>Write the XML here instead of stdout.</summary>
        [CliOption(Name = "--output", Aliases = ["-o"], Required = false, Description = "Write the XML here instead of stdout.")]
        public FileInfo? Target { get; set; }

        /// <summary>The XML, stamped by the clock.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig mail sweep</c>: the plan as JSON.</summary>
    [CliCommand(Name = "sweep", Description = "Print the sweep plan as JSON: per rule, the query to search and the actions to apply.")]
    internal sealed class SweepCommand(ICliHandler<SweepCommand> handler)
    {
        /// <summary>Rules YAML. Defaults to $MAIL_RULES, else ~/code/personal/rig/temp/mail/rules.yaml.</summary>
        [CliOption(Name = "--rules", Required = false, Description = "Rules YAML. Defaults to $MAIL_RULES, else ~/code/personal/rig/temp/mail/rules.yaml.")]
        public FileInfo? Rules { get; set; }

        /// <summary>Only this rule.</summary>
        [CliOption(Name = "--rule", Required = false, Description = "Only this rule.")]
        public string? Only { get; set; }

        /// <summary>The plan for every rule, or for <see cref="Only"/>.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig mail apps-script</c>: the bulk sweeper to paste into Apps Script.</summary>
    [CliCommand(
        Name = "apps-script",
        Description = "Export a Google Apps Script that sweeps in bulk and creates the filters (no Cloud project needed). The script embeds real queries: write it under temp/, never into a tracked file.")]
    internal sealed class AppsScriptCommand(ICliHandler<AppsScriptCommand> handler)
    {
        /// <summary>Rules YAML. Defaults to $MAIL_RULES, else ~/code/personal/rig/temp/mail/rules.yaml.</summary>
        [CliOption(Name = "--rules", Required = false, Description = "Rules YAML. Defaults to $MAIL_RULES, else ~/code/personal/rig/temp/mail/rules.yaml.")]
        public FileInfo? Rules { get; set; }

        /// <summary>Write here, not stdout.</summary>
        [CliOption(Name = "--output", Aliases = ["-o"], Required = false, Description = "Write here, not stdout.")]
        public FileInfo? Target { get; set; }

        /// <summary>The script, which embeds the real queries.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig mail coverage</c>: which senders the rules claim.</summary>
    [CliCommand(Name = "coverage", Description = "Show which senders in a saved inbox sample the rules claim, busiest first.")]
    internal sealed class CoverageCommand(ICliHandler<CoverageCommand> handler)
    {
        /// <summary>Saved search_threads JSON pages.</summary>
        [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "DotMake binds a repeated CLI argument to an array.")]
        [CliArgument(Name = "samples", Required = true, Arity = CliArgumentArity.OneOrMore, ValidationRules = CliValidationRules.ExistingFile, Description = "Saved search_threads JSON pages.")]
        public FileInfo[] Samples { get; set; } = [];

        /// <summary>Rules YAML. Defaults to $MAIL_RULES, else ~/code/personal/rig/temp/mail/rules.yaml.</summary>
        [CliOption(Name = "--rules", Required = false, Description = "Rules YAML. Defaults to $MAIL_RULES, else ~/code/personal/rig/temp/mail/rules.yaml.")]
        public FileInfo? Rules { get; set; }

        /// <summary>JSON output.</summary>
        [CliOption(Name = "--json", Description = "JSON output.")]
        public bool Json { get; set; }

        /// <summary>Only senders rules miss.</summary>
        [CliOption(Name = "--unclaimed", Description = "Only senders rules miss.")]
        public bool Unclaimed { get; set; }

        /// <summary>The table, busiest sender first, or the same rows as JSON.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
