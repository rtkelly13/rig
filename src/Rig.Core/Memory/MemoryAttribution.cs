using System.Globalization;

namespace Rig.Core.Memory;

/// <summary>Where a family's name came from.</summary>
public enum FamilySource
{
    /// <summary>The executable's own name: no rule matched and no app bundle holds it.</summary>
    Plain = 0,

    /// <summary>A rule in <c>config/memory.json</c>.</summary>
    Rule = 1,

    /// <summary>The outermost <c>.app</c> bundle the executable sits in.</summary>
    App = 2,

    /// <summary>A child rule's processes with no owner above them: an MCP server whose session is gone, say.</summary>
    Orphan = 3,
}

/// <summary>What one instance runs besides itself, grouped by the child's own family.</summary>
/// <param name="Family">The child's own family: a rule, its app bundle or its executable name.</param>
/// <param name="Named">Whether a rule named the family, so it is worth comparing across instances.</param>
/// <param name="Processes">How many processes.</param>
/// <param name="FootprintBytes">Their footprint together.</param>
public sealed record ChildUsage(string Family, bool Named, int Processes, long FootprintBytes);

/// <summary>One owning process and everything under it: one Claude session, one Chrome.</summary>
/// <param name="Pid">The owning process.</param>
/// <param name="Path">Its executable, which tells builds apart.</param>
/// <param name="Processes">How many processes, the owner included.</param>
/// <param name="FootprintBytes">Their footprint together.</param>
/// <param name="Children">What it runs besides its own family, largest first.</param>
public sealed record InstanceUsage(int Pid, string Path, int Processes, long FootprintBytes, IReadOnlyList<ChildUsage> Children);

/// <summary>One family: every instance of it and what they cost together.</summary>
/// <param name="Name">The family's name.</param>
/// <param name="Source">Where the name came from.</param>
/// <param name="Processes">How many processes.</param>
/// <param name="FootprintBytes">Their footprint together.</param>
/// <param name="Instances">Its instances, largest first.</param>
public sealed record FamilyUsage(string Name, FamilySource Source, int Processes, long FootprintBytes, IReadOnlyList<InstanceUsage> Instances);

/// <summary>What kind of finding.</summary>
public enum FindingKind
{
    /// <summary>Not a finding.</summary>
    None = 0,

    /// <summary>The kernel reports warning or critical pressure.</summary>
    Pressure = 1,

    /// <summary>Swap in use is past the threshold.</summary>
    Swap = 2,

    /// <summary>Many instances of a family each run their own copy of the same child.</summary>
    RepeatedChild = 3,

    /// <summary>One family runs several builds side by side.</summary>
    Builds = 4,

    /// <summary>Child processes whose owner is gone.</summary>
    Orphans = 5,

    /// <summary>A budgeted family's footprint reached or exceeded its configured budget.</summary>
    FamilyBudget = 6,
}

/// <summary>Something in a reading worth acting on.</summary>
/// <param name="Kind">What kind.</param>
/// <param name="Family">The family it is about; empty for machine-wide findings.</param>
/// <param name="Bytes">The memory it concerns.</param>
/// <param name="Message">One line saying what and how much.</param>
public sealed record MemoryFinding(FindingKind Kind, string Family, long Bytes, string Message);

/// <summary>A reading attributed to families, with its findings.</summary>
/// <param name="System">The machine-wide figures.</param>
/// <param name="Families">Every family, largest first.</param>
/// <param name="Findings">What is worth acting on, machine-wide first.</param>
/// <param name="Processes">How many processes were measured.</param>
/// <param name="Unreadable">How many could not be.</param>
/// <param name="MeasuredBytes">The measured processes' footprint together.</param>
/// <param name="HasParents">Whether instances follow the process tree; without parents each process is its own instance.</param>
public sealed record MemoryReport(
    SystemMemory System,
    IReadOnlyList<FamilyUsage> Families,
    IReadOnlyList<MemoryFinding> Findings,
    int Processes,
    int Unreadable,
    long MeasuredBytes,
    bool HasParents);

/// <summary>
/// Attributes every process to the family that owns it and reports what is worth acting on. A process belongs to the nearest
/// process at or above it that an owner rule matches, else the nearest one inside an app bundle, else the topmost one; its
/// instance is the outermost consecutive ancestor of that same family, so a Chrome helper counts toward its Chrome and an MCP
/// server toward the agent session that started it.
/// </summary>
public static class MemoryAttribution
{
    private const int LaunchdPid = 1;
    private const double Gigabyte = 1024d * 1024 * 1024;

    /// <summary>The report for <paramref name="snapshot"/> under <paramref name="rules"/>.</summary>
    public static MemoryReport Attribute(MemorySnapshot snapshot, MemoryRules rules) => AttributeDetailed(snapshot, rules).Report;

    /// <summary>The report for <paramref name="snapshot"/> under <paramref name="rules"/>, with each family's attributed processes largest first.</summary>
    public static (MemoryReport Report, IReadOnlyDictionary<string, IReadOnlyList<ProcessUsage>> ProcessesByFamily) AttributeDetailed(MemorySnapshot snapshot, MemoryRules rules)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(rules);
        var byPid = snapshot.Processes.GroupBy(process => process.Pid).ToDictionary(group => group.Key, group => group.First());
        var own = byPid.Values.ToDictionary(process => process.Pid, process => OwnFamily(process, rules));
        var placed = byPid.Values
            .Select(process => snapshot.HasParents ? Place(process, Chain(process, byPid), own) : Alone(process, own[process.Pid]))
            .ToList();
        var grouped = placed.GroupBy(entry => entry.Family).ToList();
        var families = grouped
            .Select(group => new FamilyUsage(
                group.Key,
                group.First().Source,
                group.Count(),
                group.Sum(entry => entry.Process.FootprintBytes),
                [.. group.GroupBy(entry => entry.Root)
                    .Select(instance => Instance(instance.Key, [.. instance], group.Key, own))
                    .OrderByDescending(instance => instance.FootprintBytes)
                    .ThenBy(instance => instance.Pid)]))
            .OrderByDescending(family => family.FootprintBytes)
            .ThenBy(family => family.Name, StringComparer.Ordinal)
            .ToList();
        var byFamily = grouped.ToDictionary(
            group => group.Key,
            group => (IReadOnlyList<ProcessUsage>)[.. group.Select(entry => entry.Process).OrderByDescending(p => p.FootprintBytes).ThenBy(p => p.Pid)],
            StringComparer.OrdinalIgnoreCase);
        var report = new MemoryReport(
            snapshot.System,
            families,
            Findings(snapshot.System, families, rules),
            byPid.Count,
            snapshot.Unreadable,
            byPid.Values.Sum(process => process.FootprintBytes),
            snapshot.HasParents);
        return (report, byFamily);
    }

    /// <summary><paramref name="bytes"/> in the largest unit that keeps it above one: <c>812 MB</c>, <c>3.4 GB</c>.</summary>
    public static string Size(long bytes) =>
        bytes >= Gigabyte
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes / Gigabyte:0.0} GB")
            : string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024d * 1024):0} MB");

    private static List<MemoryFinding> Findings(SystemMemory system, IReadOnlyList<FamilyUsage> families, MemoryRules rules)
    {
        var thresholds = rules.Thresholds;
        List<MemoryFinding> findings = [];
        if (system.Pressure is PressureLevel.Warning or PressureLevel.Critical)
        {
            findings.Add(new MemoryFinding(
                FindingKind.Pressure,
                "",
                system.CompressedBytes + system.SwapUsedBytes,
                $"memory pressure is {system.Pressure.ToString().ToLowerInvariant()}: {Size(system.CompressedBytes)} compressed, "
                + $"{Size(system.SwapUsedBytes)} swapped, {Size(system.FreeBytes)} free of {Size(system.TotalBytes)}"));
        }

        if (system.SwapUsedBytes >= thresholds.SwapUsedGb * Gigabyte)
        {
            findings.Add(new MemoryFinding(
                FindingKind.Swap,
                "",
                system.SwapUsedBytes,
                $"{Size(system.SwapUsedBytes)} of swap in use (threshold {thresholds.SwapUsedGb.ToString(CultureInfo.InvariantCulture)} GB)"));
        }

        findings.AddRange(families
            .Where(family => family.Source == FamilySource.Orphan)
            .Select(family => new MemoryFinding(
                FindingKind.Orphans,
                family.Name,
                family.FootprintBytes,
                $"{family.Processes} {family.Name} process(es) run with no owner above them, {Size(family.FootprintBytes)}")));

        findings.AddRange(families
            .Where(family => family.Instances.Count >= thresholds.RepeatedChildInstances)
            .SelectMany(family => family.Instances
                .SelectMany(instance => instance.Children.Where(child => child.Named))
                .GroupBy(child => child.Family)
                .Where(children => children.Count() >= thresholds.RepeatedChildInstances)
                .Select(children => new MemoryFinding(
                    FindingKind.RepeatedChild,
                    family.Name,
                    children.Sum(child => child.FootprintBytes),
                    $"{children.Key} runs separately under {children.Count()} of {family.Instances.Count} {family.Name} instances, "
                    + $"{Size(children.Sum(child => child.FootprintBytes))} together"))));

        findings.AddRange(families
            .Where(family => family.Source is FamilySource.Rule or FamilySource.App)
            .Select(family => (family, builds: family.Instances.Select(instance => Build(instance.Path)).Distinct(StringComparer.Ordinal).ToList()))
            .Where(entry => entry.builds.Count >= thresholds.Builds)
            .Select(entry => new MemoryFinding(
                FindingKind.Builds,
                entry.family.Name,
                entry.family.FootprintBytes,
                $"{entry.family.Name} runs {entry.builds.Count} builds side by side across {entry.family.Instances.Count} instances, "
                + $"{Size(entry.family.FootprintBytes)} together")));

        return [.. findings, .. families
            .Select(family => (family, budget: rules.RuleByName(family.Name)?.EffectiveBudget(system.TotalBytes)))
            .Where(entry => entry.budget is { } b && entry.family.FootprintBytes >= b.BudgetBytes)
            .Select(entry => new MemoryFinding(
                FindingKind.FamilyBudget,
                entry.family.Name,
                entry.family.FootprintBytes,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{entry.family.Name} uses {Size(entry.family.FootprintBytes)} across {entry.family.Processes} {(entry.family.Processes == 1 ? "process" : "processes")} (budget {Size(entry.budget!.Value.BudgetBytes)}: {entry.budget.Value.Reason})")))];
    }

    /// <summary>
    /// What tells two builds of a family apart: its outermost app bundle, else the first version-numbered segment of
    /// <paramref name="path"/> (<c>claude/versions/2.1.50</c>), else the path. A helper and its app's main executable are one
    /// build, even when macOS runs the main one from a code-signing clone; two installed versions of a CLI are two.
    /// </summary>
    public static string Build(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return AppBundle(path) ?? path.Split('/').FirstOrDefault(IsVersion) ?? path;
    }

    private static bool IsVersion(string segment) =>
        segment.Length > 2 && char.IsAsciiDigit(segment[0]) && segment.Contains('.', StringComparison.Ordinal)
        && segment.All(character => char.IsAsciiDigit(character) || character == '.');

    private static InstanceUsage Instance(int root, IReadOnlyList<Placed> members, string family, Dictionary<int, Own> own)
    {
        var owner = members.FirstOrDefault(member => member.Process.Pid == root)?.Process;
        var children = members
            .Where(member => own[member.Process.Pid].Name != family)
            .GroupBy(member => own[member.Process.Pid].Name)
            .Select(group => new ChildUsage(
                group.Key,
                own[group.First().Process.Pid].Source == FamilySource.Rule,
                group.Count(),
                group.Sum(member => member.Process.FootprintBytes)))
            .OrderByDescending(child => child.FootprintBytes)
            .ThenBy(child => child.Family, StringComparer.Ordinal)
            .ToList();
        return new InstanceUsage(root, owner?.Path ?? "", members.Count, members.Sum(member => member.Process.FootprintBytes), children);
    }

    // The process, then each parent up to (not including) launchd; a cycle or a parent that exited ends the walk.
    private static List<ProcessUsage> Chain(ProcessUsage process, Dictionary<int, ProcessUsage> byPid)
    {
        List<ProcessUsage> chain = [process];
        HashSet<int> seen = [process.Pid];
        var current = process;
        while (current.ParentPid > LaunchdPid && byPid.TryGetValue(current.ParentPid, out var parent) && seen.Add(parent.Pid))
        {
            chain.Add(parent);
            current = parent;
        }

        return chain;
    }

    // Without a process tree nothing is known about owners: a process is its own family and instance, never an orphan.
    private static Placed Alone(ProcessUsage process, Own own) =>
        new(process, own.Name, own.Source, process.Pid);

    private static Placed Place(ProcessUsage process, List<ProcessUsage> chain, Dictionary<int, Own> own)
    {
        var families = chain.Select(member => own[member.Pid]).ToList();
        var owner = families.FindIndex(family => family.Source == FamilySource.Rule && !family.Child);
        var source = FamilySource.Rule;
        if (owner < 0)
        {
            owner = families.FindIndex(family => family.Source == FamilySource.App);
            source = FamilySource.App;
        }

        if (owner < 0)
        {
            owner = families.FindIndex(family => family.Child);
            source = FamilySource.Orphan;
        }

        if (owner < 0)
        {
            owner = chain.Count - 1;
            source = FamilySource.Plain;
        }

        var name = families[owner].Name;
        var root = owner;
        while (root + 1 < chain.Count && families[root + 1].Name == name)
        {
            root++;
        }

        return new Placed(process, name, source, chain[root].Pid);
    }

    private static Own OwnFamily(ProcessUsage process, MemoryRules rules) =>
        rules.RuleFor(process) is { } rule ? new Own(rule.Name, FamilySource.Rule, rule.Child)
        : AppBundle(process.Path) is { } app ? new Own(app, FamilySource.App, Child: false)
        : new Own(process.Name, FamilySource.Plain, Child: false);

    // The outermost bundle: /Applications/Google Chrome.app/.../Google Chrome Helper.app/... is Google Chrome, and so is the
    // .app.bundle code-signing clone macOS runs an updated app's main executable from.
    private static string? AppBundle(string path)
    {
        var end = new[] { path.IndexOf(".app/", StringComparison.Ordinal), path.IndexOf(".app.bundle/", StringComparison.Ordinal) }
            .Where(index => index >= 0)
            .DefaultIfEmpty(-1)
            .Min();
        if (end < 0)
        {
            return null;
        }

        var start = path.AsSpan(0, end).LastIndexOf('/') + 1;
        return end > start ? path[start..end] : null;
    }

    private sealed record Own(string Name, FamilySource Source, bool Child);

    private sealed record Placed(ProcessUsage Process, string Family, FamilySource Source, int Root);
}
