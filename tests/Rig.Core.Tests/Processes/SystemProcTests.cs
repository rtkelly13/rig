using System.Diagnostics;
using Rig.Core.Processes;

namespace Rig.Core.Tests.Processes;

/// <summary>Real processes. git is on every CI runner and dev machine, so it stands in for "a program".</summary>
public sealed class SystemProcTests
{
    // Exits 1 and writes nothing. An attached child writes to the test host's own streams, and a host that has closed
    // them (Stryker's test server does) kills a child that writes, so its exit code would be the signal's.
    private static readonly string[] SilentFailure = ["git", "config", "--get", "rig.no-such-key"];

    private readonly SystemProc _proc = new();

    [Theory]
    [InlineData(new[] { @"C:\npm\opencode.cmd", "models" }, true, "/d /s /c \"C:\\npm\\opencode.cmd models\"")]
    [InlineData(new[] { @"C:\npm\codex.CMD", "fix a & b", "", "say \"hi\"" }, true, "/d /s /c \"C:\\npm\\codex.CMD \"fix a & b\" \"\" \"say \"\"hi\"\"\"\"")]
    [InlineData(new[] { @"C:\Program Files\x.bat" }, true, "/d /s /c \"\"C:\\Program Files\\x.bat\"\"")]
    [InlineData(new[] { "opencode.exe", "models" }, true, null)]
    [InlineData(new[] { "/usr/bin/opencode.cmd" }, false, null)]
    public void A_windows_batch_file_runs_through_cmd(string[] argv, bool windows, string? line) =>
        Assert.Equal(line, SystemProc.BatchLine(argv, windows));

    [Fact]
    public async Task Captures_standard_output()
    {
        var ran = await _proc.RunAsync(new ProcRequest(["git", "--version"]), TestContext.Current.CancellationToken);

        Assert.True(ran.Ok);
        Assert.StartsWith("git version", ran.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reports_a_failing_exit_code_without_throwing()
    {
        var ran = await _proc.RunAsync(new ProcRequest(["git", "not-a-command"]), TestContext.Current.CancellationToken);

        Assert.Equal(1, ran.Code);
        Assert.Contains("not-a-command", ran.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_attached_process_keeps_its_exit_code()
    {
        var ran = await _proc.RunAsync(new ProcRequest(SilentFailure) { Attached = true }, TestContext.Current.CancellationToken);

        Assert.Equal(1, ran.Code);
    }

    [Theory]
    [InlineData("--version")] // writes to standard output
    [InlineData("not-a-command")] // writes to standard error
    public async Task An_attached_process_s_output_is_not_captured(string argument)
    {
        var ran = await _proc.RunAsync(new ProcRequest(["git", argument]) { Attached = true }, TestContext.Current.CancellationToken);

        Assert.Equal((string.Empty, string.Empty), (ran.Out, ran.Err));
    }

    [Fact]
    public async Task An_attached_process_cannot_be_given_stdin_text()
    {
        var request = new ProcRequest(["git", "--version"]) { Attached = true, StdinText = "x" };

        await Assert.ThrowsAsync<ArgumentException>(() => _proc.RunAsync(request, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_process_on_the_console_s_input_still_has_its_output_captured()
    {
        var ran = await _proc.RunAsync(new ProcRequest(["git", "--version"]) { ConsoleInput = true }, TestContext.Current.CancellationToken);

        Assert.StartsWith("git version", ran.Out, StringComparison.Ordinal);
        Assert.Empty(ran.Err);
    }

    [Fact]
    public async Task A_process_on_the_console_s_input_cannot_be_given_stdin_text()
    {
        var request = new ProcRequest(["git", "--version"]) { ConsoleInput = true, StdinText = "x" };

        await Assert.ThrowsAsync<ArgumentException>(() => _proc.RunAsync(request, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_missing_program_is_127()
    {
        var ran = await _proc.RunAsync(new ProcRequest(["rig-no-such-program"]), TestContext.Current.CancellationToken);

        Assert.Equal(Ran.NotFound, ran.Code);
        Assert.Equal("rig-no-such-program is not on PATH", ran.Err);
    }

    [Fact]
    public async Task Writes_stdin_text()
    {
        var ran = await _proc.RunAsync(
            new ProcRequest(["git", "hash-object", "--stdin"]) { StdinText = "hello\n" },
            TestContext.Current.CancellationToken);

        Assert.Equal("ce013625030ba8dba906f756967f9e9ca394464a", ran.OutOrEmpty);
    }

    [Fact]
    public async Task Adds_to_the_inherited_environment()
    {
        var ran = await _proc.RunAsync(
            new ProcRequest(["git", "config", "--get", "rig.test"])
            {
                Environment = new Dictionary<string, string>
                {
                    ["GIT_CONFIG_COUNT"] = "1",
                    ["GIT_CONFIG_KEY_0"] = "rig.test",
                    ["GIT_CONFIG_VALUE_0"] = "yes",
                },
            },
            TestContext.Current.CancellationToken);

        Assert.Equal("yes", ran.OutOrEmpty);
    }

    [Fact]
    public async Task Runs_in_the_working_directory()
    {
        using var dir = new TempDir();

        var ran = await _proc.RunAsync(new ProcRequest(["git", "init", "-q", "."]) { WorkingDirectory = dir.Path }, TestContext.Current.CancellationToken);

        Assert.True(ran.Ok, ran.Err);
        Assert.True(Directory.Exists(Path.Combine(dir.Path, ".git")));
    }

    [Fact]
    public async Task A_timeout_still_fires_when_a_grandchild_holds_the_output_open()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh(1) is a Unix program.");

        // sh exits at once, but the background sleep inherits stdout, so the output never reaches EOF.
        var ran = await _proc.RunAsync(
            new ProcRequest(["sh", "-c", "sleep 30 &"]) { Timeout = TimeSpan.FromMilliseconds(500) },
            TestContext.Current.CancellationToken);

        Assert.Equal(Ran.TimedOut, ran.Code);
    }

    [Fact]
    public async Task A_timeout_stops_the_process_and_is_124()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sleep(1) is a Unix program.");

        var ran = await _proc.RunAsync(
            new ProcRequest(["sleep", "10"]) { Timeout = TimeSpan.FromMilliseconds(200) },
            TestContext.Current.CancellationToken);

        Assert.Equal(Ran.TimedOut, ran.Code);
        Assert.Equal("sleep timed out after 0s", ran.Err);
    }

    [Fact]
    public async Task Stdin_larger_than_a_pipe_is_echoed_without_deadlock()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "cat(1) is a Unix program.");
        var text = new string('x', 1 << 20);

        var ran = await _proc.RunAsync(
            new ProcRequest(["cat"]) { StdinText = text, Timeout = TimeSpan.FromSeconds(30) },
            TestContext.Current.CancellationToken);

        Assert.True(ran.Ok);
        Assert.Equal(text.Length, ran.Out.Length);
    }

    [Fact]
    public async Task The_timeout_covers_a_child_that_neither_reads_nor_exits()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sleep(1) is a Unix program.");
        var watch = Stopwatch.StartNew();

        var ran = await _proc.RunAsync(
            new ProcRequest(["sleep", "30"]) { StdinText = new string('x', 1 << 20), Timeout = TimeSpan.FromMilliseconds(200) },
            TestContext.Current.CancellationToken);

        Assert.Equal(Ran.TimedOut, ran.Code);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Input_the_child_never_reads_is_not_an_error()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "true(1) is a Unix program.");

        var ran = await _proc.RunAsync(
            new ProcRequest(["true"]) { StdinText = new string('x', 1 << 20) },
            TestContext.Current.CancellationToken);

        Assert.True(ran.Ok);
    }

    [Fact]
    public async Task Caller_cancellation_stops_the_child_and_propagates()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh(1) is a Unix program.");
        using var dir = new TempDir();
        var marker = Path.Combine(dir.Path, "still-running");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _proc.RunAsync(new ProcRequest(["sh", "-c", $"sleep 1; touch '{marker}'"]), cancel.Token));

        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Records_a_span_per_call()
    {
        using var spans = new RecordedSpans(SystemProc.Source.Name);

        await _proc.RunAsync(new ProcRequest(["git", "not-a-command"]), TestContext.Current.CancellationToken);
        await _proc.RunAsync(new ProcRequest(["git", "--version"]), TestContext.Current.CancellationToken);

        var mine = spans.Stopped.Where(s => (s.GetTagItem("process.command_args") as string)?.StartsWith("git ", StringComparison.Ordinal) == true).ToList();
        Assert.Contains(mine, s => s.Status == ActivityStatusCode.Error && (int)s.GetTagItem("process.exit.code")! == 1);
        Assert.Contains(mine, s => s.Status == ActivityStatusCode.Unset && (int)s.GetTagItem("process.exit.code")! == 0);
    }

    [Fact]
    public async Task Records_the_working_directory_it_runs_in()
    {
        using var dir = new TempDir();
        using var spans = new RecordedSpans(SystemProc.Source.Name);

        await _proc.RunAsync(new ProcRequest(["git", "--version"]) { WorkingDirectory = dir.Path }, TestContext.Current.CancellationToken);

        var span = Assert.Single(spans.Stopped);
        Assert.Equal(dir.Path, span.GetTagItem("process.cwd"));
        Assert.Equal("git --version", span.GetTagItem("process.command_args"));
    }

    [Fact]
    public void Records_this_process_s_working_directory_when_none_is_given()
    {
        using var spans = new RecordedSpans(SystemProc.Source.Name);

        _ = _proc.Run(new ProcRequest(["git", "--version"]));

        Assert.Equal(Environment.CurrentDirectory, Assert.Single(spans.Stopped).GetTagItem("process.cwd"));
    }

    [Fact]
    public void Run_captures_standard_output()
    {
        var ran = _proc.Run(new ProcRequest(["git", "--version"]));

        Assert.True(ran.Ok);
        Assert.StartsWith("git version", ran.Out, StringComparison.Ordinal);
        Assert.Empty(ran.Err);
    }

    [Fact]
    public void Run_reports_a_failing_exit_code_and_its_errors()
    {
        var ran = _proc.Run(new ProcRequest(["git", "not-a-command"]));

        Assert.Equal(1, ran.Code);
        Assert.Contains("not-a-command", ran.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_gives_a_missing_program_127()
    {
        var ran = _proc.Run(new ProcRequest(["rig-no-such-program"]));

        Assert.Equal(Ran.NotFound, ran.Code);
        Assert.Equal("rig-no-such-program is not on PATH", ran.Err);
    }

    [Fact]
    public void Run_writes_stdin_text()
    {
        var ran = _proc.Run(new ProcRequest(["git", "hash-object", "--stdin"]) { StdinText = "hello\n" });

        Assert.Equal("ce013625030ba8dba906f756967f9e9ca394464a", ran.OutOrEmpty);
    }

    [Fact]
    public void Run_runs_in_the_working_directory_with_the_added_environment()
    {
        using var dir = new TempDir();

        var ran = _proc.Run(new ProcRequest(["git", "config", "--get", "rig.test"])
        {
            WorkingDirectory = dir.Path,
            Environment = new Dictionary<string, string>
            {
                ["GIT_CONFIG_COUNT"] = "1",
                ["GIT_CONFIG_KEY_0"] = "rig.test",
                ["GIT_CONFIG_VALUE_0"] = "yes",
            },
        });

        Assert.Equal("yes", ran.OutOrEmpty);
    }

    [Fact]
    public void Run_keeps_an_attached_process_s_exit_code()
    {
        var ran = _proc.Run(new ProcRequest(SilentFailure) { Attached = true });

        Assert.Equal(1, ran.Code);
    }

    [Theory]
    [InlineData("--version")] // writes to standard output
    [InlineData("not-a-command")] // writes to standard error
    public void Run_does_not_capture_an_attached_process_s_output(string argument)
    {
        var ran = _proc.Run(new ProcRequest(["git", argument]) { Attached = true });

        Assert.Equal((string.Empty, string.Empty), (ran.Out, ran.Err));
    }

    [Fact]
    public void Run_still_captures_the_output_of_a_process_on_the_console_s_input()
    {
        var ran = _proc.Run(new ProcRequest(["git", "--version"]) { ConsoleInput = true });

        Assert.StartsWith("git version", ran.Out, StringComparison.Ordinal);
        Assert.Empty(ran.Err);
    }

    [Fact]
    public void Run_cannot_give_a_process_on_the_console_stdin_text() =>
        Assert.Throws<ArgumentException>(() => _proc.Run(new ProcRequest(["git", "--version"]) { Attached = true, StdinText = "x" }));

    [Fact]
    public void Run_stops_a_process_at_its_timeout_and_gives_124()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sleep(1) is a Unix program.");
        var watch = Stopwatch.StartNew();

        var ran = _proc.Run(new ProcRequest(["sleep", "10"]) { Timeout = TimeSpan.FromMilliseconds(200) });

        Assert.Equal(Ran.TimedOut, ran.Code);
        Assert.Equal("sleep timed out after 0s", ran.Err);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    [Fact]
    public void Run_times_out_when_a_grandchild_holds_the_output_open()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh(1) is a Unix program.");

        // sh exits at once, but the background sleep inherits stdout, so the output never reaches EOF.
        var ran = _proc.Run(new ProcRequest(["sh", "-c", "sleep 30 &"]) { Timeout = TimeSpan.FromMilliseconds(500) });

        Assert.Equal(Ran.TimedOut, ran.Code);
    }

    [Fact]
    public void Run_echoes_stdin_larger_than_a_pipe_without_deadlock()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "cat(1) is a Unix program.");
        var text = new string('x', 1 << 20);

        var ran = _proc.Run(new ProcRequest(["cat"]) { StdinText = text, Timeout = TimeSpan.FromSeconds(30) });

        Assert.True(ran.Ok);
        Assert.Equal(text, ran.Out);
    }

    [Fact]
    public void Run_drains_large_output_and_errors_together_without_deadlock()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh(1) is a Unix program.");

        // Each stream is far past a pipe's buffer, and the errors come only after all the output has been written.
        var ran = _proc.Run(new ProcRequest(["sh", "-c", "head -c 1048576 /dev/zero | tr '\\0' o; head -c 1048576 /dev/zero | tr '\\0' e >&2"])
        {
            Timeout = TimeSpan.FromSeconds(30),
        });

        Assert.True(ran.Ok, ran.Err.Length > 200 ? ran.Err[..200] : ran.Err);
        Assert.Equal(new string('o', 1 << 20), ran.Out);
        Assert.Equal(new string('e', 1 << 20), ran.Err);
    }

    [Fact]
    public void Run_times_out_a_child_that_neither_reads_nor_exits()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sleep(1) is a Unix program.");
        var watch = Stopwatch.StartNew();

        var ran = _proc.Run(new ProcRequest(["sleep", "30"]) { StdinText = new string('x', 1 << 20), Timeout = TimeSpan.FromMilliseconds(200) });

        Assert.Equal(Ran.TimedOut, ran.Code);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"took {watch.Elapsed}");
    }

    [Fact]
    public void Run_ignores_input_the_child_never_reads()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "true(1) is a Unix program.");

        var ran = _proc.Run(new ProcRequest(["true"]) { StdinText = new string('x', 1 << 20) });

        Assert.True(ran.Ok);
    }

    [Fact]
    public void Run_records_a_span_per_call()
    {
        using var spans = new RecordedSpans(SystemProc.Source.Name);

        _ = _proc.Run(new ProcRequest(["git", "not-a-sync-command"]));
        _ = _proc.Run(new ProcRequest(["git", "--version", "--build-options"]));
        _ = _proc.Run(new ProcRequest(["rig-no-such-sync-program"]));

        Assert.Contains(spans.Stopped, s => Args(s) == "git not-a-sync-command" && s.Status == ActivityStatusCode.Error && Code(s) == 1);
        Assert.Contains(spans.Stopped, s => Args(s) == "git --version --build-options" && s.Status == ActivityStatusCode.Unset && Code(s) == 0);
        Assert.Contains(spans.Stopped, s => Args(s) == "rig-no-such-sync-program" && s.Status == ActivityStatusCode.Error && Code(s) == Ran.NotFound);

        static string? Args(Activity span) => span.GetTagItem("process.command_args") as string;
        static int Code(Activity span) => (int)span.GetTagItem("process.exit.code")!;
    }
}
