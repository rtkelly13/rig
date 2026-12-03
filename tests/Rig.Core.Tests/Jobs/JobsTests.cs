using Rig.Core.Jobs;
using Rig.Core.Processes;
using Rig.Core.Runtime;
using Rig.Core.Tests.Fakes;
using Rig.Core.Workspace;

namespace Rig.Core.Tests.Jobs;

/// <summary>The pieces of <c>Rig.Core.Jobs</c> the oracle does not reach: times, paths, the scheduler and machine config.</summary>
public sealed class JobsTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("2026-11-12", "2026-11-12T00:00:00.0000000")]
    [InlineData("2026-11-12T09", "2026-11-12T09:00:00.0000000")]
    [InlineData("2026-11-12 09:30Z", "2026-11-12T09:30:00.0000000+00:00")]
    [InlineData("2026-11-12T093015+0130", "2026-11-12T09:30:15.0000000+01:30")]
    [InlineData("2026-11-12T09:30:15.1234567-05:00", "2026-11-12T09:30:15.1234560-05:00")]
    [InlineData("2026-11-12T09:30:15,5+00", "2026-11-12T09:30:15.5000000+00:00")]
    public void An_iso_time_reads_as_recorded(string text, string expected)
    {
        var parsed = IsoStamp.Parse(text);

        Assert.NotNull(parsed);
        Assert.Equal(expected, expected.Length > 27 ? parsed.Value.ToString("o") : parsed.Value.DateTime.ToString("o"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a time")]
    [InlineData("2026-13-01")]
    [InlineData("2026-02-30T09:00")]
    [InlineData("2026-11-12T25:00")]
    [InlineData("2026-11-12Z")]
    [InlineData("20261112")]
    public void Anything_else_is_not_a_time(string text)
    {
        Assert.Null(IsoStamp.Parse(text));
    }

    [Fact]
    public void An_outcome_built_with_a_bad_start_says_so_when_asked()
    {
        Assert.Throws<InvalidOperationException>(() => new Outcome("yesterday", 1, 0, "tick").StartedAt);
    }

    [Fact]
    public void Boot_time_is_uptime_back_on_windows_and_the_epoch_elsewhere()
    {
        var now = new DateTimeOffset(2026, 11, 12, 9, 0, 0, TimeSpan.Zero);

        Assert.Equal(now.AddHours(-2), BootTime.At(now, TimeSpan.FromHours(2), windows: true));
        Assert.Equal(DateTimeOffset.UnixEpoch, BootTime.At(now, TimeSpan.FromHours(2), windows: false));
    }

    [Fact]
    public async Task A_task_is_registered_when_schtasks_query_finds_it()
    {
        var proc = new FakeProc()
            .Answer(new Ran(0, string.Empty, string.Empty), "schtasks", "/Query", "/TN", CoordinatorTasks.Logon)
            .Answer(new Ran(1, string.Empty, "ERROR: not found"), "schtasks", "/Query", "/TN", CoordinatorTasks.Tick);
        using var scratch = new TempDir();
        var tasks = new Schtasks(proc, scratch.Path);

        Assert.True(await tasks.ExistsAsync(CoordinatorTasks.Logon, TestContext.Current.CancellationToken));
        Assert.False(await tasks.ExistsAsync(CoordinatorTasks.Tick, TestContext.Current.CancellationToken));
        Assert.Equal(["schtasks", "/Query", "/TN", CoordinatorTasks.Logon], proc.Requests[0].Argv);
    }

    [Fact]
    public async Task Deleting_a_task_reports_schtasks_success_and_preserves_the_whole_name()
    {
        var proc = new FakeProc().Answer(new Ran(0, string.Empty, string.Empty), "schtasks");
        using var scratch = new TempDir();
        var tasks = new Schtasks(proc, scratch.Path);

        Assert.True(await tasks.DeleteAsync(CoordinatorTasks.Guard, TestContext.Current.CancellationToken));
        Assert.Equal(["schtasks", "/Delete", "/TN", CoordinatorTasks.Guard, "/F"], Assert.Single(proc.Requests).Argv);

        proc.Answer(new Ran(1, string.Empty, "not found"), "schtasks");
        Assert.False(await tasks.DeleteAsync(CoordinatorTasks.Guard, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_plan_lives_under_appdata_on_windows_and_the_config_folder_elsewhere()
    {
        Assert.Equal(Path.Join("/appdata", "workspace-manager", "windows-workspace.json"), JobRegistry.DefaultPlanPath("/appdata", "/home", windows: true));
        Assert.Equal(Path.Join("/home", ".config", "workspace-manager", "windows-workspace.json"), JobRegistry.DefaultPlanPath(string.Empty, "/home", windows: true));
        Assert.Equal(Path.Join("/home", ".config", "workspace-manager", "windows-workspace.json"), JobRegistry.DefaultPlanPath("/appdata", "/home", windows: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_jobs_rig_is_the_checkouts_published_one(bool windows)
    {
        var env = new JobsEnvironment(RuntimeManager.PublishedFolder("/copy"), "plan", null, "/code/personal", [], "feed", "orca", windows);
        Assert.Equal(RuntimeManager.Published("/copy", "rig", windows), env.Script("rig"));
        Assert.DoesNotContain(".venv", env.Script("rig"), StringComparison.Ordinal);
    }

    [Fact]
    public void On_windows_scripts_carry_exe_and_estate_roots_compare_without_case()
    {
        var env = new JobsEnvironment("/rig/Scripts", "plan", "/Code/work/workspace", "/code/personal", ["/CODE/work", "/elsewhere/work"], "feed", "orca", Windows: true);

        Assert.Equal(Path.Join("/rig/Scripts", "rig.exe"), env.Script("rig"));
        Assert.Equal([env.CodeRoot, "/elsewhere/work"], env.EstateRoots);
    }

    [Fact]
    public void Off_windows_case_tells_estate_roots_apart()
    {
        var env = new JobsEnvironment("/rig/bin", "plan", "/Code/work/ws", "/code/personal", ["work"], "feed", "orca", Windows: false);

        Assert.Equal([env.CodeRoot, "work", "/Code/work/ws"], env.EstateRoots);
        Assert.Equal(Path.Join("/rig/bin", "rig"), env.Script("rig"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Restore_and_align_are_scheduled_only_on_windows(bool windows)
    {
        var env = new JobsEnvironment("/rig/bin", "plan", null, "/code/personal", [], "feed", "orca", windows);

        var names = JobRegistry.Default(env).Select(job => job.Name).ToList();

        Assert.Equal(windows, names.Contains("restore"));
        Assert.Equal(windows, names.Contains("align"));
        Assert.Contains("chrome-relieve", names);
    }

    [Fact]
    public void The_orca_worktrees_job_runs_daily_after_estate_sync()
    {
        var env = new JobsEnvironment("/rig/bin", "/plan", null, "/code/personal", [], "feed", "/orca", Windows: false);
        var jobs = JobRegistry.Default(env);

        var job = Assert.Single(jobs, candidate => candidate.Name == "estate-orca-worktrees");
        Assert.Equal(
            [Path.Join("/rig/bin", "rig"), "estate", "orca-worktrees", "--all", "--apply", "--orca-data", "/orca"],
            job.Argv);
        Assert.Equal([JobTrigger.Logon, JobTrigger.Tick], job.Triggers.Order());
        Assert.Equal(JobCadence.Daily, job.Cadence);
        Assert.Equal(15, job.TimeoutMinutes);
        Assert.Equal([JobRegistry.OrcaUnavailable], job.RetryExitCodes.Order());

        var names = jobs.Select(candidate => candidate.Name).ToList();
        Assert.True(names.IndexOf("estate-sync") < names.IndexOf("estate-orca-worktrees"));
    }

    [Fact]
    public void The_workspace_paths_need_a_workspace_repo()
    {
        var env = new JobsEnvironment("/rig/bin", "plan", null, "/code/personal", [], "feed", "orca", Windows: false);

        Assert.Throws<InvalidOperationException>(() => env.WorkspacePython);
    }

    [Theory]
    [InlineData("""{"tools": {"estate": {"workspace_repo": "work/workspace"}}}""", "work/workspace")]
    [InlineData("""{"tools": {"estate": {"workspace_repo": "  /abs/ws  "}}}""", "/abs/ws")]
    [InlineData("""{"tools": {"estate": {"workspace_repo": "~/ws"}}}""", "~/ws")]
    [InlineData("""{"tools": {"estate": {"workspace_repo": "   "}}}""", null)]
    [InlineData("""{"tools": {"estate": {"workspace_repo": 3}}}""", null)]
    [InlineData("""{"tools": {"estate": {}}}""", null)]
    [InlineData("""[]""", null)]
    [InlineData("""not json""", null)]
    public void The_workspace_repo_resolves_as_a_work_folder_does(string config, string? expected)
    {
        var path = Path.Join(_temp.Path, "config.json");
        File.WriteAllText(path, config);

        Assert.Equal(
            expected switch
            {
                null => null,
                "~/ws" => Path.Join("/home", "ws"),
                _ => Path.Combine("/code", expected),
            },
            MachineConfig.WorkspaceRepo(path, "/code", "/home"));
    }
}
