using System.CommandLine;
using System.Globalization;
using System.Text;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Cli.Rendering;
using Rig.Core;
using Rig.Core.Mail;

namespace Rig.Cli.Mail;

/// <summary>What <c>rig mail</c> needs from the machine.</summary>
/// <param name="Environment">Reads an environment variable, or returns null.</param>
/// <param name="Home">The user's home folder.</param>
/// <param name="Personal">The code root's <c>personal</c> folder, which holds the main rig checkout.</param>
/// <param name="Clock">The clock that stamps exported filters.</param>
internal sealed record MailHost(Func<string, string?> Environment, string Home, string Personal, TimeProvider Clock);

/// <summary>Executes <see cref="MailCommand"/> and its subcommands.</summary>
internal sealed class MailHandler(MailHost host, TextWriter output, TextWriter error)
    : ICliHandler<MailCommand>,
      ICliHandler<MailCommand.CheckCommand>,
      ICliHandler<MailCommand.FiltersCommand>,
      ICliHandler<MailCommand.SweepCommand>,
      ICliHandler<MailCommand.AppsScriptCommand>,
      ICliHandler<MailCommand.CoverageCommand>
{
    /// <summary>A rules file that cannot be loaded, an unknown <c>--rule</c> or an unreadable sample exits with this.</summary>
    public const int FailedExit = 1;

    /// <summary>The <c>mail</c> command.</summary>
    public static Command Build(MailHost host, TextWriter output, TextWriter error)
    {
        var handler = new MailHandler(host, output, error);
        return DeclarativeCommand.Build<MailCommand>(new CliServices()
            .Handle<MailCommand>(handler)
            .Handle<MailCommand.CheckCommand>(handler)
            .Handle<MailCommand.FiltersCommand>(handler)
            .Handle<MailCommand.SweepCommand>(handler)
            .Handle<MailCommand.AppsScriptCommand>(handler)
            .Handle<MailCommand.CoverageCommand>(handler));
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(MailCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public Task<int> HandleAsync(MailCommand.CheckCommand command, CliContext context) =>
        Task.FromResult(WithRules(command.Rules, ruleset =>
        {
            var table = new TextTable($"{ruleset.Rules.Count} rules", [("Rule", false), ("Query", false), ("Actions", false), ("Filter", false)]);
            foreach (var rule in ruleset.Rules)
            {
                var acts = rule.Actions;
                var names = new List<string>();
                if (!string.IsNullOrEmpty(acts.Label))
                {
                    names.Add($"label:{acts.Label}");
                }

                names.AddRange(new[] { ("archive", acts.Archive), ("read", acts.MarkRead), ("star", acts.Star), ("trash", acts.Trash) }
                    .Where(flag => flag.Item2)
                    .Select(flag => flag.Item1));
                if (acts.Important is { } important)
                {
                    names.Add(important ? "important" : "not-important");
                }

                table.Add(rule.Name, MailRuleSet.MatchQuery(rule.Match), string.Join(", ", names), rule.Exportable ? "yes" : $"sweep only (older_than:{rule.OlderThan})");
            }

            output.Write(table.Render());
            return (int)ExitCode.Clean;
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(MailCommand.FiltersCommand command, CliContext context) =>
        Task.FromResult(WithRules(command.Rules, ruleset =>
            Emit(MailExport.FiltersXml(ruleset, host.Clock.GetUtcNow()), command.Target)));

    /// <inheritdoc />
    public Task<int> HandleAsync(MailCommand.SweepCommand command, CliContext context) =>
        Task.FromResult(WithRules(command.Rules, ruleset =>
        {
            var steps = MailExport.SweepPlan(ruleset, command.Only);
            if (command.Only is not null && steps.Count == 0)
            {
                error.WriteLine($"error: no rule named '{command.Only}'");
                return FailedExit;
            }

            output.WriteLine(MailExport.SweepJson(steps));
            return (int)ExitCode.Clean;
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(MailCommand.AppsScriptCommand command, CliContext context) =>
        Task.FromResult(WithRules(command.Rules, ruleset =>
            Emit(AppsScript.Render(MailExport.SweepPlan(ruleset), MailExport.ApiFilters(ruleset)), command.Target)));

    /// <inheritdoc />
    public Task<int> HandleAsync(MailCommand.CoverageCommand command, CliContext context) =>
        Task.FromResult(WithRules(command.Rules, ruleset =>
        {
            IReadOnlyList<SampleMessage> sample;
            try
            {
                sample = MailCoverage.ReadSample(command.Samples.Select(file => file.FullName));
            }
            catch (InvalidDataException e)
            {
                error.WriteLine($"error: {e.Message}");
                return FailedExit;
            }

            var rows = MailCoverage.Coverage(ruleset, sample).Where(row => !command.Unclaimed || !row.FullyClaimed).ToList();
            if (command.Json)
            {
                output.WriteLine(MailCoverage.CoverageJson(rows));
                return (int)ExitCode.Clean;
            }

            var table = new TextTable(
                $"{rows.Sum(row => row.Claimed)}/{rows.Sum(row => row.Threads)} sampled threads claimed",
                [("Threads", true), ("Sender", false), ("Rule", false), ("Unclaimed example", false)]);
            foreach (var row in rows)
            {
                var label = string.Join(", ", row.Rules) + (row.Approximate ? " ~" : string.Empty);
                if (!row.FullyClaimed)
                {
                    label = $"{row.Claimed}/{row.Threads} {label}".TrimEnd();
                }

                table.Add(row.Threads.ToString(CultureInfo.InvariantCulture), row.Sender, label, row.UnclaimedSubject ?? string.Empty);
            }

            output.Write(table.Render());
            return (int)ExitCode.Clean;
        }));

    private static string Posix(string path) => path.Replace('\\', '/');

    // Loads the named rules, or the default one, and says why when it cannot: a missing or broken file is exit 1.
    private int WithRules(FileInfo? rules, Func<MailRuleSet, int> run)
    {
        MailRuleSet ruleset;
        try
        {
            ruleset = MailRuleSet.Load(rules?.FullName ?? MailRuleSet.DefaultPath(host.Environment, host.Home, host.Personal));
        }
        catch (RulesException e)
        {
            error.WriteLine($"error: {e.Message}");
            return FailedExit;
        }

        return run(ruleset);
    }

    // To stdout as it is, or to the file, saying where it went.
    private int Emit(string text, FileInfo? file)
    {
        if (file is null)
        {
            output.Write(text);
            return (int)ExitCode.Clean;
        }

        File.WriteAllText(file.FullName, text, new UTF8Encoding(false));
        output.WriteLine($"wrote {Posix(file.ToString())}");
        return (int)ExitCode.Clean;
    }
}
