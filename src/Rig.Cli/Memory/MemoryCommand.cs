using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Core.Memory;
using Rig.Core.Text;

namespace Rig.Cli.Memory;

/// <summary>What <c>rig memory</c> reads and writes.</summary>
/// <param name="Probe">Reads the machine's memory.</param>
/// <param name="Rules">Loads the family rules and thresholds; throws <see cref="JsonInputException"/> when they are invalid.</param>
/// <param name="Store">The sample history in <c>rig.db</c>.</param>
internal sealed record MemoryHost(IMemoryProbe Probe, Func<MemoryRules> Rules, MemorySampleStore Store);

/// <summary>
/// <c>rig memory</c>: where the machine's memory goes, grouped into families (an agent session with its MCP servers, a
/// browser with its helpers), what is worth acting on, and a history of samples to compare across days and OS upgrades.
/// Report only: nothing is closed or killed. Exit codes: 0 clean, 1 <c>report</c> found something, 2 the rules or the
/// database could not be read.
/// </summary>
[CliCommand(Name = "memory", Description = "Where memory goes, by family and process tree, with findings and a sampled history. Report only.")]
internal sealed class MemoryCommand(ICliHandler<MemoryCommand> handler)
{
    private const int MaxDays = 3650;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    /// <summary>The <c>memory</c> command.</summary>
    public static Command Build(MemoryHost host, TextWriter output, TextWriter error) =>
        DeclarativeCommand.Build<MemoryCommand>(new CliServices()
            .Handle<MemoryCommand>(_ => DeclarativeCommand.RequireSubcommand(error))
            .Handle<ReportCommand>(cmd => Guarded(error, () => Report(host, output, cmd)))
            .Handle<RecordCommand>(_ => Guarded(error, () => Record(host, output)))
            .Handle<HistoryCommand>(cmd => Guarded(error, () => History(host, output, error, cmd))));

    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);

    private static int Guarded(TextWriter error, Func<int> run)
    {
        try
        {
            return run();
        }
        catch (Exception failure) when (failure is JsonInputException or Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"rig memory: {failure.Message}");
            return (int)ExitCode.Error;
        }
    }

    private static int Report(MemoryHost host, TextWriter output, ReportCommand cmd)
    {
        var report = MemoryAttribution.Attribute(host.Probe.Read(), host.Rules());
        output.Write(cmd.AsJson ? JsonSerializer.Serialize(report, Json) + "\n" : MemoryText.Report(report, cmd.Top, cmd.Instances));
        return (int)(report.Findings.Count > 0 ? ExitCode.Drift : ExitCode.Clean);
    }

    private static int Record(MemoryHost host, TextWriter output)
    {
        var rules = host.Rules();
        var report = MemoryAttribution.Attribute(host.Probe.Read(), rules);
        var pruned = host.Store.Record(report, rules.RecordedFamilies, rules.RetentionDays);
        var system = report.System;
        var pruning = pruned > 0 ? string.Create(CultureInfo.InvariantCulture, $"; pruned {pruned} old sample(s)") : "";
        output.Write(string.Create(
            CultureInfo.InvariantCulture,
            $"recorded: pressure {system.Pressure.ToString().ToLowerInvariant()}, {MemoryAttribution.Size(report.MeasuredBytes)} measured across {report.Processes} {(report.Processes == 1 ? "process" : "processes")}, {MemoryAttribution.Size(system.SwapUsedBytes)} swap, {report.Findings.Count} finding(s){pruning}\n"));
        return (int)ExitCode.Clean;
    }

    private static int History(MemoryHost host, TextWriter output, TextWriter error, HistoryCommand cmd)
    {
        if (cmd.Days is < 1 or > MaxDays || cmd.Top < 1)
        {
            error.WriteLine($"rig memory history: --days must be 1 to {MaxDays} and --top at least 1");
            return (int)ExitCode.Error;
        }

        var days = host.Store.History(cmd.Days, cmd.Top);
        output.Write(cmd.AsJson
            ? JsonSerializer.Serialize(days, Json) + "\n"
            : MemoryText.History(days));
        return (int)ExitCode.Clean;
    }

    /// <summary><c>rig memory report</c>.</summary>
    [CliCommand(
        Name = "report",
        Description = "Read memory now: pressure, compressor and swap, then every family largest first with its instances and children, "
            + "then findings. Off macOS there is no process tree or pressure, so each process is its own instance.")]
    internal sealed class ReportCommand(ICliHandler<ReportCommand> handler)
    {
        /// <summary>How many families to list.</summary>
        [CliOption(Name = "--top", Description = "How many families to list.")]
        public int Top { get; set; } = 12;

        /// <summary>List each family's instances and what they run.</summary>
        [CliOption(Name = "--instances", Description = "List each family's instances and the children each runs.")]
        public bool Instances { get; set; }

        /// <summary>Machine-readable output.</summary>
        [CliOption(Name = "--json", Description = "The whole report as JSON: every family, instance and child.")]
        public bool AsJson { get; set; }

        /// <summary>Prints the report; exits 1 when there are findings.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);
    }

    /// <summary><c>rig memory record</c>.</summary>
    [CliCommand(
        Name = "record",
        Description = "Read memory now and store the sample in rig.db for `rig memory history`, pruning samples past retention. "
            + "The scheduled memory-sample job runs this; findings never fail it.")]
    internal sealed class RecordCommand(ICliHandler<RecordCommand> handler)
    {
        /// <summary>Stores the sample and says what it stored.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);
    }

    /// <summary><c>rig memory history</c>.</summary>
    [CliCommand(Name = "history", Description = "One line per day of recorded samples: OS version, pressure, compressor, swap and the largest families.")]
    internal sealed class HistoryCommand(ICliHandler<HistoryCommand> handler)
    {
        /// <summary>How many days back.</summary>
        [CliOption(Name = "--days", Description = "How many days back, today included.")]
        public int Days { get; set; } = 14;

        /// <summary>How many families per day.</summary>
        [CliOption(Name = "--top", Description = "How many families to show per day.")]
        public int Top { get; set; } = 5;

        /// <summary>Machine-readable output.</summary>
        [CliOption(Name = "--json", Description = "The days as JSON.")]
        public bool AsJson { get; set; }

        /// <summary>Prints the days.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context.CancellationToken);
    }
}
