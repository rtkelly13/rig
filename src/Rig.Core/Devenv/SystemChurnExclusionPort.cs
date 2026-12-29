using System.Globalization;
using Rig.Core.Processes;

namespace Rig.Core.Devenv;

/// <summary>Real OS adapter for <see cref="IChurnExclusionPort"/> backed by <see cref="IProc"/>.</summary>
public sealed class SystemChurnExclusionPort(IProc proc, Func<string, string?> find, Func<bool>? isPrivileged = null, string procSysRoot = "/proc/sys", string sysctlFilePath = ChurnExclusions.InotifySysctlPath) : IChurnExclusionPort
{
    private const string MpQuery = "$p = Get-MpPreference; [pscustomobject]@{ ExclusionPath = @($p.ExclusionPath); ExclusionProcess = @($p.ExclusionProcess) } | ConvertTo-Json -Compress";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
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
            _ => Task.FromResult(ObserveLinux()),
        };
    }

    /// <inheritdoc />
    public Task<string?> ApplyAsync(ExclusionChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change.Category switch
        {
            "spotlight" => Task.FromResult(CreateMarker(change.Subject)),
            "time-machine" => RunAsync(["tmutil", "addexclusion", change.Subject], cancellationToken),
            "defender-path" => RunAsync([PowerShell(), "-NoProfile", "-NonInteractive", "-Command", ChurnExclusions.BuildDefenderCommand("ExclusionPath", [change.Subject])], cancellationToken),
            "defender-process" => RunAsync([PowerShell(), "-NoProfile", "-NonInteractive", "-Command", ChurnExclusions.BuildDefenderCommand("ExclusionProcess", [change.Subject])], cancellationToken),
            "inotify" => ApplyInotifyAsync(change, cancellationToken),
            _ => Task.FromResult<string?>($"unsupported exclusion category: {change.Category}"),
        };
    }

    private async Task<ObservedExclusions> ObserveMacOsAsync(DesiredExclusions desired, CancellationToken ct)
    {
        var roots = new List<MacRootState>(desired.ChurnRoots.Count);
        foreach (var root in desired.ChurnRoots)
        {
            if (!Directory.Exists(root))
            {
                roots.Add(new(root, false, false, null));
                continue;
            }

            var tm = await _proc.RunAsync(new ProcRequest(["tmutil", "isexcluded", root]) { Timeout = Timeout }, ct).ConfigureAwait(false);
            var excluded = tm.Ok ? ChurnExclusions.ParseTmutil(tm.Out) : null;
            var err = !tm.Ok ? First(tm.Err, tm.Out, $"tmutil exited {tm.Code}") : excluded is null ? $"unrecognised tmutil output: {tm.Out.Trim()}" : null;
            roots.Add(new(root, true, File.Exists(Path.Join(root, ChurnExclusions.SpotlightMarker)), excluded, err));
        }

        var spctl = await _proc.RunAsync(new ProcRequest(["spctl", "developer-mode", "status"]) { Timeout = Timeout }, ct).ConfigureAwait(false);
        var text = First(spctl.Out, spctl.Err, $"spctl exited {spctl.Code}");
        return new(ExclusionPlatform.MacOs, _isPrivileged(), MacRoots: roots, GatekeeperEnabled: ChurnExclusions.ParseSpctl(text), GatekeeperDetail: text);
    }

    private async Task<ObservedExclusions> ObserveWindowsAsync(CancellationToken ct)
    {
        var ran = await _proc.RunAsync(new ProcRequest([PowerShell(), "-NoProfile", "-NonInteractive", "-Command", MpQuery]) { Timeout = Timeout }, ct).ConfigureAwait(false);
        if (!ran.Ok)
        {
            return new(ExclusionPlatform.Windows, _isPrivileged(), DefenderError: First(ran.Err, ran.Out, $"Get-MpPreference exited {ran.Code}"));
        }

        var (paths, procs, err) = ChurnExclusions.ParseMpPreferenceJson(ran.Out);
        return new(ExclusionPlatform.Windows, _isPrivileged(), DefenderPaths: paths, DefenderProcesses: procs, DefenderError: err);
    }

    private ObservedExclusions ObserveLinux()
    {
        var (w, wErr) = ReadSysctl(Path.Join(procSysRoot, "fs", "inotify", "max_user_watches"));
        var (i, iErr) = ReadSysctl(Path.Join(procSysRoot, "fs", "inotify", "max_user_instances"));
        return new(ExclusionPlatform.Linux, _isPrivileged(), MaxUserWatches: w, MaxUserInstances: i, InotifyError: wErr ?? iErr);
    }

    private async Task<string?> ApplyInotifyAsync(ExclusionChange change, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(change.TargetValue))
        {
            return "missing target sysctl value";
        }

        try
        {
            if (Path.GetDirectoryName(sysctlFilePath) is { Length: > 0 } dir)
            {
                _ = Directory.CreateDirectory(dir);
            }

            var lines = File.Exists(sysctlFilePath) ? (await File.ReadAllTextAsync(sysctlFilePath, ct).ConfigureAwait(false)).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList() : [];
            var entry = $"{change.Subject} = {change.TargetValue}";
            var idx = lines.FindIndex(l => l.TrimStart().StartsWith($"{change.Subject} ", StringComparison.Ordinal) || l.TrimStart().StartsWith($"{change.Subject}=", StringComparison.Ordinal));
            if (idx >= 0) { lines[idx] = entry; } else { lines.Add(entry); }
            await File.WriteAllTextAsync(sysctlFilePath, string.Join('\n', lines) + "\n", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }

        return await RunAsync(["sysctl", "--system"], ct).ConfigureAwait(false);
    }

    private async Task<string?> RunAsync(string[] argv, CancellationToken ct)
    {
        var ran = await _proc.RunAsync(new ProcRequest(argv) { Timeout = Timeout }, ct).ConfigureAwait(false);
        return ran.Ok ? null : First(ran.Err, ran.Out, $"{argv[0]} exited {ran.Code}");
    }

    private static string? CreateMarker(string directory)
    {
        try
        {
            var path = Path.Join(directory, ChurnExclusions.SpotlightMarker);
            if (!File.Exists(path)) { File.WriteAllText(path, string.Empty); }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private string PowerShell() => _find("powershell") is not null ? "powershell" : _find("pwsh") is not null ? "pwsh" : "powershell";

    private static (int? Value, string? Error) ReadSysctl(string path) =>
        !File.Exists(path) ? (null, $"{path} not found")
        : int.TryParse(File.ReadAllText(path).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? (n, null)
        : (null, $"unparseable sysctl value in {path}");

    private static string First(params string?[] values) => values.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? string.Empty;
}
