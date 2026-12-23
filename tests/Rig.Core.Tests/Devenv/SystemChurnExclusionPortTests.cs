using Rig.Core.Devenv;
using Rig.Core.Reconciliation;
using Rig.Core.Tests.Fakes;

namespace Rig.Core.Tests.Devenv;

/// <summary>
/// Adapter tests for <see cref="SystemChurnExclusionPort"/> across macOS, Windows, and Linux using <see cref="FakeProc"/>
/// and temp folders so every platform path runs on Linux CI without touching the real host.
/// </summary>
public sealed class SystemChurnExclusionPortTests : IDisposable
{
    private readonly TempDir _root = new();
    private readonly FakeProc _proc = new();

    public void Dispose() => _root.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MacOs_observe_and_apply_cover_spotlight_timemachine_and_gatekeeper()
    {
        var code = _root.Folder("code");
        var orca = _root.Folder("orca");
        var missing = Path.Join(_root.Path, "missing");
        await File.WriteAllTextAsync(Path.Join(code, ChurnExclusionPlanner.SpotlightMarkerFile), string.Empty, Token);

        _ = _proc
            .Answer(new(0, $"[Excluded]    {code}\n", string.Empty), "tmutil", "isexcluded", code)
            .Answer(new(0, $"[Included]    {orca}\n", string.Empty), "tmutil", "isexcluded", orca)
            .Answer(new(0, "developer mode: enabled\n", string.Empty), "spctl", "developer-mode", "status")
            .Answer(new(0, string.Empty, string.Empty), "tmutil", "addexclusion", orca);

        var port = new SystemChurnExclusionPort(_proc, _ => null, isPrivileged: () => false);
        var desired = new DesiredExclusions(ExclusionPlatform.MacOs, [code, orca, missing], [], 0, 0, true);

        var observed = await port.ObserveAsync(desired, Token);

        Assert.Equal(ExclusionPlatform.MacOs, observed.Platform);
        Assert.Equal(3, observed.MacRoots!.Count);
        Assert.True(observed.MacRoots[0].HasSpotlightMarker);
        Assert.True(observed.MacRoots[0].TimeMachineExcluded);
        Assert.False(observed.MacRoots[1].HasSpotlightMarker);
        Assert.False(observed.MacRoots[1].TimeMachineExcluded);
        Assert.False(observed.MacRoots[2].Exists);
        Assert.True(observed.Gatekeeper!.Enabled);

        var spotOutcome = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.Spotlight, orca, ChangeKind.WouldChange, "create", ExclusionActionKind.CreateSpotlightMarker),
            Token);
        var tmOutcome = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.TimeMachine, orca, ChangeKind.WouldChange, "tm", ExclusionActionKind.AddTimeMachineExclusion),
            Token);

        Assert.True(spotOutcome.Succeeded);
        Assert.True(File.Exists(Path.Join(orca, ChurnExclusionPlanner.SpotlightMarkerFile)));
        Assert.True(tmOutcome.Succeeded);
        Assert.Contains(_proc.Requests, r => r.Argv.SequenceEqual(["tmutil", "addexclusion", orca]));
    }

    [Fact]
    public async Task MacOs_observe_records_tmutil_errors_and_unrecognised_output()
    {
        var failDir = _root.Folder("fail");
        var oddDir = _root.Folder("odd");
        _ = _proc
            .Answer(new(1, string.Empty, "tmutil boom"), "tmutil", "isexcluded", failDir)
            .Answer(new(0, "weird output", string.Empty), "tmutil", "isexcluded", oddDir)
            .Answer(new(1, string.Empty, "spctl missing"), "spctl", "developer-mode", "status");

        var port = new SystemChurnExclusionPort(_proc, _ => null, isPrivileged: () => false);
        var observed = await port.ObserveAsync(new DesiredExclusions(ExclusionPlatform.MacOs, [failDir, oddDir], [], 0, 0, true), Token);

        Assert.Null(observed.MacRoots![0].TimeMachineExcluded);
        Assert.Equal("tmutil boom", observed.MacRoots[0].TimeMachineError);
        Assert.Null(observed.MacRoots[1].TimeMachineExcluded);
        Assert.Contains("unrecognised tmutil output", observed.MacRoots[1].TimeMachineError, StringComparison.Ordinal);
        Assert.Null(observed.Gatekeeper!.Enabled);
    }

    [Fact]
    public async Task Windows_observe_and_apply_use_powershell_mp_preference()
    {
        _ = _proc
            .Answer(new(0, """{"ExclusionPath":["C:\\code"],"ExclusionProcess":["dotnet.exe"]}""", string.Empty), "powershell", "-NoProfile")
            .Answer(new(0, string.Empty, string.Empty), "powershell", "-NoProfile", "-NonInteractive", "-Command", "Add-MpPreference -ExclusionPath 'C:\\orca'");

        var port = new SystemChurnExclusionPort(_proc, p => p == "powershell" ? "/bin/powershell" : null, isPrivileged: () => true);
        var observed = await port.ObserveAsync(new DesiredExclusions(ExclusionPlatform.Windows, [@"C:\code"], ["dotnet.exe"], 0, 0, false), Token);

        Assert.True(observed.IsAdmin);
        Assert.True(observed.Defender!.Available);
        Assert.Equal([@"C:\code"], observed.Defender.ExclusionPaths);
        Assert.Equal(["dotnet.exe"], observed.Defender.ExclusionProcesses);

        var pathOutcome = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.DefenderPath, @"C:\orca", ChangeKind.WouldChange, "add", ExclusionActionKind.AddDefenderPath, true),
            Token);
        var procOutcome = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.DefenderProcess, "msbuild.exe", ChangeKind.WouldChange, "add", ExclusionActionKind.AddDefenderProcess, true),
            Token);

        Assert.True(pathOutcome.Succeeded);
        Assert.True(procOutcome.Succeeded);
        Assert.Contains(_proc.Requests, r => r.Argv[^1] == "Add-MpPreference -ExclusionProcess 'msbuild.exe'");
    }

    [Fact]
    public async Task Windows_observe_reports_powershell_failure_and_supports_pwsh_fallback()
    {
        _ = _proc.Answer(new(1, string.Empty, "Get-MpPreference failed"), "pwsh", "-NoProfile");
        var port = new SystemChurnExclusionPort(_proc, p => p == "pwsh" ? "/bin/pwsh" : null, isPrivileged: () => false);

        var observed = await port.ObserveAsync(new DesiredExclusions(ExclusionPlatform.Windows, [@"C:\code"], [], 0, 0, false), Token);

        Assert.False(observed.Defender!.Available);
        Assert.Equal("Get-MpPreference failed", observed.Defender.Error);
    }

    [Fact]
    public async Task Linux_observe_and_apply_cover_inotify_plocate_baloo_and_tracker3()
    {
        var procSys = _root.Folder("proc_sys");
        var inotifyDir = Path.Join(procSys, "fs", "inotify");
        Directory.CreateDirectory(inotifyDir);
        await File.WriteAllTextAsync(Path.Join(inotifyDir, "max_user_watches"), "65536\n", Token);
        await File.WriteAllTextAsync(Path.Join(inotifyDir, "max_user_instances"), "1024\n", Token);

        var home = _root.Folder("home");
        var code = Path.Join(home, "code");
        var orca = Path.Join(home, "orca");
        Directory.CreateDirectory(code);
        Directory.CreateDirectory(orca);
        await File.WriteAllTextAsync(Path.Join(code, ChurnExclusionPlanner.TrackerIgnoreFile), string.Empty, Token);

        var updatedb = Path.Join(_root.Path, "updatedb.conf");
        await File.WriteAllTextAsync(updatedb, $"PRUNEPATHS=\"/tmp {code}\"\nPRUNENAMES=\".git\"\n", Token);

        var xdgConfig = Path.Join(home, ".config");
        Directory.CreateDirectory(xdgConfig);
        await File.WriteAllTextAsync(Path.Join(xdgConfig, "baloofilerc"), "[General]\nexclude folders[$e]=$HOME/code\n", Token);

        var sysctlFile = Path.Join(_root.Path, "sysctl.d", "99-rig-inotify.conf");

        _ = _proc
            .Answer(new(0, "Baloo File Indexer is running\n", string.Empty), "balooctl6", "status")
            .Answer(new(0, string.Empty, string.Empty), "balooctl6", "config", "add", "excludeFolders", orca)
            .Answer(new(0, "['$HOME', '&DOCUMENTS']\n", string.Empty), "gsettings", "get", "org.freedesktop.Tracker3.Miner.Files", "index-recursive-directories")
            .Answer(new(0, "['.cache']\n", string.Empty), "gsettings", "get", "org.freedesktop.Tracker3.Miner.Files", "ignored-directories")
            .Answer(new(0, "['.trackerignore', '.nomedia']\n", string.Empty), "gsettings", "get", "org.freedesktop.Tracker3.Miner.Files", "ignored-directories-with-content")
            .Answer(new(0, string.Empty, string.Empty), "sysctl", "--system");

        var tools = new HashSet<string>(["plocate", "balooctl6", "tracker3", "gsettings"], StringComparer.Ordinal);
        var port = new SystemChurnExclusionPort(
            _proc,
            name => tools.Contains(name) ? $"/usr/bin/{name}" : null,
            isPrivileged: () => true,
            home: home,
            xdgConfigHome: xdgConfig,
            procSysRoot: procSys,
            updatedbConfPath: updatedb,
            sysctlFilePath: sysctlFile);

        var desired = new DesiredExclusions(ExclusionPlatform.Linux, [code, orca], [], 524_288, 1_024, false);
        var observed = await port.ObserveAsync(desired, Token);

        Assert.Equal(65536, observed.Linux!.MaxUserWatches);
        Assert.Equal(1024, observed.Linux.MaxUserInstances);
        Assert.True(observed.Linux.Plocate.Active);
        Assert.Contains(code, observed.Linux.Plocate.PrunePaths);
        Assert.True(observed.Linux.Baloo.Active);
        Assert.Equal([code], observed.Linux.Baloo.ExcludedFolders);
        Assert.True(observed.Linux.Tracker3.Active);
        Assert.Equal([home], observed.Linux.Tracker3.IndexedDirectories);
        Assert.Equal([code], observed.Linux.Tracker3.RootsWithMarker);

        // Apply inotify (twice to verify upsert behavior), baloo, tracker3, and unsupported action.
        var inotify1 = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.Inotify, "fs.inotify.max_user_watches", ChangeKind.WouldChange, "low", ExclusionActionKind.ConfigureInotify, true, TargetValue: "524288"),
            Token);
        var inotify2 = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.Inotify, "fs.inotify.max_user_watches", ChangeKind.WouldChange, "low", ExclusionActionKind.ConfigureInotify, true, TargetValue: "524288"),
            Token);
        var balooApply = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.Baloo, orca, ChangeKind.WouldChange, "add", ExclusionActionKind.AddBalooExclusion),
            Token);
        var trackerApply = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.Tracker3, orca, ChangeKind.WouldChange, "add", ExclusionActionKind.CreateTrackerIgnore),
            Token);
        var unsupported = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.Gatekeeper, "x", ChangeKind.WouldChange, "x", ExclusionActionKind.ManualOnly),
            Token);
        var missingTarget = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.Inotify, "fs.inotify.max_user_watches", ChangeKind.WouldChange, "x", ExclusionActionKind.ConfigureInotify),
            Token);

        Assert.True(inotify1.Succeeded);
        Assert.True(inotify2.Succeeded);
        Assert.Equal("fs.inotify.max_user_watches = 524288\n", await File.ReadAllTextAsync(sysctlFile, Token));
        Assert.True(balooApply.Succeeded);
        Assert.True(trackerApply.Succeeded);
        Assert.True(File.Exists(Path.Join(orca, ChurnExclusionPlanner.TrackerIgnoreFile)));
        Assert.False(unsupported.Succeeded);
        Assert.False(missingTarget.Succeeded);
    }

    [Fact]
    public async Task Linux_observe_handles_missing_sysctl_and_inactive_indexers()
    {
        var procSys = _root.Folder("bad_proc");
        var inotifyDir = Path.Join(procSys, "fs", "inotify");
        Directory.CreateDirectory(inotifyDir);
        await File.WriteAllTextAsync(Path.Join(inotifyDir, "max_user_watches"), "not-a-number\n", Token);

        var port = new SystemChurnExclusionPort(
            _proc,
            _ => null,
            isPrivileged: () => false,
            home: _root.Path,
            procSysRoot: procSys,
            updatedbConfPath: Path.Join(_root.Path, "nope.conf"));

        var observed = await port.ObserveAsync(new DesiredExclusions(ExclusionPlatform.Linux, [], [], 524_288, 1_024, false), Token);

        Assert.Null(observed.Linux!.MaxUserWatches);
        Assert.Null(observed.Linux.MaxUserInstances);
        Assert.Contains("unparseable", observed.Linux.InotifyError, StringComparison.Ordinal);
        Assert.False(observed.Linux.Plocate.Active);
        Assert.False(observed.Linux.Baloo.Active);
        Assert.False(observed.Linux.Tracker3.Active);
    }

    [Fact]
    public async Task Linux_observe_handles_missing_updatedb_conf_legacy_balooctl_and_failing_gsettings_and_apply_failures()
    {
        var procSys = _root.Folder("proc_ok");
        var inotifyDir = Path.Join(procSys, "fs", "inotify");
        Directory.CreateDirectory(inotifyDir);
        await File.WriteAllTextAsync(Path.Join(inotifyDir, "max_user_watches"), "524288\n", Token);
        await File.WriteAllTextAsync(Path.Join(inotifyDir, "max_user_instances"), "1024\n", Token);

        var home = _root.Folder("home2");
        var tools = new HashSet<string>(["updatedb", "balooctl", "localsearch", "gsettings"], StringComparer.Ordinal);
        _ = _proc
            .Answer(new(0, "Baloo is currently disabled\n", string.Empty), "balooctl", "status")
            .Answer(new(1, string.Empty, "no schema"), "gsettings", "get", "org.freedesktop.Tracker3.Miner.Files", "index-recursive-directories")
            .Answer(new(1, string.Empty, "baloo err"), "balooctl", "config", "add", "excludeFolders", "/nope");

        var port = new SystemChurnExclusionPort(
            _proc,
            name => tools.Contains(name) ? $"/usr/bin/{name}" : null,
            isPrivileged: () => false,
            home: home,
            procSysRoot: procSys,
            updatedbConfPath: Path.Join(_root.Path, "does-not-exist.conf"),
            sysctlFilePath: Path.Join(_root.Path, "blocked-dir"));

        var observed = await port.ObserveAsync(new DesiredExclusions(ExclusionPlatform.Linux, [], [], 524_288, 1_024, false), Token);

        Assert.True(observed.Linux!.Plocate.Active);
        Assert.Empty(observed.Linux.Plocate.PrunePaths);
        Assert.False(observed.Linux.Baloo.Active);
        Assert.Equal("balooctl", observed.Linux.Baloo.Command);
        Assert.False(observed.Linux.Tracker3.Active);

        // Apply error paths: missing parent directory for marker, failing command, and IO error writing sysctl over a directory.
        Directory.CreateDirectory(Path.Join(_root.Path, "blocked-dir"));
        var markerFail = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.Spotlight, Path.Join(_root.Path, "no-such-dir"), ChangeKind.WouldChange, "create", ExclusionActionKind.CreateSpotlightMarker),
            Token);
        var balooFail = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.Baloo, "/nope", ChangeKind.WouldChange, "add", ExclusionActionKind.AddBalooExclusion),
            Token);
        var sysctlFail = await port.ApplyAsync(
            new ExclusionChange(ExclusionCategory.Inotify, "fs.inotify.max_user_watches", ChangeKind.WouldChange, "low", ExclusionActionKind.ConfigureInotify, true, TargetValue: "524288"),
            Token);

        Assert.False(markerFail.Succeeded);
        Assert.False(balooFail.Succeeded);
        Assert.False(sysctlFail.Succeeded);
    }
}
