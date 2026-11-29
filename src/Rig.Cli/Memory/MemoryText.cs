using System.Globalization;
using System.Text;
using Rig.Core.Memory;

namespace Rig.Cli.Memory;

/// <summary>The plain-text forms of <c>rig memory report</c> and <c>rig memory history</c>.</summary>
internal static class MemoryText
{
    private const int ChildrenShown = 4;

    /// <summary>The report: machine figures, the <paramref name="top"/> largest families, then findings.</summary>
    public static string Report(MemoryReport report, int top, bool instances)
    {
        var text = new StringBuilder();
        var system = report.System;
        text.Append(CultureInfo.InvariantCulture, $"{system.OsVersion}: pressure {system.Pressure.ToString().ToLowerInvariant()}, ")
            .Append(CultureInfo.InvariantCulture, $"{Size(system.TotalBytes)} installed, {Size(system.FreeBytes)} free, ")
            .Append(CultureInfo.InvariantCulture, $"{Size(system.CompressedBytes)} compressed, swap {Size(system.SwapUsedBytes)} of {Size(system.SwapTotalBytes)}\n")
            .Append(CultureInfo.InvariantCulture, $"Measured {Size(report.MeasuredBytes)} across {report.Processes} processes")
            .Append(report.Unreadable > 0 ? string.Create(CultureInfo.InvariantCulture, $" ({report.Unreadable} unreadable, not counted)") : "")
            .Append(report.HasParents ? "" : "; no process tree on this platform, so each process is its own instance")
            .Append('\n')
            .Append(report.Cpu is null && !report.HasParents ? "" : Cpu(report.Cpu))
            .Append('\n');

        var cores = report.Families.Any(family => family.CpuCores is not null);
        foreach (var family in report.Families.Take(top))
        {
            text.Append(CultureInfo.InvariantCulture, $"{Size(family.FootprintBytes),9}  ")
                .Append(cores ? string.Create(CultureInfo.InvariantCulture, $"{family.CpuCores ?? 0,5:0.00} cores  ") : "")
                .Append(family.Name)
                .Append(CultureInfo.InvariantCulture, $"  ({Count(family.Instances.Count, "instance")}, {Count(family.Processes, "process")})")
                .Append(family.Source == FamilySource.Orphan ? "  orphaned" : "")
                .Append('\n');
            if (instances)
            {
                foreach (var instance in family.Instances)
                {
                    var children = instance.Children.Take(ChildrenShown).Select(child => $"{child.Family} {Size(child.FootprintBytes)}");
                    var more = instance.Children.Count > ChildrenShown ? $", +{instance.Children.Count - ChildrenShown} more" : "";
                    text.Append(CultureInfo.InvariantCulture, $"{"",11}{Size(instance.FootprintBytes),9}  pid {instance.Pid}")
                        .Append(instance.Children.Count > 0 ? $": {string.Join(", ", children)}{more}" : "")
                        .Append('\n');
                }
            }
        }

        if (report.Families.Count > top)
        {
            var rest = report.Families.Skip(top).ToList();
            text.Append(CultureInfo.InvariantCulture, $"{Size(rest.Sum(family => family.FootprintBytes)),9}  {rest.Count} other families\n");
        }

        text.Append('\n');
        if (report.Findings.Count == 0)
        {
            return text.Append("No findings.\n").ToString();
        }

        text.Append(CultureInfo.InvariantCulture, $"{Count(report.Findings.Count, "finding")}:\n");
        foreach (var finding in report.Findings)
        {
            text.Append(CultureInfo.InvariantCulture, $"  - {finding.Message}\n");
        }

        return text.ToString();
    }

    /// <summary>One line per day, oldest first, with its largest families on the next line.</summary>
    public static string History(IReadOnlyList<MemoryDay> days)
    {
        if (days.Count == 0)
        {
            return "No samples recorded yet: `rig memory record` stores one, and the memory-sample job records one every tick.\n";
        }

        var text = new StringBuilder();
        foreach (var day in days)
        {
            text.Append(CultureInfo.InvariantCulture, $"{day.Date:yyyy-MM-dd}  {Count(day.Samples, "sample")}, ")
                .Append(CultureInfo.InvariantCulture, $"pressured {day.PressuredShare:P0}, compressed {Size(day.AverageCompressedBytes)}, ")
                .Append(CultureInfo.InvariantCulture, $"swap {Size(day.AverageSwapUsedBytes)} (peak {Size(day.PeakSwapUsedBytes)}), ")
                .Append(CultureInfo.InvariantCulture, $"measured {Size(day.AverageMeasuredBytes)}")
                .Append(day.Cpu is { } cpu
                    ? string.Create(CultureInfo.InvariantCulture, $", cpu {cpu.AverageBusy:P0} busy ({cpu.AverageSystem:P0} kernel, peak {cpu.PeakBusy:P0})")
                    : "")
                .Append(CultureInfo.InvariantCulture, $"  [{string.Join(" → ", day.OsVersions)}]\n")
                .Append(CultureInfo.InvariantCulture, $"            {string.Join(", ", day.Families.Select(family => $"{family.Family} {Size(family.AverageBytes)}"))}\n")
                .Append(day.CpuFamilies.Count > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"            cpu: {string.Join(", ", day.CpuFamilies.Select(family => string.Create(CultureInfo.InvariantCulture, $"{family.Family} {family.AverageCores:0.00}")))} cores\n")
                    : "");
        }

        return text.ToString();
    }

    // The machine's CPU since the previous sample, or why there is none (off macOS there are no machine ticks, so nothing is said).
    private static string Cpu(CpuUsage? cpu) =>
        cpu is null
            ? "CPU: no rate yet; it needs a recorded sample from earlier this boot, under an hour ago\n"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"CPU over the last {TimeSpan.FromTicks(cpu.IntervalNanoseconds / 100):h\\:mm\\:ss} awake: {cpu.Busy:P0} busy of {cpu.Cores} cores ({cpu.User:P0} user, {cpu.System:P0} kernel)\n");

    private static string Size(long bytes) => MemoryAttribution.Size(bytes);

    private static string Count(int count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? "" : noun.EndsWith('s', StringComparison.Ordinal) ? "es" : "s")}");
}
