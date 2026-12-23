using Rig.Core.Devenv;
using Rig.Core.Reconciliation;
using Rig.Core.Tests.Fakes;

namespace Rig.Core.Tests.Devenv;

/// <summary>
/// Table-driven tests for the pure <see cref="ChurnExclusionPlanner"/> and <see cref="ChurnExclusionReconciler"/>
/// across macOS, Windows, and Linux.
/// </summary>
public sealed class ChurnExclusionPlannerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Desired_macos_lists_all_required_churn_roots_and_enables_gatekeeper_check()
    {
        var desired = ChurnExclusionPlanner.Desired(new ExclusionTarget(
            ExclusionPlatform.MacOs,
            Home: "/Users/dev",
            CodeRoot: "/Users/dev/code"));

        Assert.Equal(ExclusionPlatform.MacOs, desired.Platform);
        Assert.True(desired.CheckGatekeeper);
        Assert.Empty(desired.WindowsProcesses);
        Assert.Equal(
            [
                "/Users/dev/code",
                "/Users/dev/orca",
                "/Users/dev/.nuget",
                "/Users/dev/.cache",
                "/Users/dev/Library/pnpm",
                "/Users/dev/.npm",
                "/Users/dev/.gradle",
                "/Users/dev/.dotnet",
                "/Users/dev/Library/Application Support/rig/runtime",
            ],
            desired.ChurnRoots);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 6)]
    public void Desired_windows_lists_defender_roots_and_optional_tool_processes(bool includeProcesses, int expectedProcesses)
    {
        var desired = ChurnExclusionPlanner.Desired(new ExclusionTarget(
            ExclusionPlatform.Windows,
            Home: @"C:\Users\dev",
            CodeRoot: @"C:\code",
            LocalAppData: @"C:\Users\dev\AppData\Local",
            IncludeProcesses: includeProcesses));

        Assert.Equal(ExclusionPlatform.Windows, desired.Platform);
        Assert.False(desired.CheckGatekeeper);
        Assert.Equal(
            [
                @"C:\code",
                @"C:\Users\dev\orca\workspaces",
                @"C:\Users\dev\.nuget",
                @"C:\Users\dev\AppData\Local\pnpm",
                @"C:\Users\dev\AppData\Local\uv",
                @"C:\Users\dev\AppData\Local\rig\runtime",
            ],
            desired.ChurnRoots);
        Assert.Equal(expectedProcesses, desired.WindowsProcesses.Count);
        if (includeProcesses)
        {
            Assert.Equal(["dotnet.exe", "msbuild.exe", "VBCSCompiler.exe", "node.exe", "git.exe", "uv.exe"], desired.WindowsProcesses);
        }
    }

    [Fact]
    public void Desired_windows_falls_back_to_default_local_appdata_and_deduplicates_roots()
    {
        var desired = ChurnExclusionPlanner.Desired(new ExclusionTarget(
            ExclusionPlatform.Windows,
            Home: @"C:\Users\dev",
            CodeRoot: @"C:\Users\dev\.nuget"));

        Assert.Equal(5, desired.ChurnRoots.Count);
        Assert.Contains(@"C:\Users\dev\AppData\Local\rig\runtime", desired.ChurnRoots);
    }

    [Fact]
    public void Desired_linux_respects_xdg_overrides_and_sets_inotify_thresholds()
    {
        var desired = ChurnExclusionPlanner.Desired(new ExclusionTarget(
            ExclusionPlatform.Linux,
            Home: "/home/dev",
            CodeRoot: "/home/dev/code",
            XdgDataHome: "/data/xdg",
            XdgCacheHome: "/cache/xdg"));

        Assert.Equal(524_288, desired.MinInotifyWatches);
        Assert.Equal(1_024, desired.MinInotifyInstances);
        Assert.False(desired.CheckGatekeeper);
        Assert.Contains("/cache/xdg", desired.ChurnRoots);
        Assert.Contains("/data/xdg/pnpm", desired.ChurnRoots);
        Assert.Contains("/data/xdg/rig/runtime", desired.ChurnRoots);
    }

    [Theory]
    [InlineData("[Excluded]    /Users/dev/code\n", true)]
    [InlineData("[Included]    /Users/dev/code\n", false)]
    [InlineData("  [excluded] /Users/dev/orca", true)]
    [InlineData("unexpected output", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseTmutilIsExcluded_decodes_status_lines(string? output, bool? expected) =>
        Assert.Equal(expected, ChurnExclusionPlanner.ParseTmutilIsExcluded(output));

    [Theory]
    [InlineData("developer mode: enabled\n", true)]
    [InlineData("developer mode: disabled\n", false)]
    [InlineData("Developer mode enabled", true)]
    [InlineData("unknown response", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseSpctlDeveloperMode_decodes_status_lines(string? output, bool? expected) =>
        Assert.Equal(expected, ChurnExclusionPlanner.ParseSpctlDeveloperMode(output));

    [Theory]
    [InlineData("""{"ExclusionPath":["C:\\code","C:\\cache"],"ExclusionProcess":["dotnet.exe"]}""", true, 2, 1)]
    [InlineData("""{"ExclusionPath":"C:\\code","ExclusionProcess":"dotnet.exe"}""", true, 1, 1)]
    [InlineData("""{"ExclusionPath":null,"ExclusionProcess":null}""", true, 0, 0)]
    [InlineData("""{"ExclusionPath":[null,"","C:\\code"]}""", true, 1, 0)]
    [InlineData("[]", false, 0, 0)]
    [InlineData("not json", false, 0, 0)]
    [InlineData("", false, 0, 0)]
    public void ParseMpPreferenceJson_handles_arrays_scalars_nulls_and_errors(
        string json,
        bool available,
        int pathCount,
        int processCount)
    {
        var obs = ChurnExclusionPlanner.ParseMpPreferenceJson(json);

        Assert.Equal(available, obs.Available);
        Assert.Equal(pathCount, obs.ExclusionPaths.Count);
        Assert.Equal(processCount, obs.ExclusionProcesses.Count);
    }

    [Fact]
    public void ParseUpdatedbConf_reads_prunepaths_and_prunenames_ignoring_comments()
    {
        var conf = """
            # comment line
            PRUNE_BIND_MOUNTS="yes"
            PRUNEPATHS = "/tmp /var/spool /home/dev/code"
            PRUNENAMES='.git .cache node_modules'
            """;

        var (paths, names) = ChurnExclusionPlanner.ParseUpdatedbConf(conf);

        Assert.Equal(["/tmp", "/var/spool", "/home/dev/code"], paths);
        Assert.Equal([".git", ".cache", "node_modules"], names);
        Assert.Equal(([], []), ChurnExclusionPlanner.ParseUpdatedbConf(null));
    }

    [Theory]
    [InlineData("[Basic Settings]\nIndexing-Enabled=false\n[General]\nexclude folders[$e]=$HOME/code,~/orca/\n", false, new[] { "/home/dev/code", "/home/dev/orca/" })]
    [InlineData("[General]\nexclude folders=/home/dev/.nuget,$HOME\n", true, new[] { "/home/dev/.nuget", "/home/dev" })]
    [InlineData("# only comments\n; semicolon\ninvalidline\n", true, new string[0])]
    [InlineData("", true, new string[0])]
    public void ParseBalooConfig_parses_indexing_flag_and_excluded_folders(string config, bool expectedEnabled, string[] expectedFolders)
    {
        var (enabled, folders) = ChurnExclusionPlanner.ParseBalooConfig(config, "/home/dev");

        Assert.Equal(expectedEnabled, enabled);
        Assert.Equal(expectedFolders, folders);
    }

    [Theory]
    [InlineData("Baloo File Indexer is running\n", true, true)]
    [InlineData("Baloo File Indexer is running\n", false, false)]
    [InlineData("Baloo is currently disabled\n", true, false)]
    [InlineData("", true, false)]
    public void IsBalooActive_requires_enabled_config_and_running_status(string status, bool enabled, bool expected) =>
        Assert.Equal(expected, ChurnExclusionPlanner.IsBalooActive(status, enabled));

    [Theory]
    [InlineData("['&DOCUMENTS', '$HOME', '/srv/code']", new[] { "&DOCUMENTS", "$HOME", "/srv/code" })]
    [InlineData("@as []", new string[0])]
    [InlineData("[\".trackerignore\", \"foo\\\"bar\"]", new[] { ".trackerignore", "foo\\\"bar" })]
    [InlineData("[plain, item]", new[] { "plain", "item" })]
    [InlineData("", new string[0])]
    [InlineData("malformed", new string[0])]
    public void ParseGSettingsStringArray_parses_gvariant_lists(string raw, string[] expected) =>
        Assert.Equal(expected, ChurnExclusionPlanner.ParseGSettingsStringArray(raw));

    [Theory]
    [InlineData("&DOCUMENTS", null)]
    [InlineData("$HOME", "/home/dev")]
    [InlineData("$HOME/code", "/home/dev/code")]
    [InlineData("~/orca", "/home/dev/orca")]
    [InlineData("/opt/work", "/opt/work")]
    [InlineData("", null)]
    public void ResolveTrackerDirectory_expands_home_and_ignores_xdg_tokens(string token, string? expected) =>
        Assert.Equal(expected, ChurnExclusionPlanner.ResolveTrackerDirectory(token, "/home/dev"));

    [Theory]
    [InlineData(@"C:\code", @"C:\code", ExclusionPlatform.Windows, true)]
    [InlineData(@"c:\code\sub", @"C:\CODE\", ExclusionPlatform.Windows, true)]
    [InlineData(@"C:\code2", @"C:\code", ExclusionPlatform.Windows, false)]
    [InlineData(@"C:\Users\dev", @"C:\", ExclusionPlatform.Windows, true)]
    [InlineData("/Users/dev/code", "/users/dev", ExclusionPlatform.MacOs, true)]
    [InlineData("/home/dev/code", "/home/Dev", ExclusionPlatform.Linux, false)]
    [InlineData("/home/dev/code", "/home/dev", ExclusionPlatform.Linux, true)]
    [InlineData("/home/dev/code", "/", ExclusionPlatform.Linux, true)]
    [InlineData("", "/home/dev", ExclusionPlatform.Linux, false)]
    public void IsPathCovered_checks_exact_and_ancestor_matches_with_platform_case_rules(
        string candidate,
        string excluded,
        ExclusionPlatform platform,
        bool expected) =>
        Assert.Equal(expected, ChurnExclusionPlanner.IsPathCovered(candidate, excluded, platform));

    [Fact]
    public void Plan_macos_handles_existing_missing_aligned_drifted_errored_and_gatekeeper_states()
    {
        var desired = new DesiredExclusions(
            ExclusionPlatform.MacOs,
            ["/Users/dev/code", "/Users/dev/orca", "/Users/dev/.gradle", "/Users/dev/.npm"],
            [],
            0,
            0,
            CheckGatekeeper: true);
        var observed = new ObservedExclusions(
            ExclusionPlatform.MacOs,
            IsAdmin: false,
            MacRoots:
            [
                new("/Users/dev/code", Exists: true, HasSpotlightMarker: true, TimeMachineExcluded: true),
                new("/Users/dev/orca", Exists: true, HasSpotlightMarker: false, TimeMachineExcluded: false),
                new("/Users/dev/.gradle", Exists: false, HasSpotlightMarker: false, TimeMachineExcluded: null),
                new("/Users/dev/.npm", Exists: true, HasSpotlightMarker: true, TimeMachineExcluded: null, TimeMachineError: "tmutil failed"),
            ],
            Gatekeeper: new GatekeeperObservation(false, "developer mode: disabled"));

        var plan = ChurnExclusionPlanner.Plan(desired, observed);

        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Spotlight && c.Subject == "/Users/dev/code" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.TimeMachine && c.Subject == "/Users/dev/code" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Spotlight && c.Subject == "/Users/dev/orca" && c.Kind == ChangeKind.WouldChange && c.Action == ExclusionActionKind.CreateSpotlightMarker);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.TimeMachine && c.Subject == "/Users/dev/orca" && c.Kind == ChangeKind.WouldChange && c.Action == ExclusionActionKind.AddTimeMachineExclusion);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Spotlight && c.Subject == "/Users/dev/.gradle" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.TimeMachine && c.Subject == "/Users/dev/.npm" && c.Kind == ChangeKind.Error);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Gatekeeper && c.Kind == ChangeKind.WouldChange && c.Action == ExclusionActionKind.ManualOnly);
        Assert.Single(plan.Hints);
        Assert.Single(plan.Errors);
        Assert.Equal(ExitCode.Error, plan.ComputeExitCode());
    }

    [Theory]
    [InlineData(true, ChangeKind.Aligned, 0)]
    [InlineData(false, ChangeKind.WouldChange, 1)]
    [InlineData(null, ChangeKind.Refused, 1)]
    public void Plan_macos_gatekeeper_states_emit_expected_kind_and_hints(bool? enabled, ChangeKind expectedKind, int expectedHints)
    {
        var desired = new DesiredExclusions(ExclusionPlatform.MacOs, [], [], 0, 0, CheckGatekeeper: true);
        var observed = new ObservedExclusions(ExclusionPlatform.MacOs, IsAdmin: false, MacRoots: [], Gatekeeper: new(enabled, "status"));

        var plan = ChurnExclusionPlanner.Plan(desired, observed);

        var row = Assert.Single(plan.Changes);
        Assert.Equal(expectedKind, row.Kind);
        Assert.Equal(expectedHints, plan.Hints.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_windows_emits_exact_powershell_commands_for_missing_paths_and_processes(bool isAdmin)
    {
        var desired = ChurnExclusionPlanner.Desired(new ExclusionTarget(
            ExclusionPlatform.Windows,
            Home: @"C:\Users\o'dev",
            CodeRoot: @"C:\code",
            LocalAppData: @"C:\Users\o'dev\AppData\Local",
            IncludeProcesses: true));
        var observed = new ObservedExclusions(
            ExclusionPlatform.Windows,
            IsAdmin: isAdmin,
            Defender: new DefenderObservation(
                Available: true,
                ExclusionPaths: [@"C:\code"],
                ExclusionProcesses: ["dotnet.exe", "git.exe"]));

        var plan = ChurnExclusionPlanner.Plan(desired, observed);

        Assert.Contains(plan.Changes, c => c.Subject == @"C:\code" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Subject == @"C:\Users\o'dev\orca\workspaces" && c.Kind == ChangeKind.WouldChange && c.RequiresElevation);
        Assert.Contains(plan.Changes, c => c.Subject == "dotnet.exe" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Subject == "msbuild.exe" && c.Kind == ChangeKind.WouldChange && c.RequiresElevation);
        Assert.Equal(2, plan.ElevatedCommands.Count);
        Assert.Contains(@"Add-MpPreference -ExclusionPath 'C:\Users\o''dev\orca\workspaces'", plan.ElevatedCommands[0], StringComparison.Ordinal);
        Assert.Equal("Add-MpPreference -ExclusionProcess 'msbuild.exe', 'VBCSCompiler.exe', 'node.exe', 'uv.exe'", plan.ElevatedCommands[1]);
        Assert.Equal(ExitCode.Drift, plan.ComputeExitCode());
    }

    [Fact]
    public void Plan_windows_reports_error_when_defender_unavailable()
    {
        var desired = ChurnExclusionPlanner.Desired(new ExclusionTarget(ExclusionPlatform.Windows, @"C:\Users\dev", @"C:\code"));
        var observed = new ObservedExclusions(
            ExclusionPlatform.Windows,
            IsAdmin: false,
            Defender: new DefenderObservation(false, [], [], "Access denied"));

        var plan = ChurnExclusionPlanner.Plan(desired, observed);

        Assert.Equal(ExitCode.Error, plan.ComputeExitCode());
        Assert.Single(plan.Errors, "Access denied");
    }

    [Theory]
    [InlineData(524288, 1024, ChangeKind.Aligned, ChangeKind.Aligned, 0)]
    [InlineData(65536, 128, ChangeKind.WouldChange, ChangeKind.WouldChange, 1)]
    [InlineData(524288, 512, ChangeKind.Aligned, ChangeKind.WouldChange, 1)]
    [InlineData(null, 1024, ChangeKind.Error, ChangeKind.Aligned, 0)]
    public void Plan_linux_checks_inotify_thresholds(
        int? watches,
        int? instances,
        ChangeKind expectedWatches,
        ChangeKind expectedInstances,
        int expectedElevatedCount)
    {
        var desired = new DesiredExclusions(ExclusionPlatform.Linux, ["/home/dev/code"], [], 524_288, 1_024, false);
        var observed = new ObservedExclusions(
            ExclusionPlatform.Linux,
            IsAdmin: false,
            Linux: new LinuxObservation(
                watches,
                instances,
                watches is null ? "unreadable" : null,
                [],
                new PlocateObservation(false, "/etc/updatedb.conf", [], []),
                new BalooObservation(false, null, []),
                new Tracker3Observation(false, [], [], [], [])));

        var plan = ChurnExclusionPlanner.Plan(desired, observed);

        Assert.Equal(expectedWatches, plan.Changes.Single(c => c.Subject == "fs.inotify.max_user_watches").Kind);
        Assert.Equal(expectedInstances, plan.Changes.Single(c => c.Subject == "fs.inotify.max_user_instances").Kind);
        Assert.Equal(expectedElevatedCount, plan.ElevatedCommands.Count);
    }

    [Fact]
    public void Plan_linux_audits_active_plocate_baloo_and_tracker3_indexers()
    {
        var desired = new DesiredExclusions(
            ExclusionPlatform.Linux,
            ["/home/dev/code", "/home/dev/.cache", "/home/dev/orca"],
            [],
            524_288,
            1_024,
            false);
        var observed = new ObservedExclusions(
            ExclusionPlatform.Linux,
            IsAdmin: false,
            Linux: new LinuxObservation(
                524_288,
                1_024,
                null,
                ["/home/dev/code", "/home/dev/.cache", "/home/dev/orca"],
                new PlocateObservation(true, "/etc/updatedb.conf", ["/home/dev/code"], [".cache"]),
                new BalooObservation(true, "balooctl6", ["/home/dev/code"]),
                new Tracker3Observation(
                    Active: true,
                    IndexedDirectories: ["/home/dev"],
                    IgnoredDirectoryNames: [".cache"],
                    IgnoredMarkerFiles: [".trackerignore", ".git"],
                    RootsWithMarker: ["/home/dev/code"])));

        var plan = ChurnExclusionPlanner.Plan(desired, observed);

        // plocate: code pruned by path, .cache pruned by name, orca missing
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Plocate && c.Subject == "/home/dev/code" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Plocate && c.Subject == "/home/dev/.cache" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Plocate && c.Subject == "/home/dev/orca" && c.Kind == ChangeKind.WouldChange);
        Assert.Contains(plan.ElevatedCommands, cmd => cmd.Contains("/home/dev/orca", StringComparison.Ordinal) && cmd.Contains("sudo updatedb", StringComparison.Ordinal));

        // baloo: code excluded, .cache and orca missing
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Baloo && c.Subject == "/home/dev/code" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Baloo && c.Subject == "/home/dev/orca" && c.Kind == ChangeKind.WouldChange && c.Action == ExclusionActionKind.AddBalooExclusion);

        // tracker3: code has marker, .cache ignored by name/hidden, orca needs .trackerignore
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Tracker3 && c.Subject == "/home/dev/code" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Tracker3 && c.Subject == "/home/dev/.cache" && c.Kind == ChangeKind.Aligned);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Tracker3 && c.Subject == "/home/dev/orca" && c.Kind == ChangeKind.WouldChange && c.Action == ExclusionActionKind.CreateTrackerIgnore);
    }

    [Fact]
    public void Plan_linux_marks_hidden_roots_skipped_by_tracker3_and_handles_empty_existing_roots_and_tracker_errors()
    {
        var desired = new DesiredExclusions(
            ExclusionPlatform.Linux,
            ["/home/dev/code", "/home/dev/.nuget"],
            [],
            524_288,
            1_024,
            false);

        // Hidden root under $HOME is skipped by tracker3 automatically even without ignored-directories or marker.
        var hiddenObs = new ObservedExclusions(
            ExclusionPlatform.Linux,
            IsAdmin: false,
            Linux: new LinuxObservation(
                524_288,
                1_024,
                null,
                ["/home/dev/.nuget"],
                new PlocateObservation(false, "/etc/updatedb.conf", [], []),
                new BalooObservation(false, null, []),
                new Tracker3Observation(true, ["/home/dev"], [], [".trackerignore"], [])));
        var hiddenPlan = ChurnExclusionPlanner.Plan(desired, hiddenObs);
        var trackerRow = Assert.Single(hiddenPlan.Changes, c => c.Category == ExclusionCategory.Tracker3);
        Assert.Equal(ChangeKind.Aligned, trackerRow.Kind);
        Assert.Contains("hidden", trackerRow.Detail, StringComparison.Ordinal);

        // Active plocate & baloo with no existing roots, plus tracker3 error.
        var emptyRootsObs = new ObservedExclusions(
            ExclusionPlatform.Linux,
            IsAdmin: false,
            Linux: new LinuxObservation(
                524_288,
                1_024,
                null,
                [],
                new PlocateObservation(true, "/etc/updatedb.conf", [], []),
                new BalooObservation(true, "balooctl6", []),
                new Tracker3Observation(true, [], [], [], [], Error: "gsettings failed")));
        var emptyPlan = ChurnExclusionPlanner.Plan(desired, emptyRootsObs);
        Assert.Contains(emptyPlan.Changes, c => c.Category == ExclusionCategory.Plocate && c.Kind == ChangeKind.Aligned);
        Assert.Contains(emptyPlan.Changes, c => c.Category == ExclusionCategory.Baloo && c.Kind == ChangeKind.Aligned);
        Assert.Contains(emptyPlan.Changes, c => c.Category == ExclusionCategory.Tracker3 && c.Kind == ChangeKind.Error);
        Assert.Single(emptyPlan.Errors);
        Assert.False(hiddenPlan.HasDrift);
    }

    [Fact]
    public void Plan_linux_handles_indexer_errors_and_unindexed_tracker3_roots()
    {
        var desired = new DesiredExclusions(ExclusionPlatform.Linux, ["/home/dev/code"], [], 524_288, 1_024, false);
        var observed = new ObservedExclusions(
            ExclusionPlatform.Linux,
            IsAdmin: false,
            Linux: new LinuxObservation(
                524_288,
                1_024,
                null,
                ["/home/dev/code"],
                new PlocateObservation(true, "/etc/updatedb.conf", [], [], Error: "permission denied"),
                new BalooObservation(true, "balooctl", [], Error: "corrupt rc"),
                new Tracker3Observation(true, IndexedDirectories: ["/home/dev/Documents"], [], [], [])));

        var plan = ChurnExclusionPlanner.Plan(desired, observed);

        Assert.Equal(2, plan.Errors.Count);
        Assert.Contains(plan.Changes, c => c.Category == ExclusionCategory.Tracker3 && c.Kind == ChangeKind.Aligned && c.Detail.Contains("does not index", StringComparison.Ordinal));

        // Tracker3 without .trackerignore support falls back to manual gsettings hint.
        var noIgnoreObs = observed with
        {
            Linux = observed.Linux! with
            {
                Plocate = new PlocateObservation(false, "/etc/updatedb.conf", [], []),
                Baloo = new BalooObservation(false, null, []),
                Tracker3 = new Tracker3Observation(true, ["/home/dev"], [], [".nomedia"], []),
            },
        };
        var noIgnorePlan = ChurnExclusionPlanner.Plan(desired, noIgnoreObs);
        Assert.Contains(noIgnorePlan.Changes, c => c.Category == ExclusionCategory.Tracker3 && c.Action == ExclusionActionKind.ManualOnly);
    }

    [Fact]
    public async Task Reconciler_is_read_only_by_default_and_never_calls_apply_when_apply_is_false()
    {
        var target = new ExclusionTarget(ExclusionPlatform.MacOs, "/Users/dev", "/Users/dev/code");
        var port = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(
            ExclusionPlatform.MacOs,
            IsAdmin: false,
            MacRoots: [new("/Users/dev/code", Exists: true, HasSpotlightMarker: false, TimeMachineExcluded: false)],
            Gatekeeper: new(true, "developer mode: enabled")));

        var run = await new ChurnExclusionReconciler(port).RunAsync(target, apply: false, Token);

        Assert.False(run.Applied);
        Assert.Equal(ExitCode.Drift, run.ExitCode);
        Assert.Empty(port.AppliedChanges);
    }

    [Fact]
    public async Task Reconciler_apply_executes_automatable_changes_and_refuses_manual_or_unprivileged_ones()
    {
        var target = new ExclusionTarget(ExclusionPlatform.Windows, @"C:\Users\dev", @"C:\code", @"C:\Users\dev\AppData\Local");
        var nonAdminPort = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(
            ExclusionPlatform.Windows,
            IsAdmin: false,
            Defender: new DefenderObservation(true, [], [])));

        var nonAdminRun = await new ChurnExclusionReconciler(nonAdminPort).RunAsync(target, apply: true, Token);

        Assert.Empty(nonAdminPort.AppliedChanges);
        Assert.Equal(ExitCode.Drift, nonAdminRun.ExitCode);
        Assert.All(nonAdminRun.Plan.Changes, c => Assert.Equal(ChangeKind.Refused, c.Kind));
        Assert.NotEmpty(nonAdminRun.Plan.ElevatedCommands);

        // When elevated, all changes apply and elevated commands clear.
        var adminPort = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(
            ExclusionPlatform.Windows,
            IsAdmin: true,
            Defender: new DefenderObservation(true, [], [])));

        var adminRun = await new ChurnExclusionReconciler(adminPort).RunAsync(target, apply: true, Token);

        Assert.Equal(6, adminPort.AppliedChanges.Count);
        Assert.Equal(ExitCode.Clean, adminRun.ExitCode);
        Assert.All(adminRun.Plan.Changes, c => Assert.Equal(ChangeKind.Changed, c.Kind));
        Assert.Empty(adminRun.Plan.ElevatedCommands);
    }

    [Fact]
    public async Task Reconciler_apply_records_errors_and_is_idempotent_on_second_run()
    {
        var target = new ExclusionTarget(ExclusionPlatform.MacOs, "/Users/dev", "/Users/dev/code");
        var port = new FakeChurnExclusionPort()
            .WithObservation(new ObservedExclusions(
                ExclusionPlatform.MacOs,
                IsAdmin: false,
                MacRoots: [new("/Users/dev/code", Exists: true, HasSpotlightMarker: false, TimeMachineExcluded: false)],
                Gatekeeper: new(true, "developer mode: enabled")))
            .WithOutcome(ExclusionActionKind.AddTimeMachineExclusion, "/Users/dev/code", new ApplyOutcome(false, "tmutil failed"));

        var failedRun = await new ChurnExclusionReconciler(port).RunAsync(target, apply: true, Token);

        Assert.Equal(ExitCode.Error, failedRun.ExitCode);
        Assert.Contains(failedRun.Plan.Changes, c => c.Category == ExclusionCategory.Spotlight && c.Kind == ChangeKind.Changed);
        Assert.Contains(failedRun.Plan.Changes, c => c.Category == ExclusionCategory.TimeMachine && c.Kind == ChangeKind.Error);
        Assert.Single(failedRun.Plan.Errors);

        // Second run when already aligned produces an empty diff and zero applies.
        var alignedPort = new FakeChurnExclusionPort().WithObservation(new ObservedExclusions(
            ExclusionPlatform.MacOs,
            IsAdmin: false,
            MacRoots: [new("/Users/dev/code", Exists: true, HasSpotlightMarker: true, TimeMachineExcluded: true)],
            Gatekeeper: new(true, "developer mode: enabled")));
        var cleanRun = await new ChurnExclusionReconciler(alignedPort).RunAsync(target, apply: true, Token);

        Assert.Equal(ExitCode.Clean, cleanRun.ExitCode);
        Assert.Empty(alignedPort.AppliedChanges);
    }
}
