using System.Text;
using Rig.Core.Jobs;
using Rig.Core.Processes;
using Rig.Core.Services;
using Rig.Core.Tests.Fakes;

namespace Rig.Core.Tests.Jobs;

/// <summary>The macOS and Linux tick agents, against a temp folder and a fake <c>launchctl</c> and <c>systemctl</c>.</summary>
public sealed class JobsAgentTests : IDisposable
{
    private readonly TempDir _temp = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private JobsAgentSpec Spec(string rig = "/launch/rig/rig") => new(
        rig,
        "/launch",
        Path.Join(_temp.Path, "jobs"),
        new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = "/usr/bin:/bin", ["CODE_ROOT"] = "/code" });

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void The_command_is_a_scheduled_tick_of_the_given_rig()
    {
        Assert.Equal(["/r/rig", "jobs", "run", "--trigger", "tick", "--scheduled"], Spec("/r/rig").Command);
    }

    [Fact]
    public void The_environment_carries_the_roots_and_the_shell_variables_that_are_set()
    {
        var shell = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = "/usr/bin",
            ["DOTNET_ROOT"] = "/home/u/dotnet",
            ["XDG_DATA_HOME"] = string.Empty,
            ["SECRET"] = "x",
        };

        var environment = JobsAgentSpec.EnvironmentFor("/home/u/Work", "/home/u", "/traces", shell.GetValueOrDefault);

        Assert.Equal(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["CODE_ROOT"] = "/home/u/Work",
                ["HOME"] = "/home/u",
                ["SHARED_UTILITIES_TRACE_HOME"] = "/traces",
                ["PATH"] = "/usr/bin",
                ["DOTNET_ROOT"] = "/home/u/dotnet",
            },
            environment);
    }

    [Fact]
    public void The_plist_runs_the_tick_in_the_background_at_load_and_every_tick()
    {
        var xml = Encoding.UTF8.GetString(LaunchdJobsAgent.Plist(Spec()));

        Assert.Equal(Spec().Command, Rig.Core.Services.Plist.ProgramArguments(xml));
        Assert.Contains("<key>Label</key>\n\t<string>dev.rtkelly.rig.jobs</string>", xml, StringComparison.Ordinal);
        Assert.Contains("<key>StartInterval</key>\n\t<integer>900</integer>", xml, StringComparison.Ordinal);
        Assert.Contains("<key>RunAtLoad</key>\n\t<true/>", xml, StringComparison.Ordinal);
        Assert.Contains("<key>Nice</key>\n\t<integer>10</integer>", xml, StringComparison.Ordinal);
        Assert.Contains("<key>ProcessType</key>\n\t<string>Background</string>", xml, StringComparison.Ordinal);
        Assert.Contains("<key>WorkingDirectory</key>\n\t<string>/launch</string>", xml, StringComparison.Ordinal);
        Assert.Contains($"<string>{Path.Join(_temp.Path, "jobs", "launchd.log")}</string>", xml, StringComparison.Ordinal);
        Assert.Contains("<key>PATH</key>\n\t\t<string>/usr/bin:/bin</string>", xml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not xml")]
    [InlineData("<plist><dict><key>Label</key><string>x</string></dict></plist>")]
    [InlineData("<plist><dict><key>ProgramArguments</key><string>x</string></dict></plist>")]
    public void A_plist_without_program_arguments_reads_as_none(string xml)
    {
        Assert.Empty(Rig.Core.Services.Plist.ProgramArguments(xml));
    }

    [Fact]
    public async Task The_launch_agent_is_missing_current_or_elsewhere_by_its_program_arguments()
    {
        var agents = _temp.Folder("Agents");
        var agent = new LaunchdJobsAgent(_ => throw new InvalidOperationException("no launchctl here"), agents);
        var path = Path.Join(agents, "dev.rtkelly.rig.jobs.plist");

        Assert.Equal(JobsAgentState.Missing, await agent.StateAsync(Spec(), Token));
        await File.WriteAllBytesAsync(path, LaunchdJobsAgent.Plist(Spec()), Token);
        Assert.Equal(JobsAgentState.Current, await agent.StateAsync(Spec(), Token));
        Assert.Equal(JobsAgentState.Elsewhere, await agent.StateAsync(Spec("/current/rig/rig"), Token));
        Assert.Equal([(path, Encoding.UTF8.GetString(LaunchdJobsAgent.Plist(Spec())))], agent.Render(Spec()));
        Assert.Equal("dev.rtkelly.rig.jobs", agent.Name);
    }

    [Fact]
    public async Task Installing_the_launch_agent_creates_the_log_folder_and_bootstraps_the_plist()
    {
        var agents = _temp.Folder("Agents");
        var proc = new FakeProc().Answer(new Ran(0, string.Empty, string.Empty), "launchctl");
        var agent = new LaunchdJobsAgent(_ => Task.FromResult(new Launchd(proc, agents, "gui/501")), agents);
        var path = Path.Join(agents, "dev.rtkelly.rig.jobs.plist");

        await agent.InstallAsync(Spec(), Token);

        Assert.True(Directory.Exists(Spec().LogDir));
        Assert.Equal(LaunchdJobsAgent.Plist(Spec()), await File.ReadAllBytesAsync(path, Token));
        Assert.Equal(["launchctl", "bootstrap", "gui/501", path], proc.Requests[^1].Argv);
        Assert.True(await agent.RemoveAsync(Token));
        Assert.False(File.Exists(path));
        Assert.False(await agent.RemoveAsync(Token));
    }

    [Fact]
    public void The_service_runs_one_niced_tick_and_appends_to_the_jobs_logs()
    {
        var logs = Path.Join(_temp.Path, "jobs");

        Assert.Equal(
            "[Unit]\nDescription=rig jobs tick\n\n[Service]\nType=oneshot\n"
            + "ExecStart=/launch/rig/rig jobs run --trigger tick --scheduled\n"
            + "WorkingDirectory=/launch\n"
            + "Environment=CODE_ROOT=/code\nEnvironment=PATH=/usr/bin:/bin\n"
            + "Nice=10\nIOSchedulingClass=idle\n"
            + $"StandardOutput=append:{Path.Join(logs, "systemd.log")}\n"
            + $"StandardError=append:{Path.Join(logs, "systemd-error.log")}\n",
            SystemdJobsAgent.Service(Spec()));
    }

    [Fact]
    public void Exec_start_takes_the_executable_literally_and_the_working_directory_whole()
    {
        var spec = new JobsAgentSpec("/My Code/$rig", "/My Code/100%", "/logs", new Dictionary<string, string>(StringComparer.Ordinal));

        var service = SystemdJobsAgent.Service(spec);

        Assert.Contains("ExecStart=\"/My Code/$rig\" jobs run --trigger tick --scheduled\n", service, StringComparison.Ordinal);
        Assert.Contains("WorkingDirectory=/My Code/100%%\n", service, StringComparison.Ordinal);
    }

    [Fact]
    public void The_timer_starts_after_sign_in_and_repeats_every_tick()
    {
        Assert.Equal(
            "[Unit]\nDescription=rig jobs tick every 15 minutes\n\n[Timer]\nOnStartupSec=1min\nOnUnitInactiveSec=15min\n\n[Install]\nWantedBy=timers.target\n",
            SystemdJobsAgent.Timer());
    }

    [Theory]
    [InlineData("/plain/path", "/plain/path")]
    [InlineData("50%", "50%%")]
    [InlineData("/My Code/rig", "\"/My Code/rig\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData("it's", "\"it's\"")]
    [InlineData("a\\b", "\"a\\\\b\"")]
    public void Values_are_quoted_as_systemd_reads_them(string value, string quoted)
    {
        Assert.Equal(quoted, SystemdJobsAgent.Quote(value));
    }

    [Fact]
    public async Task The_timer_is_missing_current_or_elsewhere_by_its_exec_start()
    {
        var units = Path.Join(_temp.Path, "units");
        var agent = new SystemdJobsAgent(new FakeProc(), units);

        Assert.Equal(JobsAgentState.Missing, await agent.StateAsync(Spec(), Token));
        Directory.CreateDirectory(units);
        await File.WriteAllTextAsync(Path.Join(units, "rig-jobs.service"), SystemdJobsAgent.Service(Spec()), Token);
        Assert.Equal(JobsAgentState.Missing, await agent.StateAsync(Spec(), Token));
        await File.WriteAllTextAsync(Path.Join(units, "rig-jobs.timer"), SystemdJobsAgent.Timer(), Token);
        Assert.Equal(JobsAgentState.Current, await agent.StateAsync(Spec(), Token));
        Assert.Equal(JobsAgentState.Elsewhere, await agent.StateAsync(Spec("/current/rig/rig"), Token));
    }

    [Fact]
    public async Task Installing_the_timer_writes_both_units_reloads_and_enables_it()
    {
        var units = Path.Join(_temp.Path, "units");
        var proc = new FakeProc().Answer(new Ran(0, string.Empty, string.Empty), "systemctl");
        var agent = new SystemdJobsAgent(proc, units);

        await agent.InstallAsync(Spec(), Token);

        Assert.Equal(SystemdJobsAgent.Service(Spec()), await File.ReadAllTextAsync(Path.Join(units, "rig-jobs.service"), Token));
        Assert.Equal(SystemdJobsAgent.Timer(), await File.ReadAllTextAsync(Path.Join(units, "rig-jobs.timer"), Token));
        Assert.True(Directory.Exists(Spec().LogDir));
        Assert.Equal(
            [["systemctl", "--user", "daemon-reload"], ["systemctl", "--user", "enable", "--now", "rig-jobs.timer"]],
            proc.Requests.Select(request => request.Argv.ToArray()));
        Assert.Equal([Path.Join(units, "rig-jobs.service"), Path.Join(units, "rig-jobs.timer")], agent.Render(Spec()).Select(file => file.Path));
    }

    [Fact]
    public async Task A_refused_enable_throws()
    {
        var proc = new FakeProc()
            .Answer(new Ran(0, string.Empty, string.Empty), "systemctl")
            .Answer(new Ran(1, string.Empty, "Failed to connect to bus"), "systemctl", "--user", "enable");

        var error = await Assert.ThrowsAsync<ProcException>(() => new SystemdJobsAgent(proc, Path.Join(_temp.Path, "units")).InstallAsync(Spec(), Token));

        Assert.Contains("enable", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removing_the_timer_disables_it_even_when_systemd_has_forgotten_it_and_deletes_both_units()
    {
        var units = Path.Join(_temp.Path, "units");
        var proc = new FakeProc()
            .Answer(new Ran(0, string.Empty, string.Empty), "systemctl")
            .Answer(new Ran(1, string.Empty, "not loaded"), "systemctl", "--user", "disable");
        var agent = new SystemdJobsAgent(proc, units);
        Assert.False(await agent.RemoveAsync(Token));
        await agent.InstallAsync(Spec(), Token);
        proc.Requests.Clear();

        Assert.True(await agent.RemoveAsync(Token));

        Assert.False(File.Exists(Path.Join(units, "rig-jobs.service")));
        Assert.False(File.Exists(Path.Join(units, "rig-jobs.timer")));
        Assert.Equal(
            [
                ["systemctl", "--user", "disable", "--now", "rig-jobs.timer"],
                ["systemctl", "--user", "stop", "rig-jobs.service"],
                ["systemctl", "--user", "daemon-reload"],
            ],
            proc.Requests.Select(request => request.Argv.ToArray()));
    }

    [Fact]
    public async Task A_refused_service_stop_keeps_the_units()
    {
        var units = Path.Join(_temp.Path, "units");
        var proc = new FakeProc().Answer(new Ran(0, string.Empty, string.Empty), "systemctl");
        var agent = new SystemdJobsAgent(proc, units);
        await agent.InstallAsync(Spec(), Token);
        proc.Answer(new Ran(1, string.Empty, "Access denied"), "systemctl", "--user", "stop");

        _ = await Assert.ThrowsAsync<ProcException>(() => agent.RemoveAsync(Token));

        Assert.True(File.Exists(Path.Join(units, "rig-jobs.service")));
        Assert.True(File.Exists(Path.Join(units, "rig-jobs.timer")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void The_units_folder_defaults_to_dot_config(string? xdgConfigHome)
    {
        Assert.Equal(Path.Join("/home/u", ".config", "systemd", "user"), SystemdJobsAgent.UnitsDir(xdgConfigHome, "/home/u"));
    }

    [Fact]
    public void The_units_folder_follows_xdg_config_home()
    {
        Assert.Equal(Path.Join("/cfg", "systemd", "user"), SystemdJobsAgent.UnitsDir("/cfg", "/home/u"));
    }
}
