using System.Globalization;
using System.Text.Json;
using Rig.Core.Reconciliation;
using Rig.Core.Roots;

namespace Rig.Core.Devenv;

/// <summary>
/// Pure desired-state builder, output parsers, and planner for <c>rig devenv exclusions</c>. Performs no I/O.
/// </summary>
public static class ChurnExclusionPlanner
{
    /// <summary>Minimum recommended Linux <c>fs.inotify.max_user_watches</c>.</summary>
    public const int DefaultMinInotifyWatches = 524_288;

    /// <summary>Minimum recommended Linux <c>fs.inotify.max_user_instances</c>.</summary>
    public const int DefaultMinInotifyInstances = 1_024;

    /// <summary>The Spotlight marker file that prevents macOS from indexing a churn directory.</summary>
    public const string SpotlightMarkerFile = ".metadata_never_index";

    /// <summary>The GNOME Tracker3 marker file that prevents recursive indexing of a directory.</summary>
    public const string TrackerIgnoreFile = ".trackerignore";

    /// <summary>The sysctl drop-in file for persistent Linux inotify limits.</summary>
    public const string InotifySysctlPath = "/etc/sysctl.d/99-rig-inotify.conf";

    /// <summary>The optional Windows compiler and build-tool process exclusions.</summary>
    public static readonly IReadOnlyList<string> WindowsToolProcesses =
    [
        "dotnet.exe",
        "msbuild.exe",
        "VBCSCompiler.exe",
        "node.exe",
        "git.exe",
        "uv.exe",
    ];

    /// <summary>Builds the desired exclusion specification for <paramref name="target"/>.</summary>
    public static DesiredExclusions Desired(ExclusionTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var roots = target.Platform switch
        {
            ExclusionPlatform.MacOs => MacRoots(target),
            ExclusionPlatform.Windows => WindowsRoots(target),
            _ => LinuxRoots(target),
        };

        var processes = target.Platform == ExclusionPlatform.Windows && target.IncludeProcesses
            ? WindowsToolProcesses
            : [];

        return new DesiredExclusions(
            target.Platform,
            DeduplicatePaths(roots, target.Platform),
            processes,
            DefaultMinInotifyWatches,
            DefaultMinInotifyInstances,
            CheckGatekeeper: target.Platform == ExclusionPlatform.MacOs);
    }

    /// <summary>Compares <paramref name="desired"/> with <paramref name="observed"/> and returns a pure plan.</summary>
    public static ExclusionPlan Plan(DesiredExclusions desired, ObservedExclusions observed)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(observed);
        return desired.Platform switch
        {
            ExclusionPlatform.MacOs => PlanMacOs(desired, observed),
            ExclusionPlatform.Windows => PlanWindows(desired, observed),
            _ => PlanLinux(desired, observed),
        };
    }

    /// <summary>Parses <c>tmutil isexcluded &lt;path&gt;</c> output: true for <c>[Excluded]</c>, false for <c>[Included]</c>, else null.</summary>
    public static bool? ParseTmutilIsExcluded(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.StartsWith("[Excluded]", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (line.StartsWith("[Included]", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return null;
    }

    /// <summary>Parses <c>spctl developer-mode status</c> output: true when enabled, false when disabled, else null.</summary>
    public static bool? ParseSpctlDeveloperMode(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var trimmed = output.Trim();
        if (trimmed.Contains("disabled", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (trimmed.Contains("enabled", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return null;
    }

    /// <summary>Parses JSON emitted by PowerShell <c>Get-MpPreference</c> into a <see cref="DefenderObservation"/>.</summary>
    public static DefenderObservation ParseMpPreferenceJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new DefenderObservation(false, [], [], "Get-MpPreference produced empty output.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new DefenderObservation(false, [], [], "Get-MpPreference did not return a JSON object.");
            }

            var paths = ReadStringOrArray(document.RootElement, "ExclusionPath");
            var processes = ReadStringOrArray(document.RootElement, "ExclusionProcess");
            return new DefenderObservation(true, paths, processes);
        }
        catch (JsonException ex)
        {
            return new DefenderObservation(false, [], [], $"Could not parse Get-MpPreference JSON: {ex.Message}");
        }
    }

    /// <summary>Parses <c>/etc/updatedb.conf</c> into <c>PRUNEPATHS</c> and <c>PRUNENAMES</c> lists.</summary>
    public static (IReadOnlyList<string> PrunePaths, IReadOnlyList<string> PruneNames) ParseUpdatedbConf(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return ([], []);
        }

        IReadOnlyList<string> prunePaths = [];
        IReadOnlyList<string> pruneNames = [];
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#', StringComparison.Ordinal))
            {
                continue;
            }

            if (TryReadShellAssignment(line, "PRUNEPATHS", out var pathsValue))
            {
                prunePaths = pathsValue.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            }
            else if (TryReadShellAssignment(line, "PRUNENAMES", out var namesValue))
            {
                pruneNames = namesValue.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            }
        }

        return (prunePaths, pruneNames);
    }

    /// <summary>Parses KDE <c>~/.config/baloofilerc</c> excluded folders and checks whether indexing is enabled.</summary>
    public static (bool IndexingEnabled, IReadOnlyList<string> ExcludedFolders) ParseBalooConfig(string? content, string home)
    {
        ArgumentNullException.ThrowIfNull(home);
        if (string.IsNullOrWhiteSpace(content))
        {
            return (true, []);
        }

        var section = string.Empty;
        var indexingEnabled = true;
        var excluded = new List<string>();
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#', StringComparison.Ordinal) || line.StartsWith(';', StringComparison.Ordinal))
            {
                continue;
            }

            if (line.StartsWith('[', StringComparison.Ordinal) && line.EndsWith(']', StringComparison.Ordinal))
            {
                section = line[1..^1].Trim();
                continue;
            }

            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                continue;
            }

            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            if (section.Equals("Basic Settings", StringComparison.OrdinalIgnoreCase)
                && key.Equals("Indexing-Enabled", StringComparison.OrdinalIgnoreCase)
                && bool.TryParse(value, out var enabled))
            {
                indexingEnabled = enabled;
            }
            else if (section.Equals("General", StringComparison.OrdinalIgnoreCase)
                && (key.Equals("exclude folders[$e]", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("exclude folders", StringComparison.OrdinalIgnoreCase)))
            {
                excluded = [.. value
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(entry => ExpandHomeToken(entry, home))
                    .Where(entry => entry.Length > 0)];
            }
        }

        return (indexingEnabled, excluded);
    }

    /// <summary>Determines whether Baloo is active from <c>balooctl status</c> output and its config flag.</summary>
    public static bool IsBalooActive(string? statusOutput, bool indexingEnabled)
    {
        if (!indexingEnabled || string.IsNullOrWhiteSpace(statusOutput))
        {
            return false;
        }

        return !statusOutput.Contains("disabled", StringComparison.OrdinalIgnoreCase)
            && statusOutput.Contains("running", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Parses a GSettings string array such as <c>['&amp;DOCUMENTS', '$HOME']</c> or <c>@as []</c>.</summary>
    public static IReadOnlyList<string> ParseGSettingsStringArray(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        var open = output.IndexOf('[', StringComparison.Ordinal);
        var close = output.LastIndexOf(']', StringComparison.Ordinal);
        if (open < 0 || close <= open)
        {
            return [];
        }

        var inner = output[(open + 1)..close].Trim();
        if (inner.Length == 0)
        {
            return [];
        }

        var items = new List<string>();
        var index = 0;
        while (index < inner.Length)
        {
            while (index < inner.Length && (char.IsWhiteSpace(inner[index]) || inner[index] == ','))
            {
                index++;
            }

            if (index >= inner.Length)
            {
                break;
            }

            var quote = inner[index];
            if (quote is '\'' or '"')
            {
                index++;
                var start = index;
                while (index < inner.Length && inner[index] != quote)
                {
                    if (inner[index] == '\\' && index + 1 < inner.Length)
                    {
                        index += 2;
                        continue;
                    }

                    index++;
                }

                items.Add(inner[start..index]);
                if (index < inner.Length)
                {
                    index++;
                }
            }
            else
            {
                var start = index;
                while (index < inner.Length && inner[index] != ',')
                {
                    index++;
                }

                items.Add(inner[start..index].Trim());
            }
        }

        return items;
    }

    /// <summary>Resolves a Tracker3 directory token (<c>$HOME</c>, <c>~</c>, or absolute path) to a concrete path, or null for XDG placeholders like <c>&amp;MUSIC</c>.</summary>
    public static string? ResolveTrackerDirectory(string token, string home)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(home);
        var trimmed = token.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('&', StringComparison.Ordinal))
        {
            return null;
        }

        return ExpandHomeToken(trimmed, home);
    }

    /// <summary>Formats a PowerShell single-quoted literal, doubling any embedded single quotes.</summary>
    public static string PowerShellLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";
    }

    /// <summary>Builds a PowerShell <c>Add-MpPreference -ExclusionPath ...</c> command for <paramref name="paths"/>.</summary>
    public static string BuildDefenderPathCommand(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return $"Add-MpPreference -ExclusionPath {string.Join(", ", paths.Select(PowerShellLiteral))}";
    }

    /// <summary>Builds a PowerShell <c>Add-MpPreference -ExclusionProcess ...</c> command for <paramref name="processes"/>.</summary>
    public static string BuildDefenderProcessCommand(IReadOnlyList<string> processes)
    {
        ArgumentNullException.ThrowIfNull(processes);
        return $"Add-MpPreference -ExclusionProcess {string.Join(", ", processes.Select(PowerShellLiteral))}";
    }

    /// <summary>Builds the shell command to persist and reload Linux inotify sysctl values.</summary>
    public static string BuildLinuxInotifyCommand(IReadOnlyList<(string Key, int Value)> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var payload = string.Join(@"\n", settings.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Key} = {s.Value}"))) + @"\n";
        return $"printf '{payload}' | sudo tee {InotifySysctlPath} && sudo sysctl --system";
    }

    /// <summary>True when <paramref name="candidate"/> equals <paramref name="excluded"/> or lies inside it.</summary>
    public static bool IsPathCovered(string candidate, string excluded, ExclusionPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(excluded);
        var comparison = platform == ExclusionPlatform.Linux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var normCandidate = NormalizePathForCompare(candidate, platform);
        var normExcluded = NormalizePathForCompare(excluded, platform);
        if (normCandidate.Length == 0 || normExcluded.Length == 0)
        {
            return false;
        }

        if (normCandidate.Equals(normExcluded, comparison))
        {
            return true;
        }

        var sep = platform == ExclusionPlatform.Windows ? '\\' : '/';
        var prefix = normExcluded.EndsWith(sep, StringComparison.Ordinal) ? normExcluded : normExcluded + sep;
        return normCandidate.StartsWith(prefix, comparison);
    }

    private static ExclusionPlan PlanMacOs(DesiredExclusions desired, ObservedExclusions observed)
    {
        var changes = new List<ExclusionChange>();
        var hints = new List<string>();
        var errors = new List<string>();
        var byPath = (observed.MacRoots ?? []).ToDictionary(
            r => NormalizePathForCompare(r.Path, ExclusionPlatform.MacOs),
            StringComparer.OrdinalIgnoreCase);

        foreach (var root in desired.ChurnRoots)
        {
            var key = NormalizePathForCompare(root, ExclusionPlatform.MacOs);
            var obs = byPath.GetValueOrDefault(key) ?? new MacRootObservation(root, Exists: false, HasSpotlightMarker: false, TimeMachineExcluded: null);
            if (!obs.Exists)
            {
                changes.Add(new ExclusionChange(ExclusionCategory.Spotlight, root, ChangeKind.Aligned, "directory not present; skipped"));
                changes.Add(new ExclusionChange(ExclusionCategory.TimeMachine, root, ChangeKind.Aligned, "directory not present; skipped"));
                continue;
            }

            changes.Add(obs.HasSpotlightMarker
                ? new ExclusionChange(ExclusionCategory.Spotlight, root, ChangeKind.Aligned, "spotlight marker present")
                : new ExclusionChange(
                    ExclusionCategory.Spotlight,
                    root,
                    ChangeKind.WouldChange,
                    $"create {SpotlightMarkerFile}",
                    ExclusionActionKind.CreateSpotlightMarker));

            if (obs.TimeMachineExcluded is true)
            {
                changes.Add(new ExclusionChange(ExclusionCategory.TimeMachine, root, ChangeKind.Aligned, "excluded from Time Machine"));
            }
            else if (obs.TimeMachineExcluded is false)
            {
                changes.Add(new ExclusionChange(
                    ExclusionCategory.TimeMachine,
                    root,
                    ChangeKind.WouldChange,
                    $"run tmutil addexclusion {root}",
                    ExclusionActionKind.AddTimeMachineExclusion,
                    ManualCommand: $"tmutil addexclusion '{root.Replace("'", "'\\''", StringComparison.Ordinal)}'"));
            }
            else
            {
                var detail = string.IsNullOrWhiteSpace(obs.TimeMachineError) ? "tmutil isexcluded could not determine status" : obs.TimeMachineError;
                changes.Add(new ExclusionChange(ExclusionCategory.TimeMachine, root, ChangeKind.Error, detail));
                errors.Add($"Time Machine ({root}): {detail}");
            }
        }

        if (desired.CheckGatekeeper)
        {
            var gk = observed.Gatekeeper ?? new GatekeeperObservation(null, "spctl developer-mode status unavailable");
            if (gk.Enabled is true)
            {
                changes.Add(new ExclusionChange(ExclusionCategory.Gatekeeper, "developer-mode", ChangeKind.Aligned, "Developer Tools enabled"));
            }
            else if (gk.Enabled is false)
            {
                const string cmd = "spctl developer-mode enable-terminal";
                changes.Add(new ExclusionChange(
                    ExclusionCategory.Gatekeeper,
                    "developer-mode",
                    ChangeKind.WouldChange,
                    "Developer Tools disabled; local build binaries incur Gatekeeper scans",
                    ExclusionActionKind.ManualOnly,
                    ManualCommand: cmd));
                hints.Add("Run `spctl developer-mode enable-terminal` and enable your terminal in System Settings > Privacy & Security > Developer Tools.");
            }
            else
            {
                changes.Add(new ExclusionChange(
                    ExclusionCategory.Gatekeeper,
                    "developer-mode",
                    ChangeKind.Refused,
                    $"could not verify Gatekeeper developer-mode ({gk.Detail})",
                    ExclusionActionKind.ManualOnly,
                    ManualCommand: "spctl developer-mode enable-terminal"));
                hints.Add("Verify Gatekeeper Developer Tools manually in System Settings > Privacy & Security > Developer Tools (`spctl developer-mode enable-terminal`).");
            }
        }

        return new ExclusionPlan(ExclusionPlatform.MacOs, observed.IsAdmin, changes, [], hints, errors);
    }

    private static ExclusionPlan PlanWindows(DesiredExclusions desired, ObservedExclusions observed)
    {
        var changes = new List<ExclusionChange>();
        var elevatedCommands = new List<string>();
        var hints = new List<string>();
        var errors = new List<string>();

        var defender = observed.Defender ?? new DefenderObservation(false, [], [], "Windows Defender preferences were not observed.");
        if (!defender.Available)
        {
            var err = string.IsNullOrWhiteSpace(defender.Error) ? "Could not query Windows Defender preferences." : defender.Error;
            changes.Add(new ExclusionChange(ExclusionCategory.DefenderPath, "defender", ChangeKind.Error, err));
            errors.Add(err);
            return new ExclusionPlan(ExclusionPlatform.Windows, observed.IsAdmin, changes, elevatedCommands, hints, errors);
        }

        var missingPaths = new List<string>();
        foreach (var root in desired.ChurnRoots)
        {
            var covered = defender.ExclusionPaths.Any(existing => IsPathCovered(root, existing, ExclusionPlatform.Windows));
            if (covered)
            {
                changes.Add(new ExclusionChange(ExclusionCategory.DefenderPath, root, ChangeKind.Aligned, "excluded in Windows Defender"));
            }
            else
            {
                missingPaths.Add(root);
                var cmd = BuildDefenderPathCommand([root]);
                var detail = observed.IsAdmin
                    ? "add Defender folder exclusion"
                    : "missing Defender folder exclusion (requires Administrator)";
                changes.Add(new ExclusionChange(
                    ExclusionCategory.DefenderPath,
                    root,
                    ChangeKind.WouldChange,
                    detail,
                    ExclusionActionKind.AddDefenderPath,
                    RequiresElevation: true,
                    ManualCommand: cmd));
            }
        }

        var missingProcesses = new List<string>();
        foreach (var process in desired.WindowsProcesses)
        {
            var covered = defender.ExclusionProcesses.Any(existing => existing.Equals(process, StringComparison.OrdinalIgnoreCase));
            if (covered)
            {
                changes.Add(new ExclusionChange(ExclusionCategory.DefenderProcess, process, ChangeKind.Aligned, "excluded in Windows Defender"));
            }
            else
            {
                missingProcesses.Add(process);
                var cmd = BuildDefenderProcessCommand([process]);
                var detail = observed.IsAdmin
                    ? "add Defender process exclusion"
                    : "missing Defender process exclusion (requires Administrator)";
                changes.Add(new ExclusionChange(
                    ExclusionCategory.DefenderProcess,
                    process,
                    ChangeKind.WouldChange,
                    detail,
                    ExclusionActionKind.AddDefenderProcess,
                    RequiresElevation: true,
                    ManualCommand: cmd));
            }
        }

        if (missingPaths.Count > 0)
        {
            elevatedCommands.Add(BuildDefenderPathCommand(missingPaths));
        }

        if (missingProcesses.Count > 0)
        {
            elevatedCommands.Add(BuildDefenderProcessCommand(missingProcesses));
        }

        if (desired.WindowsProcesses.Count == 0)
        {
            hints.Add("Pass `--processes` to also audit/configure optional Defender process exclusions (dotnet.exe, msbuild.exe, VBCSCompiler.exe, node.exe, git.exe, uv.exe).");
        }

        return new ExclusionPlan(ExclusionPlatform.Windows, observed.IsAdmin, changes, elevatedCommands, hints, errors);
    }

    private static ExclusionPlan PlanLinux(DesiredExclusions desired, ObservedExclusions observed)
    {
        var changes = new List<ExclusionChange>();
        var elevatedCommands = new List<string>();
        var hints = new List<string>();
        var errors = new List<string>();

        var linux = observed.Linux ?? new LinuxObservation(
            null,
            null,
            "Linux exclusion state was not observed.",
            [],
            new PlocateObservation(false, "/etc/updatedb.conf", [], []),
            new BalooObservation(false, null, []),
            new Tracker3Observation(false, [], [], [], []));

        var inotifyToFix = new List<(string Key, int Value)>();
        PlanInotifyLimit("fs.inotify.max_user_watches", linux.MaxUserWatches, desired.MinInotifyWatches, linux.InotifyError, changes, inotifyToFix, errors);
        PlanInotifyLimit("fs.inotify.max_user_instances", linux.MaxUserInstances, desired.MinInotifyInstances, linux.InotifyError, changes, inotifyToFix, errors);
        if (inotifyToFix.Count > 0)
        {
            elevatedCommands.Add(BuildLinuxInotifyCommand(inotifyToFix));
        }

        var existingSet = new HashSet<string>(
            linux.ExistingRoots.Select(r => NormalizePathForCompare(r, ExclusionPlatform.Linux)),
            StringComparer.Ordinal);
        var activeRoots = desired.ChurnRoots
            .Where(r => existingSet.Contains(NormalizePathForCompare(r, ExclusionPlatform.Linux)))
            .ToList();

        PlanPlocate(linux.Plocate, activeRoots, changes, elevatedCommands, errors);
        PlanBaloo(linux.Baloo, activeRoots, changes, errors);
        PlanTracker3(linux.Tracker3, activeRoots, changes, errors);

        return new ExclusionPlan(ExclusionPlatform.Linux, observed.IsAdmin, changes, elevatedCommands, hints, errors);
    }

    private static void PlanInotifyLimit(
        string key,
        int? observedValue,
        int minimum,
        string? readError,
        List<ExclusionChange> changes,
        List<(string Key, int Value)> inotifyToFix,
        List<string> errors)
    {
        if (observedValue is null)
        {
            var detail = string.IsNullOrWhiteSpace(readError) ? $"could not read {key}" : readError;
            changes.Add(new ExclusionChange(ExclusionCategory.Inotify, key, ChangeKind.Error, detail));
            errors.Add($"inotify ({key}): {detail}");
            return;
        }

        if (observedValue.Value >= minimum)
        {
            changes.Add(new ExclusionChange(
                ExclusionCategory.Inotify,
                key,
                ChangeKind.Aligned,
                string.Create(CultureInfo.InvariantCulture, $"{observedValue.Value} (>= {minimum})")));
            return;
        }

        inotifyToFix.Add((key, minimum));
        changes.Add(new ExclusionChange(
            ExclusionCategory.Inotify,
            key,
            ChangeKind.WouldChange,
            string.Create(CultureInfo.InvariantCulture, $"{observedValue.Value} (want >= {minimum})"),
            ExclusionActionKind.ConfigureInotify,
            RequiresElevation: true,
            ManualCommand: BuildLinuxInotifyCommand([(key, minimum)]),
            TargetValue: minimum.ToString(CultureInfo.InvariantCulture)));
    }

    private static void PlanPlocate(
        PlocateObservation plocate,
        List<string> activeRoots,
        List<ExclusionChange> changes,
        List<string> elevatedCommands,
        List<string> errors)
    {
        if (!string.IsNullOrWhiteSpace(plocate.Error))
        {
            changes.Add(new ExclusionChange(ExclusionCategory.Plocate, plocate.ConfigPath, ChangeKind.Error, plocate.Error));
            errors.Add($"plocate: {plocate.Error}");
            return;
        }

        if (!plocate.Active)
        {
            changes.Add(new ExclusionChange(ExclusionCategory.Plocate, plocate.ConfigPath, ChangeKind.Aligned, "plocate/updatedb not active"));
            return;
        }

        var missing = new List<string>();
        foreach (var root in activeRoots)
        {
            var coveredByPath = plocate.PrunePaths.Any(p => IsPathCovered(root, p, ExclusionPlatform.Linux));
            var coveredByName = HasPrunedSegment(root, plocate.PruneNames);
            if (coveredByPath || coveredByName)
            {
                changes.Add(new ExclusionChange(ExclusionCategory.Plocate, root, ChangeKind.Aligned, "pruned in updatedb.conf"));
            }
            else
            {
                missing.Add(root);
                changes.Add(new ExclusionChange(
                    ExclusionCategory.Plocate,
                    root,
                    ChangeKind.WouldChange,
                    $"missing from PRUNEPATHS in {plocate.ConfigPath}",
                    ExclusionActionKind.ManualOnly,
                    RequiresElevation: true,
                    ManualCommand: $"Add {root} to PRUNEPATHS in {plocate.ConfigPath} and run `sudo updatedb`"));
            }
        }

        if (activeRoots.Count == 0)
        {
            changes.Add(new ExclusionChange(ExclusionCategory.Plocate, plocate.ConfigPath, ChangeKind.Aligned, "no existing churn roots to prune"));
        }

        if (missing.Count > 0)
        {
            var joined = string.Join(' ', plocate.PrunePaths.Concat(missing).Distinct(StringComparer.Ordinal));
            elevatedCommands.Add($"# Update PRUNEPATHS in {plocate.ConfigPath} to include: {string.Join(' ', missing)}\n# PRUNEPATHS=\"{joined}\"\nsudo updatedb");
        }
    }

    private static void PlanBaloo(
        BalooObservation baloo,
        List<string> activeRoots,
        List<ExclusionChange> changes,
        List<string> errors)
    {
        if (!string.IsNullOrWhiteSpace(baloo.Error))
        {
            changes.Add(new ExclusionChange(ExclusionCategory.Baloo, "baloo", ChangeKind.Error, baloo.Error));
            errors.Add($"baloo: {baloo.Error}");
            return;
        }

        if (!baloo.Active)
        {
            changes.Add(new ExclusionChange(ExclusionCategory.Baloo, "baloo", ChangeKind.Aligned, "baloo not active"));
            return;
        }

        if (activeRoots.Count == 0)
        {
            changes.Add(new ExclusionChange(ExclusionCategory.Baloo, "baloo", ChangeKind.Aligned, "no existing churn roots to exclude"));
            return;
        }

        var tool = baloo.Command ?? "balooctl6";
        foreach (var root in activeRoots)
        {
            var covered = baloo.ExcludedFolders.Any(f => IsPathCovered(root, f, ExclusionPlatform.Linux));
            changes.Add(covered
                ? new ExclusionChange(ExclusionCategory.Baloo, root, ChangeKind.Aligned, "excluded in baloo")
                : new ExclusionChange(
                    ExclusionCategory.Baloo,
                    root,
                    ChangeKind.WouldChange,
                    $"add to baloo exclude folders via {tool}",
                    ExclusionActionKind.AddBalooExclusion,
                    ManualCommand: $"{tool} config add excludeFolders '{root.Replace("'", "'\\''", StringComparison.Ordinal)}'"));
        }
    }

    private static void PlanTracker3(
        Tracker3Observation tracker,
        List<string> activeRoots,
        List<ExclusionChange> changes,
        List<string> errors)
    {
        if (!string.IsNullOrWhiteSpace(tracker.Error))
        {
            changes.Add(new ExclusionChange(ExclusionCategory.Tracker3, "tracker3", ChangeKind.Error, tracker.Error));
            errors.Add($"tracker3: {tracker.Error}");
            return;
        }

        if (!tracker.Active)
        {
            changes.Add(new ExclusionChange(ExclusionCategory.Tracker3, "tracker3", ChangeKind.Aligned, "tracker3 not active"));
            return;
        }

        var indexedRoots = activeRoots
            .Where(root => tracker.IndexedDirectories.Any(dir => IsPathCovered(root, dir, ExclusionPlatform.Linux)))
            .ToList();

        if (indexedRoots.Count == 0)
        {
            changes.Add(new ExclusionChange(ExclusionCategory.Tracker3, "tracker3", ChangeKind.Aligned, "tracker3 does not index churn roots"));
            return;
        }

        var markerSet = new HashSet<string>(
            tracker.RootsWithMarker.Select(r => NormalizePathForCompare(r, ExclusionPlatform.Linux)),
            StringComparer.Ordinal);
        var supportsTrackerIgnore = tracker.IgnoredMarkerFiles.Count == 0
            || tracker.IgnoredMarkerFiles.Any(m => m.Equals(TrackerIgnoreFile, StringComparison.Ordinal));

        foreach (var root in indexedRoots)
        {
            var ignoredByName = HasPrunedSegment(root, tracker.IgnoredDirectoryNames);
            var ignoredByMarker = markerSet.Contains(NormalizePathForCompare(root, ExclusionPlatform.Linux));
            var hiddenUnderIndexed = IsHiddenUnderAny(root, tracker.IndexedDirectories);
            if (ignoredByName || ignoredByMarker || hiddenUnderIndexed)
            {
                var detail = hiddenUnderIndexed && !ignoredByName && !ignoredByMarker
                    ? "hidden directory skipped by tracker3"
                    : "excluded from tracker3";
                changes.Add(new ExclusionChange(ExclusionCategory.Tracker3, root, ChangeKind.Aligned, detail));
            }
            else if (supportsTrackerIgnore)
            {
                changes.Add(new ExclusionChange(
                    ExclusionCategory.Tracker3,
                    root,
                    ChangeKind.WouldChange,
                    $"create {TrackerIgnoreFile}",
                    ExclusionActionKind.CreateTrackerIgnore));
            }
            else
            {
                changes.Add(new ExclusionChange(
                    ExclusionCategory.Tracker3,
                    root,
                    ChangeKind.WouldChange,
                    "indexed by tracker3 and .trackerignore is not enabled in ignored-directories-with-content",
                    ExclusionActionKind.ManualOnly,
                    ManualCommand: "gsettings set org.freedesktop.Tracker3.Miner.Files ignored-directories-with-content \"['.trackerignore', '.git', '.nomedia']\""));
            }
        }
    }

    private static IReadOnlyList<string> MacRoots(ExclusionTarget target)
    {
        var appData = AppData.Resolve(target.LocalAppData, target.XdgDataHome, target.Home, macOs: true);
        return
        [
            target.CodeRoot,
            JoinFor(target.Platform, target.Home, "orca"),
            JoinFor(target.Platform, target.Home, ".nuget"),
            JoinFor(target.Platform, target.Home, ".cache"),
            JoinFor(target.Platform, target.Home, "Library", "pnpm"),
            JoinFor(target.Platform, target.Home, ".npm"),
            JoinFor(target.Platform, target.Home, ".gradle"),
            JoinFor(target.Platform, target.Home, ".dotnet"),
            JoinFor(target.Platform, appData, "runtime"),
        ];
    }

    private static IReadOnlyList<string> WindowsRoots(ExclusionTarget target)
    {
        var localAppData = !string.IsNullOrWhiteSpace(target.LocalAppData)
            ? target.LocalAppData
            : JoinFor(target.Platform, target.Home, "AppData", "Local");
        var rigAppData = JoinFor(target.Platform, localAppData, AppData.Name);
        return
        [
            target.CodeRoot,
            JoinFor(target.Platform, target.Home, "orca", "workspaces"),
            JoinFor(target.Platform, target.Home, ".nuget"),
            JoinFor(target.Platform, localAppData, "pnpm"),
            JoinFor(target.Platform, localAppData, "uv"),
            JoinFor(target.Platform, rigAppData, "runtime"),
        ];
    }

    private static IReadOnlyList<string> LinuxRoots(ExclusionTarget target)
    {
        var cacheHome = !string.IsNullOrWhiteSpace(target.XdgCacheHome)
            ? target.XdgCacheHome
            : JoinFor(target.Platform, target.Home, ".cache");
        var dataHome = !string.IsNullOrWhiteSpace(target.XdgDataHome)
            ? target.XdgDataHome
            : JoinFor(target.Platform, target.Home, ".local", "share");
        var appData = AppData.Resolve(target.LocalAppData, target.XdgDataHome, target.Home, macOs: false);
        return
        [
            target.CodeRoot,
            JoinFor(target.Platform, target.Home, "orca"),
            JoinFor(target.Platform, target.Home, ".nuget"),
            cacheHome,
            JoinFor(target.Platform, dataHome, "pnpm"),
            JoinFor(target.Platform, target.Home, ".npm"),
            JoinFor(target.Platform, target.Home, ".gradle"),
            JoinFor(target.Platform, target.Home, ".dotnet"),
            JoinFor(target.Platform, appData, "runtime"),
        ];
    }

    private static string JoinFor(ExclusionPlatform platform, params string[] parts)
    {
        var sep = platform == ExclusionPlatform.Windows ? '\\' : '/';
        var result = string.Empty;
        foreach (var part in parts)
        {
            if (string.IsNullOrEmpty(part))
            {
                continue;
            }

            var normalized = platform == ExclusionPlatform.Windows
                ? part.Replace('/', '\\')
                : part.Replace('\\', '/');
            if (result.Length == 0)
            {
                result = normalized.TrimEnd(sep);
                if (result.Length == 0 && normalized.StartsWith(sep, StringComparison.Ordinal))
                {
                    result = sep.ToString();
                }
            }
            else
            {
                var trimmed = normalized.Trim(sep);
                if (trimmed.Length > 0)
                {
                    result = result.EndsWith(sep, StringComparison.Ordinal) ? result + trimmed : result + sep + trimmed;
                }
            }
        }

        return result;
    }

    private static List<string> DeduplicatePaths(IReadOnlyList<string> paths, ExclusionPlatform platform)
    {
        var comparer = platform == ExclusionPlatform.Linux ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var seen = new HashSet<string>(comparer);
        var unique = new List<string>(paths.Count);
        foreach (var path in paths)
        {
            var normalized = NormalizePathForCompare(path, platform);
            if (normalized.Length > 0 && seen.Add(normalized))
            {
                unique.Add(path);
            }
        }

        return unique;
    }

    private static string NormalizePathForCompare(string path, ExclusionPlatform platform)
    {
        var sep = platform == ExclusionPlatform.Windows ? '\\' : '/';
        var replaced = platform == ExclusionPlatform.Windows
            ? path.Trim().Replace('/', '\\')
            : path.Trim().Replace('\\', '/');
        if (replaced.Length == 0)
        {
            return string.Empty;
        }

        if (platform == ExclusionPlatform.Windows && replaced.Length == 3 && replaced[1] == ':' && replaced[2] == '\\')
        {
            return replaced;
        }

        var trimmed = replaced.TrimEnd(sep);
        return trimmed.Length == 0 && replaced.StartsWith(sep, StringComparison.Ordinal) ? sep.ToString() : trimmed;
    }

    private static bool HasPrunedSegment(string path, IReadOnlyList<string> pruneNames)
    {
        if (pruneNames.Count == 0)
        {
            return false;
        }

        var names = new HashSet<string>(pruneNames, StringComparer.Ordinal);
        return path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(names.Contains);
    }

    // Tracker3 skips hidden directories (components starting with '.') beneath an indexed root.
    private static bool IsHiddenUnderAny(string root, IReadOnlyList<string> indexedDirectories)
    {
        var normRoot = NormalizePathForCompare(root, ExclusionPlatform.Linux);
        foreach (var indexed in indexedDirectories)
        {
            var normIndexed = NormalizePathForCompare(indexed, ExclusionPlatform.Linux);
            if (!IsPathCovered(normRoot, normIndexed, ExclusionPlatform.Linux) || normRoot.Equals(normIndexed, StringComparison.Ordinal))
            {
                continue;
            }

            var relative = normRoot[normIndexed.Length..].TrimStart('/');
            if (relative.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment.StartsWith('.', StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadShellAssignment(string line, string key, out string value)
    {
        value = string.Empty;
        if (!line.StartsWith(key, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = line[key.Length..].TrimStart();
        if (!rest.StartsWith('=', StringComparison.Ordinal))
        {
            return false;
        }

        var raw = rest[1..].Trim();
        if (raw.Length >= 2 && ((raw.StartsWith('"', StringComparison.Ordinal) && raw.EndsWith('"', StringComparison.Ordinal))
            || (raw.StartsWith('\'', StringComparison.Ordinal) && raw.EndsWith('\'', StringComparison.Ordinal))))
        {
            raw = raw[1..^1];
        }

        value = raw;
        return true;
    }

    private static string ExpandHomeToken(string path, string home)
    {
        var trimmed = path.Trim();
        var cleanHome = home.TrimEnd('/');
        if (trimmed == "$HOME" || trimmed == "~")
        {
            return cleanHome;
        }

        if (trimmed.StartsWith("$HOME/", StringComparison.Ordinal))
        {
            return $"{cleanHome}/{trimmed["$HOME/".Length..]}";
        }

        if (trimmed.StartsWith("~/", StringComparison.Ordinal))
        {
            return $"{cleanHome}/{trimmed[2..]}";
        }

        return trimmed;
    }

    private static List<string> ReadStringOrArray(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var prop))
        {
            return [];
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            var single = prop.GetString();
            return string.IsNullOrWhiteSpace(single) ? [] : [single];
        }

        if (prop.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>();
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text)
                {
                    list.Add(text);
                }
            }

            return list;
        }

        return [];
    }
}
