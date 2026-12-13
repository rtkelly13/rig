using System.Text.Json.Nodes;
using Rig.Core.Governance;

namespace Rig.Core.Tests.Governance;

/// <summary><see cref="RepoHygiene"/> over temp repos. Ported from the repo hygiene tests.</summary>
public sealed class RepoHygieneTests : IDisposable
{
    private readonly TempDir _root = new();

    public void Dispose() => _root.Dispose();

    private string Repo => _root.Folder("app");

    // Every policy here requires the `lint` job that LintedInCi declares, unless the JSON names its own checks.
    private static RepoPolicies Policy(string json)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        var defaults = root["defaults"]!.AsObject();
        defaults["required_checks"] ??= new JsonArray("lint");
        return RepoPolicies.Parse(root, "policy.json");
    }

    private void Put(string relative, string content) => File.WriteAllText(_root.File($"app/{relative}"), content);

    private string Read(string relative) => File.ReadAllText(Path.Join(Repo, relative));

    private void LintedInCi() => Put(".github/workflows/ci.yml", $$"""
        on: pull_request
        jobs:
          lint:
            runs-on: ubuntu-latest
            steps:
              - uses: ls-lint/action@{{new string('0', 40)}} # v2.3.2
        """);

    [Fact]
    public void Agents_md_is_created_then_reads_as_configured()
    {
        Assert.Equal("MISSING", RepoHygiene.InspectAgentsMd(Repo).Status);
        Assert.Equal("created", RepoHygiene.AlignAgentsMd(Repo, dryRun: true).Status);
        Assert.False(File.Exists(Path.Join(Repo, "AGENTS.md")));

        Assert.Equal("created", RepoHygiene.AlignAgentsMd(Repo, dryRun: false).Status);

        Assert.StartsWith("# APP\n\n## 🛑", Read("AGENTS.md"), StringComparison.Ordinal);
        Assert.Equal(new HygieneResult("CONFIGURED", true), RepoHygiene.InspectAgentsMd(Repo));
        Assert.Equal("already_configured", RepoHygiene.AlignAgentsMd(Repo, dryRun: false).Status);
    }

    [Fact]
    public void Agents_md_without_the_section_gets_it_appended_and_a_divergent_one_is_left()
    {
        Put("AGENTS.md", "# App\n");
        Assert.Equal("PARTIAL", RepoHygiene.InspectAgentsMd(Repo).Status);

        Assert.Equal("appended", RepoHygiene.AlignAgentsMd(Repo, dryRun: false).Status);
        Assert.StartsWith("# App\n\n\n## 🛑", Read("AGENTS.md"), StringComparison.Ordinal);

        Put("AGENTS.md", "# App\n\n## 🛑 Repository Conventions & Workflow Policy\n\n1. Something else.\n");
        var divergent = RepoHygiene.AlignAgentsMd(Repo, dryRun: false);
        Assert.Equal("divergent", divergent.Status);
        Assert.Contains("agents-audit", divergent.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Npmrc_is_only_for_node_repos_and_gets_the_registry_prepended()
    {
        Assert.Equal(new HygieneResult("N/A (No package.json)", true), RepoHygiene.InspectNpmrc(Repo));
        Assert.Equal("skipped", RepoHygiene.AlignNpmrc(Repo, dryRun: false).Status);

        Put("package.json", "{}");
        Put(".npmrc", "save-exact=true\n");
        Assert.Equal("MISSING / DRIFTED", RepoHygiene.InspectNpmrc(Repo).Status);
        Assert.Equal("aligned", RepoHygiene.AlignNpmrc(Repo, dryRun: false).Status);

        Assert.Equal($"{RepoHygiene.NpmrcRegistry}\nsave-exact=true\n", Read(".npmrc"));
        Assert.True(RepoHygiene.InspectNpmrc(Repo).IsAligned);
        Assert.Equal("already_configured", RepoHygiene.AlignNpmrc(Repo, dryRun: false).Status);
    }

    [Fact]
    public void Unpinned_action_refs_are_counted()
    {
        Assert.Equal(new HygieneResult("N/A (No Workflows)", true), RepoHygiene.InspectPinnedShas(Repo));

        Put(".github/workflows/ci.yml", $"""
            jobs:
              ci:
                steps:
                  - uses: actions/checkout@v4
                  - uses: actions/setup-node@{new string('a', 40)} # v4
                  - uses: ./local-action
            """);
        Put(".github/workflows/release.yaml", "      - uses: actions/cache@main\n");

        Assert.Equal(new HygieneResult("UNPINNED (2 actions)", UnpinnedCount: 2), RepoHygiene.InspectPinnedShas(Repo));
    }

    [Fact]
    public void Fully_pinned_workflows_read_as_pinned()
    {
        Put(".github/workflows/ci.yml", $"      - uses: actions/checkout@{new string('0', 40)}\n");

        Assert.Equal(new HygieneResult("PINNED", true), RepoHygiene.InspectPinnedShas(Repo));
    }

    [Fact]
    public void Quoted_and_reusable_workflow_refs_are_checked_too()
    {
        Put(".github/workflows/ci.yml", """
                  - uses: "actions/checkout@v4"
                  - uses: 'actions/cache@main'
              build:
                uses: acme/workflows/.github/workflows/build.yml@main
            """);

        Assert.Equal(new HygieneResult("UNPINNED (3 actions)", UnpinnedCount: 3), RepoHygiene.InspectPinnedShas(Repo));
    }

    [Fact]
    public void Markers_only_in_comments_are_not_a_guard()
    {
        Put(".git/hooks/pre-push", "#!/bin/sh\n# DIRECT PUSH TO MAIN BLOCKED\n# git lfs pre-push\nexit 0\n");

        Assert.Equal("MISSING", RepoHygiene.InspectGitHooks(Repo).Status);
        Assert.Equal("aligned", RepoHygiene.AlignGitHooks(Repo, dryRun: true).Status);
    }

    [Fact]
    public void Hooks_need_a_hooks_folder()
    {
        Assert.Equal("MISSING", RepoHygiene.InspectGitHooks(Repo).Status);
        Assert.Equal(new HygieneResult("skipped", Reason: "No .git/hooks directory found"), RepoHygiene.AlignGitHooks(Repo, dryRun: false));
    }

    [Fact]
    public void A_hook_without_the_lfs_handoff_is_outdated()
    {
        Put(".git/hooks/pre-push", "echo DIRECT PUSH TO MAIN BLOCKED\n");

        Assert.Equal("OUTDATED", RepoHygiene.InspectGitHooks(Repo).Status);
        Assert.Equal("aligned", RepoHygiene.AlignGitHooks(Repo, dryRun: true).Status);
        Assert.Equal("echo DIRECT PUSH TO MAIN BLOCKED\n", Read(".git/hooks/pre-push"));
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void The_installed_hook_is_executable_and_current()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "file modes are POSIX-only");
        _ = _root.Folder("app/.git/hooks");

        Assert.Equal("aligned", RepoHygiene.AlignGitHooks(Repo, dryRun: false).Status);

        var hook = Path.Join(Repo, ".git", "hooks", "pre-push");
        Assert.Equal(RepoHygiene.PrePushHookContent, File.ReadAllText(hook));
        Assert.True(File.GetUnixFileMode(hook).HasFlag(UnixFileMode.UserExecute));
        Assert.Equal(new HygieneResult("ENFORCED", true), RepoHygiene.InspectGitHooks(Repo));
        Assert.Equal("already_configured", RepoHygiene.AlignGitHooks(Repo, dryRun: false).Status);
    }

    [Fact]
    public void A_lowercase_todo_is_renamed_keeping_its_content()
    {
        Put("todo.md", "- [ ] mine\n");

        Assert.Equal("MISSING", RepoHygiene.InspectTodoMd(Repo).Status);
        Assert.Equal("renamed_to_uppercase", RepoHygiene.AlignTodoMd(Repo, dryRun: true).Status);
        Assert.Equal("MISSING", RepoHygiene.InspectTodoMd(Repo).Status);
        Assert.Equal("renamed_to_uppercase", RepoHygiene.AlignTodoMd(Repo, dryRun: false).Status);

        Assert.Equal(["TODO.md"], Directory.EnumerateFileSystemEntries(Repo).Select(Path.GetFileName));
        Assert.Equal("- [ ] mine\n", Read("TODO.md"));
        Assert.Equal(new HygieneResult("PRESENT", true), RepoHygiene.InspectTodoMd(Repo));
        Assert.Equal("already_exists", RepoHygiene.AlignTodoMd(Repo, dryRun: false).Status);
    }

    [Fact]
    public void A_missing_todo_is_created()
    {
        Assert.Equal("aligned", RepoHygiene.AlignTodoMd(Repo, dryRun: false).Status);

        Assert.Equal("# TODO: APP\n\n- [ ] Local tasks and notes (gitignored)\n", Read("TODO.md"));
    }

    [Fact]
    public void Ls_lint_without_a_policy_needs_only_the_shell_bans()
    {
        LintedInCi();
        Assert.Equal("MISSING", RepoHygiene.InspectLsLint(Repo, null, "app").Status);
        Put(".ls-lint.yml", "ls:\n  .sh: exists:0\n");
        Assert.Equal("INCOMPLETE_RULES", RepoHygiene.InspectLsLint(Repo, null, "app").Status);

        Assert.Equal("aligned", RepoHygiene.AlignLsLint(Repo, null, "app", dryRun: false).Status);

        Assert.Equal(RepoHygiene.RenderLsLintConfig([], [], []), Read(".ls-lint.yml"));
        Assert.DoesNotContain("scripts:", Read(".ls-lint.yml"), StringComparison.Ordinal);
        Assert.True(RepoHygiene.InspectLsLint(Repo, null, "app").IsAligned);
        Assert.Equal("already_configured", RepoHygiene.AlignLsLint(Repo, null, "app", dryRun: false).Status);
    }

    [Fact]
    public void Ls_lint_carries_the_policy_exceptions_and_script_rules()
    {
        var policy = Policy("""
            {"defaults": {"script_ban": {"allowed_exceptions": ["tools/legacy.sh"], "allowed_script_extensions": ["cs"], "banned_script_extensions": [".py"]}}}
            """);
        LintedInCi();
        Put(".ls-lint.yml", RepoHygiene.RenderLsLintConfig([], [], []));
        Assert.Equal(
            new HygieneResult("MISSING_EXCEPTIONS", File: Path.Join(Repo, ".ls-lint.yml"), Reason: "Missing allowed exception: tools/legacy.sh"),
            RepoHygiene.InspectLsLint(Repo, policy, "app"));
        Put(".ls-lint.yml", RepoHygiene.RenderLsLintConfig(["tools/legacy.sh"], [], []));
        Assert.Equal("MISSING_SCRIPTS_RULES", RepoHygiene.InspectLsLint(Repo, policy, "app").Status);
        Put(".ls-lint.yml", RepoHygiene.RenderLsLintConfig(["tools/legacy.sh"], [".cs"], []));
        Assert.Equal("Missing banned script extension: .py", RepoHygiene.InspectLsLint(Repo, policy, "app").Reason);
        Put(".ls-lint.yml", RepoHygiene.RenderLsLintConfig(["tools/legacy.sh"], [], [".py"]));
        Assert.Equal("Missing allowed script extension: .cs", RepoHygiene.InspectLsLint(Repo, policy, "app").Reason);

        Assert.Equal("aligned", RepoHygiene.AlignLsLint(Repo, policy, "app", dryRun: false).Status);

        var config = Read(".ls-lint.yml");
        Assert.Contains("  scripts:\n    .dir: regex:.*\n", config, StringComparison.Ordinal);
        Assert.Contains("    .cs: regex:.*\n    .py: exists:0\n    .*: exists:0\n\nignore:\n", config, StringComparison.Ordinal);
        Assert.DoesNotContain("  \"scripts/**\":", config, StringComparison.Ordinal);
        Assert.EndsWith("  # Explicit repository exceptions:\n  - tools/legacy.sh\n", config, StringComparison.Ordinal);
        Assert.True(RepoHygiene.InspectLsLint(Repo, policy, "app").IsAligned);
    }

    [Fact]
    public void A_disabled_ban_checks_no_exceptions_and_a_narrower_ban_checks_only_its_extensions()
    {
        var disabled = Policy("""{"defaults": {"script_ban": {"enabled": false, "allowed_exceptions": ["x.sh"]}}}""");
        var narrow = Policy("""{"defaults": {"script_ban": {"banned_extensions": [".ps1"]}}}""");
        LintedInCi();
        Put(".ls-lint.yml", "ls:\n  .sh: exists:0\n  .ps1: exists:0\n");

        Assert.True(RepoHygiene.InspectLsLint(Repo, disabled, "app").IsAligned);
        Assert.Equal("MISSING_MULTI_DOT_BAN", RepoHygiene.InspectLsLint(Repo, narrow, "app").Status);
        Put(".ls-lint.yml", "ls:\n  .ps1: exists:0\n  .*.ps1: exists:0\n");
        Assert.True(RepoHygiene.InspectLsLint(Repo, narrow, "app").IsAligned);
    }

    [Fact]
    public void Align_renders_only_the_extensions_the_ban_policy_names()
    {
        var narrow = Policy("""{"defaults": {"script_ban": {"banned_extensions": ["ps1"]}}}""");
        var disabled = Policy("""{"defaults": {"script_ban": {"enabled": false}}}""");
        LintedInCi();

        RepoHygiene.AlignLsLint(Repo, narrow, "app", dryRun: false);

        Assert.StartsWith("# .ls-lint.yml\n# Ban on .ps1 scripts, as this repo's script_ban policy sets.\n", Read(".ls-lint.yml"), StringComparison.Ordinal);
        Assert.Contains("ls:\n  .ps1: exists:0\n  .*.ps1: exists:0\n  \"**\":\n    .ps1: exists:0\n    .*.ps1: exists:0\n", Read(".ls-lint.yml"), StringComparison.Ordinal);
        Assert.DoesNotContain(".sh:", Read(".ls-lint.yml"), StringComparison.Ordinal);
        Assert.True(RepoHygiene.InspectLsLint(Repo, narrow, "app").IsAligned);
        Put(".ls-lint.yml", "ls:\n  .sh: exists:0\n");
        Assert.Equal("INCOMPLETE_RULES", RepoHygiene.InspectLsLint(Repo, narrow, "app").Status);

        File.Delete(Path.Join(Repo, ".ls-lint.yml"));
        RepoHygiene.AlignLsLint(Repo, disabled, "app", dryRun: false);

        Assert.Contains("# This repo's script_ban policy bans no scripts.\n", Read(".ls-lint.yml"), StringComparison.Ordinal);
        Assert.Contains("\nls: {}\n", Read(".ls-lint.yml"), StringComparison.Ordinal);
        Assert.DoesNotContain("exists:0", Read(".ls-lint.yml"), StringComparison.Ordinal);
        Assert.True(RepoHygiene.InspectLsLint(Repo, disabled, "app").IsAligned);
    }

    [Fact]
    public void A_scripts_glob_beside_the_catch_all_is_flagged_and_rewritten_with_exact_folders()
    {
        var policy = Policy("""{"defaults": {"script_ban": {"allowed_script_extensions": ["cs"]}}}""");
        LintedInCi();
        _ = _root.Folder("app/scripts/tools/deep");
        _ = _root.Folder("app/scripts/__pycache__");
        _ = _root.Folder("app/scripts/node_modules/pkg");
        Put(".ls-lint.yml", RepoHygiene.RenderLsLintConfig([], [".cs"], []).Replace("\nignore:\n", "\n  \"scripts/**\":\n    .cs: regex:.*\n\nignore:\n", StringComparison.Ordinal));

        var overlapping = RepoHygiene.InspectLsLint(Repo, policy, "app");

        Assert.Equal("OVERLAPPING_GLOBS", overlapping.Status);
        Assert.Equal("\"scripts/**\" overlaps \"**\": ls-lint picks one at random each run", overlapping.Reason);
        Assert.Equal(["scripts/tools", "scripts/tools/deep"], RepoHygiene.ScriptFolders(Repo));

        Assert.Equal("aligned", RepoHygiene.AlignLsLint(Repo, policy, "app", dryRun: false).Status);

        var config = Read(".ls-lint.yml");
        Assert.Contains("\n  scripts:\n", config, StringComparison.Ordinal);
        Assert.Contains("\n  \"scripts/tools\":\n", config, StringComparison.Ordinal);
        Assert.Contains("\n  \"scripts/tools/deep\":\n", config, StringComparison.Ordinal);
        Assert.DoesNotContain("__pycache__", config, StringComparison.Ordinal);
        Assert.True(RepoHygiene.InspectLsLint(Repo, policy, "app").IsAligned);

        // Single-quoted catch-all and single-star directory globs overlap too.
        Put(".ls-lint.yml", "ls:\n  .sh: exists:0\n  .*.sh: exists:0\n  .ps1: exists:0\n  .*.ps1: exists:0\n  '**':\n    .sh: exists:0\n    .*.sh: exists:0\n    .ps1: exists:0\n    .*.ps1: exists:0\n  \"tools/*\":\n    .cs: regex:.*\n");
        var singleStar = RepoHygiene.InspectLsLint(Repo, policy, "app");
        Assert.Equal("OVERLAPPING_GLOBS", singleStar.Status);
        Assert.Equal("\"tools/*\" overlaps \"**\": ls-lint picks one at random each run", singleStar.Reason);
    }

    [Fact]
    public void A_new_scripts_folder_without_its_own_rules_is_drift()
    {
        var policy = Policy("""{"defaults": {"script_ban": {"allowed_script_extensions": ["py"]}}}""");
        LintedInCi();
        RepoHygiene.AlignLsLint(Repo, policy, "app", dryRun: false);
        _ = _root.Folder("app/scripts/new");

        Assert.Equal(
            new HygieneResult("MISSING_SCRIPTS_FOLDER", File: Path.Join(Repo, ".ls-lint.yml"), Reason: "No rules for scripts/new, so only the \"**\" bans reach it"),
            RepoHygiene.InspectLsLint(Repo, policy, "app"));
    }

    [Fact]
    public void A_config_no_pull_request_job_runs_is_reported_and_left_alone()
    {
        RepoHygiene.AlignLsLint(Repo, null, "app", dryRun: false);
        var written = Read(".ls-lint.yml");
        Put(".github/workflows/ci.yml", """
            on: pull_request
            jobs:
              build:
                steps:
                  # - uses: ls-lint/action@v2
                  - run: echo hi
            """);
        Put(".github/workflows/nightly.yml", "on: schedule\njobs:\n  lint:\n    steps:\n      - uses: ls-lint/action@v2\n");

        Assert.Equal("NOT_IN_CI", RepoHygiene.InspectLsLint(Repo, null, "app").Status);
        Assert.Equal("not_in_ci", RepoHygiene.AlignLsLint(Repo, null, "app", dryRun: false).Status);
        Assert.Equal(written, Read(".ls-lint.yml"));

        Put(".github/workflows/lint.yaml", "on: [pull_request]\njobs:\n  files:\n    name: file names\n    steps:\n      - run: pnpm dlx @ls-lint/ls-lint@2.3.1\n");

        Assert.Equal(["file names"], CheckNames.LsLintCheckNames(Repo));
        Assert.True(RepoHygiene.InspectLsLint(Repo, null, "app").IsAligned);
    }

    [Fact]
    public void A_package_script_that_runs_ls_lint_counts_and_one_that_does_not_is_ignored()
    {
        Put("package.json", """{"scripts": {"lint": "biome check .", "lint:fs": "ls-lint", "lint:fs:warn": "ls-lint --warn", "lint:fs:fix": "echo"}}""");
        Put(".github/workflows/ci.yml", """
            on: pull_request
            jobs:
              biome:
                steps:
                  - run: pnpm lint
              fix:
                steps:
                  - run: pnpm lint:fs:fix
              script-warned:
                steps:
                  - run: pnpm lint:fs:warn
              installed-only:
                steps:
                  - run: npm install --ignore-scripts --save-dev @ls-lint/ls-lint
              files:
                steps:
                  - run: pnpm run lint:fs
              direct:
                steps:
                  - run: pnpm exec ls-lint
              warned:
                steps:
                  - run: pnpm exec ls-lint --warn
              action-warned:
                steps:
                  - uses: ls-lint/action@v2
                    with:
                      warn: true
              tolerated:
                steps:
                  - uses: ls-lint/action@v2
                    continue-on-error: true
            """);

        Assert.Equal(["files", "direct"], CheckNames.LsLintCheckNames(Repo));
    }

    [Fact]
    public void Ls_lint_in_a_job_no_required_check_names_is_not_a_gate()
    {
        var policy = Policy("""{"defaults": {"required_checks": ["build"]}}""");
        LintedInCi();
        RepoHygiene.AlignLsLint(Repo, policy, "app", dryRun: false);

        Assert.Equal(
            new HygieneResult("NOT_REQUIRED", File: Path.Join(Repo, ".ls-lint.yml"), Reason: "No required_checks entry names ['lint'], the ls-lint jobs and the gates that need them"),
            RepoHygiene.InspectLsLint(Repo, policy, "app"));
        Assert.Equal("not_required", RepoHygiene.AlignLsLint(Repo, policy, "app", dryRun: false).Status);
        Assert.True(RepoHygiene.InspectLsLint(Repo, Policy("""{"defaults": {"required_checks": ["build", "lint"]}}"""), "app").IsAligned);
    }

    [Fact]
    public void An_aggregate_gate_that_needs_ls_lint_and_runs_after_failures_counts_as_requiring_it()
    {
        Put(".github/workflows/ci.yml", """
            on:
              pull_request:
            jobs:
              lint:
                steps:
                  - uses: ls-lint/action@v2
              docs:
                needs: lint
                steps:
                  - run: echo docs
              cancelled-only:
                if: ${{ cancelled() }}
                needs: lint
                steps:
                  - env:
                      NEEDS_JSON: ${{ toJSON(needs) }}
                    run: echo cancelled
              no-propagation:
                if: always()
                needs: lint
                steps:
                  - run: echo all passed
              tests:
                if: always()
                needs: [build]
                steps:
                  - env:
                      NEEDS_JSON: ${{ toJSON(needs) }}
                    run: echo tests
              check:
                name: ci
                if: ${{ !cancelled() }}
                needs: [lint, tests]
                steps:
                  - env:
                      NEEDS_JSON: ${{ toJSON(needs) }}
                    run: dotnet run scripts/require-jobs-succeeded.cs
              release:
                if: always() && github.ref == 'refs/heads/main'
                needs: check
                steps:
                  - run: test "${{ needs.check.result }}" = "success"
            """);

        Assert.Equal(["lint", "ci", "release"], CheckNames.LsLintCheckNames(Repo));

        var policy = Policy("""{"defaults": {"required_checks": ["ci"]}}""");
        RepoHygiene.AlignLsLint(Repo, policy, "app", dryRun: false);
        Assert.True(RepoHygiene.InspectLsLint(Repo, policy, "app").IsAligned);
        Assert.Equal("NOT_REQUIRED", RepoHygiene.InspectLsLint(Repo, Policy("""{"defaults": {"required_checks": ["docs"]}}"""), "app").Status);
        Assert.Equal("NOT_REQUIRED", RepoHygiene.InspectLsLint(Repo, Policy("""{"defaults": {"required_checks": ["no-propagation"]}}"""), "app").Status);
        Assert.Equal("NOT_REQUIRED", RepoHygiene.InspectLsLint(Repo, Policy("""{"defaults": {"required_checks": ["cancelled-only"]}}"""), "app").Status);
    }

    private const string Preset = "github>acme/.github:renovate-config";

    private static RenovateRules Governed => RenovateRules.For(Policy($$$$$"""
        {"defaults": {"renovate": {"preset": "{{{{{Preset}}}}}", "governed": {"rebaseWhen": "conflicted"}}}}
        """).Renovate("app")!);

    [Fact]
    public void A_repo_renovate_is_not_enabled_for_is_off_and_gets_no_config()
    {
        Assert.Equal(new HygieneResult("OFF", true), RepoHygiene.InspectRenovate(Repo, RenovateRules.Off));
        Assert.Equal("off", RepoHygiene.AlignRenovate(Repo, RenovateRules.Off, dryRun: false).Status);
        Assert.False(File.Exists(Path.Join(Repo, "renovate.json")));
    }

    [Fact]
    public void A_renovate_config_in_a_repo_not_enabled_for_it_is_reported_and_left_alone()
    {
        Put("renovate.json", "{}");

        var inspected = RepoHygiene.InspectRenovate(Repo, RenovateRules.Off);

        Assert.Equal("NOT_ENABLED", inspected.Status);
        Assert.Equal(
            "renovate.json is here but config/managed-projects.json does not enable Renovate for this repo: set \"renovate\": true, or delete the config",
            inspected.Reason);
        Assert.Equal("not_enabled", RepoHygiene.AlignRenovate(Repo, RenovateRules.Off, dryRun: false).Status);
        Assert.Equal("{}", Read("renovate.json"));
    }

    [Fact]
    public void An_enablement_that_cannot_be_honoured_is_reported_without_writing()
    {
        var rules = RenovateRules.Misconfigured("no preset");

        Assert.Equal(new HygieneResult("MISCONFIGURED", Reason: "no preset"), RepoHygiene.InspectRenovate(Repo, rules));
        Assert.Equal("misconfigured", RepoHygiene.AlignRenovate(Repo, rules, dryRun: false).Status);
        Assert.False(File.Exists(Path.Join(Repo, "renovate.json")));
    }

    [Fact]
    public void A_governed_repo_without_a_config_gets_one_that_only_extends_the_preset()
    {
        Assert.Equal("MISSING", RepoHygiene.InspectRenovate(Repo, Governed).Status);
        Assert.Equal("aligned", RepoHygiene.AlignRenovate(Repo, Governed, dryRun: true).Status);
        Assert.False(File.Exists(Path.Join(Repo, "renovate.json")));

        Assert.Equal("aligned", RepoHygiene.AlignRenovate(Repo, Governed, dryRun: false).Status);

        Assert.Equal(RepoHygiene.RenderRenovateConfig(Preset), Read("renovate.json"));
        Assert.Equal(new HygieneResult("CONFIGURED", true, Path.Join(Repo, "renovate.json")), RepoHygiene.InspectRenovate(Repo, Governed));
        Assert.Equal("already_configured", RepoHygiene.AlignRenovate(Repo, Governed, dryRun: false).Status);
    }

    [Fact]
    public void A_repo_on_dependabot_version_updates_is_not_switched_without_a_person()
    {
        Put(".github/dependabot.yml", "version: 2\nupdates:\n  - package-ecosystem: npm\n");

        var missing = RepoHygiene.InspectRenovate(Repo, Governed);
        var aligned = RepoHygiene.AlignRenovate(Repo, Governed, dryRun: false);

        Assert.Equal("MISSING", missing.Status);
        Assert.Contains("open-pull-requests-limit: 0", missing.Reason, StringComparison.Ordinal);
        Assert.Equal("blocked_dependabot", aligned.Status);
        Assert.False(File.Exists(Path.Join(Repo, "renovate.json")));
    }

    [Theory]
    [InlineData("""{"extends": ["config:recommended"]}""", "NO_PRESET")]
    [InlineData("""{"extends": "github>acme/.github:renovate-config"}""", "NO_PRESET")]
    [InlineData("""{"extends": ["github>acme/.github:renovate-config"], "rebaseWhen": "auto"}""", "OVERRIDES")]
    [InlineData("""{"extends": ["github>acme/.github:renovate-config"], "rebaseWhen": "conflicted"}""", "CONFIGURED")]
    [InlineData("""{"extends": ["local>acme/.github:renovate-config#v1"]}""", "CONFIGURED")]
    [InlineData("""// onboarding left a comment\n{"extends": ["github>acme/.github:renovate-config"]}""", "CONFIGURED")]
    [InlineData("""{"extends": [""", "UNREADABLE")]
    [InlineData("""["github>acme/.github:renovate-config"]""", "UNREADABLE")]
    public void An_existing_config_is_judged_by_its_extends_and_governed_options_and_never_rewritten(string config, string expected)
    {
        Put("renovate.json", config.Replace("\\n", "\n", StringComparison.Ordinal));

        var inspected = RepoHygiene.InspectRenovate(Repo, Governed);
        var aligned = RepoHygiene.AlignRenovate(Repo, Governed, dryRun: false);

        Assert.Equal(expected, inspected.Status);
        Assert.Equal(expected == "CONFIGURED" ? "already_configured" : expected.ToLowerInvariant(), aligned.Status);
        Assert.Equal(config.Replace("\\n", "\n", StringComparison.Ordinal), Read("renovate.json"));
    }

    [Fact]
    public void An_override_names_the_option_and_both_values()
    {
        Put(".github/renovate.json", """{"extends": ["github>acme/.github:renovate-config"], "rebaseWhen": "behind-base-branch"}""");

        Assert.Equal(
            """renovate.json changes what the preset sets: rebaseWhen (preset: "conflicted", here: "behind-base-branch")""",
            RepoHygiene.InspectRenovate(Repo, Governed).Reason);
    }

    [Fact]
    public void A_dot_renovaterc_is_read_as_json()
    {
        Put(".renovaterc", """{"extends": ["github>acme/.github:renovate-config"]}""");

        Assert.Equal("CONFIGURED", RepoHygiene.InspectRenovate(Repo, Governed).Status);
    }

    [Fact]
    public void Json5_configs_are_reported_rather_than_passed_unread()
    {
        Put("renovate.json5", "{extends: ['github>acme/.github:renovate-config']}");

        var result = RepoHygiene.InspectRenovate(Repo, Governed);

        Assert.Equal("UNREADABLE", result.Status);
        Assert.Equal("renovate.json5 is JSON5, which is not checked: convert it to renovate.json", result.Reason);
    }

    [Fact]
    public void Governance_still_reports_renovate_beside_dependabot_version_updates_as_a_conflict()
    {
        Put("renovate.json", """{"extends": ["github>acme/.github:renovate-config"]}""");
        Put(".github/dependabot.yml", "version: 2\nupdates:\n  - package-ecosystem: npm\n");

        Assert.Equal("CONFLICT", RepoHygiene.InspectRenovate(Repo, Governed).Status);
    }

    [Fact]
    public void Renovate_alone_or_with_security_only_dependabot_is_fine()
    {
        Assert.Equal(new HygieneResult("NO_RENOVATE", true), RepoHygiene.InspectDependabotRenovate(Repo));
        Put("renovate.json", "{}");
        Assert.Equal(new HygieneResult("CONFIGURED", true, Path.Join(Repo, "renovate.json")), RepoHygiene.InspectDependabotRenovate(Repo));

        Put(".github/dependabot.yml", "version: 2\nupdates:\n  - package-ecosystem: npm\n    open-pull-requests-limit: 0\n");

        Assert.True(RepoHygiene.InspectDependabotRenovate(Repo).IsAligned);
    }

    [Fact]
    public void Renovate_beside_dependabot_version_updates_conflicts()
    {
        Put("renovate.json", "{}");
        Put(".github/dependabot.yaml", "version: 2\nupdates:\n  - package-ecosystem: npm\n  - package-ecosystem: nuget\n    open-pull-requests-limit: 5\n");

        var result = RepoHygiene.InspectDependabotRenovate(Repo);

        Assert.Equal("CONFLICT", result.Status);
        Assert.StartsWith("Conflicting dependency automation: found both Renovate config (renovate.json) and active version updates in .github/dependabot.yaml.", result.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("version: 2\n", false)]
    [InlineData("version: 2\nupdates:\n", true)]
    [InlineData("version: 2\nupdates: []\n", false)]
    [InlineData("updates: not-a-list\n", true)]
    [InlineData("updates:\n  - just-a-string\n", true)]
    [InlineData("updates:\n  - open-pull-requests-limit: lots\n", true)]
    [InlineData("updates: [unclosed\n", true)]
    [InlineData("- a list\n", false)]
    public void Dependabot_updates_are_read_from_its_shape_or_else_from_the_text(string config, bool expected)
    {
        Put(".github/dependabot.yml", config);

        Assert.Equal(expected, RepoHygiene.HasDependabotVersionUpdates(Repo));
    }

    [Fact]
    public void Editorconfig_missing_or_invalid_is_reported()
    {
        Assert.Equal("MISSING", RepoHygiene.InspectEditorconfig(Repo).Status);

        Put(".editorconfig", "[*]\nindent_size = 4\n");
        var invalid = RepoHygiene.InspectEditorconfig(Repo);
        Assert.Equal("INVALID", invalid.Status);
        Assert.Equal("Missing 'root = true'", invalid.Reason);

        Put(".editorconfig", "root = true\n\n[*]\nindent_size = 4\n");
        Assert.Equal("CONFIGURED", RepoHygiene.InspectEditorconfig(Repo).Status);
    }

    [Fact]
    public void Editorconfig_in_dotnet_repo_checks_for_csharp_rules()
    {
        Put("global.json", "{}\n");
        Put(".editorconfig", "root = true\n\n[*]\nindent_size = 4\n");

        var partial = RepoHygiene.InspectEditorconfig(Repo);
        Assert.Equal("PARTIAL", partial.Status);
        Assert.Equal(".NET repository missing [*.cs] rules", partial.Reason);

        Put(".editorconfig", "root = true\n\n[*.cs]\nindent_size = 4\n");
        Assert.Equal("CONFIGURED", RepoHygiene.InspectEditorconfig(Repo).Status);
    }

    [Fact]
    public void Editorconfig_csharp_rules_come_from_section_headers_not_substrings()
    {
        Put("global.json", "{}\n");

        // A csproj section contains "*.cs" as a substring but does not apply to C# source files.
        Put(".editorconfig", "root = true\n\n[*.csproj]\nindent_size = 2\n");
        Assert.Equal("PARTIAL", RepoHygiene.InspectEditorconfig(Repo).Status);

        Put(".editorconfig", "root = true\n\n[*.{csproj,props}]\nindent_size = 2\n");
        Assert.Equal("PARTIAL", RepoHygiene.InspectEditorconfig(Repo).Status);

        // Neither does a comment or property that merely mentions "*.cs".
        Put(".editorconfig", "root = true\n\n[*]\n# C# files follow *.cs conventions\nindent_size = 4\n");
        Assert.Equal("PARTIAL", RepoHygiene.InspectEditorconfig(Repo).Status);

        Put(".editorconfig", "root = true\n\n[*.{cs,vb}]\nindent_size = 4\n");
        Assert.Equal("CONFIGURED", RepoHygiene.InspectEditorconfig(Repo).Status);

        Put(".editorconfig", "root = true\n\n[src/**/*.cs]\nindent_size = 4\n");
        Assert.Equal("CONFIGURED", RepoHygiene.InspectEditorconfig(Repo).Status);

        // Alignment replaces a .NET config that has no C# section rather than reporting it configured.
        Put(".editorconfig", "root = true\n\n[*.csproj]\nindent_size = 2\n");
        Assert.Equal("aligned", RepoHygiene.AlignEditorconfig(Repo, dryRun: false).Status);
        Assert.Equal("CONFIGURED", RepoHygiene.InspectEditorconfig(Repo).Status);
    }

    [Fact]
    public void Missing_editorconfig_is_created_from_canonical_template()
    {
        Assert.Equal("MISSING", RepoHygiene.InspectEditorconfig(Repo).Status);

        var dry = RepoHygiene.AlignEditorconfig(Repo, dryRun: true);
        Assert.Equal("aligned", dry.Status);
        Assert.Equal("MISSING", RepoHygiene.InspectEditorconfig(Repo).Status);

        var run = RepoHygiene.AlignEditorconfig(Repo, dryRun: false);
        Assert.Equal("aligned", run.Status);
        Assert.Equal("CONFIGURED", RepoHygiene.InspectEditorconfig(Repo).Status);
        Assert.Contains("root = true", Read(".editorconfig"), StringComparison.Ordinal);
        Assert.Contains("[*.cs]", Read(".editorconfig"), StringComparison.Ordinal);

        var already = RepoHygiene.AlignEditorconfig(Repo, dryRun: false);
        Assert.Equal("already_configured", already.Status);
    }
}
