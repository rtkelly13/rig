using System.Text.Json;
using Rig.Core.Factory;
using Rig.Core.Flags;
using Rig.Core.Storage;
using Rig.Core.Workspace;

namespace Rig.Cli.Factory;

/// <summary>
/// <c>rig factory plan</c>, <c>rig factory apply</c> and <c>rig factory daily</c>. Plan gathers ideas and candidate
/// actions into <c>factory_plan</c>. Apply evaluates one clip of the actions. The two stay apart so a later batch
/// can apply what this one left. <c>factory-dry-run</c> prints the clip and does not start work.
/// </summary>
internal static class FactoryDaily
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The gather file beside <paramref name="dbPath"/>.</summary>
    /// <param name="dbPath">This machine's rig.db.</param>
    /// <returns><c>factory-observations.json</c> in that folder.</returns>
    public static string ObservationsPath(string dbPath)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(dbPath));
        return Path.Join(string.IsNullOrEmpty(folder) ? "." : folder, "factory-observations.json");
    }

    /// <summary>Gathers <paramref name="observationsPath"/> and replaces the stored plan. A missing file stores an empty plan.</summary>
    /// <param name="dbPath">This machine's rig.db.</param>
    /// <param name="observationsPath">The gather file.</param>
    /// <param name="output">Where the plan is written.</param>
    /// <param name="error">Where a refused file is written.</param>
    /// <returns>0 when the plan was stored. 1 when the file was refused.</returns>
    public static int Plan(string dbPath, string observationsPath, TextWriter output, TextWriter error)
    {
        if (Read(observationsPath, error) is not { } sources)
        {
            return 1;
        }

        foreach (var source in sources)
        {
            if (FactoryPlan.Refuse(source) is { } reason)
            {
                error.WriteLine(reason);
                return 1;
            }
        }

        var ledger = new FactoryLedger(dbPath);
        var plan = FactoryPlan.Gather(sources, (bot, target) => ledger.Watermark(bot, target));
        new FactoryPlans(dbPath).Replace(plan.Items.Select((item, index) => Row(item, index)).ToArray());
        WritePlan(plan, output);
        return 0;
    }

    /// <summary>
    /// Evaluates <paramref name="clip"/> pending actions. Ideas are left on the plan. Dry-run prints the batch and
    /// leaves every row pending. A live batch hands each action to <see cref="FactoryRun"/> and marks it applied.
    /// </summary>
    /// <param name="dbPath">This machine's rig.db.</param>
    /// <param name="clip">How many actions this batch evaluates.</param>
    /// <param name="output">Where the clip is written.</param>
    /// <param name="error">Where a refusal is written.</param>
    /// <param name="clock">The clock the work machine stamps rows with.</param>
    /// <returns>0 when the batch was printed or applied. 1 when it was refused.</returns>
    public static int Apply(string dbPath, int clip, TextWriter output, TextWriter error, TimeProvider clock)
    {
        if (clip < 0)
        {
            error.WriteLine("clip is zero or more");
            return 1;
        }

        PlannedItem[] pending;
        try
        {
            pending = new FactoryPlans(dbPath).Read().Where(row => !row.Applied).Select(Item).ToArray();
        }
        catch (InvalidDataException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }

        var batch = FactoryPlan.Clip(new WorkPlan(pending), clip);
        output.WriteLine($"clip actions={batch.Evaluate.Count} remainder={batch.Remainder.Count}");
        if (new FlagStore(dbPath).IsEnabled(FeatureFlags.FactoryDryRun))
        {
            output.WriteLine("dry-run");
            foreach (var item in batch.Evaluate)
            {
                output.WriteLine($"dry-run {item.WorkId} {Word(item.Observation)}");
            }

            return 0;
        }

        var plans = new FactoryPlans(dbPath);
        foreach (var item in batch.Evaluate)
        {
            var request = new FactoryRunRequest(item.Bot, item.Target, "shepherd", item.Watermark, item.Pull, item.Gate, item.Author, false);
            if (FactoryRun.Execute(dbPath, request, output, error, clock) != 0)
            {
                return 1;
            }

            plans.MarkApplied([item.WorkId]);
            output.WriteLine($"applied {item.WorkId}");
        }

        return 0;
    }

    /// <summary>
    /// The central loop. A machine whose role is not factory skips it. Otherwise it gathers, then applies
    /// <paramref name="clip"/> actions.
    /// </summary>
    /// <param name="dbPath">This machine's rig.db.</param>
    /// <param name="home">The home folder the role files live under.</param>
    /// <param name="configPath">The workspace config.</param>
    /// <param name="observationsPath">The gather file.</param>
    /// <param name="clip">How many actions this batch evaluates.</param>
    /// <param name="output">Where the plan and the clip are written.</param>
    /// <param name="error">Where a refusal is written.</param>
    /// <param name="clock">The clock the work machine stamps rows with.</param>
    /// <returns>0 when the loop skipped, planned, or applied. 1 when the file or the batch was refused.</returns>
    public static int Daily(string dbPath, string home, string configPath, string observationsPath, int clip, TextWriter output, TextWriter error, TimeProvider clock)
    {
        var role = LocalMachine.Effective(dbPath, MachineConfig.Load(home, configPath).Role);
        if (role != MachineRole.Factory)
        {
            output.WriteLine($"skipped role={MachineConfig.RoleName(role)}");
            return 0;
        }

        if (Plan(dbPath, observationsPath, output, error) != 0)
        {
            return 1;
        }

        return Apply(dbPath, clip, output, error, clock);
    }

    private static void WritePlan(WorkPlan plan, TextWriter output)
    {
        foreach (var item in plan.Items)
        {
            output.WriteLine(item.Kind == PlanKind.Idea ? $"idea {item.WorkId}" : $"action {item.WorkId} {Word(item.Observation)}");
        }

        output.WriteLine($"planned ideas={plan.Ideas.Count} actions={plan.Actions.Count}");
    }

    private static string Word(DailyObservation observation) => observation == DailyObservation.Start ? "start" : "recorded";

    private static FactoryPlanRow Row(PlannedItem item, int position) =>
        new(item.WorkId, item.Kind == PlanKind.Idea ? "idea" : "action", item.Bot, item.Target, item.Watermark, item.Pull, item.Gate, item.Author, Word(item.Observation), false, position);

    private static PlannedItem Item(FactoryPlanRow row)
    {
        var kind = row.Kind switch
        {
            "idea" => PlanKind.Idea,
            "action" => PlanKind.Action,
            _ => throw new InvalidDataException("A stored plan row could not be read."),
        };
        var observation = row.Observation switch
        {
            "start" => DailyObservation.Start,
            "recorded" => DailyObservation.Recorded,
            _ => throw new InvalidDataException("A stored plan row could not be read."),
        };
        return new PlannedItem(row.WorkId, kind, row.BotId, row.Target, row.Watermark, row.Pull, row.Gate, row.Author, observation);
    }

    private static List<PlanSource>? Read(string path, TextWriter error)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            var rows = JsonSerializer.Deserialize<List<ObservationRow>>(File.ReadAllText(path), Json);
            if (rows is null)
            {
                error.WriteLine("observations could not be read");
                return null;
            }

            return rows.Select(row => new PlanSource(row.Bot ?? string.Empty, row.Target ?? string.Empty, row.Watermark ?? string.Empty, row.Pull, row.Gate, row.Author, row.Idea)).ToList();
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            error.WriteLine("observations could not be read");
            return null;
        }
    }

    private sealed record ObservationRow(string? Bot, string? Target, string? Watermark, string? Pull, string? Gate, string? Author, bool Idea);
}
