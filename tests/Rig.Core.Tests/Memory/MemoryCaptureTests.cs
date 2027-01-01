using Rig.Core.Memory;
using Rig.Core.Processes;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Memory;

/// <summary><see cref="MemoryCapture"/> and <see cref="SystemMemoryDiagnostics"/>: raw captures, cooldowns, and retention.</summary>
public sealed class MemoryCaptureTests : IDisposable
{
    private const string OrcaMain = "/Applications/Orca.app/Contents/MacOS/Orca";
    private const string OrcaRenderer = "/Applications/Orca.app/Contents/Frameworks/Orca Helper (Renderer).app/Contents/MacOS/Orca Helper (Renderer)";
    private const string OrcaDaemon = "/Users/me/Library/Application Support/orca/daemon-host/node";

    private readonly TempDir _temp = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 23, 15, 0, 0, TimeSpan.Zero));

    private string DiagnosticsRoot => Path.Join(_temp.Path, "diagnostics", "memory");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void System_memory_diagnostics_runs_orca_and_macos_tools_through_proc()
    {
        var proc = new FakeProc()
            .Answer(new Ran(0, "{\"ok\":true}", ""), "orca", "diagnostics", "memory", "--json")
            .Answer(new Ran(0, "fp", ""), "footprint", "-p", "42")
            .Answer(new Ran(0, "vm", ""), "vmmap", "-summary", "42")
            .Answer(new Ran(0, "   ", ""), "footprint", "-p", "43")
            .Answer(new Ran(0, "vm-only", ""), "vmmap", "-summary", "43");

        var mac = new SystemMemoryDiagnostics(proc, isMacOs: true, TimeSpan.FromSeconds(5));
        Assert.True(mac.IsMacOs);
        Assert.Equal("{\"ok\":true}", mac.ReadOrcaMemoryJson());
        Assert.Equal(new ProcessMemoryDetail("fp", "vm"), mac.ReadProcessDetail(42));
        Assert.Equal(new ProcessMemoryDetail(null, "vm-only"), mac.ReadProcessDetail(43));
        Assert.Null(mac.ReadProcessDetail(99));

        var linuxProc = new FakeProc().Answer(new Ran(1, "", "err"), "orca");
        var linux = new SystemMemoryDiagnostics(linuxProc, isMacOs: false);
        Assert.False(linux.IsMacOs);
        Assert.Null(linux.ReadOrcaMemoryJson());
        Assert.Null(linux.ReadProcessDetail(42));
        Assert.DoesNotContain(linuxProc.Requests, r => r.Argv[0] is "footprint" or "vmmap");
    }

    [Theory]
    [InlineData(null, "all")]
    [InlineData("", "all")]
    [InlineData("Orca", "orca")]
    [InlineData("Claude Code", "claude-code")]
    [InlineData("!!!", "all")]
    public void Slugs_are_windows_safe(string? input, string expected) => Assert.Equal(expected, MemoryCapture.Slug(input));

    [Fact]
    public void Captures_raw_snapshot_orca_diagnostics_and_top_n_macos_files()
    {
        var rules = MemoryRules.Default() with { Capture = new MemoryCaptureSettings(CooldownHours: 6, MaxRetainedBundles: 5, TopProcesses: 2) };
        var probe = new FakeMemoryProbe()
            .Add(100, 1, OrcaMain, 460)
            .Add(101, 100, OrcaRenderer, 624)
            .Add(103, 1, OrcaDaemon, 112);
        var diagnostics = new FakeMemoryDiagnostics { IsMacOs = true, OrcaMemoryJson = "{\"ok\":true}\r\n" };
        diagnostics.ProcessDetails[101] = new ProcessMemoryDetail("fp-101", "vm-101\n");

        var result = MemoryCapture.Capture(probe.Read(), rules, diagnostics, "orca", outputDirectory: null, DiagnosticsRoot, "manual", _clock);

        Assert.EndsWith("20261223T150000Z-orca", result.BundleDirectory.Replace('\\', '/'), StringComparison.Ordinal);
        Assert.Equal(("Orca", 3, true), (result.Family, result.Processes, result.HasOrcaDiagnostics));
        Assert.Equal([101], result.MacOsPids);
        Assert.Equal([101, 100], diagnostics.RequestedPids);
        Assert.True(File.Exists(Path.Join(result.BundleDirectory, "snapshot.json")));
        Assert.True(File.Exists(Path.Join(result.BundleDirectory, "orca-diagnostics.json")));
        Assert.True(File.Exists(Path.Join(result.BundleDirectory, "footprint-101.txt")));
        Assert.True(File.Exists(Path.Join(result.BundleDirectory, "vmmap-101.txt")));

        // Unfiltered capture, missing-family capture, and explicit output directory skip retention pruning.
        var explicitOut = Path.Join(_temp.Path, "custom");
        var all = MemoryCapture.Capture(probe.Read(), rules, new FakeMemoryDiagnostics(), null, explicitOut, DiagnosticsRoot, "manual", _clock);
        Assert.Equal(("all", 0, false), (all.Family, all.PrunedBundles, all.HasOrcaDiagnostics));

        var noOrca = MemoryCapture.Capture(new FakeMemoryProbe().Add(200, 1, "/usr/bin/other", 10).Read(), rules, diagnostics, null, Path.Join(_temp.Path, "no-orca"), DiagnosticsRoot, "manual", _clock);
        Assert.False(noOrca.HasOrcaDiagnostics);

        var absentRule = MemoryCapture.Capture(new FakeMemoryProbe().Read(), rules, diagnostics, "orca", Path.Join(_temp.Path, "absent-orca"), DiagnosticsRoot, "manual", _clock);
        Assert.Equal(("Orca", 0), (absentRule.Family, absentRule.Processes));

        var absentUnknown = MemoryCapture.Capture(new FakeMemoryProbe().Read(), rules, diagnostics, "Nope", Path.Join(_temp.Path, "absent-nope"), DiagnosticsRoot, "manual", _clock);
        Assert.Equal(("Nope", 0), (absentUnknown.Family, absentUnknown.Processes));
    }

    [Fact]
    public void Auto_capture_enforces_cooldown_and_prunes_old_bundles()
    {
        var rules = MemoryRules.Default() with { Capture = new MemoryCaptureSettings(CooldownHours: 6, MaxRetainedBundles: 2, TopProcesses: 2) };
        var diagnostics = new FakeMemoryDiagnostics { IsMacOs = false, OrcaMemoryJson = "{\"ok\":true}" };
        var unrelated = Path.Join(DiagnosticsRoot, "notes");
        Directory.CreateDirectory(unrelated);

        var okProbe = new FakeMemoryProbe().Add(100, 1, OrcaMain, 500);
        Assert.Empty(MemoryCapture.TryAutoCapture(okProbe.Read(), MemoryAttribution.Attribute(okProbe.Read(), rules), rules, diagnostics, DiagnosticsRoot, _clock));

        var overProbe = new FakeMemoryProbe().Add(100, 1, OrcaMain, 2600);
        var snapshot = overProbe.Read();
        var report = MemoryAttribution.Attribute(snapshot, rules);

        var first = Assert.Single(MemoryCapture.TryAutoCapture(snapshot, report, rules, diagnostics, DiagnosticsRoot, _clock));
        Assert.True(first.Captured);

        _clock.Advance(TimeSpan.FromHours(2));
        var skipped = Assert.Single(MemoryCapture.TryAutoCapture(snapshot, report, rules, diagnostics, DiagnosticsRoot, _clock));
        Assert.False(skipped.Captured);
        Assert.Contains("cooldown active", skipped.SkippedReason, StringComparison.Ordinal);

        _clock.Advance(TimeSpan.FromHours(5));
        var second = Assert.Single(MemoryCapture.TryAutoCapture(snapshot, report, rules, diagnostics, DiagnosticsRoot, _clock));
        Assert.True(second.Captured);

        _clock.Advance(TimeSpan.FromHours(7));
        var third = Assert.Single(MemoryCapture.TryAutoCapture(snapshot, report, rules, diagnostics, DiagnosticsRoot, _clock));
        Assert.True(third.Captured);
        Assert.False(Directory.Exists(first.BundleDirectory));
        Assert.True(Directory.Exists(second.BundleDirectory));
        Assert.True(Directory.Exists(third.BundleDirectory));
        Assert.True(Directory.Exists(unrelated));
    }
}
