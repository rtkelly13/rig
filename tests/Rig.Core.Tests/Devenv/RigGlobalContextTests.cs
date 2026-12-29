using Rig.Core.Devenv;
using Rig.Core.Storage;

namespace Rig.Core.Tests.Devenv;

/// <summary>Unit tests for <see cref="RigGlobalContext.CheckTargets"/> drift detection.</summary>
public sealed class RigGlobalContextTests : IDisposable
{
    private readonly TempDir _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void CheckTargets_reports_not_installed_when_no_files_or_binaries_exist()
    {
        var personalRoot = Path.Join(_home.Path, "code", "personal");

        var checks = RigGlobalContext.CheckTargets(_home.Path, _ => null, personalRoot, MachineRole.Personal);

        Assert.Equal(5, checks.Count);
        Assert.All(checks, check => Assert.Equal(ContextSyncState.NotInstalled, check.State));
    }

    [Fact]
    public void CheckTargets_omits_estate_rules_when_personal_root_is_null_or_whitespace()
    {
        var checks = RigGlobalContext.CheckTargets(_home.Path, _ => null, personalRoot: "   ", MachineRole.Personal);

        Assert.Equal(4, checks.Count);
        Assert.DoesNotContain(checks, check => check.Label == "Estate Rules");
    }

    [Fact]
    public void CheckTargets_reports_missing_for_installed_assistants_including_grok_and_existing_estate_folder()
    {
        var personalRoot = _home.Folder("code/personal");

        var checks = RigGlobalContext.CheckTargets(
            _home.Path,
            program => program is "grok" or "agy" or "codex" or "opencode" ? $"/usr/local/bin/{program}" : null,
            personalRoot,
            MachineRole.Personal);

        Assert.Equal(5, checks.Count);
        Assert.All(checks, check => Assert.Equal(ContextSyncState.Missing, check.State));
        Assert.Equal(
            [
                ("Claude/Grok Context", "rig devenv claude"),
                ("AGY Context", "rig devenv agy"),
                ("Codex Context", "rig devenv codex"),
                ("OpenCode Context", "rig devenv opencode"),
                ("Estate Rules", "rig devenv estate-rules"),
            ],
            checks.Select(check => (check.Label, check.FixCommand)).ToArray());
    }

    [Theory]
    [InlineData(MachineRole.Unset)]
    [InlineData(MachineRole.Personal)]
    [InlineData(MachineRole.Factory)]
    public void CheckTargets_reports_up_to_date_when_every_file_matches_effective_role_including_crlf_and_user_notes(MachineRole role)
    {
        var personalRoot = _home.Folder("code/personal");
        File.WriteAllText(
            _home.File(".claude/rules/rig.md"),
            ClaudeRules.Merge("# Custom Note\n", role).Content.ReplaceLineEndings("\r\n"));
        File.WriteAllText(
            _home.File(".gemini/GEMINI.md"),
            AgyRules.Merge("## Memories\n- keep me\n", role).Content);
        File.WriteAllText(
            _home.File(".codex/AGENTS.md"),
            RigGlobalContext.Merge(null, RigGlobalContext.HeaderFor("rig devenv codex"), role).Content);
        File.WriteAllText(
            _home.File(".config/opencode/AGENTS.md"),
            RigGlobalContext.Merge(null, RigGlobalContext.HeaderFor("rig devenv opencode"), role).Content);
        File.WriteAllText(
            Path.Join(personalRoot, "AGENTS.md"),
            EstateRules.Merge("# Estate Notes\n", role).Content.ReplaceLineEndings("\r\n"));

        var checks = RigGlobalContext.CheckTargets(_home.Path, _ => null, personalRoot, role);

        Assert.Equal(5, checks.Count);
        Assert.All(checks, check => Assert.Equal(ContextSyncState.UpToDate, check.State));
    }

    [Theory]
    [InlineData(MachineRole.Unset, MachineRole.Personal)]
    [InlineData(MachineRole.Personal, MachineRole.Factory)]
    [InlineData(MachineRole.Factory, MachineRole.Personal)]
    public void CheckTargets_detects_out_of_sync_when_files_were_rendered_for_another_role(MachineRole writtenRole, MachineRole effectiveRole)
    {
        var personalRoot = _home.Folder("code/personal");
        File.WriteAllText(_home.File(".claude/rules/rig.md"), ClaudeRules.Merge(null, writtenRole).Content);
        File.WriteAllText(_home.File(".gemini/GEMINI.md"), AgyRules.Merge(null, writtenRole).Content);
        File.WriteAllText(_home.File(".codex/AGENTS.md"), RigGlobalContext.Merge(null, RigGlobalContext.HeaderFor("rig devenv codex"), writtenRole).Content);
        File.WriteAllText(_home.File(".config/opencode/AGENTS.md"), RigGlobalContext.Merge(null, RigGlobalContext.HeaderFor("rig devenv opencode"), writtenRole).Content);
        File.WriteAllText(Path.Join(personalRoot, "AGENTS.md"), EstateRules.Merge(null, writtenRole).Content);

        var checks = RigGlobalContext.CheckTargets(_home.Path, _ => null, personalRoot, effectiveRole);

        Assert.Equal(5, checks.Count);
        Assert.All(checks, check => Assert.Equal(ContextSyncState.OutOfSync, check.State));
    }

    [Fact]
    public void CheckTargets_detects_out_of_sync_for_stale_blocks_and_files_missing_markers()
    {
        var personalRoot = _home.Folder("code/personal");
        File.WriteAllText(_home.File(".claude/rules/rig.md"), $"{RigGlobalContext.Begin}\nstale\n{RigGlobalContext.End}\n");
        File.WriteAllText(_home.File(".gemini/GEMINI.md"), "## User notes without markers\n");
        File.WriteAllText(Path.Join(personalRoot, "AGENTS.md"), "# AGENTS.md\n\nNo managed estate block here.\n");

        var checks = RigGlobalContext.CheckTargets(_home.Path, _ => null, personalRoot, MachineRole.Personal);

        Assert.Equal(ContextSyncState.OutOfSync, checks.Single(check => check.Label == "Claude/Grok Context").State);
        Assert.Equal(ContextSyncState.OutOfSync, checks.Single(check => check.Label == "AGY Context").State);
        Assert.Equal(ContextSyncState.NotInstalled, checks.Single(check => check.Label == "Codex Context").State);
        Assert.Equal(ContextSyncState.NotInstalled, checks.Single(check => check.Label == "OpenCode Context").State);
        Assert.Equal(ContextSyncState.OutOfSync, checks.Single(check => check.Label == "Estate Rules").State);
    }

    [Fact]
    public void CheckTargets_reports_read_error_per_target_and_continues_checking_remaining_targets()
    {
        var personalRoot = _home.Folder("code/personal");
        var agyPath = _home.File(".gemini/GEMINI.md");
        var claudePath = _home.File(".claude/rules/rig.md");
        var estatePath = Path.Join(personalRoot, "AGENTS.md");
        File.WriteAllText(agyPath, AgyRules.Merge(null, MachineRole.Personal).Content);
        File.WriteAllText(claudePath, ClaudeRules.Merge(null, MachineRole.Personal).Content);
        File.WriteAllText(estatePath, EstateRules.Merge(null, MachineRole.Personal).Content);

        string Reader(string path) =>
            path == agyPath ? throw new IOException("device locked") :
            path == estatePath ? throw new UnauthorizedAccessException("permission denied") :
            File.ReadAllText(path);

        var checks = RigGlobalContext.CheckTargets(_home.Path, _ => null, personalRoot, MachineRole.Personal, Reader);

        var claude = checks.Single(check => check.Label == "Claude/Grok Context");
        var agy = checks.Single(check => check.Label == "AGY Context");
        var estate = checks.Single(check => check.Label == "Estate Rules");
        Assert.Equal(ContextSyncState.UpToDate, claude.State);
        Assert.Null(claude.Error);
        Assert.Equal(ContextSyncState.ReadError, agy.State);
        Assert.Equal("device locked", agy.Error);
        Assert.Equal(ContextSyncState.ReadError, estate.State);
        Assert.Equal("permission denied", estate.Error);
    }

    [Fact]
    public void CheckTargets_validates_required_arguments()
    {
        Assert.Throws<ArgumentNullException>(() => RigGlobalContext.CheckTargets(null!, _ => null));
        Assert.Throws<ArgumentException>(() => RigGlobalContext.CheckTargets(string.Empty, _ => null));
        Assert.Throws<ArgumentNullException>(() => RigGlobalContext.CheckTargets(_home.Path, null!));
    }
}
