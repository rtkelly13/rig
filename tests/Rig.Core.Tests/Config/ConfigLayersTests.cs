using Rig.Core.Config;
using Rig.Core.Estate;
using Rig.Core.Governance;
using Rig.Core.Orca;
using Rig.Core.ReviewQueue;
using Rig.Core.Roots;
using Rig.Core.Tests.Fakes;
using Rig.Core.Web;
using Rig.Core.Workspace;

namespace Rig.Core.Tests.Config;

/// <summary>Every reader of an estate list lays the overlay's file over the checkout's by the same rules.</summary>
public sealed class ConfigLayersTests : IDisposable
{
    private readonly TempDir _dir = new();

    public ConfigLayersTests()
    {
        _ = Write("base", ManagedProjects.FileName, """
            {"projects": [
              {"name": "app", "repo": "git@github.com:acme/app.git", "ports": {"start": 8000, "end": 8009}, "vercel": ["app-old"], "orca": {"group": "old"},
               "packages": [{"registry": "npm", "name": "@acme/old", "manifest": "package.json", "workflow": "ci.yml"}]},
              {"name": "lib", "repo": "git@github.com:acme/lib.git", "ports": {"start": 8010, "end": 8019}, "vercel": ["lib-web"], "orca": {"group": "libs"},
               "packages": [{"registry": "npm", "name": "@acme/lib", "manifest": "package.json", "workflow": "ci.yml"}]}
            ]}
            """);
        _ = Write("own", ManagedProjects.FileName, """
            {"projects": [
              {"name": "App", "repo": "git@github.com:acme/app-two.git", "ports": {"start": 8100, "end": 8109}, "vercel": ["app-new"], "orca": {"group": "new"},
               "packages": [{"registry": "npm", "name": "@acme/new", "manifest": "package.json", "workflow": "ci.yml"}]},
              {"name": "extra", "repo": "git@github.com:acme/extra.git", "ports": {"start": 8110, "end": 8119}, "vercel": ["extra-web"], "orca": {"group": "apps"},
               "packages": [{"registry": "nuget", "name": "Acme.Extra", "manifest": "Extra.csproj", "workflow": "ci.yml"}]}
            ]}
            """);
    }

    public void Dispose() => _dir.Dispose();

    private string Base => Path.Join(_dir.Path, "base", ManagedProjects.FileName);

    private string Own => Path.Join(_dir.Path, "own", ManagedProjects.FileName);

    private string Write(string folder, string name, string json)
    {
        var path = _dir.File(Path.Join(folder, name));
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Url_owners_take_the_overlays_entry_for_a_shared_name()
    {
        var owners = UrlOwners.Load(Base, Own);

        Assert.Null(owners.ClaimFor(8005));
        Assert.Equal("acme/app-two", owners.ClaimFor(8105)?.Slug);
        Assert.Equal("acme/lib", owners.ClaimFor(8015)?.Slug);
        Assert.Equal("acme/extra", owners.ClaimFor(8115)?.Slug);
        Assert.Null(owners.ClaimForHost("app-old.vercel.app"));
    }

    [Fact]
    public void Package_bindings_take_the_overlays_entry_for_a_shared_name() =>
        Assert.Equal(["@acme/new", "@acme/lib", "Acme.Extra"], PackageBindings.Load(Base, Own).Select(binding => binding.Spec.Name));

    [Fact]
    public void Vercel_projects_take_the_overlays_entry_for_a_shared_name()
    {
        Assert.Equal(["App", "lib", "extra"], VercelProjects.LoadClaims(Base, Own).Select(claim => claim.Project));
        Assert.Equal(["App", "lib", "extra"], VercelProjects.LoadRepoSlugs(Base, Own).Select(pair => pair.Key));
    }

    [Fact]
    public void The_review_queue_takes_the_overlays_repo_for_a_shared_name() =>
        Assert.Equal(["acme/app-two", "acme/extra", "acme/lib"], new QueueGitHub(new FakeGitHub(), () => Own).Repositories(Base).Order(StringComparer.Ordinal));

    [Fact]
    public void The_review_queue_looks_for_the_overlay_only_when_asked_for_repositories()
    {
        QueueGitHub queue = new(new FakeGitHub(), () => throw new InvalidDataException("no such folder"));

        Assert.Equal("no such folder", Assert.Throws<InvalidDataException>(() => queue.Repositories(Base)).Message);
    }

    [Fact]
    public void The_orca_layout_takes_the_overlays_entry_for_a_shared_name() =>
        Assert.Equal(
            [("App", "acme/app-two", "new"), ("lib", "acme/lib", "libs"), ("extra", "acme/extra", "apps")],
            OrcaLayout.LoadDeclared(Base, Own).Select(project => (project.Name, project.Slug, project.Group)));

    [Fact]
    public void An_overlay_that_disables_a_project_removes_it_from_every_reader()
    {
        _ = Write("own", ManagedProjects.FileName, """{"projects": [{"name": "app", "repo": "git@github.com:acme/app.git", "enabled": false}]}""");

        Assert.Equal(["@acme/lib"], PackageBindings.Load(Base, Own).Select(binding => binding.Spec.Name));
        Assert.Equal(["acme/lib"], new QueueGitHub(new FakeGitHub(), () => Own).Repositories(Base));
        Assert.Equal(["lib"], OrcaLayout.LoadDeclared(Base, Own).Select(project => project.Name));
        Assert.Equal([("app", false), ("lib", true)], ManagedProjects.Load(Base, Own).Select(spec => (spec.Name, spec.Enabled)));
    }

    [Fact]
    public void An_overlay_can_retire_a_project_and_bring_one_back()
    {
        _ = Write("base", ManagedProjects.ArchivedFileName, """{"projects": [{"name": "attic", "repo": "git@github.com:acme/attic.git"}]}""");
        _ = Write("own", ManagedProjects.FileName, """{"projects": [{"name": "attic", "repo": "git@github.com:acme/attic.git"}]}""");
        _ = Write("own", ManagedProjects.ArchivedFileName, """{"projects": [{"name": "app", "repo": "git@github.com:acme/app.git"}]}""");

        Assert.Equal(
            [("lib", true), ("attic", true), ("app", false)],
            ManagedProjects.Load(Base, Own).Select(spec => (spec.Name, spec.Enabled)));
        Assert.Equal(
            [("lib", false), ("attic", false), ("app", true)],
            OrcaLayout.LoadDeclared(Base, Own).Select(project => (project.Name, project.Archived)));
    }

    [Fact]
    public void An_overlay_folder_without_a_project_list_changes_nothing()
    {
        File.Delete(Own);

        Assert.Equal(["app", "lib"], ManagedProjects.Load(Base, Own).Select(spec => spec.Name));
        Assert.Equal(["@acme/old", "@acme/lib"], PackageBindings.Load(Base, Own).Select(binding => binding.Spec.Name));
        Assert.Equal(["app", "lib"], OrcaLayout.LoadDeclared(Base, Own).Select(project => project.Name));
    }

    [Theory]
    [InlineData("[]", "$: expected an object")]
    [InlineData("""{"project": []}""", "$.projects")]
    [InlineData("""{"projects": [7]}""", "$.projects[0]")]
    [InlineData("""{"projects": [{"name": "app"}]}""", "$.projects[0].repo")]
    [InlineData("""{"projects": [{"name": " ", "repo": "git@github.com:acme/app.git"}]}""", "$.projects[0].name")]
    [InlineData("""{"projects": [{"name": "app", "repo": "git@github.com:acme/app.git", "enabled": "yes"}]}""", "$.projects[0]")]
    public void A_malformed_overlay_list_names_the_file_and_the_place(string json, string expected)
    {
        var path = Write("own", ManagedProjects.FileName, json);

        var error = Assert.Throws<InvalidDataException>(() => ManagedProjects.Load(Base, path));

        Assert.StartsWith($"{path}: ", error.Message, StringComparison.Ordinal);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_whole_list_is_the_same_list_when_nothing_is_wrong() =>
        Assert.Equal(ManagedProjects.Load(Base, Own), ManagedProjects.LoadWhole(Base, Own));

    [Fact]
    public void A_whole_list_is_refused_when_part_of_it_is_missing_or_unreadable()
    {
        var absent = Path.Join(_dir.Path, "own", "absent.json");
        Assert.Contains(absent, Assert.Throws<InvalidDataException>(() => ManagedProjects.LoadWhole(Base, absent)).Message, StringComparison.Ordinal);
        Assert.Contains(absent, Assert.Throws<InvalidDataException>(() => ManagedProjects.LoadWhole(absent, Own)).Message, StringComparison.Ordinal);

        var partial = Write("partial", ManagedProjects.FileName, """{"projects": [{"name": "app", "repo": "git@github.com:acme/app.git"}, {"name": "lib"}]}""");
        Assert.Equal(["app", "lib"], ManagedProjects.Load(partial).Select(spec => spec.Name));
        _ = Assert.Throws<InvalidDataException>(() => ManagedProjects.LoadWhole(partial));

        var empty = Write("empty", ManagedProjects.FileName, """{"projects": []}""");
        _ = Assert.Throws<InvalidDataException>(() => ManagedProjects.LoadWhole(empty));
    }

    [Fact]
    public void The_overlays_scopes_are_read_instead_of_the_checkouts()
    {
        _ = Write("base", EstateScopes.FileName, """{"personal": {"owners": ["acme"], "orgs": ["old-org"]}}""");
        Assert.Equal(["old-org"], EstateScopes.Beside(Base, Own).Orgs);

        _ = Write("own", EstateScopes.FileName, """{"personal": {"owners": ["someone"], "orgs": ["new-org"]}}""");
        var scopes = EstateScopes.Beside(Base, Own);

        Assert.Equal(["someone"], scopes.Owners);
        Assert.Equal(["new-org"], scopes.Orgs);
    }

    [Fact]
    public void The_overlays_orca_file_replaces_repos_and_leaves_agents_alone()
    {
        var policyFile = Write("base", OrcaPolicy.FileName, """
            {"agent_args": {"claude": "--x"}, "repos": {"app": {"color": "#111111", "icon": "Box"}, "lib": {"color": "#222222"}}}
            """);
        var own = Write("own", OrcaPolicy.FileName, """{"repos": {"app": {"color": "#333333"}, "extra": {"icon": "Sun"}}}""");

        var policy = OrcaPolicy.Load(policyFile, own);

        Assert.Equal("--x", policy.AgentArgs["claude"]);
        Assert.Equal(["app", "extra", "lib"], policy.Repos.Keys);
        Assert.Equal(new RepoPolicy(Color: "#333333"), policy.Repos["app"]);
        Assert.Equal(["app", "lib"], OrcaPolicy.Load(policyFile, Path.Join(_dir.Path, "own", "absent.json")).Repos.Keys);
    }

    [Fact]
    public void An_overlay_may_not_change_how_agents_launch()
    {
        var policyFile = Write("base", OrcaPolicy.FileName, """{"repos": {}}""");
        var own = Write("own", OrcaPolicy.FileName, """{"agent_args": {"claude": "--x"}}""");

        var error = Assert.Throws<InvalidDataException>(() => OrcaPolicy.Load(policyFile, own));

        Assert.StartsWith($"{own}: $.agent_args", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_estate_cards_take_badges_from_both_folders()
    {
        _ = Write("base", OrcaPolicy.FileName, """{"repos": {"lib": {"color": "#222222"}, "extra": {"color": "#111111"}}}""");
        _ = Write("own", OrcaPolicy.FileName, """{"repos": {"extra": {"color": "#333333"}}}""");

        var projects = EstateCatalogue.Load(Base, _dir.Path, _dir.Path, Own).Projects;

        Assert.Equal([("App", null), ("lib", "#222222"), ("extra", "#333333")], projects.Select(project => (project.Name, project.Color)));
    }

    [Fact]
    public void A_repo_the_overlay_puts_in_a_profile_leaves_the_checkouts_other_profiles()
    {
        var policyFile = Write("base", RepoPolicies.FileName, """
            {"profiles": {
              "open": {"repos": ["app", "lib"], "required_checks": ["build"]},
              "closed": {"repos": ["vault"], "required_checks": ["lint"]}
            }}
            """);
        var own = Write("own", RepoPolicies.FileName, """{"profiles": {"closed": {"repos": ["acme/app"]}, "fresh": {"repos": ["vault"], "required_checks": ["test"]}}}""");

        var policies = RepoPolicies.Load(policyFile, own);

        Assert.Equal(["lint"], policies.RequiredChecks("app"));
        Assert.Equal(["build"], policies.RequiredChecks("lib"));
        Assert.Equal(["test"], policies.RequiredChecks("vault"));
    }
}
