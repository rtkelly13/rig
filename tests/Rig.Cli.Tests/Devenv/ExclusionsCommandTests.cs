using System.CommandLine;
using System.Text.Json;
using Rig.Cli.Devenv;
using Rig.Core.Devenv;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;

namespace Rig.Cli.Tests.Devenv;

/// <summary>CLI tests for <c>rig devenv exclusions</c>.</summary>
public sealed class ExclusionsCommandTests : IDisposable
{
    private readonly TempDir _home = new();
    private readonly FakeProc _proc = new();

    public void Dispose() => _home.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<(int Code, string Out, string Err)> RunAsync(FakeChurnExclusionPort port, bool windows = false, bool macOs = false, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var host = new DevenvHost(_home.Path, "/none.json", windows, "/rig", Path.Join(_home.Path, "code"), "/bin/zsh", _ => null, MacOS: macOs, LocalAppData: windows ? Path.Join(_home.Path, "AppData", "Local") : null, ExclusionsPort: port);
        var code = await ExclusionsHandler.Build(host, _proc, output, error).Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, Token);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Dry_run_and_apply_together_return_exit_code_2()
    {
        var (code, output, error) = await RunAsync(new FakeChurnExclusionPort(), args: ["--dry-run", "--apply"]);
        Assert.Equal(2, code);
        Assert.Empty(output);
        Assert.Contains("--dry-run and --apply are opposites", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Macos_audit_is_read_only_and_apply_runs_supported_changes()
    {
        var port = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(ExclusionPlatform.MacOs, false, [new(Path.Join(_home.Path, "code"), true, false, false)], GatekeeperEnabled: false, GatekeeperDetail: "disabled"));

        var (dryCode, dryOut, _) = await RunAsync(port, macOs: true);
        Assert.Equal(1, dryCode);
        Assert.Empty(port.AppliedChanges);
        Assert.Contains("[spotlight]", dryOut, StringComparison.Ordinal);
        Assert.Contains("[time-machine]", dryOut, StringComparison.Ordinal);
        Assert.Contains("spctl developer-mode enable-terminal", dryOut, StringComparison.Ordinal);

        var (applyCode, applyOut, _) = await RunAsync(port, macOs: true, args: ["--apply"]);
        Assert.Equal(1, applyCode);
        Assert.Equal(2, port.AppliedChanges.Count);
        Assert.Contains("Applied 2 change(s); 1 change(s) require elevation or manual action.", applyOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Windows_emits_elevated_powershell_when_non_admin_and_applies_when_admin()
    {
        var nonAdmin = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(ExclusionPlatform.Windows, false, DefenderPaths: [], DefenderProcesses: []));
        var (code, text, _) = await RunAsync(nonAdmin, windows: true, args: ["--processes"]);
        Assert.Equal(1, code);
        Assert.Contains("Run in an elevated PowerShell prompt (Run as Administrator):", text, StringComparison.Ordinal);
        Assert.Contains("Add-MpPreference -ExclusionProcess 'dotnet.exe', 'msbuild.exe', 'VBCSCompiler.exe', 'node.exe', 'git.exe', 'uv.exe'", text, StringComparison.Ordinal);

        var (jsonCode, jsonText, _) = await RunAsync(nonAdmin, windows: true, args: ["--processes", "--json"]);
        Assert.Equal(1, jsonCode);
        using var doc = JsonDocument.Parse(jsonText);
        Assert.Equal("windows", doc.RootElement.GetProperty("platform").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("elevated_commands").GetArrayLength());

        var admin = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(ExclusionPlatform.Windows, true, DefenderPaths: [], DefenderProcesses: []));
        var (applyCode, applyText, _) = await RunAsync(admin, windows: true, args: ["--apply"]);
        Assert.Equal(0, applyCode);
        Assert.Contains("✓ Applied 6 exclusion change(s); all configured.", applyText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Linux_clean_drifted_errored_and_default_system_port_behave_as_expected()
    {
        var (cleanCode, cleanOut, _) = await RunAsync(new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(ExclusionPlatform.Linux, false, MaxUserWatches: 524_288, MaxUserInstances: 1_024)), args: ["--dry-run", "--home", _home.Folder("alt")]);
        Assert.Equal(0, cleanCode);
        Assert.Contains("✓ All OS churn exclusions are configured.", cleanOut, StringComparison.Ordinal);

        var (driftCode, driftOut, _) = await RunAsync(new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(ExclusionPlatform.Linux, false, MaxUserWatches: 65_536, MaxUserInstances: 1_024)));
        Assert.Equal(1, driftCode);
        Assert.Contains("Run with elevated privileges:", driftOut, StringComparison.Ordinal);
        Assert.Contains("fs.inotify.max_user_watches = 524288", driftOut, StringComparison.Ordinal);

        var (errCode, errOut, _) = await RunAsync(new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(ExclusionPlatform.Linux, false, InotifyError: "cannot read")));
        Assert.Equal(2, errCode);
        Assert.Contains("Finished with 2 error(s).", errOut, StringComparison.Ordinal);

        using var output = new StringWriter();
        using var error = new StringWriter();
        var host = new DevenvHost(_home.Path, "/none.json", true, "/rig", Path.Join(_home.Path, "code"), null, _ => null);
        _ = _proc.Answer(new(0, """{"ExclusionPath":[],"ExclusionProcess":[]}""", string.Empty), "powershell", "-NoProfile");
        Assert.Equal(1, await ExclusionsHandler.Build(host, _proc, output, error).Parse([]).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, Token));
    }
}
