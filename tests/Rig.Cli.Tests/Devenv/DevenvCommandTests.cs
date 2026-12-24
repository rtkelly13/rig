using System.CommandLine;
using Microsoft.Data.Sqlite;
using Rig.Cli.Devenv;
using Rig.Core.Devenv;
using Rig.Core.Layout;
using Rig.Core.Roots;
using Rig.Core.Storage;
using Rig.Core.Tests;
using Rig.Core.Tests.Devenv;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Policy;
using Rig.Core.Workspace;

namespace Rig.Cli.Tests.Devenv;

/// <summary><c>rig devenv claude</c>, <c>opencode</c> and <c>estate-rules</c>; ported from <c>test_ai_tools.py</c>. Every home is a temp folder.</summary>
public sealed class DevenvCommandTests : IDisposable
{
    private readonly TempDir _home = new();
    private readonly PluginServer _server = new();
    private readonly FontServer _fonts = new();
    private readonly FakeProc _proc = new();

    public void Dispose()
    {
        _fonts.Dispose();
        _server.Dispose();
        _home.Dispose();
    }

    private string Settings => ClaudeBaseline.SettingsPath(_home.Path);

    private string Hook => SessionLedger.HookPath(_home.Path);

    private string GateHook => BuildGateHook.Hook.HookPath(_home.Path);

    private Command Build(TextWriter output, TextWriter error, string? policy = null, string? roleDb = null) =>
        new DevenvCommand(
            new DevenvHost(Path.Join(_home.Path, "not-this-home"), policy ?? PolicyFiles.Real, false, Checkout, Path.Join(_home.Path, "not-this-root"), "/bin/zsh", p => p == "claude" ? "/bin/claude" : null, RoleDb: roleDb),
            _server.Plugins,
            _fonts.Fonts,
            _proc,
            output,
            error).Build();

    private static string Checkout => Path.Join(Path.GetTempPath(), "rig");

    private async Task<(int Code, string Out, string Err)> RunAsync(params string[] args) => await RunWithAsync(null, args);

    private async Task<(int Code, string Out, string Err)> RunWithAsync(string? policy, params string[] args) =>
        await InvokeAsync(policy, ["claude", .. args]);

    private async Task<(int Code, string Out, string Err)> InvokeAsync(string? policy, string[] args, string? roleDb = null)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Build(output, error, policy, roleDb)
            .Parse([.. args, "--home", _home.Path])
            .InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, TestContext.Current.CancellationToken);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Devenv_offers_the_ported_subcommands() =>
        Assert.Equal(["doctor", "agent-launcher", "agents", "agy", "claude", "codex", "estate-rules", "fonts", "gh", "obsidian-plugins", "opencode", "setup", "ai", "tools", "runtimes", "update", "git", "terminal"], Build(TextWriter.Null, TextWriter.Null).Subcommands.Select(c => c.Name));

    [Fact]
    public async Task Claude_applies_the_baseline_and_hook_then_reports_up_to_date()
    {
        var rulesPath = ClaudeRules.FilePath(_home.Path);
        var (code, output, error) = await RunAsync();

        Assert.Equal(0, code);
        Assert.Empty(error);
        Assert.Contains($"Applying 15 baseline updates to {Settings}:\n  + permissions.defaultMode: 'acceptEdits'\n", output, StringComparison.Ordinal);
        Assert.Contains($"✓ Session-ledger hook script installed at {Hook}\n", output, StringComparison.Ordinal);
        Assert.Contains($"✓ Build-gate hook script installed at {GateHook}\n", output, StringComparison.Ordinal);
        Assert.Contains($"  + hooks.PreToolUse: {BuildGateHook.Command(GateHook, 8090)}\n", output, StringComparison.Ordinal);
        Assert.Contains($"✓ Successfully updated Claude Code settings at {Settings}\n", output, StringComparison.Ordinal);
        Assert.Contains($"✓ Successfully updated Claude Code rules at {rulesPath}\n", output, StringComparison.Ordinal);
        Assert.Contains("\nclaude: ", output, StringComparison.Ordinal);
        Assert.True(SessionLedger.ScriptCurrent(Hook));
        Assert.Equal(HookScriptState.Current, SessionLedger.State(SettingsFile.Load(Settings)!, Hook));
        Assert.Equal(HookScriptState.Current, BuildGateHook.Hook.State(SettingsFile.Load(Settings)!, GateHook));
        Assert.True(File.Exists(rulesPath));
        Assert.Contains(ClaudeRules.Begin, await File.ReadAllTextAsync(rulesPath, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Join(_home.Path, "not-this-home")));

        var (again, second, _) = await RunAsync();

        Assert.Equal(0, again);
        Assert.StartsWith($"✓ Claude Code settings up to date: {Settings}\n✓ Claude Code rules up to date: {rulesPath}\nclaude: ", second, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dry_run_writes_nothing()
    {
        var (code, output, _) = await RunAsync("--dry-run");

        Assert.Equal(0, code);
        Assert.Contains($"Installing the session-ledger hook script at {Hook}\n", output, StringComparison.Ordinal);
        Assert.Contains($"Installing the build-gate hook script at {GateHook}\n", output, StringComparison.Ordinal);
        Assert.Contains("Dry run: no changes written.\n", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Join(_home.Path, ".claude")));
    }

    [Fact]
    public async Task Unreadable_settings_are_left_for_the_user_to_fix()
    {
        await File.WriteAllTextAsync(_home.File(".claude/settings.json"), "[1]", TestContext.Current.CancellationToken);

        var (code, output, error) = await RunAsync();

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal($"! {Settings} is not a readable JSON object; fix it by hand, then re-run.\n", error);
        Assert.Equal("[1]", await File.ReadAllTextAsync(Settings, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Hook));
    }

    [Fact]
    public async Task A_policy_that_cannot_load_fails_after_the_baseline()
    {
        var (code, output, error) = await RunWithAsync(Path.Join(_home.Path, "none.json"));

        Assert.Equal(1, code);
        Assert.Contains("✓ Successfully updated Claude Code settings", output, StringComparison.Ordinal);
        Assert.StartsWith("rig devenv claude: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_outdated_script_alone_is_reinstalled()
    {
        _ = await RunAsync();
        await File.WriteAllTextAsync(Hook, "// an older script\n", TestContext.Current.CancellationToken);

        var (code, output, _) = await RunAsync();

        Assert.Equal(0, code);
        Assert.StartsWith($"Installing the session-ledger hook script at {Hook}\n✓ Session-ledger hook script installed at {Hook}\nclaude: ", output, StringComparison.Ordinal);
        Assert.True(SessionLedger.ScriptCurrent(Hook));
    }

    [Fact]
    public async Task A_script_that_cannot_install_leaves_the_settings_alone()
    {
        _ = _home.Folder(".claude/hooks/session-ledger.mjs");

        var (code, output, error) = await RunAsync();

        Assert.Equal(1, code);
        Assert.StartsWith($"Failed to install {Hook}: ", error, StringComparison.Ordinal);
        Assert.EndsWith("; Claude Code settings left unchanged.\n", error, StringComparison.Ordinal);
        Assert.DoesNotContain("claude: ", output, StringComparison.Ordinal);
        Assert.False(File.Exists(Settings));
    }

    [Fact]
    public async Task Settings_that_cannot_be_written_fail_before_the_projection()
    {
        _ = _home.Folder($".claude/settings.json.{Environment.ProcessId}.tmp");

        var (code, output, error) = await RunAsync();

        Assert.Equal(1, code);
        Assert.StartsWith("Failed to write Claude settings: ", error, StringComparison.Ordinal);
        Assert.DoesNotContain("claude: ", output, StringComparison.Ordinal);
        Assert.False(File.Exists(Settings));
    }

    [Fact]
    public async Task Check_walks_the_hook_states_and_changes_nothing()
    {
        Assert.Equal((1, "Session-ledger hook: not wired in settings.json\nBuild-gate hook: not wired in settings.json\n", string.Empty), await RunAsync("--check"));
        Assert.False(Directory.Exists(Path.Join(_home.Path, ".claude")));

        _ = await RunAsync();
        Assert.Equal((0, "Session-ledger hook: installed\nBuild-gate hook: installed\n", string.Empty), await RunAsync("--check"));

        await File.WriteAllTextAsync(Hook, "// an older script\n", TestContext.Current.CancellationToken);
        Assert.Equal((1, "Session-ledger hook: script out of date\nBuild-gate hook: installed\n", string.Empty), await RunAsync("--check"));

        File.Delete(Hook);
        Assert.Equal((1, "Session-ledger hook: script missing\nBuild-gate hook: installed\n", string.Empty), await RunAsync("--check"));

        await File.WriteAllTextAsync(Settings, "not json", TestContext.Current.CancellationToken);
        Assert.Equal((1, "Session-ledger hook: not wired in settings.json\nBuild-gate hook: not wired in settings.json\n", string.Empty), await RunAsync("--check"));
    }

    [Fact]
    public async Task Each_other_harness_checks_its_gate_and_passes_when_it_is_not_set_up_here()
    {
        var codex = Path.Join(_home.Path, ".codex");
        Assert.Equal((0, $"Codex build gate: not set up here ({codex} is missing)\n", string.Empty), await InvokeAsync(null, ["codex", "--check"]));

        _ = Directory.CreateDirectory(codex);
        _ = Directory.CreateDirectory(Path.Join(_home.Path, ".gemini"));
        Assert.Equal((1, "Codex build gate: not wired (run 'rig devenv codex')\n", string.Empty), await InvokeAsync(null, ["codex", "--check"]));
        Assert.Equal((1, "Antigravity build gate: not wired (run 'rig devenv agy')\n", string.Empty), await InvokeAsync(null, ["agy", "--check"]));

        _ = await InvokeAsync(null, ["codex"]);
        Assert.Equal((0, "Codex build gate: installed\n", string.Empty), await InvokeAsync(null, ["codex", "--check"]));
        Assert.False(File.Exists(Path.Join(_home.Path, ".gemini", "config", "hooks.json")));
    }

    [Fact]
    public async Task Opencode_check_tells_an_out_of_date_plugin_from_a_missing_one()
    {
        _ = Directory.CreateDirectory(Path.Join(_home.Path, ".config", "opencode"));
        Assert.Equal((1, "OpenCode build gate: script missing (run 'rig devenv opencode')\n", string.Empty), await InvokeAsync(null, ["opencode", "--check"]));

        _ = await InvokeAsync(null, ["opencode"]);
        Assert.Equal((0, "OpenCode build gate: installed\n", string.Empty), await InvokeAsync(null, ["opencode", "--check"]));

        await File.WriteAllTextAsync(BuildGateHarnesses.OpencodeFiles(_home.Path)[0].Path, "// an older plugin\n", TestContext.Current.CancellationToken);
        Assert.Equal((1, "OpenCode build gate: script out of date (run 'rig devenv opencode')\n", string.Empty), await InvokeAsync(null, ["opencode", "--check"]));
    }

    private string Opencode => OpencodeDefaults.ConfigPath(_home.Path);

    private string Rules => Path.Join(_home.Path, "code", "personal", "AGENTS.md");

    private string OpencodeGateInstalled =>
        string.Concat(BuildGateHarnesses.OpencodeFiles(_home.Path).Select(file => $"Installing the OpenCode build-gate file at {file.Path}\n")) + "✓ OpenCode build gate wired\n";

    [Fact]
    public async Task Opencode_merges_the_defaults_then_reports_them_configured()
    {
        var (code, output, error) = await InvokeAsync(null, ["opencode"]);

        Assert.Equal((0, string.Empty), (code, error));
        Assert.StartsWith($"✓ Configured OpenCode default settings at {Opencode}\n{OpencodeGateInstalled}opencode: ", output, StringComparison.Ordinal);
        var written = SettingsFile.Load(Opencode)!;
        Assert.Null(OpencodeDefaults.Merge(written)); // the defaults, plus the policy the projection added
        Assert.True(written.ContainsKey("permission"));

        var (again, second, _) = await InvokeAsync(null, ["opencode"]);

        Assert.Equal(0, again);
        Assert.StartsWith($"✓ OpenCode config already configured: {Opencode}\n✓ OpenCode build gate up to date\nopencode: ", second, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Opencode_merges_defaults_into_the_config_file_opencode_reads()
    {
        var path = _home.File(".config/opencode/opencode.jsonc");
        await File.WriteAllTextAsync(path, "{\"permission\":{\"bash\":{\"*\":\"ask\"}}}", TestContext.Current.CancellationToken);

        var (code, output, error) = await InvokeAsync(null, ["opencode"]);

        Assert.Equal((0, string.Empty), (code, error));
        Assert.StartsWith($"✓ Configured OpenCode default settings at {path}\n{OpencodeGateInstalled}opencode: ", output, StringComparison.Ordinal);
        Assert.True(SettingsFile.Load(path)!.ContainsKey("agents"));
        Assert.False(File.Exists(Path.Join(_home.Path, ".config", "opencode", "opencode.json")));
    }

    [Fact]
    public async Task A_commented_opencode_jsonc_is_left_to_its_author()
    {
        var path = _home.File(".config/opencode/opencode.jsonc");
        var original = "{\n  // hand edits stay\n  \"permission\": {\"bash\": {\"*\": \"ask\"}}\n}\n";
        await File.WriteAllTextAsync(path, original, TestContext.Current.CancellationToken);

        var (code, output, error) = await InvokeAsync(null, ["opencode"]);

        Assert.Equal((0, string.Empty), (code, error));
        Assert.Contains("apply by hand", output, StringComparison.Ordinal);
        Assert.Contains(OpencodeGateInstalled, output, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_opencode_dry_run_writes_nothing()
    {
        var (code, output, _) = await InvokeAsync(null, ["opencode", "--dry-run"]);

        Assert.Equal(0, code);
        Assert.StartsWith($"Dry run: would merge defaults into {Opencode}\n", output, StringComparison.Ordinal);
        Assert.Contains($"Installing the OpenCode build-gate file at {BuildGateHarnesses.OpencodeFiles(_home.Path)[1].Path}\n", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Join(_home.Path, ".config", "opencode")));
    }

    [Fact]
    public async Task An_unreadable_opencode_config_is_left_alone()
    {
        await File.WriteAllTextAsync(_home.File(".config/opencode/config.json"), "{\"a\": 1, \"a\": 2}", TestContext.Current.CancellationToken);

        var (code, output, error) = await InvokeAsync(null, ["opencode"]);

        Assert.Equal((1, $"Created OpenCode global context at {RigGlobalContext.OpencodePath(_home.Path)}\n"), (code, output));
        Assert.Equal($"! {Opencode} is not a readable JSON object; fix it by hand, then re-run.\n", error);
    }

    [Fact]
    public async Task An_opencode_config_that_cannot_be_written_fails_before_the_projection()
    {
        _ = _home.Folder($".config/opencode/opencode.json.{Environment.ProcessId}.tmp");

        var (code, output, error) = await InvokeAsync(null, ["opencode"]);

        Assert.Equal(1, code);
        Assert.StartsWith("! Failed to write OpenCode config: ", error, StringComparison.Ordinal);
        Assert.DoesNotContain("opencode: ", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_opencode_policy_that_cannot_load_fails()
    {
        var (code, _, error) = await InvokeAsync(Path.Join(_home.Path, "none.json"), ["opencode"]);

        Assert.Equal(1, code);
        Assert.StartsWith("rig devenv opencode: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Estate_rules_skip_a_home_without_the_estate()
    {
        var (code, output, _) = await InvokeAsync(null, ["estate-rules"]);

        Assert.Equal(0, code);
        Assert.Equal($"Estate root not present, skipping: {Path.Join(_home.Path, "code", "personal")}\n", output);
    }

    [Fact]
    public async Task Estate_rules_are_created_then_up_to_date_and_never_make_a_claude_md()
    {
        _ = _home.Folder("code/personal");

        var (code, output, _) = await InvokeAsync(null, ["estate-rules"]);

        Assert.Equal(0, code);
        Assert.Equal($"Created estate agent rules at {Rules}\n✓ Estate agent rules created at {Rules}\n", output);
        Assert.Equal(EstateRules.Merge(null).Content, await File.ReadAllTextAsync(Rules, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Join(_home.Path, "code", "personal", "CLAUDE.md")));

        Assert.Equal((0, $"✓ Estate agent rules up to date: {Rules}\n", string.Empty), await InvokeAsync(null, ["estate-rules"]));
    }

    [Fact]
    public async Task An_estate_rules_dry_run_writes_nothing()
    {
        await File.WriteAllTextAsync(_home.File("code/personal/AGENTS.md"), "Mine.\n", TestContext.Current.CancellationToken);

        var (code, output, _) = await InvokeAsync(null, ["estate-rules", "--dry-run"]);

        Assert.Equal(0, code);
        Assert.Equal($"Updated estate agent rules at {Rules}\nDry run: no changes written.\n", output);
        Assert.Equal("Mine.\n", await File.ReadAllTextAsync(Rules, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Estate_rules_that_cannot_be_written_fail()
    {
        _ = _home.Folder("code/personal/AGENTS.md");

        var (code, _, error) = await InvokeAsync(null, ["estate-rules"]);

        Assert.Equal(1, code);
        Assert.StartsWith("Failed to write estate rules: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_factory_machine_tells_each_harness_why_bare_gh_is_the_wrong_identity()
    {
        await StateRoleAsync("factory");

        foreach (var (command, path) in new (string Command, string Path)[]
        {
            ("claude", ClaudeRules.FilePath(_home.Path)),
            ("agy", AgyRules.FilePath(_home.Path)),
            ("codex", RigGlobalContext.CodexPath(_home.Path)),
            ("opencode", RigGlobalContext.OpencodePath(_home.Path)),
        })
        {
            var (code, _, error) = await InvokeAsync(null, [command]);
            Assert.Equal(0, code);
            Assert.Empty(error);
            Assert.Contains(RigGlobalContext.FactoryGitHub, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }

        var rules = Path.Join(_home.Path, "code", "personal");
        _ = Directory.CreateDirectory(rules);
        var (estate, _, estateError) = await InvokeAsync(null, ["estate-rules"]);
        Assert.Equal(0, estate);
        Assert.Empty(estateError);
        Assert.Contains(RigGlobalContext.FactoryGitHub, await File.ReadAllTextAsync(Path.Join(rules, "AGENTS.md"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_personal_machine_keeps_the_gh_login_out_of_the_factory_sentence()
    {
        await StateRoleAsync("personal");

        var (code, _, error) = await InvokeAsync(null, ["claude"]);

        Assert.Equal(0, code);
        Assert.Empty(error);
        var written = await File.ReadAllTextAsync(ClaudeRules.FilePath(_home.Path), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(RigGlobalContext.FactoryGitHub, written, StringComparison.Ordinal);
        Assert.Contains(RigGlobalContext.PersonalGitHub, written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_home_uses_its_own_role_and_not_the_operator_database()
    {
        var db = Path.Join(_home.Path, "operator.db");
        LocalMachine.SetRole(db, MachineRole.Factory, TimeProvider.System);
        var workspace = _home.File("operator-workspace.json");
        await File.WriteAllTextAsync(workspace, """{"role":"factory"}""", TestContext.Current.CancellationToken);
        var other = _home.Folder("other-home");
        Directory.CreateDirectory(Path.Join(other, ".rig"));
        await File.WriteAllTextAsync(Path.Join(other, ".rig", "machine.json"), """{"schema":"rig.machine/1","role":"personal"}""", TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await new DevenvCommand(
            new DevenvHost(Path.Join(_home.Path, "not-this-home"), PolicyFiles.Real, false, Checkout, Path.Join(_home.Path, "not-this-root"), "/bin/zsh", p => p == "claude" ? "/bin/claude" : null, WorkspaceConfig: workspace, RoleDb: db),
            _server.Plugins,
            _fonts.Fonts,
            _proc,
            output,
            error).Build().Parse(["claude", "--home", other]).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, TestContext.Current.CancellationToken);

        Assert.Equal(0, code);
        Assert.Empty(error.ToString());
        var written = await File.ReadAllTextAsync(ClaudeRules.FilePath(other), TestContext.Current.CancellationToken);
        Assert.Contains(RigGlobalContext.PersonalGitHub, written, StringComparison.Ordinal);
        Assert.DoesNotContain(RigGlobalContext.FactoryGitHub, written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_operator_home_still_lets_its_database_role_win()
    {
        var home = _home.Folder("this-home");
        var db = Path.Join(home, "rig.db");
        LocalMachine.SetRole(db, MachineRole.Factory, TimeProvider.System);
        Directory.CreateDirectory(Path.Join(home, ".rig"));
        await File.WriteAllTextAsync(Path.Join(home, ".rig", "machine.json"), """{"schema":"rig.machine/1","role":"personal"}""", TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await new DevenvCommand(
            new DevenvHost(home, PolicyFiles.Real, false, Checkout, Path.Join(_home.Path, "not-this-root"), "/bin/zsh", p => p == "claude" ? "/bin/claude" : null, RoleDb: db),
            _server.Plugins,
            _fonts.Fonts,
            _proc,
            output,
            error).Build().Parse(["claude", "--home", home]).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, TestContext.Current.CancellationToken);

        Assert.Equal(0, code);
        var written = await File.ReadAllTextAsync(ClaudeRules.FilePath(home), TestContext.Current.CancellationToken);
        Assert.Contains(RigGlobalContext.FactoryGitHub, written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dry_run_does_not_migrate_a_database_without_role_tables()
    {
        var home = _home.Folder("dry-home");
        var db = Path.Join(home, "rig.db");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            using var version = connection.CreateCommand();
            version.CommandText = "PRAGMA user_version = 5;";
            _ = await version.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        Directory.CreateDirectory(Path.Join(home, ".rig"));
        await File.WriteAllTextAsync(Path.Join(home, ".rig", "machine.json"), """{"schema":"rig.machine/1","role":"personal"}""", TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await new DevenvCommand(
            new DevenvHost(home, PolicyFiles.Real, false, Checkout, Path.Join(_home.Path, "not-this-root"), "/bin/zsh", _ => null, RoleDb: db),
            _server.Plugins,
            _fonts.Fonts,
            _proc,
            output,
            error).Build().Parse(["agy", "--dry-run", "--home", home]).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, TestContext.Current.CancellationToken);

        Assert.Equal(0, code);
        Assert.Contains("Dry run: no changes written.", output.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(AgyRules.FilePath(home)));
        using var read = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await read.OpenAsync(TestContext.Current.CancellationToken);
        using var check = read.CreateCommand();
        check.CommandText = "PRAGMA user_version";
        Assert.Equal(5L, (long)(await check.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
        check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'machine_role'";
        Assert.Equal(0L, (long)(await check.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
    }

    private async Task StateRoleAsync(string role)
    {
        Directory.CreateDirectory(Path.Join(_home.Path, ".rig"));
        await File.WriteAllTextAsync(
            MachineConfig.MachineFile(_home.Path),
            "{\"schema\":\"" + MachineConfig.MachineSchema + "\",\"role\":\"" + role + "\"}",
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Agy_global_context_is_created_then_up_to_date()
    {
        var target = AgyRules.FilePath(_home.Path);
        var (code, output, _) = await InvokeAsync(null, ["agy"]);

        Assert.Equal(0, code);
        var script = BuildGateHarnesses.AgyScriptPath(_home.Path);
        Assert.Equal(
            $"Created AGY global context at {target}\nInstalling the Antigravity build-gate file at {script}\n  + rig-build-gate.PreToolUse: {BuildGateHook.Command(script, 8090)}\n✓ Antigravity build gate wired\n",
            output);
        Assert.True(File.Exists(target));
        Assert.Contains(AgyRules.Begin, await File.ReadAllTextAsync(target, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(HookScriptState.Current, BuildGateHarnesses.AgyState(SettingsFile.Load(BuildGateHarnesses.AgyHooksPath(_home.Path))!, script));

        Assert.Equal((0, $"✓ AGY global context up to date: {target}\n✓ Antigravity build gate up to date\n", string.Empty), await InvokeAsync(null, ["agy"]));
    }

    [Fact]
    public async Task An_agy_dry_run_writes_nothing()
    {
        var target = AgyRules.FilePath(_home.Path);
        var (code, output, _) = await InvokeAsync(null, ["agy", "--dry-run"]);

        Assert.Equal(0, code);
        var script = BuildGateHarnesses.AgyScriptPath(_home.Path);
        Assert.Equal(
            $"Created AGY global context at {target}\nDry run: no changes written.\n" +
            $"Installing the Antigravity build-gate file at {script}\n  + {BuildGateHarnesses.AgyName}.PreToolUse: {BuildGateHook.Command(script, 8090)}\nDry run: no changes written.\n",
            output);
        Assert.False(Directory.Exists(Path.Join(_home.Path, ".gemini")));
    }

    [Fact]
    public async Task Codex_global_context_is_created_with_its_header_then_up_to_date_and_the_policy_is_projected()
    {
        var target = RigGlobalContext.CodexPath(_home.Path);

        var (code, output, error) = await InvokeAsync(null, ["codex"]);

        Assert.Equal((0, string.Empty), (code, error));
        Assert.StartsWith($"Created Codex global context at {target}\ncodex: ", output, StringComparison.Ordinal);
        var written = await File.ReadAllTextAsync(target, TestContext.Current.CancellationToken);
        Assert.StartsWith("# Rig Global Rules\n\nManaged by `rig devenv codex`.", written, StringComparison.Ordinal);
        Assert.Contains(RigGlobalContext.Render(), written, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Join(_home.Path, ".codex", "rules", "default.rules")));

        var (again, second, _) = await InvokeAsync(null, ["codex"]);

        Assert.Equal(0, again);
        Assert.StartsWith($"✓ Codex global context up to date: {target}\ncodex: ", second, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Codex_keeps_what_is_written_outside_the_markers()
    {
        var target = _home.File(".codex/AGENTS.md");
        await File.WriteAllTextAsync(target, "# Mine\n\nKeep this.\n", TestContext.Current.CancellationToken);

        var (code, output, _) = await InvokeAsync(null, ["codex"]);

        Assert.Equal(0, code);
        Assert.StartsWith($"Updated Codex global context at {target}\n", output, StringComparison.Ordinal);
        Assert.Equal($"# Mine\n\nKeep this.\n\n{RigGlobalContext.Render()}", await File.ReadAllTextAsync(target, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_failed_codex_context_write_leaves_the_existing_file_whole()
    {
        var target = _home.File(".codex/AGENTS.md");
        await File.WriteAllTextAsync(target, "# Mine\n\nKeep this.\n", TestContext.Current.CancellationToken);
        _ = _home.Folder($".codex/AGENTS.md.{Environment.ProcessId}.tmp");

        var (code, _, error) = await InvokeAsync(null, ["codex"]);

        Assert.Equal(1, code);
        Assert.StartsWith("Failed to write Codex global context: ", error, StringComparison.Ordinal);
        Assert.Equal("# Mine\n\nKeep this.\n", await File.ReadAllTextAsync(target, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_codex_dry_run_writes_nothing()
    {
        var (code, output, _) = await InvokeAsync(null, ["codex", "--dry-run"]);

        Assert.Equal(0, code);
        Assert.StartsWith($"Created Codex global context at {RigGlobalContext.CodexPath(_home.Path)}\nDry run: no changes written.\n", output, StringComparison.Ordinal);
        Assert.False(File.Exists(RigGlobalContext.CodexPath(_home.Path)));
    }

    [Fact]
    public async Task Opencode_writes_its_global_context_even_when_a_commented_config_is_left_alone()
    {
        var config = _home.File(".config/opencode/opencode.jsonc");
        await File.WriteAllTextAsync(config, "{\n  // hand edits stay\n}\n", TestContext.Current.CancellationToken);
        var target = RigGlobalContext.OpencodePath(_home.Path);

        var (code, output, error) = await InvokeAsync(null, ["opencode"]);

        Assert.Equal((0, string.Empty), (code, error));
        Assert.EndsWith($"Created OpenCode global context at {target}\n", output, StringComparison.Ordinal);
        var written = await File.ReadAllTextAsync(target, TestContext.Current.CancellationToken);
        Assert.StartsWith("# Rig Global Rules\n\nManaged by `rig devenv opencode`.", written, StringComparison.Ordinal);
        Assert.Contains(RigGlobalContext.Render(), written, StringComparison.Ordinal);

        var (_, second, _) = await InvokeAsync(null, ["opencode"]);

        Assert.EndsWith($"✓ OpenCode global context up to date: {target}\n", second, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agy_keeps_other_hooks_in_its_hooks_file()
    {
        var hooks = _home.File(".gemini/config/hooks.json");
        await File.WriteAllTextAsync(hooks, """{"orca-status":{"Stop":[]}}""", TestContext.Current.CancellationToken);

        Assert.Equal(0, (await InvokeAsync(null, ["agy"])).Code);

        Assert.Equal(["orca-status", BuildGateHarnesses.AgyName], SettingsFile.Load(hooks)!.Select(entry => entry.Key));
    }

    [Fact]
    public async Task Codex_gets_the_gate_after_its_existing_hooks_and_is_told_to_approve_it()
    {
        var hooks = _home.File(".codex/hooks.json");
        await File.WriteAllTextAsync(hooks, """{"hooks":{"PreToolUse":[{"hooks":[{"type":"command","command":"orca"}]}]}}""", TestContext.Current.CancellationToken);
        var script = BuildGateHarnesses.CodexScriptPath(_home.Path);

        var (code, output, error) = await InvokeAsync(null, ["codex"]);

        Assert.Equal((0, string.Empty), (code, error));
        Assert.EndsWith(
            $"Installing the Codex build-gate file at {script}\n  + hooks.PreToolUse: {BuildGateHook.Command(script, 8090)}\n✓ Codex build gate wired\n" +
            "Codex skips a new hook until it is approved: start codex and approve the build-gate hook when it asks.\n",
            output,
            StringComparison.Ordinal);
        var groups = SettingsFile.Load(hooks)!["hooks"]!["PreToolUse"]!.AsArray();
        Assert.Equal(["orca", BuildGateHook.Command(script, 8090)], groups.Select(group => (string?)group!["hooks"]![0]!["command"]));
        Assert.Equal("Bash", (string?)groups[1]!["matcher"]);

        var (again, second, _) = await InvokeAsync(null, ["codex"]);

        Assert.Equal(0, again);
        Assert.EndsWith("✓ Codex build gate up to date\n", second, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"hooks":null}""", "$.hooks is null, expected an object")]
    [InlineData("""{"hooks":[]}""", "$.hooks is a list, expected an object")]
    [InlineData("""{"hooks":"x"}""", "$.hooks is a string, expected an object")]
    [InlineData("""{"hooks":1}""", "$.hooks is a number, expected an object")]
    [InlineData("""{"hooks":true}""", "$.hooks is a boolean, expected an object")]
    [InlineData("""{"hooks":{"PreToolUse":{}}}""", "$.hooks.PreToolUse is an object, expected a list")]
    public async Task A_codex_hooks_file_of_the_wrong_shape_fails_and_is_left_alone(string content, string problem)
    {
        var hooks = _home.File(".codex/hooks.json");
        await File.WriteAllTextAsync(hooks, content, TestContext.Current.CancellationToken);

        var (code, output, error) = await InvokeAsync(null, ["codex"]);

        Assert.Equal(1, code);
        Assert.DoesNotContain("build gate wired", output, StringComparison.Ordinal);
        Assert.Equal($"! {hooks}: {problem}; fix it by hand, then re-run.\n", error);
        Assert.Equal(content, await File.ReadAllTextAsync(hooks, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(BuildGateHarnesses.CodexScriptPath(_home.Path)));
    }

    [Fact]
    public async Task An_unreadable_codex_hooks_file_fails_and_is_left_alone()
    {
        var hooks = _home.File(".codex/hooks.json");
        await File.WriteAllTextAsync(hooks, "not json", TestContext.Current.CancellationToken);

        var (code, _, error) = await InvokeAsync(null, ["codex"]);

        Assert.Equal((1, $"! {hooks} is not a readable JSON object; fix it by hand, then re-run.\n"), (code, error));
        Assert.Equal("not json", await File.ReadAllTextAsync(hooks, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(BuildGateHarnesses.CodexScriptPath(_home.Path)));
    }

    [Fact]
    public async Task A_gate_script_that_cannot_be_installed_leaves_the_hooks_unwired()
    {
        var script = _home.Folder(Path.GetRelativePath(_home.Path, BuildGateHarnesses.CodexScriptPath(_home.Path)));

        var (code, output, error) = await InvokeAsync(null, ["codex"]);

        Assert.Equal(1, code);
        Assert.StartsWith($"Failed to install {script}: ", error, StringComparison.Ordinal);
        Assert.DoesNotContain("approve the build-gate hook", output, StringComparison.Ordinal);
        Assert.False(File.Exists(BuildGateHarnesses.CodexHooksPath(_home.Path)));
    }

    [Fact]
    public async Task A_failed_agy_context_write_stops_before_the_gate()
    {
        _ = _home.Folder($".gemini/GEMINI.md.{Environment.ProcessId}.tmp");

        var (code, _, error) = await InvokeAsync(null, ["agy"]);

        Assert.Equal(1, code);
        Assert.StartsWith("Failed to write AGY global context: ", error, StringComparison.Ordinal);
        Assert.False(File.Exists(BuildGateHarnesses.AgyHooksPath(_home.Path)));
    }

    [Fact]
    public async Task A_codex_dry_run_plans_the_gate_when_the_same_run_would_create_its_folder()
    {
        var (code, output, _) = await InvokeAsync(null, ["codex", "--dry-run"]);

        Assert.Equal(0, code);
        Assert.Contains($"Installing the Codex build-gate file at {BuildGateHarnesses.CodexScriptPath(_home.Path)}\n", output, StringComparison.Ordinal);
        Assert.EndsWith("Dry run: no changes written.\n", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Join(_home.Path, ".codex")));
    }

    private string Vault => ObsidianPlugins.DefaultVault(EstateLayout.Isolated(_home.Path).Personal);

    private const string Restart =
        "Restart Obsidian to load newly installed plugins. Plugins needing an in-app API key must be configured in Obsidian's settings.\n";

    [Fact]
    public async Task Obsidian_plugins_skip_a_folder_that_is_not_a_vault()
    {
        Assert.Equal((0, $"Not an Obsidian vault, skipping: {Vault}\n", string.Empty), await InvokeAsync(null, ["obsidian-plugins"]));
        Assert.Empty(_server.Asked);
    }

    [Fact]
    public async Task Obsidian_plugins_install_enable_then_report_installed()
    {
        await File.WriteAllTextAsync(_home.File("code/personal/obsidian-vault/.obsidian/core-plugins.json"), "{}", TestContext.Current.CancellationToken);
        _ = _server.WithPlugins("1.0", [.. ObsidianPlugins.DefaultPlugins]);

        var (code, output, error) = await InvokeAsync(null, ["obsidian-plugins"]);

        Assert.Equal((0, string.Empty), (code, error));
        Assert.Equal(
            string.Concat(ObsidianPlugins.DefaultPlugins.Select(id => $"installed Plugin {id} 1.0\n  + enabled {id}\n")) + "enabled core plugin: properties\n" + Restart,
            output);
        Assert.Equal("1.0", ObsidianPlugins.InstalledVersion(Vault, "templater-obsidian"));

        var (again, second, _) = await InvokeAsync(null, ["obsidian-plugins"]);

        Assert.Equal(0, again);
        Assert.Equal(string.Concat(ObsidianPlugins.DefaultPlugins.Select(id => $"✓ Plugin {id} 1.0 already installed\n")) + Restart, second);
    }

    [Fact]
    public async Task An_obsidian_dry_run_into_another_vault_writes_nothing()
    {
        var vault = _home.Folder("elsewhere/.obsidian");
        _ = _server.WithPlugins("2.0", [.. ObsidianPlugins.DefaultPlugins]);

        var (code, output, _) = await InvokeAsync(null, ["obsidian-plugins", "--dry-run", "--vault", Path.GetDirectoryName(vault)!]);

        Assert.Equal(0, code);
        Assert.StartsWith("would install Plugin obsidian-local-rest-api 2.0\n  + enabled obsidian-local-rest-api\n", output, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(vault));
    }

    [Fact]
    public async Task An_unreachable_registry_fails()
    {
        _ = _home.Folder("code/personal/obsidian-vault/.obsidian");

        var (code, output, error) = await InvokeAsync(null, ["obsidian-plugins"]);

        Assert.Equal((1, string.Empty), (code, output));
        Assert.StartsWith("Could not fetch the Obsidian plugin registry: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plugin_that_cannot_install_fails_after_the_rest()
    {
        _ = _home.Folder("code/personal/obsidian-vault/.obsidian");
        _ = _server.WithPlugins("1.0", [.. ObsidianPlugins.DefaultPlugins.Skip(1)]);
        _ = _server.Bodies.Remove(PluginServer.Release("templater-obsidian"));

        var (code, output, error) = await InvokeAsync(null, ["obsidian-plugins"]);

        Assert.Equal(1, code);
        Assert.StartsWith("obsidian-local-rest-api: not in the community plugin registry\ntemplater-obsidian: could not read latest release (", error, StringComparison.Ordinal);
        Assert.Contains("installed Plugin obsidian-tasks-plugin 1.0\n", output, StringComparison.Ordinal);
        Assert.EndsWith(Restart, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agents_lists_each_known_agent_and_whether_it_is_on_the_path()
    {
        using var writer = new StringWriter();
        var code = await Build(writer, TextWriter.Null).Parse(["agents"]).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);
        var output = writer.ToString().ReplaceLineEndings("\n");

        Assert.Equal(0, code);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Detected AI coding assistants:", lines[0]);
        Assert.Equal(KnownAgents.All.Count + 1, lines.Length);
        Assert.Equal("  Claude Code                claude    found", lines[2]);
        Assert.Equal("  OpenAI Codex               codex     not found", lines[3]);
    }

    private string Root => Path.Join(_home.Path, "code");

    private string Zshrc => Path.Join(_home.Path, ".zshrc");

    [Fact]
    public async Task Agent_launcher_writes_an_executable_shim_and_the_shortcut_then_reports_up_to_date()
    {
        var (code, output, error) = await InvokeAsync(null, ["agent-launcher", "--root", Root]);

        var shim = Path.Join(Root, "agent.sh");
        Assert.Equal((0, string.Empty), (code, error));
        Assert.Equal($"OK: Agent launcher shim ready: {shim}\nOK: Agent shortcut configured in .zshrc\n", output);
        Assert.Equal(LauncherShim.Posix(LauncherShim.CliProject(Checkout)), await File.ReadAllTextAsync(shim, TestContext.Current.CancellationToken));
        Assert.Equal(LauncherShim.PosixBlock(shim) + "\n", await File.ReadAllTextAsync(Zshrc, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Join(Root, "agent.ps1")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal((UnixFileMode)0b111_101_101, File.GetUnixFileMode(shim));
        }

        var (again, second, _) = await InvokeAsync(null, ["agent-launcher", "--root", Root]);

        Assert.Equal((0, $"OK: Agent launcher shim ready: {shim}\nAgent shortcut block in .zshrc is already up to date.\n"), (again, second));
    }

    [Fact]
    public async Task Agent_launcher_dry_run_writes_nothing()
    {
        var (code, output, _) = await InvokeAsync(null, ["agent-launcher", "--root", Root, "--dry-run"]);

        Assert.Equal((0, $"[dry-run] Would write agent launcher shim to {Root}\n[dry-run] Would update agent shortcut in {Zshrc}\n"), (code, output));
        Assert.False(Directory.Exists(Root));
        Assert.False(File.Exists(Zshrc));
    }

    [Fact]
    public async Task Agent_launcher_reports_a_failed_shim_write()
    {
        await File.WriteAllTextAsync(Root, "a file where the root goes", TestContext.Current.CancellationToken);

        var (code, _, error) = await InvokeAsync(null, ["agent-launcher", "--root", Root]);

        Assert.Equal(1, code);
        Assert.StartsWith("Failed to write the agent launcher shim: ", error, StringComparison.Ordinal);
        Assert.False(File.Exists(Zshrc));
    }

    [Fact]
    public async Task Agent_launcher_reports_a_failed_profile_write()
    {
        var profile = _home.Folder("profile-is-a-folder");

        var (code, _, error) = await InvokeAsync(null, ["agent-launcher", "--root", Root, "--profile", profile]);

        Assert.Equal(1, code);
        Assert.StartsWith("Failed to configure agent shortcut: ", error, StringComparison.Ordinal);
    }

    private string Overlay => GhScopes.Target(_home.Path, null);

    [Fact]
    public async Task Gh_installs_the_overlay_then_reports_it_installed()
    {
        var (missing, report, _) = await InvokeAsync(null, ["gh", "--check"]);

        Assert.Equal(1, missing);
        Assert.Equal($"gh scope overlay ({Overlay}): not installed\n", report);

        var (code, output, error) = await InvokeAsync(null, ["gh"]);

        Assert.Equal(0, code);
        Assert.Empty(error);
        Assert.Equal($"✓ Wrote gh scope overlay (admin:org, read:user) to {Overlay}\n  Check and reconcile the token with: devenv doctor git auth (workspace)\n", output);
        Assert.Equal(GhScopes.Overlay, await File.ReadAllTextAsync(Overlay, TestContext.Current.CancellationToken));

        var (again, second, _) = await InvokeAsync(null, ["gh"]);

        Assert.Equal(0, again);
        Assert.StartsWith("✓ gh scope overlay is installed (admin:org, read:user).\n", second, StringComparison.Ordinal);
        Assert.Equal(0, (await InvokeAsync(null, ["gh", "--check"])).Code);
    }

    [Fact]
    public async Task Gh_dry_run_writes_nothing()
    {
        var (code, output, _) = await InvokeAsync(null, ["gh", "--dry-run"]);

        Assert.Equal(0, code);
        Assert.Equal($"Would write gh scope overlay (admin:org, read:user) to {Overlay}\n", output);
        Assert.False(File.Exists(Overlay));
    }

    [Fact]
    public async Task Gh_reports_a_failed_write()
    {
        _ = _home.File(".config/devenv");

        var (code, _, error) = await InvokeAsync(null, ["gh"]);

        Assert.Equal(1, code);
        Assert.StartsWith("Failed to write the gh scope overlay: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gh_honours_xdg_config_home_only_for_the_default_home()
    {
        var config = Path.Join(_home.Path, "xdg");
        var command = new DevenvCommand(new DevenvHost(_home.Path, PolicyFiles.Real, false, Checkout, _home.Path, null, _ => null, config), _server.Plugins, _fonts.Fonts, _proc, TextWriter.Null, TextWriter.Null).Build();

        Assert.Equal(0, await command.Parse(["gh"]).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken));

        Assert.True(File.Exists(GhScopes.Target(_home.Path, config)));
        Assert.False(File.Exists(Overlay));
    }

    private string Fonts => NerdFonts.Folder(_home.Path, windows: false, macOS: false);

    [Fact]
    public async Task Fonts_installs_each_missing_family_then_reports_them_present()
    {
        _ = _fonts.WithAll();
        var (missing, report, _) = await InvokeAsync(null, ["fonts", "--check"]);

        Assert.Equal(1, missing);
        Assert.Equal("  JetBrainsMono Nerd Font    missing\n  CascadiaCode Nerd Font     missing\n  FiraCode Nerd Font         missing\n", report);

        var (code, output, error) = await InvokeAsync(null, ["fonts"]);

        Assert.Equal(0, code);
        Assert.Empty(error);
        Assert.Equal(
            string.Concat(NerdFonts.All.Select(f => $"Downloading {f.Name} from {NerdFonts.Url(f)}...\n✓ Installed font: {f.Name}\n")),
            output);
        Assert.True(File.Exists(Path.Join(Fonts, "FiraCodeNerdFont-Regular.ttf")));

        var (again, second, _) = await InvokeAsync(null, ["fonts"]);

        Assert.Equal(0, again);
        Assert.Equal(string.Concat(NerdFonts.All.Select(f => $"✓ Font already present: {f.Name}\n")), second);
        Assert.Equal(0, (await InvokeAsync(null, ["fonts", "--check"])).Code);
        Assert.Equal(3, _fonts.Asked.Count);
    }

    [Fact]
    public async Task Fonts_dry_run_downloads_nothing()
    {
        var (code, output, _) = await InvokeAsync(null, ["fonts", "--dry-run"]);

        Assert.Equal(0, code);
        Assert.Equal(string.Concat(NerdFonts.All.Select(f => $"Dry run: would download and install {f.Name}\n")), output);
        Assert.Empty(_fonts.Asked);
    }

    [Fact]
    public async Task Fonts_keeps_going_after_a_failed_family_and_exits_1()
    {
        _ = _fonts.With(NerdFonts.All[1], "CascadiaCodeNerdFont-Regular.ttf");

        var (code, output, error) = await InvokeAsync(null, ["fonts"]);

        Assert.Equal(1, code);
        Assert.Contains("✓ Installed font: CascadiaCode Nerd Font\n", output, StringComparison.Ordinal);
        Assert.StartsWith("! Could not download/install JetBrainsMono Nerd Font: ", error, StringComparison.Ordinal);
        Assert.Contains("! Could not download/install FiraCode Nerd Font: ", error, StringComparison.Ordinal);
    }
}
