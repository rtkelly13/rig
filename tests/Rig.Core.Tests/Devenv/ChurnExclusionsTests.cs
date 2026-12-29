using Rig.Core.Devenv;
using Rig.Core.Reconciliation;
using Rig.Core.Tests.Fakes;

namespace Rig.Core.Tests.Devenv;

/// <summary>Table-driven tests for <see cref="ChurnExclusions"/>, <see cref="ChurnExclusionReconciler"/>, and <see cref="SystemChurnExclusionPort"/>.</summary>
public sealed class ChurnExclusionsTests : IDisposable
{
    private readonly TempDir _root = new();
    private readonly FakeProc _proc = new();

    public void Dispose() => _root.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Desired_macos_lists_all_nine_churn_roots()
    {
        var desired = ChurnExclusions.Desired(new ExclusionTarget(ExclusionPlatform.MacOs, "/Users/dev", "/Users/dev/code"));
        Assert.Equal(
            ["/Users/dev/code", "/Users/dev/orca", "/Users/dev/.nuget", "/Users/dev/.cache", "/Users/dev/Library/pnpm", "/Users/dev/.npm", "/Users/dev/.gradle", "/Users/dev/.dotnet", "/Users/dev/Library/Application Support/rig/runtime"],
            desired.ChurnRoots);
        Assert.Empty(desired.WindowsProcesses);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 6)]
    public void Desired_windows_lists_defender_roots_and_optional_processes(bool includeProcesses, int processCount)
    {
        var desired = ChurnExclusions.Desired(new ExclusionTarget(ExclusionPlatform.Windows, @"C:\Users\dev", @"C:\code", @"C:\Users\dev\AppData\Local", IncludeProcesses: includeProcesses));
        Assert.Equal([@"C:\code", @"C:\Users\dev\orca\workspaces", @"C:\Users\dev\.nuget", @"C:\Users\dev\AppData\Local\pnpm", @"C:\Users\dev\AppData\Local\uv", @"C:\Users\dev\AppData\Local\rig\runtime"], desired.ChurnRoots);
        Assert.Equal(processCount, desired.WindowsProcesses.Count);
        Assert.Equal(5, ChurnExclusions.Desired(new ExclusionTarget(ExclusionPlatform.Windows, @"C:\Users\dev", @"C:\Users\dev\.nuget")).ChurnRoots.Count);
    }

    [Theory]
    [InlineData("[Excluded]    /Users/dev/code\n", true)]
    [InlineData("[Included]    /Users/dev/code\n", false)]
    [InlineData("unexpected", null)]
    [InlineData("", null)]
    public void ParseTmutil_decodes_status(string output, bool? expected) => Assert.Equal(expected, ChurnExclusions.ParseTmutil(output));

    [Theory]
    [InlineData("developer mode: enabled\n", true)]
    [InlineData("developer mode: disabled\n", false)]
    [InlineData("unknown", null)]
    [InlineData("", null)]
    public void ParseSpctl_decodes_status(string output, bool? expected) => Assert.Equal(expected, ChurnExclusions.ParseSpctl(output));

    [Theory]
    [InlineData("""{"ExclusionPath":["C:\\code","C:\\uv"],"ExclusionProcess":["dotnet.exe"]}""", false, 2, 1)]
    [InlineData("""{"ExclusionPath":"C:\\code","ExclusionProcess":"dotnet.exe"}""", false, 1, 1)]
    [InlineData("""{"ExclusionPath":null,"ExclusionProcess":null}""", false, 0, 0)]
    [InlineData("[]", true, 0, 0)]
    [InlineData("bad", true, 0, 0)]
    [InlineData("", true, 0, 0)]
    public void ParseMpPreferenceJson_decodes_arrays_scalars_nulls_and_errors(string json, bool hasError, int paths, int procs)
    {
        var (p, pr, err) = ChurnExclusions.ParseMpPreferenceJson(json);
        Assert.Equal((hasError, paths, procs), (err is not null, p.Count, pr.Count));
    }

    [Theory]
    [InlineData(@"C:\code", @"C:\code", ExclusionPlatform.Windows, true)]
    [InlineData(@"c:\code\sub", @"C:\CODE\", ExclusionPlatform.Windows, true)]
    [InlineData(@"C:\code2", @"C:\code", ExclusionPlatform.Windows, false)]
    [InlineData(@"C:\Users\dev", @"C:\", ExclusionPlatform.Windows, true)]
    [InlineData("/Users/dev/code", "/users/dev", ExclusionPlatform.MacOs, true)]
    [InlineData("/home/dev/code", "/home/Dev", ExclusionPlatform.Linux, false)]
    [InlineData("/home/dev/code", "/", ExclusionPlatform.Linux, true)]
    [InlineData("", "/home/dev", ExclusionPlatform.Linux, false)]
    public void IsPathCovered_handles_exact_and_ancestor_matches(string candidate, string excluded, ExclusionPlatform platform, bool expected) =>
        Assert.Equal(expected, ChurnExclusions.IsPathCovered(candidate, excluded, platform));

    [Theory]
    [InlineData(true, ChangeKind.Aligned, 0)]
    [InlineData(false, ChangeKind.WouldChange, 1)]
    [InlineData(null, ChangeKind.Refused, 1)]
    public void Plan_macos_covers_roots_and_gatekeeper(bool? gkEnabled, ChangeKind gkKind, int hints)
    {
        var desired = new DesiredExclusions(ExclusionPlatform.MacOs, ["/u/code", "/u/orca", "/u/.gradle", "/u/.npm"], []);
        var observed = new ObservedExclusions(
            ExclusionPlatform.MacOs,
            false,
            MacRoots: [new("/u/code", true, true, true), new("/u/orca", true, false, false), new("/u/.gradle", false, false, null), new("/u/.npm", true, true, null, "tmutil failed")],
            GatekeeperEnabled: gkEnabled,
            GatekeeperDetail: "status");
        var plan = ChurnExclusions.Plan(desired, observed);

        Assert.Contains(plan.Changes, c => c.Category == "spotlight" && c.Subject == "/u/code" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Category == "spotlight" && c.Subject == "/u/orca" && c.Kind == ChangeKind.WouldChange);
        Assert.Contains(plan.Changes, c => c.Category == "time-machine" && c.Subject == "/u/orca" && c.Kind == ChangeKind.WouldChange);
        Assert.Contains(plan.Changes, c => c.Category == "spotlight" && c.Subject == "/u/.gradle" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Category == "time-machine" && c.Subject == "/u/.npm" && c.Kind == ChangeKind.Error);
        Assert.Equal(gkKind, plan.Changes.Single(c => c.Category == "gatekeeper").Kind);
        Assert.Equal(hints, plan.Hints.Count);
        Assert.Equal(ExitCode.Error, plan.ExitCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_windows_emits_escaped_powershell_commands_and_handles_unavailable_defender(bool isAdmin)
    {
        var desired = ChurnExclusions.Desired(new ExclusionTarget(ExclusionPlatform.Windows, @"C:\Users\o'dev", @"C:\code", @"C:\Users\o'dev\AppData\Local", IncludeProcesses: true));
        var plan = ChurnExclusions.Plan(desired, new ObservedExclusions(ExclusionPlatform.Windows, isAdmin, DefenderPaths: [@"C:\code"], DefenderProcesses: ["dotnet.exe", "git.exe"]));

        Assert.Contains(plan.Changes, c => c.Subject == @"C:\code" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Subject == "dotnet.exe" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(@"Add-MpPreference -ExclusionPath 'C:\Users\o''dev\orca\workspaces'", plan.ElevatedCommands[0], StringComparison.Ordinal);
        Assert.Equal("Add-MpPreference -ExclusionProcess 'msbuild.exe', 'VBCSCompiler.exe', 'node.exe', 'uv.exe'", plan.ElevatedCommands[1]);
        Assert.Equal(ExitCode.Drift, plan.ExitCode);

        var unavailable = ChurnExclusions.Plan(desired, new ObservedExclusions(ExclusionPlatform.Windows, false, DefenderError: "Access denied"));
        Assert.Equal(ExitCode.Error, unavailable.ExitCode);
        Assert.Single(unavailable.Errors, "Access denied");
    }

    [Theory]
    [InlineData(524288, 1024, ChangeKind.Aligned, ChangeKind.Aligned, 0, ExitCode.Clean)]
    [InlineData(65536, 128, ChangeKind.WouldChange, ChangeKind.WouldChange, 1, ExitCode.Drift)]
    [InlineData(null, 1024, ChangeKind.Error, ChangeKind.Aligned, 0, ExitCode.Error)]
    public void Plan_linux_checks_inotify_thresholds(int? watches, int? instances, ChangeKind wKind, ChangeKind iKind, int cmdCount, ExitCode exit)
    {
        var desired = ChurnExclusions.Desired(new ExclusionTarget(ExclusionPlatform.Linux, "/home/dev", "/home/dev/code"));
        var plan = ChurnExclusions.Plan(desired, new ObservedExclusions(ExclusionPlatform.Linux, false, MaxUserWatches: watches, MaxUserInstances: instances, InotifyError: watches is null ? "unreadable" : null));

        Assert.Equal(wKind, plan.Changes.Single(c => c.Subject == "fs.inotify.max_user_watches").Kind);
        Assert.Equal(iKind, plan.Changes.Single(c => c.Subject == "fs.inotify.max_user_instances").Kind);
        Assert.Equal(cmdCount, plan.ElevatedCommands.Count);
        Assert.Equal(exit, plan.ExitCode);
    }

    [Fact]
    public async Task Reconciler_is_read_only_by_default_refuses_unprivileged_and_is_idempotent()
    {
        var macTarget = new ExclusionTarget(ExclusionPlatform.MacOs, "/u", "/u/code");
        var port = new FakeChurnExclusionPort()
            .WithObservation(new ObservedExclusions(ExclusionPlatform.MacOs, false, [new("/u/code", true, false, false)], GatekeeperEnabled: true))
            .WithError("time-machine", "/u/code", "tmutil failed");

        var dry = await new ChurnExclusionReconciler(port).RunAsync(macTarget, false, Token);
        Assert.Empty(port.AppliedChanges);
        Assert.Equal(ExitCode.Drift, dry.ExitCode);

        var failed = await new ChurnExclusionReconciler(port).RunAsync(macTarget, true, Token);
        Assert.Equal(ExitCode.Error, failed.ExitCode);
        Assert.Single(failed.Errors);

        var winTarget = new ExclusionTarget(ExclusionPlatform.Windows, @"C:\u", @"C:\code", @"C:\u\AppData\Local");
        var nonAdmin = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(ExclusionPlatform.Windows, false, DefenderPaths: [], DefenderProcesses: []));
        var refused = await new ChurnExclusionReconciler(nonAdmin).RunAsync(winTarget, true, Token);
        Assert.Empty(nonAdmin.AppliedChanges);
        Assert.Equal(ExitCode.Drift, refused.ExitCode);
        Assert.NotEmpty(refused.ElevatedCommands);

        var admin = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(ExclusionPlatform.Windows, true, DefenderPaths: [], DefenderProcesses: []));
        var applied = await new ChurnExclusionReconciler(admin).RunAsync(winTarget, true, Token);
        Assert.Equal(6, admin.AppliedChanges.Count);
        Assert.Equal(ExitCode.Clean, applied.ExitCode);
        Assert.Empty(applied.ElevatedCommands);
    }

    [Fact]
    public async Task SystemPort_observes_and_applies_across_macos_windows_and_linux()
    {
        var code = _root.Folder("code");
        var orca = _root.Folder("orca");
        var badTm = _root.Folder("badtm");
        await File.WriteAllTextAsync(Path.Join(code, ChurnExclusions.SpotlightMarker), string.Empty, Token);
        _ = _proc
            .Answer(new(0, $"[Excluded] {code}\n", string.Empty), "tmutil", "isexcluded", code)
            .Answer(new(0, $"[Included] {orca}\n", string.Empty), "tmutil", "isexcluded", orca)
            .Answer(new(1, string.Empty, "tmutil boom"), "tmutil", "isexcluded", badTm)
            .Answer(new(0, "developer mode: enabled\n", string.Empty), "spctl", "developer-mode", "status")
            .Answer(new(0, string.Empty, string.Empty), "tmutil", "addexclusion", orca);
        var macPort = new SystemChurnExclusionPort(_proc, _ => null, () => false);
        var macObs = await macPort.ObserveAsync(new DesiredExclusions(ExclusionPlatform.MacOs, [code, orca, badTm, Path.Join(_root.Path, "missing")], []), Token);
        Assert.True(macObs.MacRoots![0].HasSpotlightMarker && macObs.MacRoots[0].TimeMachineExcluded == true && macObs.MacRoots[2].TimeMachineError == "tmutil boom" && !macObs.MacRoots[3].Exists && macObs.GatekeeperEnabled == true);
        Assert.Null(await macPort.ApplyAsync(new("spotlight", orca, ChangeKind.WouldChange, ""), Token));
        Assert.True(File.Exists(Path.Join(orca, ChurnExclusions.SpotlightMarker)));
        Assert.Null(await macPort.ApplyAsync(new("time-machine", orca, ChangeKind.WouldChange, ""), Token));
        Assert.NotNull(await macPort.ApplyAsync(new("spotlight", Path.Join(_root.Path, "nope"), ChangeKind.WouldChange, ""), Token));

        _ = _proc
            .Answer(new(0, """{"ExclusionPath":["C:\\code"],"ExclusionProcess":["dotnet.exe"]}""", string.Empty), "powershell", "-NoProfile")
            .Answer(new(0, string.Empty, string.Empty), "powershell", "-NoProfile", "-NonInteractive", "-Command", "Add-MpPreference -ExclusionPath 'C:\\orca'")
            .Answer(new(1, string.Empty, "denied"), "pwsh", "-NoProfile");
        var winPort = new SystemChurnExclusionPort(_proc, p => p == "powershell" ? "/powershell" : null, () => true);
        var winObs = await winPort.ObserveAsync(new DesiredExclusions(ExclusionPlatform.Windows, [@"C:\code"], ["dotnet.exe"]), Token);
        Assert.True(winObs.DefenderError is null && winObs.IsAdmin);
        Assert.Null(await winPort.ApplyAsync(new("defender-path", @"C:\orca", ChangeKind.WouldChange, "", true), Token));
        Assert.Null(await winPort.ApplyAsync(new("defender-process", "uv.exe", ChangeKind.WouldChange, "", true), Token));
        var pwshPort = new SystemChurnExclusionPort(_proc, p => p == "pwsh" ? "/pwsh" : null, () => false);
        Assert.Equal("denied", (await pwshPort.ObserveAsync(new DesiredExclusions(ExclusionPlatform.Windows, [], []), Token)).DefenderError);

        var procSys = _root.Folder("proc_sys");
        var inotifyDir = Path.Join(procSys, "fs", "inotify");
        Directory.CreateDirectory(inotifyDir);
        await File.WriteAllTextAsync(Path.Join(inotifyDir, "max_user_watches"), "65536\n", Token);
        await File.WriteAllTextAsync(Path.Join(inotifyDir, "max_user_instances"), "bad\n", Token);
        var sysctlFile = Path.Join(_root.Path, "sysctl.d", "99-rig-inotify.conf");
        _ = _proc.Answer(new(0, string.Empty, string.Empty), "sysctl", "--system");
        var linuxPort = new SystemChurnExclusionPort(_proc, _ => null, () => true, procSys, sysctlFile);
        var linuxObs = await linuxPort.ObserveAsync(new DesiredExclusions(ExclusionPlatform.Linux, [], []), Token);
        Assert.Equal(65536, linuxObs.MaxUserWatches);
        Assert.Null(linuxObs.MaxUserInstances);
        Assert.Null(await linuxPort.ApplyAsync(new("inotify", "fs.inotify.max_user_watches", ChangeKind.WouldChange, "", true, TargetValue: "524288"), Token));
        Assert.Null(await linuxPort.ApplyAsync(new("inotify", "fs.inotify.max_user_watches", ChangeKind.WouldChange, "", true, TargetValue: "524288"), Token));
        Assert.Equal("fs.inotify.max_user_watches = 524288\n", await File.ReadAllTextAsync(sysctlFile, Token));
        Assert.NotNull(await linuxPort.ApplyAsync(new("gatekeeper", "x", ChangeKind.WouldChange, ""), Token));
        Assert.NotNull(await linuxPort.ApplyAsync(new("inotify", "k", ChangeKind.WouldChange, ""), Token));
        var badLinuxPort = new SystemChurnExclusionPort(_proc, _ => null, () => true, Path.Join(_root.Path, "missing-proc"), _root.Folder("blocked-sysctl"));
        Assert.Null((await badLinuxPort.ObserveAsync(new DesiredExclusions(ExclusionPlatform.Linux, [], []), Token)).MaxUserWatches);
        Assert.NotNull(await badLinuxPort.ApplyAsync(new("inotify", "fs.inotify.max_user_watches", ChangeKind.WouldChange, "", true, TargetValue: "524288"), Token));
    }
}
