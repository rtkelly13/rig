using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rig.Core.Processes;

namespace Rig.Core.Memory;

/// <summary>Raw macOS diagnostic text collected for one PID.</summary>
public sealed record ProcessMemoryDetail(string? FootprintText, string? VmmapText);

/// <summary>Port for external diagnostic tools (<c>orca diagnostics memory --json</c> and macOS <c>footprint</c>/<c>vmmap</c>).</summary>
public interface IMemoryDiagnostics
{
    /// <summary>Whether macOS process-inspection tools (<c>footprint</c>, <c>vmmap</c>) are applicable on this host.</summary>
    bool IsMacOs { get; }

    /// <summary>Runs <c>orca diagnostics memory --json</c> and returns stdout, or null when unavailable.</summary>
    string? ReadOrcaMemoryJson();

    /// <summary>Runs <c>footprint -p &lt;pid&gt;</c> and <c>vmmap -summary &lt;pid&gt;</c> on macOS, or null off macOS.</summary>
    ProcessMemoryDetail? ReadProcessDetail(int pid);
}

/// <summary>Production <see cref="IMemoryDiagnostics"/> backed by <see cref="IProc"/>.</summary>
public sealed class SystemMemoryDiagnostics(IProc proc, bool isMacOs, TimeSpan? timeout = null) : IMemoryDiagnostics
{
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(15);

    /// <inheritdoc />
    public bool IsMacOs => isMacOs;

    /// <inheritdoc />
    public string? ReadOrcaMemoryJson() => RunOrNull(["orca", "diagnostics", "memory", "--json"]);

    /// <inheritdoc />
    public ProcessMemoryDetail? ReadProcessDetail(int pid)
    {
        if (!isMacOs)
        {
            return null;
        }

        var id = pid.ToString(CultureInfo.InvariantCulture);
        var fp = RunOrNull(["footprint", "-p", id]);
        var vm = RunOrNull(["vmmap", "-summary", id]);
        return fp is null && vm is null ? null : new ProcessMemoryDetail(fp, vm);
    }

    private string? RunOrNull(IReadOnlyList<string> argv) =>
        proc.Run(new ProcRequest(argv) { Timeout = _timeout }) is { Ok: true, Out: var text } && !string.IsNullOrWhiteSpace(text) ? text : null;
}

/// <summary>Summary of one written diagnostic capture bundle.</summary>
public sealed record CaptureResult(string BundleDirectory, string Family, long FootprintBytes, int Processes, bool HasOrcaDiagnostics, IReadOnlyList<int> MacOsPids, int PrunedBundles);

/// <summary>Outcome of evaluating automatic rate-limited capture for one over-budget family.</summary>
public sealed record AutoCaptureOutcome(string Family, bool Captured, string? BundleDirectory, string? SkippedReason);

/// <summary>Writes raw diagnostic memory bundles with per-family cooldown and keep-last-N retention pruning.</summary>
public static class MemoryCapture
{
    private const string FolderStamp = "yyyyMMdd'T'HHmmss'Z'";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) } };

    /// <summary>Normalizes <paramref name="family"/> into a Windows-safe lowercase slug (<c>"all"</c> when blank).</summary>
    public static string Slug(string? family)
    {
        var slug = new StringBuilder();
        foreach (var ch in (family ?? "").Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                slug.Append(ch);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        var result = slug.ToString().TrimEnd('-');
        return result.Length == 0 ? "all" : result;
    }

    /// <summary>Writes raw <c>snapshot.json</c>, optional <c>orca-diagnostics.json</c>, and top-N macOS <c>footprint</c>/<c>vmmap</c> files.</summary>
    public static CaptureResult Capture(MemorySnapshot snapshot, MemoryRules rules, IMemoryDiagnostics diagnostics, string? family, string? outputDirectory, string defaultRoot, string trigger, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(clock);

        var (report, byFamily) = MemoryAttribution.AttributeDetailed(snapshot, rules);
        var (target, processes) = ResolveTarget(family, report, byFamily, rules);
        var now = clock.GetUtcNow();
        var managed = string.IsNullOrWhiteSpace(outputDirectory);
        var bundleDir = managed ? Path.Join(defaultRoot, $"{now.UtcDateTime.ToString(FolderStamp, CultureInfo.InvariantCulture)}-{Slug(target)}") : outputDirectory!;
        Directory.CreateDirectory(bundleDir);

        WriteLf(Path.Join(bundleDir, "snapshot.json"), JsonSerializer.Serialize(new { captured_at = now, family = target, trigger, report, processes }, Json) + "\n");

        var orcaJson = target.Equals("Orca", StringComparison.OrdinalIgnoreCase) || (target == "all" && report.Families.Any(f => f.Name.Equals("Orca", StringComparison.OrdinalIgnoreCase)))
            ? diagnostics.ReadOrcaMemoryJson()
            : null;
        if (orcaJson is not null)
        {
            WriteLf(Path.Join(bundleDir, "orca-diagnostics.json"), NormalizeLf(orcaJson));
        }

        var pids = new List<int>();
        if (diagnostics.IsMacOs)
        {
            foreach (var proc in processes.Take(rules.EffectiveCapture.TopProcesses))
            {
                if (diagnostics.ReadProcessDetail(proc.Pid) is not { } detail)
                {
                    continue;
                }

                if (detail.FootprintText is not null)
                {
                    WriteLf(Path.Join(bundleDir, string.Create(CultureInfo.InvariantCulture, $"footprint-{proc.Pid}.txt")), NormalizeLf(detail.FootprintText));
                }

                if (detail.VmmapText is not null)
                {
                    WriteLf(Path.Join(bundleDir, string.Create(CultureInfo.InvariantCulture, $"vmmap-{proc.Pid}.txt")), NormalizeLf(detail.VmmapText));
                }

                pids.Add(proc.Pid);
            }
        }

        var pruned = managed ? Prune(defaultRoot, rules.EffectiveCapture.MaxRetainedBundles) : 0;
        return new CaptureResult(bundleDir, target, processes.Sum(p => p.FootprintBytes), processes.Count, orcaJson is not null, pids, pruned);
    }

    /// <summary>Triggers rate-limited captures for any family with a <see cref="FindingKind.FamilyBudget"/> finding.</summary>
    public static IReadOnlyList<AutoCaptureOutcome> TryAutoCapture(MemorySnapshot snapshot, MemoryReport report, MemoryRules rules, IMemoryDiagnostics diagnostics, string root, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(clock);

        var cooldown = TimeSpan.FromHours(rules.EffectiveCapture.CooldownHours);
        var now = clock.GetUtcNow();
        var outcomes = new List<AutoCaptureOutcome>();
        foreach (var family in report.Findings.Where(f => f.Kind == FindingKind.FamilyBudget && f.Family.Length > 0).Select(f => f.Family).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var suffix = $"-{Slug(family)}";
            var latest = Bundles(root).Where(b => Path.GetFileName(b.Path).EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).Select(b => (DateTimeOffset?)b.At).FirstOrDefault();
            if (latest is { } lastAt && now - lastAt < cooldown)
            {
                outcomes.Add(new AutoCaptureOutcome(family, false, null, string.Create(CultureInfo.InvariantCulture, $"cooldown active ({(cooldown - (now - lastAt)).TotalMinutes:0}m remaining)")));
                continue;
            }

            var result = Capture(snapshot, rules, diagnostics, family, null, root, "auto:family_budget", clock);
            outcomes.Add(new AutoCaptureOutcome(family, true, result.BundleDirectory, null));
        }

        return outcomes;
    }

    /// <summary>Deletes oldest capture folders in <paramref name="root"/> past <paramref name="maxRetained"/>.</summary>
    public static int Prune(string root, int maxRetained)
    {
        var pruned = 0;
        foreach (var stale in Bundles(root).Skip(Math.Max(1, maxRetained)))
        {
            Directory.Delete(stale.Path, recursive: true);
            pruned++;
        }

        return pruned;
    }

    private static List<(string Path, DateTimeOffset At)> Bundles(string root) =>
        !Directory.Exists(root) ? [] :
        [.. Directory.EnumerateDirectories(root)
            .Select(dir => (dir, name: Path.GetFileName(dir)))
            .Select(e => (e.dir, dash: e.name.IndexOf('-', StringComparison.Ordinal), e.name))
            .Where(e => e.dash > 0 && DateTimeOffset.TryParseExact(e.name[..e.dash], FolderStamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _))
            .Select(e => (e.dir, at: DateTimeOffset.ParseExact(e.name[..e.dash], FolderStamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)))
            .OrderByDescending(e => e.at).ThenByDescending(e => e.dir, StringComparer.Ordinal)];

    private static (string Family, IReadOnlyList<ProcessUsage> Processes) ResolveTarget(string? family, MemoryReport report, IReadOnlyDictionary<string, IReadOnlyList<ProcessUsage>> byFamily, MemoryRules rules)
    {
        if (string.IsNullOrWhiteSpace(family))
        {
            return ("all", [.. byFamily.Values.SelectMany(list => list).OrderByDescending(p => p.FootprintBytes).ThenBy(p => p.Pid)]);
        }

        var trimmed = family.Trim();
        var canonical = report.Families.FirstOrDefault(f => f.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase))?.Name ?? rules.RuleByName(trimmed)?.Name ?? trimmed;
        return (canonical, byFamily.TryGetValue(canonical, out var list) ? list : []);
    }

    private static void WriteLf(string path, string content) => File.WriteAllText(path, content, new UTF8Encoding(false));

    private static string NormalizeLf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal) is var s && s.Length > 0 && s[^1] == '\n' ? s : s + "\n";
}
