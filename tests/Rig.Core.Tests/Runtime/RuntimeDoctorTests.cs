using System.Text;
using Rig.Core.Jobs;
using Rig.Core.Runtime;

namespace Rig.Core.Tests.Runtime;

/// <summary><see cref="RuntimeDoctor"/>: the pure planner behind <c>rig runtime doctor</c> and <c>rig runtime install</c>.</summary>
public sealed class RuntimeDoctorTests : IDisposable
{
    private const string Sha = "1111222233334444555566667777888899990000";
    private const string Short = "111122223333";

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Root => Path.Join(_temp.Path, "runtime");

    private string LaunchRig => RuntimeManager.Published(RuntimeManager.LaunchFolder(Root), "rig", windows: false);

    private string CopyRig => RuntimeManager.Published(Path.Join(Root, Short), "rig", windows: false);

    private RuntimeFacts Healthy(params InstalledAgent[] agents) =>
        new(Root, Short, MacOS: true, SigningState.Ready, new LaunchCopy(LaunchRig, Exists: true, Sha, Stable: true), agents, AccessibilityState.Trusted);

    [Fact]
    public void Nothing_installed_is_the_only_finding()
    {
        var findings = RuntimeDoctor.Plan(Healthy() with { Current = null, Signing = SigningState.Missing });

        var finding = Assert.Single(findings);
        Assert.Equal("runtime-missing", finding.Id);
        Assert.Equal(RuntimeSeverity.Error, finding.Severity);
        Assert.Equal(RuntimeDoctor.Install, finding.Fix);
        Assert.True(finding.Issue);
    }

    [Theory]
    [InlineData(false, null, "web-stale")] // a host built before it reported its copy
    [InlineData(true, "0123456789ab", "web-stale")] // a host still on an older copy
    [InlineData(true, null, "web-checkout")] // a host run from a checkout: a note, not an issue
    public void A_web_host_not_running_the_current_copy_is_reported_on_every_platform(bool reportsSha, string? sha, string id)
    {
        var finding = Assert.Single(RuntimeDoctor.Plan(new RuntimeFacts(Root, Short, MacOS: false, Web: new RunningWeb("http://127.0.0.1:8090", reportsSha, sha))));

        Assert.Equal((id, id == RuntimeDoctor.WebStale), (finding.Id, finding.Issue && finding.InstallFixes));
    }

    [Fact]
    public void A_web_host_on_the_current_copy_or_not_answering_is_no_finding()
    {
        Assert.Empty(RuntimeDoctor.Plan(new RuntimeFacts(Root, Short, MacOS: false, Web: new RunningWeb("http://127.0.0.1:8090", true, Sha))));
        Assert.Empty(RuntimeDoctor.Plan(new RuntimeFacts(Root, Short, MacOS: false, Web: null)));
    }

    [Theory]
    [InlineData("""{"port": 8090}""", false, null)]
    [InlineData("""{"port": 8090, "sha": null}""", true, null)]
    [InlineData("""{"port": 8090, "sha": "abc"}""", true, "abc")]
    public void A_status_answer_tells_an_older_host_from_a_checkout(string body, bool reportsSha, string? sha) =>
        Assert.Equal(new RunningWeb("http://x", reportsSha, sha), RunningWeb.Parse("http://x", body));

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    public void An_answer_that_is_not_a_status_is_no_host(string body) => Assert.Null(RunningWeb.Parse("http://x", body));

    [Fact]
    public void Off_macOS_an_installed_runtime_has_no_findings() =>
        Assert.Empty(RuntimeDoctor.Plan(new RuntimeFacts(Root, Short, MacOS: false)));

    [Fact]
    public void A_healthy_mac_has_no_findings() => Assert.Empty(RuntimeDoctor.Plan(Healthy()));

    [Theory]
    [InlineData(SigningState.Missing, "signing-missing")]
    [InlineData(SigningState.Untrusted, "signing-untrusted")]
    public void A_missing_or_untrusted_identity_needs_a_terminal(SigningState state, string id)
    {
        var finding = Assert.Single(RuntimeDoctor.Plan(Healthy() with { Signing = state }));

        Assert.Equal(id, finding.Id);
        Assert.StartsWith(RuntimeDoctor.InstallFromTerminal, finding.Fix, StringComparison.Ordinal);
        Assert.True(finding.InstallFixes);
    }

    [Fact]
    public void A_missing_launch_copy_is_an_error_and_hides_agent_findings()
    {
        var agent = new InstalledAgent("com.rtkelly.rig.web", "web.plist", [CopyRig, "web"]);

        var findings = RuntimeDoctor.Plan(Healthy(agent) with { Launch = new LaunchCopy(LaunchRig, Exists: false, null, Stable: false), Accessibility = AccessibilityState.NotChecked });

        var finding = Assert.Single(findings);
        Assert.Equal("launch-missing", finding.Id);
        Assert.Equal(RuntimeSeverity.Error, finding.Severity);
    }

    [Fact]
    public void A_stale_launch_copy_names_both_commits_and_notes_accessibility_is_unchecked()
    {
        var facts = Healthy() with { Launch = new LaunchCopy(LaunchRig, Exists: true, "aaaaaaaaaaaabbbb", Stable: true), Accessibility = AccessibilityState.NotChecked };

        var findings = RuntimeDoctor.Plan(facts);

        Assert.Equal(["launch-stale", "accessibility-unchecked"], findings.Select(finding => finding.Id));
        Assert.Contains("runs aaaaaaaaaaaa, not the current copy 111122223333", findings[0].Message, StringComparison.Ordinal);
        Assert.False(findings[1].Issue);
        Assert.False(RuntimeDoctor.LaunchCurrent(facts));
    }

    [Fact]
    public void A_launch_copy_with_no_recorded_commit_is_stale()
    {
        var findings = RuntimeDoctor.Plan(Healthy() with { Launch = new LaunchCopy(LaunchRig, Exists: true, null, Stable: true), Accessibility = AccessibilityState.NotChecked });

        Assert.Contains("runs an unknown commit", findings[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_full_launch_commit_matches_the_short_current_one()
    {
        Assert.True(RuntimeDoctor.LaunchCurrent(Healthy()));
        Assert.True(RuntimeDoctor.LaunchCurrent(Healthy() with { Current = Sha, Launch = new LaunchCopy(LaunchRig, Exists: true, Short, Stable: true) }));
        Assert.False(RuntimeDoctor.LaunchCurrent(Healthy() with { Current = null }));
    }

    [Fact]
    public void An_ad_hoc_launch_copy_is_fixed_by_install_only_once_signing_is_ready()
    {
        var unsigned = new LaunchCopy(LaunchRig, Exists: true, Sha, Stable: false);

        var ready = Assert.Single(RuntimeDoctor.Plan(Healthy() with { Launch = unsigned }));
        var blocked = RuntimeDoctor.Plan(Healthy() with { Launch = unsigned, Signing = SigningState.Missing });

        Assert.Equal("launch-unsigned", ready.Id);
        Assert.True(ready.InstallFixes);
        Assert.Equal(["signing-missing", "launch-unsigned"], blocked.Select(finding => finding.Id));
        Assert.False(blocked[1].InstallFixes);
        Assert.StartsWith("fix signing first", blocked[1].Fix, StringComparison.Ordinal);
    }

    [Fact]
    public void An_agent_starting_an_installed_copy_should_start_the_launch_copy()
    {
        var copy = new InstalledAgent("com.rtkelly.rig.web", "web.plist", [CopyRig, "web"]);
        var launch = new InstalledAgent(LaunchdJobsAgent.Label, "jobs.plist", [LaunchRig, "jobs"]);
        var checkout = new InstalledAgent("com.rtkelly.rig.dev", "dev.plist", ["/usr/local/bin/dotnet", "run"]);

        var finding = Assert.Single(RuntimeDoctor.Plan(Healthy(copy, launch, checkout)));

        Assert.Equal("agent-not-launch", finding.Id);
        Assert.Equal("com.rtkelly.rig.web", finding.Subject);
        Assert.Equal(LaunchRig, RuntimeDoctor.Target(copy, Root, launchExists: true));
        Assert.Null(RuntimeDoctor.Target(copy, Root, launchExists: false));
        Assert.Null(RuntimeDoctor.Target(launch, Root, launchExists: true));
        Assert.Null(RuntimeDoctor.Target(checkout, Root, launchExists: true));
    }

    [Fact]
    public void Untrusted_accessibility_is_fixed_from_a_terminal()
    {
        var finding = Assert.Single(RuntimeDoctor.Plan(Healthy() with { Accessibility = AccessibilityState.Untrusted }));

        Assert.Equal("accessibility-untrusted", finding.Id);
        Assert.StartsWith(RuntimeDoctor.InstallFromTerminal, finding.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public void No_accessibility_verdict_is_not_something_install_fixes()
    {
        var withDetail = Assert.Single(RuntimeDoctor.Plan(Healthy() with { Accessibility = AccessibilityState.NoAnswer, AccessibilityDetail = " nothing within 30s.\nrig: no such command\n" }));
        var bare = Assert.Single(RuntimeDoctor.Plan(Healthy() with { Accessibility = AccessibilityState.NoAnswer }));

        Assert.Equal("accessibility-unknown", withDetail.Id);
        Assert.False(withDetail.InstallFixes);
        Assert.EndsWith(": nothing within 30s. rig: no such command", withDetail.Message, StringComparison.Ordinal);
        Assert.EndsWith("gave no verdict.", bare.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Severity_names_match_estate_doctor()
    {
        Assert.Equal("error", new RuntimeFinding("a", RuntimeSeverity.Error, "", "", "", false).SeverityName);
        Assert.Equal("warn", new RuntimeFinding("a", RuntimeSeverity.Warn, "", "", "", false).SeverityName);
        Assert.Equal("info", new RuntimeFinding("a", RuntimeSeverity.Info, "", "", "", false).SeverityName);
    }

    [Fact]
    public async Task Repoint_changes_only_the_program_and_the_jobs_agent_then_reads_current()
    {
        var old = new JobsAgentSpec(CopyRig, _temp.Path, _temp.Path, new Dictionary<string, string> { ["PATH"] = "/usr/bin" });
        var xml = new UTF8Encoding(false).GetString(LaunchdJobsAgent.Plist(old));
        var agentsDir = _temp.Folder("agents");
        var plist = Path.Join(agentsDir, LaunchdJobsAgent.Label + ".plist");

        var updated = RuntimeDoctor.Repoint(xml, LaunchRig);
        await File.WriteAllTextAsync(plist, updated, TestContext.Current.CancellationToken);

        Assert.NotNull(updated);
        Assert.Equal(xml.Replace(CopyRig, LaunchRig, StringComparison.Ordinal), updated);
        Assert.Contains("<!DOCTYPE plist", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("[]", updated, StringComparison.Ordinal);
        var agent = new LaunchdJobsAgent(_ => throw new InvalidOperationException("reading state needs no launchd"), agentsDir);
        Assert.Equal(JobsAgentState.Current, await agent.StateAsync(old with { Rig = LaunchRig }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Repoint_escapes_the_program_and_refuses_a_plist_without_arguments()
    {
        const string Xml = "<plist><dict><key>ProgramArguments</key><array><string>/old/rig</string><string>tick</string></array></dict></plist>";

        Assert.Equal(
            "<plist><dict><key>ProgramArguments</key><array><string>/a&amp;b/rig</string><string>tick</string></array></dict></plist>",
            RuntimeDoctor.Repoint(Xml, "/a&b/rig"));
        Assert.Null(RuntimeDoctor.Repoint("<plist><dict><key>Label</key><string>x</string></dict></plist>", "/rig"));
    }

    [Fact]
    public void Installed_agents_are_rig_agents_with_arguments_or_unreadable_previews_left_out()
    {
        var dir = _temp.Folder("agents");
        static string Plist(string program) =>
            $"<?xml version=\"1.0\"?><plist><dict><key>ProgramArguments</key><array><string>{program}</string></array></dict></plist>";
        File.WriteAllText(Path.Join(dir, "com.rtkelly.rig.web.plist"), Plist("/b/rig").Replace("</dict>", "<key>WorkingDirectory</key><string>/b</string></dict>", StringComparison.Ordinal));
        File.WriteAllText(Path.Join(dir, LaunchdJobsAgent.Label + ".plist"), Plist("/a/rig"));
        File.WriteAllText(Path.Join(dir, "com.rtkelly.rig.web.preview.plist"), Plist("/c/rig"));
        File.WriteAllText(Path.Join(dir, "com.rtkelly.rig.broken.plist"), "not xml");
        File.WriteAllText(Path.Join(dir, "com.example.other.plist"), Plist("/d/rig"));

        var agents = RuntimeDoctor.InstalledAgents(dir, LaunchdJobsAgent.Label);

        Assert.Equal(["com.rtkelly.rig.broken", "com.rtkelly.rig.web", LaunchdJobsAgent.Label], agents.Select(agent => agent.Label));
        Assert.Empty(agents[0].Arguments);
        Assert.NotNull(agents[0].Unreadable);
        Assert.Equal(["/b/rig"], agents[1].Arguments);
        Assert.Equal("/b", agents[1].WorkingDirectory);
        Assert.Null(agents[1].Unreadable);
        Assert.Null(agents[2].WorkingDirectory);
        Assert.Empty(RuntimeDoctor.InstalledAgents(Path.Join(dir, "missing"), LaunchdJobsAgent.Label));
    }

    [Fact]
    public void An_unreadable_agent_is_reported_without_hiding_the_others()
    {
        var broken = new InstalledAgent("com.rtkelly.rig.broken", "broken.plist", [], Unreadable: "Data at the root level is invalid.");
        var copy = new InstalledAgent("com.rtkelly.rig.web", "web.plist", [CopyRig, "web"]);

        var findings = RuntimeDoctor.Plan(Healthy(broken, copy));

        Assert.Equal(["agent-unreadable", "agent-not-launch"], findings.Select(finding => finding.Id));
        Assert.Contains("Data at the root level is invalid.", findings[0].Message, StringComparison.Ordinal);
        Assert.False(findings[0].InstallFixes);
        Assert.Null(RuntimeDoctor.Target(broken, Root, launchExists: true));
    }

    [Fact]
    public void An_agent_starting_in_a_prunable_copy_should_start_in_the_launch_folder()
    {
        var launch = RuntimeManager.LaunchFolder(Root);
        var old = new InstalledAgent(LaunchdJobsAgent.Label, "jobs.plist", [LaunchRig, "jobs"], Path.Join(Root, "aaaaaaaaaaaa"));
        var current = new InstalledAgent("com.rtkelly.rig.web", "web.plist", [LaunchRig, "web"], RuntimeManager.CurrentLink(Root));
        var fine = new InstalledAgent("com.rtkelly.rig.ok", "ok.plist", [LaunchRig, "ok"], launch);
        var elsewhere = new InstalledAgent("com.rtkelly.rig.code", "code.plist", [LaunchRig, "code"], "/code");

        var findings = RuntimeDoctor.Plan(Healthy(old, current, fine, elsewhere));

        Assert.Equal(["agent-workdir-copy", "agent-workdir-copy"], findings.Select(finding => finding.Id));
        Assert.Equal([LaunchdJobsAgent.Label, "com.rtkelly.rig.web"], findings.Select(finding => finding.Subject));
        Assert.True(findings[0].InstallFixes);
        Assert.Equal(launch, RuntimeDoctor.WorkingTarget(old, Root));
        Assert.Null(RuntimeDoctor.WorkingTarget(fine, Root));
        Assert.Null(RuntimeDoctor.WorkingTarget(elsewhere, Root));
        Assert.Null(RuntimeDoctor.WorkingTarget(old with { WorkingDirectory = Root }, Root));
        Assert.Null(RuntimeDoctor.WorkingTarget(old with { WorkingDirectory = null }, Root));
    }

    [Fact]
    public void Repoint_changes_the_working_folder_with_the_program_or_alone()
    {
        var old = new JobsAgentSpec(CopyRig, Path.Join(Root, Short), _temp.Path, new Dictionary<string, string> { ["PATH"] = "/usr/bin" });
        var xml = new UTF8Encoding(false).GetString(LaunchdJobsAgent.Plist(old));
        var launch = RuntimeManager.LaunchFolder(Root);

        var both = RuntimeDoctor.Repoint(xml, LaunchRig, launch);
        var folderOnly = RuntimeDoctor.Repoint(xml, null, launch);

        Assert.Equal(xml.Replace($"<string>{CopyRig}</string>", $"<string>{LaunchRig}</string>", StringComparison.Ordinal)
            .Replace($"<string>{old.WorkingDirectory}</string>", $"<string>{launch}</string>", StringComparison.Ordinal), both);
        Assert.Equal(xml.Replace($"<string>{old.WorkingDirectory}</string>", $"<string>{launch}</string>", StringComparison.Ordinal), folderOnly);
        Assert.Null(RuntimeDoctor.Repoint("<plist><dict><key>Label</key><string>x</string></dict></plist>", null, launch));
    }

    [Fact]
    public void A_lingering_accessibility_job_is_reported_with_its_bootout()
    {
        var finding = Assert.Single(RuntimeDoctor.Plan(Healthy() with { LingeringJob = "dev.rtkelly.rig.accessibility.abc" }));

        Assert.Equal("accessibility-job-lingering", finding.Id);
        Assert.Equal("dev.rtkelly.rig.accessibility.abc", finding.Subject);
        Assert.EndsWith("/dev.rtkelly.rig.accessibility.abc", finding.Fix, StringComparison.Ordinal);
        Assert.False(finding.InstallFixes);
    }
}
