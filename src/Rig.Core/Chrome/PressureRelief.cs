using System.Globalization;

namespace Rig.Core.Chrome;

/// <summary>How much a tab is worth keeping, in five bands over its <see cref="TabRank"/> score; low tiers close first.</summary>
public enum CloseTier
{
    /// <summary>Never closed for memory: a call, audible or live media, pinned, active, unidentified, or its audio unknown.</summary>
    Protected = 0,

    /// <summary>Score −2 or lower: merged PRs and the like.</summary>
    Spent = 1,

    /// <summary>Score −1: closed PRs, someone else's approved or draft PR, weakly identified pages, minimised windows.</summary>
    Low = 2,

    /// <summary>Score 0: nothing for or against it.</summary>
    Neutral = 3,

    /// <summary>Score +1: a work item, or something with one point in its favour.</summary>
    Useful = 4,

    /// <summary>Score +2 or higher: your own PRs and reviews waiting on you.</summary>
    Valuable = 5,
}

/// <summary>The machine's memory as relief reads it: plain numbers, so Chrome need not know the memory probe.</summary>
/// <param name="TotalMb">Installed memory.</param>
/// <param name="FreePercent">The kernel's free-memory level (macOS <c>kern.memorystatus_level</c>); null when unreadable.</param>
/// <param name="Critical">The kernel reports critical pressure.</param>
public sealed record PressureReading(double TotalMb, int? FreePercent, bool Critical);

/// <summary>When relief starts and stops, and how much one run may close.</summary>
/// <param name="StartPercent">Start when free memory is at or below this percentage, or pressure is critical.</param>
/// <param name="TargetPercent">Free memory to get back to; above <paramref name="StartPercent"/>, so runs do not flap.</param>
/// <param name="MaxTier">The highest tier closed under ordinary pressure; one more under critical pressure.</param>
/// <param name="MaxCloses">Most tabs one run closes.</param>
/// <param name="BatchSize">Tabs closed between two readings.</param>
public sealed record ReliefOptions(int StartPercent = 20, int TargetPercent = 30, int MaxTier = 3, int MaxCloses = 12, int BatchSize = 4)
{
    /// <summary>The highest tier closed at <paramref name="reading"/>.</summary>
    public CloseTier Ceiling(PressureReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return (CloseTier)Math.Clamp(MaxTier + (reading.Critical ? 1 : 0), (int)CloseTier.Spent, (int)CloseTier.Valuable);
    }
}

/// <summary>A tab relief would close, with its tier.</summary>
/// <param name="Item">The tab.</param>
/// <param name="Tier">Its tier.</param>
/// <param name="Reason">Why, for people.</param>
/// <param name="Keeper">Always null: nothing replaces it.</param>
public sealed record ReliefClose(RankedTab Item, CloseTier Tier, string Reason, ChromeTab? Keeper = null) : IPlannedTabClose
{
    IPlacedTab IPlannedTabClose.Item => Item;
}

/// <summary>One batch of closes.</summary>
/// <param name="Closes">The tabs, lowest tier first and biggest first within a tier.</param>
public sealed record ReliefBatch(IReadOnlyList<ReliefClose> Closes) : IClosePlan
{
    /// <summary>What Chrome reports the batch's tabs use.</summary>
    public double Mb => Closes.Sum(close => close.Item.MemoryMb);

    IReadOnlyList<IPlannedTabClose> IClosePlan.Closes => Closes;
}

/// <summary>How a relief run ended.</summary>
/// <param name="Closed">Tabs closed.</param>
/// <param name="FreedMb">What Chrome reported those tabs used.</param>
/// <param name="Failed">Closes the driver could not make.</param>
/// <param name="Stop">Why it stopped, for people.</param>
public sealed record ReliefOutcome(int Closed, double FreedMb, int Failed, string Stop);

/// <summary>What a relief run needs from the machine and from Chrome.</summary>
/// <param name="Pressure">Reads memory now.</param>
/// <param name="ReadWindows">Reads every Chrome window now.</param>
/// <param name="Rank">Ranks the tabs of those windows.</param>
/// <param name="Hold">Tabs that must stay this batch, from those windows (an unattended run's active tabs); null holds none.</param>
/// <param name="Blocked">Why nothing may close right now, such as a live call; null when closing may go ahead.</param>
/// <param name="Apply">Closes a batch and says how each close went.</param>
/// <param name="Settle">Waits for the closed tabs' memory to return to the system.</param>
/// <param name="Say">Writes a line for the user.</param>
public sealed record ReliefPorts(
    Func<PressureReading?> Pressure,
    Func<IReadOnlyList<ChromeWindow>> ReadWindows,
    Func<IReadOnlyList<ChromeWindow>, IReadOnlyList<RankedTab>> Rank,
    Func<IReadOnlyList<ChromeWindow>, IReadOnlySet<RuntimeId>>? Hold,
    Func<IReadOnlyList<ChromeWindow>, string?> Blocked,
    Func<ReliefBatch, IReadOnlyList<ChromeWindow>, IReadOnlyList<AppliedClose>> Apply,
    Action Settle,
    Action<string> Say);

/// <summary>
/// Closes Chrome tabs when the machine runs short of memory: the lowest tier first and the biggest tab first within it,
/// a batch at a time, reading memory again after each batch, until free memory is back at the target, the tabs closed
/// account for the shortfall, or the run's cap is reached.
/// </summary>
/// <remarks>
/// Starting at <see cref="ReliefOptions.StartPercent"/> and stopping only at the higher
/// <see cref="ReliefOptions.TargetPercent"/> is the hysteresis: a run that brings memory back to the target leaves the
/// next run nothing to do until memory falls past the start again. The kernel's own pressure level is not a trigger on
/// its own: macOS reports a warning for long, ordinary stretches. The memory the closed tabs reported is a second stop,
/// because the kernel's figures lag the closes and a run waiting for them alone would close up to its cap.
/// </remarks>
public static class PressureRelief
{
    /// <summary>The tier <paramref name="item"/> falls in.</summary>
    public static CloseTier Tier(RankedTab item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Protected.Length > 0 || item.Tab.EvidenceUnknown ? CloseTier.Protected
            : item.Score <= -2 ? CloseTier.Spent
            : item.Score == -1 ? CloseTier.Low
            : item.Score == 0 ? CloseTier.Neutral
            : item.Score == 1 ? CloseTier.Useful
            : CloseTier.Valuable;
    }

    /// <summary>
    /// How much memory to free, in MB, to get from <paramref name="reading"/> back to the target; 0 when relief should not
    /// start (or, mid-run, has done enough).
    /// </summary>
    public static double Shortfall(PressureReading reading, ReliefOptions options, bool started)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(options);
        if (reading.FreePercent is not { } free)
        {
            return 0;
        }

        var pressed = started || free <= options.StartPercent || reading.Critical;
        return pressed && free < options.TargetPercent ? (options.TargetPercent - free) * reading.TotalMb / 100 : 0;
    }

    /// <summary>
    /// The next batch: up to <paramref name="size"/> loaded tabs at or below <paramref name="ceiling"/>, lowest tier first
    /// and biggest first within a tier, leaving out <paramref name="held"/> tabs. Pure.
    /// </summary>
    public static ReliefBatch Batch(IEnumerable<RankedTab> ranked, CloseTier ceiling, int size, IReadOnlySet<RuntimeId>? held = null)
    {
        ArgumentNullException.ThrowIfNull(ranked);
        return new ReliefBatch(
        [
            .. ranked
                .Select(item => (Item: item, Tier: Tier(item)))
                .Where(pair => pair.Tier != CloseTier.Protected && pair.Tier <= ceiling && pair.Item.MemoryMb > 0
                    && held?.Contains(pair.Item.Tab.RuntimeId) != true)
                .OrderBy(pair => pair.Tier)
                .ThenByDescending(pair => pair.Item.MemoryMb)
                .ThenBy(pair => pair.Item.WindowAge)
                .ThenBy(pair => pair.Item.Tab.Index)
                .Take(Math.Max(size, 0))
                .Select(pair => new ReliefClose(
                    pair.Item,
                    pair.Tier,
                    $"tier {(int)pair.Tier} ({pair.Tier.ToString().ToLowerInvariant()}), frees {TabRank.FormatSize(pair.Item.MemoryMb)}")),
        ]);
    }

    /// <summary>
    /// The front of <paramref name="batch"/> that covers <paramref name="needMb"/>: each tab is taken while the ones before
    /// it report less than that, so a run never closes a tab the earlier ones already made unnecessary.
    /// </summary>
    public static ReliefBatch Covering(ReliefBatch batch, double needMb)
    {
        ArgumentNullException.ThrowIfNull(batch);
        return new ReliefBatch(
        [
            .. batch.Closes
                .Select((close, index) => (Close: close, Before: batch.Closes.Take(index).Sum(earlier => earlier.Item.MemoryMb)))
                .TakeWhile(pair => pair.Before < needMb)
                .Select(pair => pair.Close),
        ]);
    }

    /// <summary>Per tier, how many tabs could close and what Chrome reports they use: the summary a run prints first.</summary>
    public static IReadOnlyList<string> TierLines(IEnumerable<RankedTab> ranked, CloseTier ceiling)
    {
        ArgumentNullException.ThrowIfNull(ranked);
        var byTier = ranked.GroupBy(Tier).ToDictionary(group => group.Key, group => group.ToList());
        return
        [
            .. Enum.GetValues<CloseTier>().Select(tier =>
            {
                var items = byTier.GetValueOrDefault(tier) ?? [];
                var verdict = tier == CloseTier.Protected ? "never closed" : tier <= ceiling ? "may close" : "kept at this pressure";
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"  tier {(int)tier} {tier.ToString().ToLowerInvariant(),-9} {items.Count,3} tabs {TabRank.FormatSize(items.Sum(item => item.MemoryMb)),9}  {verdict}");
            }),
        ];
    }

    /// <summary>One line for a reading: <c>"free 18% of 36.00 GB, critical"</c>.</summary>
    public static string Describe(PressureReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        var free = reading.FreePercent is { } percent ? string.Create(CultureInfo.InvariantCulture, $"{percent}%") : "unknown";
        return $"free {free} of {TabRank.FormatSize(reading.TotalMb)}{(reading.Critical ? ", critical" : "")}";
    }

    /// <summary>Runs relief: reads memory, then closes batches until one of the stops in the class remarks.</summary>
    public static ReliefOutcome Run(ReliefPorts ports, ReliefOptions options, bool dryRun = false)
    {
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(options);
        if (ports.Pressure() is not { FreePercent: not null } reading)
        {
            return Stop(ports, 0, 0, 0, "No free-memory reading on this platform; nothing to do");
        }

        var shortfall = Shortfall(reading, options, started: false);
        ports.Say($"Memory: {Describe(reading)}; start at {options.StartPercent}%, target {options.TargetPercent}%");
        if (shortfall <= 0 && !dryRun)
        {
            return Stop(ports, 0, 0, 0, NotPressed(reading, options));
        }

        var ceiling = options.Ceiling(reading);
        var windows = ports.ReadWindows();
        var ranked = ports.Rank(windows);
        if (shortfall <= 0)
        {
            // A dry run with no pressure plans for memory at the start threshold, so it still shows what a run would close.
            shortfall = (options.TargetPercent - options.StartPercent) * reading.TotalMb / 100;
            ports.Say($"Not under pressure; at {options.StartPercent}% free a run would be short by {TabRank.FormatSize(shortfall)}");
        }
        else
        {
            ports.Say($"Short by {TabRank.FormatSize(shortfall)}");
        }

        ports.Say($"Closing up to tier {(int)ceiling}, at most {options.MaxCloses} tabs");
        foreach (var line in TierLines(ranked, ceiling))
        {
            ports.Say(line);
        }

        if (dryRun)
        {
            var planned = Covering(Batch(ranked, ceiling, options.MaxCloses, ports.Hold?.Invoke(windows)), shortfall).Closes;
            foreach (var close in planned)
            {
                ports.Say(TabPlanText.PlanLine(close.Item, close.Reason));
            }

            return Stop(ports, 0, 0, 0, $"Dry run: would close {planned.Count} tabs, {TabRank.FormatSize(planned.Sum(close => close.Item.MemoryMb))}");
        }

        return Batches(ports, options, reading, shortfall, windows, ranked);
    }

    private static ReliefOutcome Batches(
        ReliefPorts ports,
        ReliefOptions options,
        PressureReading reading,
        double shortfall,
        IReadOnlyList<ChromeWindow> windows,
        IReadOnlyList<RankedTab> ranked)
    {
        var closed = 0;
        var failed = 0;
        var freed = 0.0;

        // What the next batch must cover: the opening shortfall less what closed, or the latest reading if that says less,
        // since memory freed elsewhere (or the kernel catching up) shrinks the gap too.
        var need = shortfall;
        while (true)
        {
            if (ports.Blocked(windows) is { } block)
            {
                return Stop(ports, closed, freed, failed, $"Stopped: {block}");
            }

            var batch = Covering(
                Batch(ranked, options.Ceiling(reading), Math.Min(options.BatchSize, options.MaxCloses - closed), ports.Hold?.Invoke(windows)),
                need);
            if (batch.Closes.Count == 0)
            {
                return Stop(ports, closed, freed, failed, "Nothing left to close at this pressure");
            }

            var applied = ports.Apply(batch, windows);
            foreach (var result in applied)
            {
                ports.Say(TabPlanText.PlanLine(result.Planned.Item, result.Closed ? ((ReliefClose)result.Planned).Reason : $"not closed: {result.Detail}"));
            }

            var done = applied.Where(result => result.Closed).ToList();
            closed += done.Count;
            failed += applied.Count - done.Count;
            freed += done.Sum(result => ((ReliefClose)result.Planned).Item.MemoryMb);
            if (done.Count == 0)
            {
                return Stop(ports, closed, freed, failed, "Stopped: no tab in the batch closed");
            }

            ports.Settle();
            reading = ports.Pressure() ?? reading;
            ports.Say($"Memory: {Describe(reading)} after closing {closed} tabs ({TabRank.FormatSize(freed)})");
            var measured = Shortfall(reading, options, started: true);
            if (measured <= 0)
            {
                return Stop(ports, closed, freed, failed, "Back at the target");
            }

            if (freed >= shortfall)
            {
                return Stop(ports, closed, freed, failed, "Closed tabs account for the shortfall; the system will catch up");
            }

            if (closed >= options.MaxCloses)
            {
                return Stop(ports, closed, freed, failed, $"Reached the cap of {options.MaxCloses} tabs this run");
            }

            need = Math.Min(shortfall - freed, measured);

            windows = ports.ReadWindows();
            ranked = ports.Rank(windows);
        }
    }

    /// <summary>
    /// Why a run closed nothing: the reading against the start, and that a kernel warning alone does not start relief, so
    /// the line reads plainly beside the memory sample's "pressure warning".
    /// </summary>
    public static string NotPressed(PressureReading reading, ReliefOptions options)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(options);
        var free = reading.FreePercent is { } percent ? string.Create(CultureInfo.InvariantCulture, $"{percent}%") : "unknown";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Not under pressure (free {free}, starts at {options.StartPercent}% or critical); nothing to close");
    }

    private static ReliefOutcome Stop(ReliefPorts ports, int closed, double freed, int failed, string why)
    {
        ports.Say(closed > 0 ? $"{why}. Closed {closed} tabs, {TabRank.FormatSize(freed)}" : why);
        return new ReliefOutcome(closed, freed, failed, why);
    }
}
