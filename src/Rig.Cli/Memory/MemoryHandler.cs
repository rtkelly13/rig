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

/// <summary>Executes <see cref="MemoryCommand"/> and its subcommands.</summary>
internal sealed class MemoryHandler(MemoryHost host, TextWriter output, TextWriter error)
    : ICliHandler<MemoryCommand>,
      ICliHandler<MemoryCommand.ReportCommand>,
      ICliHandler<MemoryCommand.RecordCommand>,
      ICliHandler<MemoryCommand.HistoryCommand>
{
    private const int MaxDays = 3650;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    /// <summary>The <c>memory</c> command.</summary>
    public static Command Build(MemoryHost host, TextWriter output, TextWriter error)
    {
        var handler = new MemoryHandler(host, output, error);
        return DeclarativeCommand.Build<MemoryCommand>(new CliServices()
            .Handle<MemoryCommand>(handler)
            .Handle<MemoryCommand.ReportCommand>(handler)
            .Handle<MemoryCommand.RecordCommand>(handler)
            .Handle<MemoryCommand.HistoryCommand>(handler));
    }

    /// <inheritdoc />
    public Task<int> HandleAsync(MemoryCommand command, CliContext context) =>
        Task.FromResult(DeclarativeCommand.RequireSubcommand(error));

    /// <inheritdoc />
    public Task<int> HandleAsync(MemoryCommand.ReportCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
        {
            var report = MemoryAttribution.Attribute(host.Probe.Read(), host.Rules());
            output.Write(command.AsJson ? JsonSerializer.Serialize(report, Json) + "\n" : MemoryText.Report(report, command.Top, command.Instances));
            return (int)(report.Findings.Count > 0 ? ExitCode.Drift : ExitCode.Clean);
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(MemoryCommand.RecordCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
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
        }));

    /// <inheritdoc />
    public Task<int> HandleAsync(MemoryCommand.HistoryCommand command, CliContext context) =>
        Task.FromResult(Guarded(() =>
        {
            if (command.Days is < 1 or > MaxDays || command.Top < 1)
            {
                error.WriteLine($"rig memory history: --days must be 1 to {MaxDays} and --top at least 1");
                return (int)ExitCode.Error;
            }

            var days = host.Store.History(command.Days, command.Top);
            output.Write(command.AsJson
                ? JsonSerializer.Serialize(days, Json) + "\n"
                : MemoryText.History(days));
            return (int)ExitCode.Clean;
        }));

    private int Guarded(Func<int> run)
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
}
