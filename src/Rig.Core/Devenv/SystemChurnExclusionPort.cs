using System.Globalization;
using Rig.Core.Processes;

namespace Rig.Core.Devenv;

/// <summary>
/// Real OS adapter for <see cref="IChurnExclusionPort"/>, delegating every external command to <see cref="IProc"/>.
/// Path roots (<paramref name="procSysRoot"/>, <paramref name="updatedbConfPath"/>, <paramref name="sysctlFilePath"/>)
/// and privilege checks are injectable so every platform path is testable deterministically.
/// </summary>
public sealed class SystemChurnExclusionPort(
    IProc proc,
    Func<string, string?> find,
    Func<bool>? isPrivileged = null,
    string? home = null,
    string? xdgConfigHome = null,
    string procSysRoot = "/proc/sys",
    string updatedbConfPath = "/etc/updatedb.conf",
    string sysctlFilePath = ChurnExclusionPlanner.InotifySysctlPath) : IChurnExclusionPort
{
    private const string MpPreferenceQuery =
        "$p = Get-MpPreference; [pscustomobject]@{ ExclusionPath = @($p.ExclusionPath); ExclusionProcess = @($p.ExclusionProcess) } | ConvertTo-Json -Compress";

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);

    private readonly IProc _proc = proc ?? throw new ArgumentNullException(nameof(proc));
    private readonly Func<string, string?> _find = find ?? throw new ArgumentNullException(nameof(find));
    private readonly Func<bool> _isPrivileged = isPrivileged ?? (() => Environment.IsPrivilegedProcess);

    /// <inheritdoc />
    public Task<ObservedExclusions> ObserveAsync(DesiredExclusions desired, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(desired);
        return desired.Platform switch
        {
            ExclusionPlatform.MacOs => ObserveMacOsAsync(desired, cancellationToken),
            ExclusionPlatform.Windows => ObserveWindowsAsync(cancellationToken),
            _ => ObserveLinuxAsync(desired, cancellationToken),
        };
    }

    /// <inheritdoc />
    public Task<ApplyOutcome> ApplyAsync(ExclusionChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change.Action switch
        {
            ExclusionActionKind.CreateSpotlightMarker => Task.FromResult(CreateMarkerFile(change.Subject, ChurnExclusionPlanner.SpotlightMarkerFile)),
            ExclusionActionKind.AddTimeMachineExclusion => RunCommandApplyAsync(["tmutil", "addexclusion", change.Subject], "added Time Machine exclusion", cancellationToken),
            ExclusionActionKind.AddDefenderPath => RunPowerShellApplyAsync(ChurnExclusionPlanner.BuildDefenderPathCommand([change.Subject]), "added Defender folder exclusion", cancellationToken),
            ExclusionActionKind.AddDefenderProcess => RunPowerShellApplyAsync(ChurnExclusionPlanner.BuildDefenderProcessCommand([change.Subject]), "added Defender process exclusion", cancellationToken),
            ExclusionActionKind.ConfigureInotify => ApplyInotifyAsync(change, cancellationToken),
            ExclusionActionKind.AddBalooExclusion => ApplyBalooAsync(change.Subject, cancellationToken),
            ExclusionActionKind.CreateTrackerIgnore => Task.FromResult(CreateMarkerFile(change.Subject, ChurnExclusionPlanner.TrackerIgnoreFile)),
            _ => Task.FromResult(new ApplyOutcome(false, $"unsupported apply action: {change.Action}")),
        };
    }

    private async Task<ObservedExclusions> ObserveMacOsAsync(DesiredExclusions desired, CancellationToken cancellationToken)
    {
        var roots = new List<MacRootObservation>(desired.ChurnRoots.Count);
        foreach (var root in desired.ChurnRoots)
        {
            if (!Directory.Exists(root))
            {
                roots.Add(new MacRootObservation(root, Exists: false, HasSpotlightMarker: false, TimeMachineExcluded: null));
                continue;
            }

            var hasMarker = File.Exists(Path.Join(root, ChurnExclusionPlanner.SpotlightMarkerFile));
            var tm = await _proc.RunAsync(new ProcRequest(["tmutil", "isexcluded", root]) { Timeout = CommandTimeout }, cancellationToken).ConfigureAwait(false);
            if (!tm.Ok)
            {
                var err = FirstNonEmpty(tm.Err, tm.Out, $"tmutil isexcluded exited {tm.Code}");
                roots.Add(new MacRootObservation(root, Exists: true, hasMarker, TimeMachineExcluded: null, TimeMachineError: err));
            }
            else
            {
                var excluded = ChurnExclusionPlanner.ParseTmutilIsExcluded(tm.Out);
                var err = excluded is null ? $"unrecognised tmutil output: {tm.Out.Trim()}" : null;
                roots.Add(new MacRootObservation(root, Exists: true, hasMarker, excluded, err));
            }
        }

        var spctl = await _proc.RunAsync(new ProcRequest(["spctl", "developer-mode", "status"]) { Timeout = CommandTimeout }, cancellationToken).ConfigureAwait(false);
        var spctlText = FirstNonEmpty(spctl.Out, spctl.Err, $"spctl exited {spctl.Code}");
        var gkEnabled = ChurnExclusionPlanner.ParseSpctlDeveloperMode(spctlText);
        var gatekeeper = new GatekeeperObservation(gkEnabled, spctlText);

        return new ObservedExclusions(ExclusionPlatform.MacOs, _isPrivileged(), MacRoots: roots, Gatekeeper: gatekeeper);
    }

    private async Task<ObservedExclusions> ObserveWindowsAsync(CancellationToken cancellationToken)
    {
        var isAdmin = _isPrivileged();
        var shell = PowerShellExecutable();
        var ran = await _proc.RunAsync(
            new ProcRequest([shell, "-NoProfile", "-NonInteractive", "-Command", MpPreferenceQuery]) { Timeout = CommandTimeout },
            cancellationToken).ConfigureAwait(false);
        var defender = ran.Ok
            ? ChurnExclusionPlanner.ParseMpPreferenceJson(ran.Out)
            : new DefenderObservation(false, [], [], FirstNonEmpty(ran.Err, ran.Out, $"Get-MpPreference exited {ran.Code}"));

        return new ObservedExclusions(ExclusionPlatform.Windows, isAdmin, Defender: defender);
    }

    private async Task<ObservedExclusions> ObserveLinuxAsync(DesiredExclusions desired, CancellationToken cancellationToken)
    {
        var (watches, watchesErr) = ReadSysctlInt(Path.Join(procSysRoot, "fs", "inotify", "max_user_watches"));
        var (instances, instancesErr) = ReadSysctlInt(Path.Join(procSysRoot, "fs", "inotify", "max_user_instances"));
        var inotifyError = watchesErr ?? instancesErr;

        var existingRoots = desired.ChurnRoots.Where(Directory.Exists).ToList();
        var plocate = ObservePlocate();
        var effectiveHome = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var baloo = await ObserveBalooAsync(effectiveHome, cancellationToken).ConfigureAwait(false);
        var tracker = await ObserveTracker3Async(effectiveHome, existingRoots, cancellationToken).ConfigureAwait(false);

        var linux = new LinuxObservation(watches, instances, inotifyError, existingRoots, plocate, baloo, tracker);
        return new ObservedExclusions(ExclusionPlatform.Linux, _isPrivileged(), Linux: linux);
    }

    private PlocateObservation ObservePlocate()
    {
        var active = _find("plocate") is not null || _find("updatedb") is not null;
        if (!active)
        {
            return new PlocateObservation(false, updatedbConfPath, [], []);
        }

        if (!File.Exists(updatedbConfPath))
        {
            return new PlocateObservation(true, updatedbConfPath, [], []);
        }

        try
        {
            var text = File.ReadAllText(updatedbConfPath);
            var (paths, names) = ChurnExclusionPlanner.ParseUpdatedbConf(text);
            return new PlocateObservation(true, updatedbConfPath, paths, names);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PlocateObservation(true, updatedbConfPath, [], [], ex.Message);
        }
    }

    private async Task<BalooObservation> ObserveBalooAsync(string effectiveHome, CancellationToken cancellationToken)
    {
        var command = _find("balooctl6") is not null ? "balooctl6"
            : _find("balooctl") is not null ? "balooctl"
            : null;
        if (command is null)
        {
            return new BalooObservation(false, null, []);
        }

        var configDir = !string.IsNullOrWhiteSpace(xdgConfigHome) ? xdgConfigHome : Path.Join(effectiveHome, ".config");
        var rcPath = Path.Join(configDir, "baloofilerc");
        string? rcText = null;
        if (File.Exists(rcPath))
        {
            try
            {
                rcText = await File.ReadAllTextAsync(rcPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new BalooObservation(true, command, [], ex.Message);
            }
        }

        var (indexingEnabled, excluded) = ChurnExclusionPlanner.ParseBalooConfig(rcText, effectiveHome);
        var status = await _proc.RunAsync(new ProcRequest([command, "status"]) { Timeout = CommandTimeout }, cancellationToken).ConfigureAwait(false);
        var active = status.Ok && ChurnExclusionPlanner.IsBalooActive(status.Out, indexingEnabled);
        return new BalooObservation(active, command, excluded);
    }

    private async Task<Tracker3Observation> ObserveTracker3Async(
        string effectiveHome,
        IReadOnlyList<string> existingRoots,
        CancellationToken cancellationToken)
    {
        var installed = _find("tracker3") is not null || _find("localsearch") is not null;
        if (!installed || _find("gsettings") is null)
        {
            return new Tracker3Observation(false, [], [], [], []);
        }

        const string schema = "org.freedesktop.Tracker3.Miner.Files";
        var recursive = await _proc.RunAsync(
            new ProcRequest(["gsettings", "get", schema, "index-recursive-directories"]) { Timeout = CommandTimeout },
            cancellationToken).ConfigureAwait(false);
        if (!recursive.Ok)
        {
            return new Tracker3Observation(false, [], [], [], []);
        }

        var rawDirs = ChurnExclusionPlanner.ParseGSettingsStringArray(recursive.Out);
        var resolvedDirs = rawDirs
            .Select(token => ChurnExclusionPlanner.ResolveTrackerDirectory(token, effectiveHome))
            .Where(path => path is not null)
            .Cast<string>()
            .ToList();

        var ignoredDirsRan = await _proc.RunAsync(
            new ProcRequest(["gsettings", "get", schema, "ignored-directories"]) { Timeout = CommandTimeout },
            cancellationToken).ConfigureAwait(false);
        var ignoredDirs = ignoredDirsRan.Ok ? ChurnExclusionPlanner.ParseGSettingsStringArray(ignoredDirsRan.Out) : [];

        var ignoredMarkersRan = await _proc.RunAsync(
            new ProcRequest(["gsettings", "get", schema, "ignored-directories-with-content"]) { Timeout = CommandTimeout },
            cancellationToken).ConfigureAwait(false);
        var ignoredMarkers = ignoredMarkersRan.Ok ? ChurnExclusionPlanner.ParseGSettingsStringArray(ignoredMarkersRan.Out) : [];

        var markerCandidates = ignoredMarkers.Count > 0 ? ignoredMarkers : [ChurnExclusionPlanner.TrackerIgnoreFile];
        var rootsWithMarker = existingRoots
            .Where(root => markerCandidates.Any(marker => File.Exists(Path.Join(root, marker))))
            .ToList();

        return new Tracker3Observation(true, resolvedDirs, ignoredDirs, ignoredMarkers, rootsWithMarker);
    }

    private async Task<ApplyOutcome> ApplyInotifyAsync(ExclusionChange change, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(change.TargetValue))
        {
            return new ApplyOutcome(false, "missing target sysctl value");
        }

        try
        {
            var dir = Path.GetDirectoryName(sysctlFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                _ = Directory.CreateDirectory(dir);
            }

            var existingLines = File.Exists(sysctlFilePath)
                ? (await File.ReadAllTextAsync(sysctlFilePath, cancellationToken).ConfigureAwait(false))
                    .ReplaceLineEndings("\n")
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .ToList()
                : [];
            var entry = $"{change.Subject} = {change.TargetValue}";
            var prefix = $"{change.Subject} ";
            var eqPrefix = $"{change.Subject}=";
            var replaced = false;
            for (var i = 0; i < existingLines.Count; i++)
            {
                var trimmed = existingLines[i].TrimStart();
                if (trimmed.StartsWith(prefix, StringComparison.Ordinal) || trimmed.StartsWith(eqPrefix, StringComparison.Ordinal))
                {
                    existingLines[i] = entry;
                    replaced = true;
                }
            }

            if (!replaced)
            {
                existingLines.Add(entry);
            }

            await File.WriteAllTextAsync(sysctlFilePath, string.Join('\n', existingLines) + "\n", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ApplyOutcome(false, ex.Message);
        }

        return await RunCommandApplyAsync(["sysctl", "--system"], $"configured {change.Subject} = {change.TargetValue}", cancellationToken).ConfigureAwait(false);
    }

    private async Task<ApplyOutcome> ApplyBalooAsync(string root, CancellationToken cancellationToken)
    {
        var command = _find("balooctl6") is not null ? "balooctl6" : "balooctl";
        return await RunCommandApplyAsync([command, "config", "add", "excludeFolders", root], $"excluded in {command}", cancellationToken).ConfigureAwait(false);
    }

    private async Task<ApplyOutcome> RunPowerShellApplyAsync(string script, string successDetail, CancellationToken cancellationToken) =>
        await RunCommandApplyAsync([PowerShellExecutable(), "-NoProfile", "-NonInteractive", "-Command", script], successDetail, cancellationToken).ConfigureAwait(false);

    private async Task<ApplyOutcome> RunCommandApplyAsync(string[] argv, string successDetail, CancellationToken cancellationToken)
    {
        var ran = await _proc.RunAsync(new ProcRequest(argv) { Timeout = CommandTimeout }, cancellationToken).ConfigureAwait(false);
        return ran.Ok
            ? new ApplyOutcome(true, successDetail)
            : new ApplyOutcome(false, FirstNonEmpty(ran.Err, ran.Out, $"{argv[0]} exited {ran.Code}"));
    }

    private static ApplyOutcome CreateMarkerFile(string directory, string markerName)
    {
        try
        {
            var markerPath = Path.Join(directory, markerName);
            if (!File.Exists(markerPath))
            {
                File.WriteAllText(markerPath, string.Empty);
            }

            return new ApplyOutcome(true, $"created {markerName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ApplyOutcome(false, ex.Message);
        }
    }

    private string PowerShellExecutable() => _find("powershell") is not null ? "powershell" : _find("pwsh") is not null ? "pwsh" : "powershell";

    private static (int? Value, string? Error) ReadSysctlInt(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return (null, $"{path} not found");
            }

            var raw = File.ReadAllText(path).Trim();
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? (parsed, null)
                : (null, $"unparseable sysctl value in {path}: '{raw}'");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
    }

    private static string FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? string.Empty;
}
