using System.CommandLine;
using System.Text.Json;
using Rig.Cli.Devenv;
using Rig.Core.Devenv;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;

namespace Rig.Cli.Tests.Devenv;

/// <summary>CLI tests for <c>rig devenv exclusions</c>: read-only default, <c>--apply</c>, <c>--json</c>, <c>--dry-run</c>, and <c>--processes</c>.</summary>
public sealed class ExclusionsCommandTests : IDisposable
{
    private readonly TempDir _home = new();
    private readonly FakeProc _proc = new();

    public void Dispose() => _home.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<(int Code, string Out, string Err)> RunAsync(
        FakeChurnExclusionPort port,
        bool windows = false,
        bool macOs = false,
        params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var host = new DevenvHost(
            _home.Path,
            "/none.json",
            windows,
            "/rig",
            Path.Join(_home.Path, "code"),
            "/bin/zsh",
            _ => null,
            MacOS: macOs,
            LocalAppData: windows ? Path.Join(_home.Path, "AppData", "Local") : null,
            ExclusionsPort: port);
        var command = ExclusionsHandler.Build(host, _proc, output, error);
        var code = await command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, Token);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Dry_run_and_apply_together_fail_with_exit_code_2()
    {
        var port = new FakeChurnExclusionPort();

        var (code, output, error) = await RunAsync(port, args: ["--dry-run", "--apply"]);

        Assert.Equal(2, code);
        Assert.Empty(output);
        Assert.Contains("--dry-run and --apply are opposites", error, StringComparison.Ordinal);
        Assert.Empty(port.ObservedRequests);
    }

    [Fact]
    public async Task Macos_read_only_audit_exits_1_on_drift_and_apply_applies_supported_exclusions()
    {
        var codeRoot = Path.Join(_home.Path, "code");
        var port = new FakeChurnExclusionPort()
            .WithObservation(new ObservedExclusions(
                ExclusionPlatform.MacOs,
                IsAdmin: false,
                MacRoots: [new(codeRoot, Exists: true, HasSpotlightMarker: false, TimeMachineExcluded: false)],
                Gatekeeper: new(false, "developer mode: disabled")));

        var (dryCode, dryOut, dryErr) = await RunAsync(port, macOs: true);

        Assert.Equal(1, dryCode);
        Assert.Empty(dryErr);
        Assert.Empty(port.AppliedChanges);
        Assert.Contains("OS churn exclusions (macos, read-only):", dryOut, StringComparison.Ordinal);
        Assert.Contains("[spotlight]", dryOut, StringComparison.Ordinal);
        Assert.Contains("[time-machine]", dryOut, StringComparison.Ordinal);
        Assert.Contains("[gatekeeper]", dryOut, StringComparison.Ordinal);
        Assert.Contains("spctl developer-mode enable-terminal", dryOut, StringComparison.Ordinal);
        Assert.Contains("rig devenv exclusions --apply", dryOut, StringComparison.Ordinal);

        // Now --apply runs Spotlight and Time Machine, leaves Gatekeeper as refused with hint.
        var (applyCode, applyOut, _) = await RunAsync(port, macOs: true, args: ["--apply"]);

        Assert.Equal(1, applyCode);
        Assert.Equal(2, port.AppliedChanges.Count);
        Assert.Contains("Applied 2 change(s); 1 change(s) require elevation or manual action.", applyOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Windows_non_admin_emits_exact_elevated_powershell_commands_in_text_and_json()
    {
        var port = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(
            ExclusionPlatform.Windows,
            IsAdmin: false,
            Defender: new DefenderObservation(true, [], [])));

        var (code, text, err) = await RunAsync(port, windows: true, args: ["--processes"]);

        Assert.Equal(1, code);
        Assert.Empty(err);
        Assert.Contains("Run in an elevated PowerShell prompt (Run as Administrator):", text, StringComparison.Ordinal);
        Assert.Contains("Add-MpPreference -ExclusionPath", text, StringComparison.Ordinal);
        Assert.Contains("Add-MpPreference -ExclusionProcess 'dotnet.exe', 'msbuild.exe', 'VBCSCompiler.exe', 'node.exe', 'git.exe', 'uv.exe'", text, StringComparison.Ordinal);

        var (jsonCode, jsonText, _) = await RunAsync(port, windows: true, args: ["--processes", "--json"]);

        Assert.Equal(1, jsonCode);
        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        Assert.Equal("windows", root.GetProperty("platform").GetString());
        Assert.False(root.GetProperty("applied").GetBoolean());
        Assert.False(root.GetProperty("is_admin").GetBoolean());
        Assert.True(root.GetProperty("has_drift").GetBoolean());
        Assert.Equal(1, root.GetProperty("exit_code").GetInt32());
        Assert.Equal(2, root.GetProperty("elevated_commands").GetArrayLength());
        Assert.Contains(root.GetProperty("changes").EnumerateArray(), c => c.GetProperty("category").GetString() == "defender-process");
    }

    [Fact]
    public async Task Windows_admin_apply_exits_0_when_all_exclusions_succeed()
    {
        var port = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(
            ExclusionPlatform.Windows,
            IsAdmin: true,
            Defender: new DefenderObservation(true, [], [])));

        var (code, text, _) = await RunAsync(port, windows: true, args: ["--apply"]);

        Assert.Equal(0, code);
        Assert.Contains("✓ Applied 6 exclusion change(s); all configured.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Run in an elevated PowerShell prompt", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Linux_clean_audit_exits_0_and_supports_home_override()
    {
        var customHome = _home.Folder("other-home");
        var port = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(
            ExclusionPlatform.Linux,
            IsAdmin: false,
            Linux: new LinuxObservation(
                524_288,
                1_024,
                null,
                [],
                new PlocateObservation(false, "/etc/updatedb.conf", [], []),
                new BalooObservation(false, null, []),
                new Tracker3Observation(false, [], [], [], []))));

        var (code, text, _) = await RunAsync(port, args: ["--dry-run", "--home", customHome]);

        Assert.Equal(0, code);
        Assert.Contains("OS churn exclusions (linux, read-only):", text, StringComparison.Ordinal);
        Assert.Contains("✓ All OS churn exclusions are configured.", text, StringComparison.Ordinal);
        Assert.Contains(port.ObservedRequests[0].ChurnRoots, r => r.StartsWith(customHome.Replace('\\', '/'), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Errors_render_and_return_exit_code_2()
    {
        var port = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(
            ExclusionPlatform.Linux,
            IsAdmin: false,
            Linux: new LinuxObservation(
                null,
                null,
                "cannot read /proc/sys",
                [],
                new PlocateObservation(false, "/etc/updatedb.conf", [], []),
                new BalooObservation(false, null, []),
                new Tracker3Observation(false, [], [], [], []))));

        var (code, text, _) = await RunAsync(port);

        Assert.Equal(2, code);
        Assert.Contains("Errors:", text, StringComparison.Ordinal);
        Assert.Contains("Finished with 2 error(s).", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Linux_elevated_commands_and_default_system_port_render_cleanly()
    {
        var port = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(
            ExclusionPlatform.Linux,
            IsAdmin: false,
            Linux: new LinuxObservation(
                65536,
                1024,
                null,
                [],
                new PlocateObservation(false, "/etc/updatedb.conf", [], []),
                new BalooObservation(false, null, []),
                new Tracker3Observation(false, [], [], [], []))));

        var (code, text, _) = await RunAsync(port);

        Assert.Equal(1, code);
        Assert.Contains("Run with elevated privileges:", text, StringComparison.Ordinal);
        Assert.Contains("fs.inotify.max_user_watches = 524288", text, StringComparison.Ordinal);
        Assert.Contains("(elevation or manual action required).", text, StringComparison.Ordinal);

        // Also exercise the default SystemChurnExclusionPort construction path (ExclusionsPort == null).
        using var output = new StringWriter();
        using var error = new StringWriter();
        var host = new DevenvHost(_home.Path, "/none.json", Windows: true, "/rig", Path.Join(_home.Path, "code"), null, _ => null);
        _ = _proc.Answer(new(0, """{"ExclusionPath":[],"ExclusionProcess":[]}""", string.Empty), "powershell", "-NoProfile");
        var defaultCode = await ExclusionsHandler.Build(host, _proc, output, error)
            .Parse([])
            .InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, Token);
        Assert.Equal(1, defaultCode);
    }
}
