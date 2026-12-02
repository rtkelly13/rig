using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Memory;

/// <summary>
/// <c>rig memory</c>: where the machine's memory goes, grouped into families (an agent session with its MCP servers, a
/// browser with its helpers), what is worth acting on, and a history of samples to compare across days and OS upgrades.
/// Report only: nothing is closed or killed. Exit codes: 0 clean, 1 <c>report</c> found something, 2 the rules or the
/// database could not be read.
/// </summary>
[CliCommand(Name = "memory", Description = "Where memory goes, by family and process tree, with findings and a sampled history. Report only.")]
internal sealed class MemoryCommand(ICliHandler<MemoryCommand> handler)
{
    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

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
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig memory record</c>.</summary>
    [CliCommand(
        Name = "record",
        Description = "Read memory now and store the sample in rig.db for `rig memory history`, pruning samples past retention. "
            + "The scheduled memory-sample job runs this; findings never fail it.")]
    internal sealed class RecordCommand(ICliHandler<RecordCommand> handler)
    {
        /// <summary>Stores the sample and says what it stored.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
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
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
