using Rig.Core.Orca;
using Rig.Core.Storage;
using static Rig.Core.Tests.Orca.OrcaFixtures;

namespace Rig.Core.Tests.Orca;

/// <summary>Tests for <see cref="OrcaAutomationsLoader"/>, <see cref="OrcaAutomationsParser"/>, and <see cref="OrcaAutomationsSync"/>.</summary>
public sealed class OrcaAutomationsTests : IDisposable
{
    private readonly TempDir _dir = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Parse_reads_all_fields_defaults_lists_and_prompt_with_horizontal_rule()
    {
        const string Doc = """
            ---
            name: "Nightly Audit"
            enabled: false
            role: factory
            os:
              - linux
              - macos
              - linux
            provider: codex
            schedule: "0 3 * * *"
            timezone: UTC
            repo: personal/rig
            workspace_mode: new-per-run
            setup: run
            precheck: 'test -d /tmp && echo "ok"'
            precheck_timeout: 45
            missed_run_grace_minutes: 90
            reuse_session: true
            ---

            Run the audit carefully.

            ---

            Keep the summary short.

            """;

        var spec = OrcaAutomationsLoader.Parse("\uFEFF" + Doc.Replace("\n", "\r\n", StringComparison.Ordinal), "nightly.md");

        Assert.Equal("nightly.md", spec.SourcePath);
        Assert.Equal("Nightly Audit", spec.Name);
        Assert.False(spec.Enabled);
        Assert.Equal("factory", spec.Role);
        Assert.Equal(["linux", "macos"], spec.Os);
        Assert.Equal("codex", spec.Provider);
        Assert.Equal("0 3 * * *", spec.Schedule);
        Assert.Equal("UTC", spec.Timezone);
        Assert.Equal("personal/rig", spec.Repo);
        Assert.Equal("new-per-run", spec.WorkspaceMode);
        Assert.Equal("run", spec.Setup);
        Assert.Equal("""test -d /tmp && echo "ok" """, spec.Precheck + " ");
        Assert.Equal(45, spec.PrecheckTimeout);
        Assert.Equal(90, spec.MissedRunGraceMinutes);
        Assert.True(spec.ReuseSession);
        Assert.Equal("Run the audit carefully.\n\n---\n\nKeep the summary short.", spec.Prompt);
    }

    [Fact]
    public void Parse_applies_defaults_and_accepts_single_os_or_empty_os()
    {
        const string SingleOs = """
            ---
            name: "Single OS"
            role: any
            os: macos
            provider: antigravity
            schedule: "0 9 * * *"
            repo: personal/rig
            workspace_mode: existing
            ---
            Hello world.
            """;

        const string AnyOs = """
            ---
            name: "Any OS"
            role: personal
            os: []
            provider: claude
            schedule: "0 8 * * *"
            repo: personal/rig
            workspace_mode: existing
            ---
            Hello again.
            """;

        var single = OrcaAutomationsLoader.Parse(SingleOs, "single.md");
        var any = OrcaAutomationsLoader.Parse(AnyOs, "any.md");

        Assert.True(single.Enabled);
        Assert.Equal(OrcaAutomationsLoader.DefaultTimezone, single.Timezone);
        Assert.False(single.ReuseSession);
        Assert.Equal(["macos"], single.Os);
        Assert.True(single.Matches(MachineRole.Unset, "macos"));
        Assert.False(single.Matches(MachineRole.Personal, "linux"));

        Assert.Empty(any.Os);
        Assert.True(any.Matches(MachineRole.Personal, "windows"));
        Assert.False(any.Matches(MachineRole.Factory, "windows"));
        Assert.False((any with { Role = "unknown" }).MatchesRole(MachineRole.Personal));

        const string NullOptionals = """
            ---
            name: "Null Optionals"
            enabled: null
            role: personal
            os: "   "
            provider: claude
            schedule: "0 8 * * *"
            timezone: null
            repo: personal/rig
            workspace_mode: existing
            setup: null
            precheck: "   "
            precheck_timeout: null
            missed_run_grace_minutes: null
            reuse_session: null
            ---
            Minimal body.
            """;
        var withNulls = OrcaAutomationsLoader.Parse(NullOptionals, "nulls.md");
        Assert.True(withNulls.Enabled);
        Assert.Empty(withNulls.Os);
        Assert.Equal(OrcaAutomationsLoader.DefaultTimezone, withNulls.Timezone);
        Assert.Null(withNulls.Setup);
        Assert.Null(withNulls.Precheck);
        Assert.Null(withNulls.PrecheckTimeout);
        Assert.Null(withNulls.MissedRunGraceMinutes);
        Assert.False(withNulls.ReuseSession);
    }

    [Theory]
    [InlineData("No frontmatter here", "frontmatter")]
    [InlineData("---\nname: Only opening", "frontmatter")]
    [InlineData("---", "frontmatter")]
    [InlineData("---\n- a\n- b\n---\nPrompt", "frontmatter")]
    [InlineData("---\nname: [unclosed\n---\nPrompt", "malformed YAML")]
    [InlineData("---\n123: bad\n---\nPrompt", "frontmatter")]
    [InlineData("---\nname: x\nenabled: false\nenabled: true\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\n---\nPrompt", "duplicate key 'enabled'")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\nextra_field: 1\n---\nPrompt", "extra_field")]
    [InlineData("---\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\n---\nPrompt", "name")]
    [InlineData("---\nname: 123\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\n---\nPrompt", "name")]
    [InlineData("---\nname: x\nenabled: \"yes\"\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\n---\nPrompt", "enabled")]
    [InlineData("---\nname: x\nrole: robot\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\n---\nPrompt", "role")]
    [InlineData("---\nname: x\nrole: personal\nos: bsd\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\n---\nPrompt", "os")]
    [InlineData("---\nname: x\nrole: personal\nos: [macos, solaris]\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\n---\nPrompt", "os")]
    [InlineData("---\nname: x\nrole: personal\nos: [123]\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\n---\nPrompt", "os")]
    [InlineData("---\nname: x\nrole: personal\nos: 42\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\n---\nPrompt", "os")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: pooled\n---\nPrompt", "workspace_mode")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: new-per-run\nsetup: always\n---\nPrompt", "setup")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\nsetup: skip\n---\nPrompt", "setup")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\nprecheck_timeout: 15\n---\nPrompt", "precheck_timeout")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\nprecheck: true\nprecheck_timeout: 0\n---\nPrompt", "precheck")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\nprecheck: \"true\"\nprecheck_timeout: 0\n---\nPrompt", "precheck_timeout")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: a/b\nworkspace_mode: existing\nmissed_run_grace_minutes: -5\n---\nPrompt", "missed_run_grace_minutes")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: ../escape\nworkspace_mode: existing\n---\nPrompt", "repo")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: personal/../rig\nworkspace_mode: existing\n---\nPrompt", "repo")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: /abs/rig\nworkspace_mode: existing\n---\nPrompt", "repo")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: ~/code/rig\nworkspace_mode: existing\n---\nPrompt", "repo")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: C:\\code\\rig\nworkspace_mode: existing\n---\nPrompt", "repo")]
    [InlineData("---\nname: x\nrole: personal\nprovider: p\nschedule: s\nrepo: personal/rig\nworkspace_mode: existing\n---\n   \n", "prompt")]
    public void Parse_rejects_invalid_documents_naming_file_and_field(string document, string expectedMention)
    {
        var error = Assert.Throws<InvalidDataException>(() => OrcaAutomationsLoader.Parse(document, "bad-spec.md"));

        Assert.Contains("bad-spec.md", error.Message, StringComparison.Ordinal);
        Assert.Contains(expectedMention, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadDirectory_skips_readme_sorts_by_filename_and_rejects_duplicate_names()
    {
        var folder = _dir.Folder("automations");
        File.WriteAllText(Path.Join(folder, "README.md"), "# Docs only");
        File.WriteAllText(Path.Join(folder, "b.md"), SpecMarkdown("Beta"));
        File.WriteAllText(Path.Join(folder, "a.md"), SpecMarkdown("Alpha"));

        var loaded = OrcaAutomationsLoader.LoadDirectory(folder);
        Assert.Equal(["Alpha", "Beta"], loaded.Select(spec => spec.Name));

        File.WriteAllText(Path.Join(folder, "c.md"), SpecMarkdown("Alpha"));
        var duplicate = Assert.Throws<InvalidDataException>(() => OrcaAutomationsLoader.LoadDirectory(folder));
        Assert.Contains("c.md", duplicate.Message, StringComparison.Ordinal);
        Assert.Contains("Alpha", duplicate.Message, StringComparison.Ordinal);

        _ = Assert.Throws<DirectoryNotFoundException>(() => OrcaAutomationsLoader.LoadDirectory(Path.Join(_dir.Path, "missing")));
    }

    [Fact]
    public async Task Repository_config_automations_directory_parses_cleanly_and_has_zero_drift_against_expected_hosts()
    {
        var automationsDir = Path.Join(RepoRoot(), "config", "automations");
        var specs = OrcaAutomationsLoader.LoadDirectory(automationsDir);

        Assert.Equal(6, specs.Count);
        Assert.Equal(
            [
                "Chrome Tab Triage",
                "Morning Factory Sync & Summary",
                "Overnight Read-Only Factory Fact-Finding & Exploration",
                "Vault Rig Maintenance & Capture PRs",
                "Weekly Factory Host Hygiene & Auto-Update",
                "Worktree & Session Triage",
            ],
            specs.Select(spec => spec.Name).Order(StringComparer.Ordinal));

        var macSpecs = specs.Where(spec => spec.Matches(MachineRole.Personal, "macos")).ToList();
        var linuxSpecs = specs.Where(spec => spec.Matches(MachineRole.Factory, "linux")).ToList();
        Assert.Equal(4, macSpecs.Count);
        Assert.Equal(
            [
                "Overnight Read-Only Factory Fact-Finding & Exploration",
                "Weekly Factory Host Hygiene & Auto-Update",
            ],
            linuxSpecs.Select(spec => spec.Name).Order(StringComparer.Ordinal));

        var macLiveJson = BuildListJson(macSpecs, "/Users/ryankelly/code");
        var linuxLiveJson = BuildListJson(linuxSpecs, "/home/ryank/Work");

        var macActions = await OrcaAutomationsSync.SyncAsync(
            specs, "/Users/ryankelly/code", MachineRole.Personal, "macos", apply: false, new FakeOrcaCli(_ => macLiveJson), Token);
        var linuxActions = await OrcaAutomationsSync.SyncAsync(
            specs, "/home/ryank/Work", MachineRole.Factory, "linux", apply: false, new FakeOrcaCli(_ => linuxLiveJson), Token);

        Assert.Empty(macActions);
        Assert.Empty(linuxActions);
    }

    [Fact]
    public void ParseListJson_handles_valid_and_invalid_payloads()
    {
        Assert.Null(OrcaAutomationsParser.ParseListJson(null));
        Assert.Null(OrcaAutomationsParser.ParseListJson("   "));
        Assert.Null(OrcaAutomationsParser.ParseListJson("not json"));
        Assert.Null(OrcaAutomationsParser.ParseListJson("""{"ok": false, "result": {"automations": []}}"""));
        Assert.Null(OrcaAutomationsParser.ParseListJson("""{"ok": true, "result": {}}"""));

        const string Json = """
            {
              "ok": true,
              "result": {
                "automations": [
                  {
                    "id": "id-1",
                    "name": "Vault",
                    "agentId": "antigravity",
                    "rrule": "0 */4 * * *",
                    "timezone": "Europe/London",
                    "enabled": true,
                    "workspaceMode": "new_per_run",
                    "setupDecision": "skip",
                    "runContext": {"path": "/code/personal/obsidian-vault"},
                    "precheck": {"command": "test -f ok", "timeoutSeconds": 60},
                    "missedRunGraceMinutes": 720,
                    "reuseSession": false,
                    "prompt": "Line 1\r\nLine 2\r\n"
                  },
                  {
                    "id": "id-2",
                    "name": "Bot Only",
                    "enabled": false,
                    "workspaceMode": "new-per-run",
                    "precheck": null
                  },
                  {
                    "id": "id-3",
                    "name": "Custom Mode",
                    "workspaceMode": "custom_mode"
                  }
                ]
              }
            }
            """;

        var parsed = OrcaAutomationsParser.ParseListJson(Json);
        Assert.NotNull(parsed);
        Assert.Equal(3, parsed.Count);
        Assert.Equal("new-per-run", parsed[0].WorkspaceMode);
        Assert.Equal("skip", parsed[0].Setup);
        Assert.Equal("test -f ok", parsed[0].Precheck);
        Assert.Equal(60, parsed[0].PrecheckTimeout);
        Assert.Equal("Line 1\nLine 2", parsed[0].Prompt);
        Assert.Null(parsed[1].Precheck);
        Assert.Equal("new-per-run", parsed[1].WorkspaceMode);
        Assert.Equal("custom_mode", parsed[2].WorkspaceMode);
    }

    [Fact]
    public async Task Sync_emits_manual_warning_when_role_is_unset_and_skips_role_scoped_specs()
    {
        var specs = new[]
        {
            OrcaAutomationsLoader.Parse(SpecMarkdown("Personal Only", role: "personal"), "p.md"),
            OrcaAutomationsLoader.Parse(SpecMarkdown("Universal", role: "any"), "u.md"),
        };
        var cli = new FakeOrcaCli(_ => """{"ok": true, "result": {"automations": []}}""");

        var actions = await OrcaAutomationsSync.SyncAsync(specs, "/code", MachineRole.Unset, "macos", apply: false, cli, Token);

        var roleNotice = Assert.Single(actions, a => a.Field == "machine_role");
        Assert.Equal(("automations", "manual", "unset", "personal or factory", false), (roleNotice.Repo, roleNotice.Action, roleNotice.OldValue, roleNotice.NewValue, roleNotice.Applied));
        Assert.Contains("rig factory role personal|factory", roleNotice.Detail, StringComparison.Ordinal);

        var planned = Assert.Single(actions, a => a.Action == "create");
        Assert.Equal("Universal", planned.Repo);
    }

    [Fact]
    public async Task Sync_creates_existing_and_new_per_run_automations_with_exact_cli_flags()
    {
        var existingSpec = OrcaAutomationsLoader.Parse(
            SpecMarkdown("Existing Job", workspaceMode: "existing", enabled: false, precheck: "pgrep chrome", precheckTimeout: 15, grace: 180, reuseSession: true),
            "existing.md");
        var newPerRunSpec = OrcaAutomationsLoader.Parse(
            SpecMarkdown("Fresh Job", workspaceMode: "new-per-run", setup: "skip", enabled: true),
            "fresh.md");

        var dryCli = new FakeOrcaCli(_ => """{"ok": true, "result": {"automations": []}}""");
        var planned = await OrcaAutomationsSync.SyncAsync([existingSpec, newPerRunSpec], "/Users/r/code", MachineRole.Personal, "macos", apply: false, dryCli, Token);
        Assert.Equal(2, planned.Count);
        Assert.All(planned, a => Assert.Equal(("create", false, "planned"), (a.Action, a.Applied, a.Detail)));
        Assert.Single(dryCli.Calls);

        var applyCli = new FakeOrcaCli(args => args[1] == "list" ? """{"ok": true, "result": {"automations": []}}""" : """{"ok": true}""");
        var applied = await OrcaAutomationsSync.SyncAsync(
            [existingSpec, newPerRunSpec], "/Users/r/code", MachineRole.Personal, "macos", apply: true, applyCli, Token, environment: "100.66.13.122");

        Assert.All(applied, a => Assert.Equal(("create", true), (a.Action, a.Applied)));
        Assert.Equal(3, applyCli.Calls.Count);
        Assert.Equal(["automations", "list", "--environment", "100.66.13.122", "--json"], applyCli.Calls[0]);

        var existingCall = applyCli.Calls[1];
        Assert.Contains("--workspace", existingCall);
        Assert.Contains("path:/Users/r/code/personal/rig", existingCall);
        Assert.Contains("--workspace-mode", existingCall);
        Assert.Contains("existing", existingCall);
        Assert.DoesNotContain("--repo", existingCall);
        Assert.DoesNotContain("--setup", existingCall);
        Assert.Contains("--disabled", existingCall);
        Assert.Contains("--precheck", existingCall);
        Assert.Contains("pgrep chrome", existingCall);
        Assert.Contains("--precheck-timeout", existingCall);
        Assert.Contains("15", existingCall);
        Assert.Contains("--missed-run-grace-minutes", existingCall);
        Assert.Contains("180", existingCall);
        Assert.Contains("--reuse-session", existingCall);
        Assert.Contains("--environment", existingCall);

        var freshCall = applyCli.Calls[2];
        Assert.Contains("--repo", freshCall);
        Assert.Contains("path:/Users/r/code/personal/rig", freshCall);
        Assert.Contains("--workspace-mode", freshCall);
        Assert.Contains("new-per-run", freshCall);
        Assert.Contains("--setup", freshCall);
        Assert.Contains("skip", freshCall);
        Assert.DoesNotContain("--workspace", freshCall);
        Assert.Contains("--enabled", freshCall);
        Assert.Contains("--fresh-session", freshCall);
    }

    [Fact]
    public async Task Sync_edits_only_drifted_fields_in_one_call_and_supports_precheck_removal_and_prompt_summary()
    {
        var spec = OrcaAutomationsLoader.Parse(
            """
            ---
            name: "Drifted Job"
            enabled: true
            role: personal
            os: [macos]
            provider: claude
            schedule: "30 8 * * *"
            timezone: UTC
            repo: personal/rig
            workspace_mode: new-per-run
            setup: run
            missed_run_grace_minutes: 60
            reuse_session: true
            ---
            New prompt body text.
            """,
            "drifted.md");

        const string LiveJson = """
            {
              "ok": true,
              "result": {
                "automations": [
                  {
                    "id": "auto-123",
                    "name": "Drifted Job",
                    "agentId": "antigravity",
                    "rrule": "0 8 * * *",
                    "timezone": "Europe/London",
                    "enabled": false,
                    "workspaceMode": "existing",
                    "runContext": {"path": "/code/personal/other"},
                    "precheck": {"command": "pgrep chrome", "timeoutSeconds": 15},
                    "missedRunGraceMinutes": 720,
                    "reuseSession": false,
                    "prompt": "Old prompt."
                  }
                ]
              }
            }
            """;

        var cli = new FakeOrcaCli(args => args[1] == "list" ? LiveJson : """{"ok": true}""");
        var planned = await OrcaAutomationsSync.SyncAsync([spec], "/code", MachineRole.Personal, "macos", apply: false, cli, Token);
        Assert.All(planned, a => Assert.Equal(("update", false, "planned"), (a.Action, a.Applied, a.Detail)));
        Assert.Single(cli.Calls);

        var actions = await OrcaAutomationsSync.SyncAsync([spec], "/code", MachineRole.Personal, "macos", apply: true, cli, Token);

        var fields = actions.Select(a => a.Field).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(
            ["enabled", "missed_run_grace_minutes", "path", "precheck", "prompt", "provider", "reuse_session", "schedule", "setup", "timezone", "workspace_mode"],
            fields.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("precheck_timeout", fields);
        Assert.All(actions, a => Assert.True(a.Applied));

        var promptAction = Assert.Single(actions, a => a.Field == "prompt");
        Assert.Contains("chars (", promptAction.OldValue, StringComparison.Ordinal);
        Assert.Contains("chars (", promptAction.NewValue, StringComparison.Ordinal);
        Assert.NotEqual(promptAction.OldValue, promptAction.NewValue);

        Assert.Equal(3, cli.Calls.Count);
        var editCall = cli.Calls[2];
        Assert.Equal("automations", editCall[0]);
        Assert.Equal("edit", editCall[1]);
        Assert.Equal("--id", editCall[2]);
        Assert.Equal("auto-123", editCall[3]);
        Assert.Contains("--repo", editCall);
        Assert.Contains("path:/code/personal/rig", editCall);
        Assert.Contains("--workspace-mode", editCall);
        Assert.Contains("new-per-run", editCall);
        Assert.Contains("--setup", editCall);
        Assert.Contains("run", editCall);
        Assert.Equal(1, editCall.Count(arg => arg == "--setup"));
        var precheckIndex = editCall.ToList().IndexOf("--precheck");
        Assert.True(precheckIndex >= 0);
        Assert.Equal(string.Empty, editCall[precheckIndex + 1]);
    }

    [Fact]
    public async Task Sync_reconciles_setup_policy_independently_of_workspace_or_path_drift()
    {
        var spec = OrcaAutomationsLoader.Parse(
            SpecMarkdown("Setup Job", workspaceMode: "new-per-run", setup: "run"),
            "setup.md");
        const string LiveJson = """
            {
              "ok": true,
              "result": {
                "automations": [
                  {
                    "id": "auto-setup",
                    "name": "Setup Job",
                    "agentId": "antigravity",
                    "rrule": "0 9 * * *",
                    "timezone": "Europe/London",
                    "enabled": true,
                    "workspaceMode": "new_per_run",
                    "setupDecision": "skip",
                    "runContext": {"path": "/code/personal/rig"},
                    "precheck": null,
                    "reuseSession": false,
                    "prompt": "Prompt for Setup Job."
                  }
                ]
              }
            }
            """;

        var cli = new FakeOrcaCli(args => args[1] == "list" ? LiveJson : """{"ok": true}""");
        var planned = await OrcaAutomationsSync.SyncAsync([spec], "/code", MachineRole.Personal, "macos", apply: false, cli, Token);
        Assert.All(planned, a => Assert.Equal(("update", false, "planned"), (a.Action, a.Applied, a.Detail)));
        Assert.Single(cli.Calls);

        var actions = await OrcaAutomationsSync.SyncAsync([spec], "/code", MachineRole.Personal, "macos", apply: true, cli, Token);

        var action = Assert.Single(actions);
        Assert.Equal(("setup", "skip", "run", true), (action.Field, action.OldValue, action.NewValue, action.Applied));
        Assert.Equal(["automations", "edit", "--id", "auto-setup", "--setup", "run", "--json"], cli.Calls[2]);
    }

    [Fact]
    public async Task Sync_sends_only_single_drifted_field_and_updates_precheck_timeout()
    {
        var spec = OrcaAutomationsLoader.Parse(
            SpecMarkdown("Timed Job", precheck: "pgrep chrome", precheckTimeout: 30, grace: 180),
            "timed.md");
        const string LiveJson = """
            {
              "ok": true,
              "result": {
                "automations": [
                  {
                    "id": "auto-9",
                    "name": "Timed Job",
                    "agentId": "antigravity",
                    "rrule": "0 9 * * *",
                    "timezone": "Europe/London",
                    "enabled": true,
                    "workspaceMode": "existing",
                    "runContext": {"path": "/code/personal/rig/"},
                    "precheck": {"command": "pgrep chrome", "timeoutSeconds": 15},
                    "missedRunGraceMinutes": 180,
                    "reuseSession": false,
                    "prompt": "Prompt for Timed Job."
                  }
                ]
              }
            }
            """;

        var cli = new FakeOrcaCli(args => args[1] == "list" ? LiveJson : """{"ok": true}""");
        var planned = await OrcaAutomationsSync.SyncAsync([spec], "/code", MachineRole.Personal, "macos", apply: false, cli, Token);
        Assert.All(planned, a => Assert.Equal(("update", false, "planned"), (a.Action, a.Applied, a.Detail)));
        Assert.Single(cli.Calls);

        var actions = await OrcaAutomationsSync.SyncAsync([spec], "/code", MachineRole.Personal, "macos", apply: true, cli, Token);

        var action = Assert.Single(actions);
        Assert.Equal(("precheck_timeout", "15", "30", true), (action.Field, action.OldValue, action.NewValue, action.Applied));
        Assert.Equal(["automations", "edit", "--id", "auto-9", "--precheck-timeout", "30", "--json"], cli.Calls[2]);
    }

    [Fact]
    public async Task Sync_reports_unmanaged_automations_without_deleting_and_respects_target_name_and_errors()
    {
        var spec = OrcaAutomationsLoader.Parse(SpecMarkdown("Known Job"), "known.md");
        const string LiveJson = """
            {
              "ok": true,
              "result": {
                "automations": [
                  {
                    "id": "id-known",
                    "name": "Known Job",
                    "agentId": "antigravity",
                    "rrule": "0 9 * * *",
                    "timezone": "Europe/London",
                    "enabled": true,
                    "workspaceMode": "existing",
                    "runContext": {"path": "C:\\Code\\personal\\rig"},
                    "precheck": null,
                    "reuseSession": false,
                    "prompt": "Prompt for Known Job."
                  },
                  {
                    "id": "id-extra",
                    "name": "Handcrafted",
                    "agentId": "claude",
                    "rrule": "0 10 * * *",
                    "timezone": "Europe/London",
                    "enabled": true,
                    "workspaceMode": "existing",
                    "runContext": {"path": "C:\\Code\\personal\\rig"},
                    "prompt": "Manual one."
                  }
                ]
              }
            }
            """;

        var cli = new FakeOrcaCli(_ => LiveJson);
        var all = await OrcaAutomationsSync.SyncAsync([spec], @"C:\code", MachineRole.Personal, "windows", apply: true, cli, Token);
        var unmanaged = Assert.Single(all);
        Assert.Equal(("Handcrafted", "manual", "unmanaged", false), (unmanaged.Repo, unmanaged.Action, unmanaged.Field, unmanaged.Applied));
        Assert.Single(cli.Calls);

        var targeted = await OrcaAutomationsSync.SyncAsync([spec], @"C:\code", MachineRole.Personal, "windows", apply: true, cli, Token, targetName: "Known Job");
        Assert.Empty(targeted);

        var failingList = await OrcaAutomationsSync.SyncAsync([spec], "/code", MachineRole.Personal, "macos", apply: false, new FakeOrcaCli(_ => null), Token);
        Assert.Equal("error", Assert.Single(failingList).Action);

        var failingCreate = await OrcaAutomationsSync.SyncAsync(
            [spec], "/code", MachineRole.Personal, "macos", apply: true,
            new FakeOrcaCli(args => args[1] == "list" ? """{"ok": true, "result": {"automations": []}}""" : null),
            Token);
        Assert.Equal("error", Assert.Single(failingCreate).Action);

        var failingEdit = await OrcaAutomationsSync.SyncAsync(
            [spec with { Enabled = false }], @"C:\code", MachineRole.Personal, "windows", apply: true,
            new FakeOrcaCli(args => args[1] == "list" ? LiveJson : """{"ok": false}"""),
            Token,
            targetName: "Known Job");
        Assert.Equal("error", Assert.Single(failingEdit).Action);

        var invalidJsonEdit = await OrcaAutomationsSync.SyncAsync(
            [spec with { Enabled = false }], @"C:\code", MachineRole.Personal, "windows", apply: true,
            new FakeOrcaCli(args => args[1] == "list" ? LiveJson : "not-json"),
            Token,
            targetName: "Known Job");
        Assert.Equal("error", Assert.Single(invalidJsonEdit).Action);

        var emptyOkEdit = await OrcaAutomationsSync.SyncAsync(
            [spec with { Enabled = false, Precheck = "test 1", PrecheckTimeout = 10, MissedRunGraceMinutes = 60 }],
            "relative-code-root",
            MachineRole.Personal,
            "linux",
            apply: true,
            new FakeOrcaCli(args => args[1] == "list" ? LiveJson : "   "),
            Token,
            targetName: "Known Job");
        Assert.All(emptyOkEdit, a => Assert.True(a.Applied));
        Assert.Contains(emptyOkEdit, a => a.Field == "path");
        Assert.Contains(emptyOkEdit, a => a.Field == "precheck" && a.OldValue.Length == 0);
        Assert.Contains(emptyOkEdit, a => a.Field == "precheck_timeout" && a.OldValue.Length == 0);
        Assert.Contains(emptyOkEdit, a => a.Field == "missed_run_grace_minutes" && a.OldValue.Length == 0);

        Assert.Equal("/personal/rig", OrcaAutomationsSync.ResolveRepoPath("/", "personal/rig"));
    }

    [Fact]
    public void OsName_maps_every_platform()
    {
        Assert.Equal("macos", OrcaAutomationsSync.OsName(OrcaOs.MacOs));
        Assert.Equal("windows", OrcaAutomationsSync.OsName(OrcaOs.Windows));
        Assert.Equal("linux", OrcaAutomationsSync.OsName(OrcaOs.Linux));
    }

    private static string SpecMarkdown(
        string name,
        string role = "personal",
        string workspaceMode = "existing",
        string? setup = null,
        bool enabled = true,
        string? precheck = null,
        int? precheckTimeout = null,
        int? grace = null,
        bool reuseSession = false)
    {
        List<string> lines =
        [
            "---",
            $"name: \"{name}\"",
            $"enabled: {(enabled ? "true" : "false")}",
            $"role: {role}",
            "provider: antigravity",
            "schedule: \"0 9 * * *\"",
            "timezone: Europe/London",
            "repo: personal/rig",
            $"workspace_mode: {workspaceMode}",
        ];
        if (setup is not null)
        {
            lines.Add($"setup: {setup}");
        }

        if (precheck is not null)
        {
            lines.Add($"precheck: \"{precheck}\"");
        }

        if (precheckTimeout is not null)
        {
            lines.Add($"precheck_timeout: {precheckTimeout}");
        }

        if (grace is not null)
        {
            lines.Add($"missed_run_grace_minutes: {grace}");
        }

        lines.Add($"reuse_session: {(reuseSession ? "true" : "false")}");
        lines.Add("---");
        lines.Add($"Prompt for {name}.");
        return string.Join('\n', lines);
    }

    private static string BuildListJson(IReadOnlyList<OrcaAutomationSpec> specs, string codeRoot)
    {
        var items = new System.Text.Json.Nodes.JsonArray();
        var index = 0;
        foreach (var spec in specs)
        {
            var item = new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = $"id-{index++}",
                ["name"] = spec.Name,
                ["agentId"] = spec.Provider,
                ["rrule"] = spec.Schedule,
                ["timezone"] = spec.Timezone,
                ["enabled"] = spec.Enabled,
                ["workspaceMode"] = spec.WorkspaceMode == "new-per-run" ? "new_per_run" : "existing",
                ["runContext"] = new System.Text.Json.Nodes.JsonObject { ["path"] = OrcaAutomationsSync.ResolveRepoPath(codeRoot, spec.Repo) },
                ["precheck"] = spec.Precheck is null
                    ? null
                    : new System.Text.Json.Nodes.JsonObject { ["command"] = spec.Precheck, ["timeoutSeconds"] = spec.PrecheckTimeout },
                ["missedRunGraceMinutes"] = spec.MissedRunGraceMinutes,
                ["reuseSession"] = spec.ReuseSession,
                ["prompt"] = spec.Prompt,
            };
            items.Add(item);
        }

        return new System.Text.Json.Nodes.JsonObject
        {
            ["ok"] = true,
            ["result"] = new System.Text.Json.Nodes.JsonObject { ["automations"] = items },
        }.ToJsonString();
    }

    private static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Join(folder.FullName, "rig.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("rig.slnx is not above the test output folder.");
    }
}
