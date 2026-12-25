using Rig.Core.Roots;
using Rig.Core.Workspace;

namespace Rig.Core.Tests.Workspace;

/// <summary>
/// <see cref="ManagedProjects"/> and <see cref="MachineConfig"/> over temp files. Ported from
/// <c>tests/test_workspace_cli.py</c>'s loading cases.
/// </summary>
public sealed class ManagedProjectsTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Write(string name, string json)
    {
        var path = _dir.File(name);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void The_overlays_list_is_used_when_the_checkout_has_none()
    {
        var registry = ManagedProjects.RegistryFile(_dir.Folder("checkout"));
        var overlay = ConfigOverlay.Resolve(_dir.Folder("own"), _dir.Path, _dir.Path);
        var own = Path.Join(_dir.Path, "own", ManagedProjects.FileName);

        var error = Assert.Throws<InvalidDataException>(() => ManagedProjects.OverlayFile(overlay, registry));
        Assert.Equal($"{own}: missing, so the projects it should list are unknown", error.Message);

        _ = Write(Path.Join("own", ManagedProjects.FileName), """{"projects": []}""");

        Assert.Equal(own, ManagedProjects.OverlayFile(overlay, registry));
    }

    [Fact]
    public void With_no_list_anywhere_the_error_says_which_setting_to_make()
    {
        var registry = ManagedProjects.RegistryFile(_dir.Folder("checkout"));

        var error = Assert.Throws<InvalidDataException>(() => ManagedProjects.OverlayFile(null, registry));

        Assert.Contains("config_dir", error.Message, StringComparison.Ordinal);
        Assert.Contains("RIG_CONFIG_DIR", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_checkout_with_its_own_list_needs_no_overlay()
    {
        var registry = Write(Path.Join("checkout", "config", ManagedProjects.FileName), """{"projects": []}""");

        Assert.Equal(registry, ManagedProjects.RegistryFile(Path.Join(_dir.Path, "checkout")));
        Assert.Null(ManagedProjects.OverlayFile(null, registry));
    }

    [Fact]
    public void Every_field_is_read_and_retired_projects_follow_disabled()
    {
        var path = Write(ManagedProjects.FileName, """
            {"projects": [
              {"name": "rig", "repo": "git@github.com:o/rig.git", "description": "d", "domain": "dm", "stack": "s",
               "branch": "trunk", "orca": {"group": "tools"}, "fork_of": "up/rig"},
              {"name": "off", "repo": "r", "enabled": false}
            ]}
            """);
        _ = Write(ManagedProjects.ArchivedFileName, """{"projects": [{"name": "old", "repo": "r2", "enabled": true}]}""");

        var specs = ManagedProjects.Load(path);

        Assert.Equal(
            [
                new ManagedRepoSpec("rig", "git@github.com:o/rig.git", "d", "dm", "s", "trunk", true, "tools", "up/rig"),
                new ManagedRepoSpec("off", "r", Enabled: false),
                new ManagedRepoSpec("old", "r2", Enabled: false),
            ],
            specs);
    }

    [Fact]
    public void A_missing_registry_has_no_projects_even_beside_an_archive()
    {
        _ = Write(ManagedProjects.ArchivedFileName, """{"projects": [{"name": "old", "repo": "r"}]}""");

        Assert.Empty(ManagedProjects.Load(Path.Join(_dir.Path, ManagedProjects.FileName)));
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("""{"projects": {}}""")]
    public void A_malformed_registry_has_no_projects(string json) =>
        Assert.Empty(ManagedProjects.Load(Write(ManagedProjects.FileName, json)));

    [Theory]
    [InlineData("""{"name": 1, "repo": "r"}""")]
    [InlineData("""{"name": "a", "repo": null}""")]
    [InlineData("""{"name": "a", "repo": "r", "enabled": "yes"}""")]
    [InlineData("""{"name": "a", "repo": "r", "branch": 3}""")]
    [InlineData("""{"name": "a", "repo": "r", "orca": "tools"}""")]
    [InlineData("""{"name": "a", "repo": "r", "orca": {"group": 1}}""")]
    [InlineData("7")]
    public void An_entry_with_a_wrong_type_is_skipped_and_the_rest_kept(string entry)
    {
        var specs = ManagedProjects.Load(Write(ManagedProjects.FileName, $$"""{"projects": [{{entry}}, {"name": "ok", "repo": "r", "branch": null, "orca": null}]}"""));

        Assert.Equal([new ManagedRepoSpec("ok", "r")], specs);
    }

    [Fact]
    public void Skip_repos_are_trimmed_and_blanks_dropped()
    {
        var path = Write("config.json", """{"tools": {"estate": {"skip_repos": [" a ", "", "b"]}}}""");

        Assert.Equal(["a", "b"], MachineConfig.SkipRepos(path).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("""{"tools": {"estate": {"skip_repos": "a"}}}""")]
    [InlineData("""{"tools": {"estate": {"skip_repos": ["a", 1]}}}""")]
    public void A_malformed_machine_config_skips_nothing(string json) =>
        Assert.Empty(MachineConfig.SkipRepos(Write("config.json", json)));

    [Fact]
    public void A_missing_machine_config_skips_nothing() =>
        Assert.Empty(MachineConfig.SkipRepos(Path.Join(_dir.Path, "none.json")));

    [Fact]
    public void Overlay_appends_private_projects_and_replaces_same_named_entries()
    {
        var basePath = Write(Path.Join("base", ManagedProjects.FileName), """
            {"projects": [
              {"name": "rig", "repo": "git@github.com:acme/rig.git", "description": "base"},
              {"name": "blog", "repo": "git@github.com:acme/blog.git", "description": "blog"}
            ]}
            """);
        var overlayPath = Write(Path.Join("overlay", ManagedProjects.FileName), """
            {"projects": [
              {"name": "rig", "repo": "git@github.com:acme/rig.git", "description": "overridden"},
              {"name": "home", "repo": "git@github.com:acme/home.git", "description": "home", "orca": {"group": "personal/apps"}}
            ]}
            """);
        _ = Write(Path.Join("overlay", ManagedProjects.ArchivedFileName), """{"projects": [{"name": "old-priv", "repo": "git@github.com:acme/old-priv.git"}]}""");

        var specs = ManagedProjects.Load(basePath, overlayPath);

        Assert.Equal(
            [
                new ManagedRepoSpec("rig", "git@github.com:acme/rig.git", "overridden"),
                new ManagedRepoSpec("blog", "git@github.com:acme/blog.git", "blog"),
                new ManagedRepoSpec("home", "git@github.com:acme/home.git", "home", OrcaGroup: "personal/apps"),
                new ManagedRepoSpec("old-priv", "git@github.com:acme/old-priv.git", Enabled: false),
            ],
            specs);
    }
}
