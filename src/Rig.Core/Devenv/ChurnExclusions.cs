using System.Globalization;
using System.Text.Json;
using Rig.Core.Reconciliation;
using Rig.Core.Roots;

namespace Rig.Core.Devenv;

/// <summary>Operating system whose churn exclusions are audited or configured.</summary>
public enum ExclusionPlatform
{
    /// <summary>macOS (Spotlight, Time Machine, Gatekeeper Developer Tools).</summary>
    MacOs,
    /// <summary>Windows (Microsoft Defender folder and optional process exclusions).</summary>
    Windows,
    /// <summary>Linux (<c>fs.inotify</c> sysctl limits).</summary>
    Linux,
}

/// <summary>Inputs for auditing or applying OS churn exclusions.</summary>
public sealed record ExclusionTarget(ExclusionPlatform Platform, string Home, string CodeRoot, string? LocalAppData = null, string? XdgDataHome = null, bool IncludeProcesses = false);

/// <summary>Pure desired exclusion targets derived from an <see cref="ExclusionTarget"/>.</summary>
public sealed record DesiredExclusions(ExclusionPlatform Platform, IReadOnlyList<string> ChurnRoots, IReadOnlyList<string> WindowsProcesses);

/// <summary>Observed Spotlight and Time Machine state for one macOS churn root.</summary>
public sealed record MacRootState(string Path, bool Exists, bool HasSpotlightMarker, bool? TimeMachineExcluded, string? TimeMachineError = null);

/// <summary>Observed OS exclusion state read through <see cref="IChurnExclusionPort"/>.</summary>
public sealed record ObservedExclusions(
    ExclusionPlatform Platform, bool IsAdmin, IReadOnlyList<MacRootState>? MacRoots = null, bool? GatekeeperEnabled = null, string? GatekeeperDetail = null,
    IReadOnlyList<string>? DefenderPaths = null, IReadOnlyList<string>? DefenderProcesses = null, string? DefenderError = null,
    int? MaxUserWatches = null, int? MaxUserInstances = null, string? InotifyError = null);

/// <summary>One typed row in an <see cref="ExclusionPlan"/>.</summary>
public sealed record ExclusionChange(string Category, string Subject, ChangeKind Kind, string Detail, bool RequiresElevation = false, string? ManualCommand = null, string? TargetValue = null) : IChange;

/// <summary>Typed plan produced by <see cref="ChurnExclusions.Plan"/> and updated on apply.</summary>
public sealed record ExclusionPlan(ExclusionPlatform Platform, bool Applied, bool IsAdmin, IReadOnlyList<ExclusionChange> Changes, IReadOnlyList<string> ElevatedCommands, IReadOnlyList<string> Hints, IReadOnlyList<string> Errors) : IPlan<ExclusionChange>
{
    /// <summary>True when at least one row still needs a change or elevated/manual step.</summary>
    public bool HasDrift => Changes.Any(c => c.Kind is ChangeKind.WouldChange or ChangeKind.Refused);

    /// <summary>Exit code: 2 on error, 1 when drift/manual steps remain, 0 when aligned or applied.</summary>
    public ExitCode ExitCode => Errors.Count > 0 || Changes.Any(c => c.Kind == ChangeKind.Error) ? ExitCode.Error : HasDrift ? ExitCode.Drift : ExitCode.Clean;
}

/// <summary>Single external-state port for reading and applying OS churn exclusions.</summary>
public interface IChurnExclusionPort
{
    /// <summary>Reads current exclusion state without mutating the machine.</summary>
    Task<ObservedExclusions> ObserveAsync(DesiredExclusions desired, CancellationToken cancellationToken = default);

    /// <summary>Applies one change; returns null on success or an error message on failure.</summary>
    Task<string?> ApplyAsync(ExclusionChange change, CancellationToken cancellationToken = default);
}

/// <summary>Pure desired-state builder, parsers, and planner for <c>rig devenv exclusions</c>.</summary>
public static class ChurnExclusions
{
    /// <summary>Minimum Linux <c>fs.inotify.max_user_watches</c>.</summary>
    public const int MinInotifyWatches = 524_288;
    /// <summary>Minimum Linux <c>fs.inotify.max_user_instances</c>.</summary>
    public const int MinInotifyInstances = 1_024;
    /// <summary>macOS Spotlight marker filename.</summary>
    public const string SpotlightMarker = ".metadata_never_index";
    /// <summary>Persistent Linux sysctl drop-in path.</summary>
    public const string InotifySysctlPath = "/etc/sysctl.d/99-rig-inotify.conf";
    /// <summary>Optional Windows compiler and build-tool Defender process exclusions.</summary>
    public static readonly IReadOnlyList<string> WindowsToolProcesses = ["dotnet.exe", "msbuild.exe", "VBCSCompiler.exe", "node.exe", "git.exe", "uv.exe"];

    /// <summary>Builds desired exclusion targets for <paramref name="target"/>.</summary>
    public static DesiredExclusions Desired(ExclusionTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var local = !string.IsNullOrWhiteSpace(target.LocalAppData) ? target.LocalAppData : Join('\\', target.Home, @"AppData\Local");
        IReadOnlyList<string> raw = target.Platform switch
        {
            ExclusionPlatform.MacOs => [target.CodeRoot, Join('/', target.Home, "orca"), Join('/', target.Home, ".nuget"), Join('/', target.Home, ".cache"), Join('/', target.Home, "Library/pnpm"), Join('/', target.Home, ".npm"), Join('/', target.Home, ".gradle"), Join('/', target.Home, ".dotnet"), Join('/', AppData.Resolve(target.LocalAppData, target.XdgDataHome, target.Home, macOs: true), "runtime")],
            ExclusionPlatform.Windows => [target.CodeRoot, Join('\\', target.Home, @"orca\workspaces"), Join('\\', target.Home, ".nuget"), Join('\\', local, "pnpm"), Join('\\', local, "uv"), Join('\\', local, $@"{AppData.Name}\runtime")],
            _ => [],
        };
        var seen = new HashSet<string>(target.Platform == ExclusionPlatform.Linux ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        return new(target.Platform, [.. raw.Where(p => Normalize(p, target.Platform) is { Length: > 0 } n && seen.Add(n))], target.Platform == ExclusionPlatform.Windows && target.IncludeProcesses ? WindowsToolProcesses : []);
    }

    /// <summary>Computes a pure plan from <paramref name="desired"/> and <paramref name="observed"/>.</summary>
    public static ExclusionPlan Plan(DesiredExclusions desired, ObservedExclusions observed)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(observed);
        return desired.Platform switch { ExclusionPlatform.MacOs => PlanMacOs(desired, observed), ExclusionPlatform.Windows => PlanWindows(desired, observed), _ => PlanLinux(observed) };
    }

    /// <summary>Parses <c>tmutil isexcluded</c> stdout.</summary>
    public static bool? ParseTmutil(string? output) =>
        string.IsNullOrWhiteSpace(output) ? null
        : output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.StartsWith("[Excluded]", StringComparison.OrdinalIgnoreCase) ? (bool?)true : l.StartsWith("[Included]", StringComparison.OrdinalIgnoreCase) ? false : null)
            .FirstOrDefault(v => v is not null);

    /// <summary>Parses <c>spctl developer-mode status</c> output.</summary>
    public static bool? ParseSpctl(string? output) =>
        string.IsNullOrWhiteSpace(output) ? null : output.Contains("disabled", StringComparison.OrdinalIgnoreCase) ? false : output.Contains("enabled", StringComparison.OrdinalIgnoreCase) ? true : null;

    /// <summary>Parses JSON from PowerShell <c>Get-MpPreference</c> into paths, processes, or an error.</summary>
    public static (IReadOnlyList<string> Paths, IReadOnlyList<string> Processes, string? Error) ParseMpPreferenceJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return ([], [], "Get-MpPreference produced empty output.");
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind != JsonValueKind.Object ? ([], [], "Get-MpPreference did not return a JSON object.") : (ReadStrings(doc.RootElement, "ExclusionPath"), ReadStrings(doc.RootElement, "ExclusionProcess"), null);
        }
        catch (JsonException ex)
        {
            return ([], [], $"Could not parse Get-MpPreference JSON: {ex.Message}");
        }
    }

    /// <summary>Formats <c>Add-MpPreference -&lt;parameter&gt; ...</c> with escaped PowerShell literals.</summary>
    public static string BuildDefenderCommand(string parameter, IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(values);
        return $"Add-MpPreference -{parameter} {string.Join(", ", values.Select(v => $"'{v.Replace("'", "''", StringComparison.Ordinal)}'"))}";
    }

    /// <summary>Formats the Linux <c>sysctl</c> drop-in command for <paramref name="settings"/>.</summary>
    public static string BuildInotifyCommand(IReadOnlyList<(string Key, int Value)> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return $"printf '{string.Join(@"\n", settings.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Key} = {s.Value}")))}\\n' | sudo tee {InotifySysctlPath} && sudo sysctl --system";
    }

    /// <summary>True when <paramref name="candidate"/> equals <paramref name="excluded"/> or lies beneath it.</summary>
    public static bool IsPathCovered(string candidate, string excluded, ExclusionPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(excluded);
        var cmp = platform == ExclusionPlatform.Linux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var (a, b, sep) = (Normalize(candidate, platform), Normalize(excluded, platform), platform == ExclusionPlatform.Windows ? '\\' : '/');
        return a.Length > 0 && b.Length > 0 && (a.Equals(b, cmp) || a.StartsWith(b.EndsWith(sep, StringComparison.Ordinal) ? b : b + sep, cmp));
    }

    private static ExclusionPlan PlanMacOs(DesiredExclusions desired, ObservedExclusions observed)
    {
        var (changes, errors) = (new List<ExclusionChange>(), new List<string>());
        var byPath = (observed.MacRoots ?? []).ToDictionary(r => Normalize(r.Path, ExclusionPlatform.MacOs), StringComparer.OrdinalIgnoreCase);
        foreach (var root in desired.ChurnRoots)
        {
            var obs = byPath.GetValueOrDefault(Normalize(root, ExclusionPlatform.MacOs)) ?? new MacRootState(root, false, false, null);
            if (!obs.Exists)
            {
                changes.Add(new("spotlight", root, ChangeKind.Aligned, "directory not present; skipped"));
                changes.Add(new("time-machine", root, ChangeKind.Aligned, "directory not present; skipped"));
                continue;
            }

            changes.Add(obs.HasSpotlightMarker ? new("spotlight", root, ChangeKind.Aligned, "spotlight marker present") : new("spotlight", root, ChangeKind.WouldChange, $"create {SpotlightMarker}"));
            changes.Add(obs.TimeMachineExcluded switch
            {
                true => new("time-machine", root, ChangeKind.Aligned, "excluded from Time Machine"),
                false => new("time-machine", root, ChangeKind.WouldChange, $"run tmutil addexclusion {root}", ManualCommand: $"tmutil addexclusion '{root.Replace("'", "'\\''", StringComparison.Ordinal)}'"),
                null => RecordError(errors, $"Time Machine ({root})", obs.TimeMachineError ?? "tmutil isexcluded failed", "time-machine", root),
            });
        }

        IReadOnlyList<string> hints = observed.GatekeeperEnabled is true ? [] : ["Run `spctl developer-mode enable-terminal` and enable your terminal in System Settings > Privacy & Security > Developer Tools."];
        changes.Add(observed.GatekeeperEnabled switch
        {
            true => new("gatekeeper", "developer-mode", ChangeKind.Aligned, "Developer Tools enabled"),
            false => new("gatekeeper", "developer-mode", ChangeKind.WouldChange, "Developer Tools disabled; local build binaries incur Gatekeeper scans", ManualCommand: "spctl developer-mode enable-terminal"),
            null => new("gatekeeper", "developer-mode", ChangeKind.Refused, $"could not verify Gatekeeper developer-mode ({observed.GatekeeperDetail ?? "unavailable"})", ManualCommand: "spctl developer-mode enable-terminal"),
        });
        return new(ExclusionPlatform.MacOs, false, observed.IsAdmin, changes, [], hints, errors);
    }

    private static ExclusionPlan PlanWindows(DesiredExclusions desired, ObservedExclusions observed)
    {
        if (!string.IsNullOrWhiteSpace(observed.DefenderError) || (observed.DefenderPaths is null && observed.DefenderProcesses is null))
        {
            var msg = string.IsNullOrWhiteSpace(observed.DefenderError) ? "Could not query Windows Defender preferences." : observed.DefenderError;
            return new(ExclusionPlatform.Windows, false, observed.IsAdmin, [new("defender-path", "defender", ChangeKind.Error, msg)], [], [], [msg]);
        }

        var changes = new List<ExclusionChange>();
        var missingPaths = CollectDefender(changes, "defender-path", "ExclusionPath", "folder", desired.ChurnRoots, observed.IsAdmin, r => (observed.DefenderPaths ?? []).Any(p => IsPathCovered(r, p, ExclusionPlatform.Windows)));
        var missingProcs = CollectDefender(changes, "defender-process", "ExclusionProcess", "process", desired.WindowsProcesses, observed.IsAdmin, n => (observed.DefenderProcesses ?? []).Any(p => p.Equals(n, StringComparison.OrdinalIgnoreCase)));
        List<string> elevated = [.. (missingPaths.Count > 0 ? new[] { BuildDefenderCommand("ExclusionPath", missingPaths) } : []), .. (missingProcs.Count > 0 ? new[] { BuildDefenderCommand("ExclusionProcess", missingProcs) } : [])];
        IReadOnlyList<string> hints = desired.WindowsProcesses.Count == 0 ? ["Pass `--processes` to also audit/configure Defender process exclusions (dotnet.exe, msbuild.exe, VBCSCompiler.exe, node.exe, git.exe, uv.exe)."] : [];
        return new(ExclusionPlatform.Windows, false, observed.IsAdmin, changes, elevated, hints, []);
    }

    private static List<string> CollectDefender(List<ExclusionChange> changes, string category, string param, string noun, IReadOnlyList<string> wanted, bool isAdmin, Func<string, bool> covered)
    {
        var missing = new List<string>();
        foreach (var item in wanted)
        {
            if (covered(item))
            {
                changes.Add(new(category, item, ChangeKind.Aligned, "excluded in Windows Defender"));
            }
            else
            {
                missing.Add(item);
                changes.Add(new(category, item, ChangeKind.WouldChange, isAdmin ? $"add Defender {noun} exclusion" : $"missing Defender {noun} exclusion (requires Administrator)", RequiresElevation: true, ManualCommand: BuildDefenderCommand(param, [item])));
            }
        }

        return missing;
    }

    private static ExclusionPlan PlanLinux(ObservedExclusions observed)
    {
        var (changes, toFix, errors) = (new List<ExclusionChange>(), new List<(string Key, int Value)>(), new List<string>());
        foreach (var (key, val, min) in new (string, int?, int)[] { ("fs.inotify.max_user_watches", observed.MaxUserWatches, MinInotifyWatches), ("fs.inotify.max_user_instances", observed.MaxUserInstances, MinInotifyInstances) })
        {
            if (val is null)
            {
                changes.Add(RecordError(errors, $"inotify ({key})", observed.InotifyError ?? $"could not read {key}", "inotify", key));
            }
            else if (val.Value >= min)
            {
                changes.Add(new("inotify", key, ChangeKind.Aligned, string.Create(CultureInfo.InvariantCulture, $"{val.Value} (>= {min})")));
            }
            else
            {
                toFix.Add((key, min));
                changes.Add(new("inotify", key, ChangeKind.WouldChange, string.Create(CultureInfo.InvariantCulture, $"{val.Value} (want >= {min})"), RequiresElevation: true, ManualCommand: BuildInotifyCommand([(key, min)]), TargetValue: min.ToString(CultureInfo.InvariantCulture)));
            }
        }

        return new(ExclusionPlatform.Linux, false, observed.IsAdmin, changes, toFix.Count > 0 ? [BuildInotifyCommand(toFix)] : [], [], errors);
    }

    private static ExclusionChange RecordError(List<string> errors, string prefix, string detail, string category, string subject)
    {
        errors.Add($"{prefix}: {detail}");
        return new(category, subject, ChangeKind.Error, detail);
    }

    private static string Join(char sep, string a, string b)
    {
        var (left, right) = (a.Replace(sep == '\\' ? '/' : '\\', sep).TrimEnd(sep), b.Replace(sep == '\\' ? '/' : '\\', sep).Trim(sep));
        return left.Length == 0 ? right : right.Length == 0 ? left : $"{left}{sep}{right}";
    }

    private static string Normalize(string path, ExclusionPlatform platform)
    {
        var sep = platform == ExclusionPlatform.Windows ? '\\' : '/';
        var replaced = path.Trim().Replace(sep == '\\' ? '/' : '\\', sep);
        if (platform == ExclusionPlatform.Windows && replaced.Length == 3 && replaced[1] == ':' && replaced[2] == '\\')
        {
            return replaced;
        }

        var trimmed = replaced.TrimEnd(sep);
        return trimmed.Length == 0 && replaced.StartsWith(sep, StringComparison.Ordinal) ? sep.ToString() : trimmed;
    }

    private static List<string> ReadStrings(JsonElement root, string name) =>
        !root.TryGetProperty(name, out var p) ? []
        : p.ValueKind == JsonValueKind.String ? (p.GetString() is { Length: > 0 } s ? [s] : [])
        : p.ValueKind == JsonValueKind.Array ? [.. p.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(s => s.Length > 0)]
        : [];
}

/// <summary>Reconciles OS churn exclusions through <see cref="IChurnExclusionPort"/> (read-only unless <c>apply</c> is set).</summary>
public sealed class ChurnExclusionReconciler(IChurnExclusionPort port)
{
    private readonly IChurnExclusionPort _port = port ?? throw new ArgumentNullException(nameof(port));

    /// <summary>Plans and optionally applies exclusions.</summary>
    public async Task<ExclusionPlan> RunAsync(ExclusionTarget target, bool apply, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var desired = ChurnExclusions.Desired(target);
        var plan = ChurnExclusions.Plan(desired, await _port.ObserveAsync(desired, cancellationToken).ConfigureAwait(false));
        if (!apply)
        {
            return plan;
        }

        var (updated, errors) = (new List<ExclusionChange>(plan.Changes.Count), new List<string>(plan.Errors));
        foreach (var change in plan.Changes)
        {
            if (change.Kind != ChangeKind.WouldChange)
            {
                updated.Add(change);
            }
            else if (change.Category == "gatekeeper" || (change.RequiresElevation && !plan.IsAdmin))
            {
                updated.Add(change with { Kind = ChangeKind.Refused });
            }
            else
            {
                var err = await _port.ApplyAsync(change, cancellationToken).ConfigureAwait(false);
                updated.Add(change with { Kind = err is null ? ChangeKind.Changed : ChangeKind.Error, Detail = err ?? $"applied {change.Category}" });
                if (err is not null)
                {
                    errors.Add($"{change.Subject}: {err}");
                }
            }
        }

        var elevatedLeft = updated.Any(c => c.RequiresElevation && c.Kind is ChangeKind.WouldChange or ChangeKind.Refused);
        return plan with { Applied = true, Changes = updated, ElevatedCommands = elevatedLeft ? plan.ElevatedCommands : [], Errors = errors };
    }
}
