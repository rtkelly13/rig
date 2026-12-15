using Rig.Core.Processes;
using Rig.Core.Runtime;
using Rig.Core.Services;
using Rig.Core.Tests.Fakes;

namespace Rig.Core.Tests.Runtime;

/// <summary><c>AccessibilityHandoff</c> over a fake <c>launchctl</c> whose bootstrap stands in for the job writing its verdict.</summary>
public sealed class AccessibilityHandoffTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Folder => Path.Join(_temp.Path, "jobs");

    // The plist the last bootstrap was handed; each handoff names its own.
    private string PlistPath { get; set; } = "";

    private string LogPath => Path.ChangeExtension(PlistPath, ".log");

    // A launchctl whose bootstrap writes `log` as the job's output, and records the plist it was handed.
    private FakeProc Launchctl(string? log, List<string> plists) => new FakeProc
    {
        BeforeRun = request =>
        {
            if (request.Argv is ["launchctl", "bootstrap", ..])
            {
                PlistPath = request.Argv[^1];
                plists.Add(File.ReadAllText(PlistPath));
                if (log is not null)
                {
                    File.WriteAllText(LogPath, log);
                }
            }
        },
    }.Answer(new(0, "", ""), "launchctl");

    private Task<AccessibilityReport> Run(FakeProc proc, string mode, TimeSpan deadline, TimeProvider? clock = null, IProc? through = null) =>
        new AccessibilityHandoff(new Launchd(through ?? proc, Path.Join(_temp.Path, "agents"), "gui/501"), clock ?? TimeProvider.System, TimeSpan.FromMilliseconds(1))
            .RunAsync("/r/launch/rig/rig", mode, "/code", new Dictionary<string, string> { ["PATH"] = "/usr/bin" }, Folder, deadline, TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_trusted_verdict_is_read_and_the_job_removed()
    {
        var plists = new List<string>();
        var proc = Launchctl("starting\n" + AccessibilityHandoff.ResultLine(true) + "\n", plists);

        var report = await Run(proc, "--check", TimeSpan.FromSeconds(5));

        Assert.True(report.Trusted);
        Assert.Contains("starting", report.Output, StringComparison.Ordinal);
        Assert.Contains(proc.Requests, request => request.Argv.SequenceEqual(["launchctl", "bootout", "gui/501", PlistPath]));
        Assert.False(File.Exists(PlistPath));
        Assert.False(File.Exists(LogPath));
        Assert.StartsWith(AccessibilityHandoff.Label + ".", Path.GetFileName(PlistPath), StringComparison.Ordinal);
        var plist = Assert.Single(plists);
        var arguments = plist.Split('\n').Select(line => line.Trim()).SkipWhile(line => line != "<key>ProgramArguments</key>").Skip(2).Take(4);
        Assert.Equal(["<string>/r/launch/rig/rig</string>", "<string>runtime</string>", "<string>accessibility</string>", "<string>--check</string>"], arguments);
        Assert.Contains("<key>RunAtLoad</key>", plist, StringComparison.Ordinal);
        Assert.DoesNotContain("KeepAlive", plist, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_untrusted_verdict_is_read()
    {
        var report = await Run(Launchctl(AccessibilityHandoff.ResultLine(false) + "\n", []), "--prompt", TimeSpan.FromSeconds(5));

        Assert.False(report.Trusted);
    }

    [Fact]
    public async Task No_verdict_by_the_deadline_is_null_and_still_removes_the_job()
    {
        var proc = Launchctl("Unhandled exception\n", []);

        var report = await Run(proc, "--check", TimeSpan.Zero);

        Assert.Null(report.Trusted);
        Assert.False(report.Exited);
        Assert.Equal("Unhandled exception\n", report.Output);
        Assert.Contains(proc.Requests, request => request.Argv is ["launchctl", "bootout", ..]);
        Assert.False(File.Exists(PlistPath));
    }

    [Fact]
    public async Task Two_handoffs_at_once_use_their_own_label_and_files()
    {
        var plists = new List<string>();
        var first = Launchctl(AccessibilityHandoff.ResultLine(true) + "\n", plists);

        _ = await Run(first, "--check", TimeSpan.FromSeconds(5));
        var firstPlist = PlistPath;
        _ = await Run(Launchctl(AccessibilityHandoff.ResultLine(true) + "\n", plists), "--prompt", TimeSpan.FromSeconds(5));

        Assert.NotEqual(firstPlist, PlistPath);
        Assert.NotEqual(plists[0].Split("<key>Label</key>")[1].Split('\n')[1], plists[1].Split("<key>Label</key>")[1].Split('\n')[1]);
    }

    // What `launchctl print` shows for a one-shot job that ran and stopped; nested endpoints have their own state lines.
    private const string ExitedPrint = "gui/501/x = {\n\tstate = not running\n\truns = 1\n\tlast exit code = 1\n\tendpoints = {\n\t\tstate = active\n\t}\n}\n";

    [Fact]
    public async Task A_job_that_exits_without_a_verdict_ends_the_wait_at_once()
    {
        var proc = Launchctl("rig: Unrecognized command or argument 'accessibility'.\n", []).Answer(new(0, ExitedPrint, ""), "launchctl", "print");

        // The clock passes the 30s deadline by its next reading, so only the exit check, made first, can set Exited.
        var report = await Run(proc, "--check", TimeSpan.FromSeconds(30), new JumpingClock());

        Assert.True(report.Exited);
        Assert.Null(report.Trusted);
        Assert.Contains("Unrecognized command", report.Output, StringComparison.Ordinal);
        Assert.Contains(proc.Requests, request => request.Argv.SequenceEqual(["launchctl", "bootout", "gui/501", PlistPath]));
        Assert.False(File.Exists(PlistPath));
        Assert.False(File.Exists(LogPath));
    }

    [Fact]
    public async Task A_job_that_exits_after_its_verdict_still_gives_the_verdict()
    {
        var proc = Launchctl(AccessibilityHandoff.ResultLine(false) + "\n", []).Answer(new(0, ExitedPrint, ""), "launchctl", "print");

        var report = await Run(proc, "--check", TimeSpan.FromMinutes(2));

        Assert.False(report.Trusted);
    }

    [Theory]
    [InlineData(ExitedPrint, true)]
    [InlineData("gui/501/x = {\n\tstate = not running\n\truns = 0\n\tlast exit code = (never exited)\n}\n", false)]
    [InlineData("gui/501/x = {\n\tstate = running\n\truns = 1\n}\n", false)]
    [InlineData("gui/501/x = {\n\tstate = not running\n}\n", false)]
    [InlineData("", false)]
    public void Exited_needs_a_finished_run(string printed, bool exited) => Assert.Equal(exited, Launchd.Exited(printed));

    [Fact]
    public async Task A_line_with_the_prefix_but_neither_verdict_is_no_verdict()
    {
        var report = await Run(Launchctl(AccessibilityHandoff.ResultPrefix + "trusted?\n", []), "--check", TimeSpan.Zero);

        Assert.Null(report.Trusted);
    }

    [Fact]
    public async Task A_refused_bootstrap_throws_and_removes_the_plist()
    {
        var proc = Launchctl(null, []).Answer(new(5, "", "Bootstrap failed: 5: Input/output error"), "launchctl", "bootstrap");

        _ = await Assert.ThrowsAsync<ProcException>(() => Run(proc, "--check", TimeSpan.FromSeconds(5)));

        Assert.False(File.Exists(PlistPath));
    }

    [Fact]
    public async Task A_bootout_that_hangs_is_given_up_on_and_the_files_still_go()
    {
        var proc = new HungBootout(Launchctl(AccessibilityHandoff.ResultLine(true) + "\n", []));

        var report = await Run(proc.Inner, "--check", TimeSpan.FromSeconds(5), new InstantTimers(), proc);

        Assert.True(report.Trusted);
        Assert.Equal(Path.GetFileNameWithoutExtension(PlistPath), report.Lingering);
        Assert.False(File.Exists(PlistPath));
        Assert.False(File.Exists(LogPath));
    }

    [Fact]
    public async Task A_finished_bootout_leaves_nothing_lingering()
    {
        var report = await Run(Launchctl(AccessibilityHandoff.ResultLine(true) + "\n", []), "--check", TimeSpan.FromSeconds(5));

        Assert.Null(report.Lingering);
    }

    // A launchctl whose bootout, once the job is bootstrapped, never returns until it is cancelled; everything else goes
    // to the fake. The bootout LoadAsync runs before bootstrapping answers at once.
    private sealed class HungBootout(FakeProc inner) : IProc
    {
        private bool _bootstrapped;

        public FakeProc Inner => inner;

        public Ran Run(ProcRequest request) => inner.Run(request);

        public async Task<Ran> RunAsync(ProcRequest request, CancellationToken cancellationToken = default)
        {
            _bootstrapped |= request.Argv is ["launchctl", "bootstrap", ..];
            if (_bootstrapped && request.Argv is ["launchctl", "bootout", ..])
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }

            return await inner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    // Every timer fires at once, so the bootout's time limit passes without a real wait.
    private sealed class InstantTimers : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    // Each reading is a minute after the last, so any deadline under that has passed by the second reading.
    private sealed class JumpingClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => _now = _now.AddMinutes(1);
    }
}
