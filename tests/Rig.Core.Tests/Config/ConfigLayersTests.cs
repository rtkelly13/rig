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
    public void Every_reader_works_from_the_overlay_alone()
    {
        File.Delete(Base);

        Assert.Equal(["App", "extra"], ManagedProjects.LoadWhole(Base, Own).Select(spec => spec.Name));
        Assert.Equal("acme/extra", UrlOwners.Load(Base, Own).ClaimFor(8115)?.Slug);
        Assert.Equal(["@acme/new", "Acme.Extra"], PackageBindings.Load(Base, Own).Select(binding => binding.Spec.Name));
        Assert.Equal(["App", "extra"], VercelProjects.LoadClaims(Base, Own).Select(claim => claim.Project));
        Assert.Equal(["App", "extra"], VercelProjects.LoadRepoSlugs(Base, Own).Select(pair => pair.Key));
        Assert.Equal(["acme/app-two", "acme/extra"], new QueueGitHub(new FakeGitHub(), () => Own).Repositories(Base).Order(StringComparer.Ordinal));
        Assert.Equal(["App", "extra"], OrcaLayout.LoadDeclared(Base, Own).Select(project => project.Name));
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
    public void A_whole_list_with_nothing_in_either_file_names_both()
    {
        var (empty, own) = (Write("empty", ManagedProjects.FileName, "{\"projects\": []}"), Write("own", ManagedProjects.FileName, "{\"projects\": []}"));

        var error = Assert.Throws<InvalidDataException>(() => ManagedProjects.LoadWhole(empty, own));

        Assert.Equal($"{empty}: no managed projects are declared here or in {own}", error.Message);
    }

    [Fact]
    public void A_whole_list_is_the_same_list_when_nothing_is_wrong() =>
        Assert.Equal(ManagedProjects.Load(Base, Own), ManagedProjects.LoadWhole(Base, Own));

    [Fact]
    public void A_whole_list_is_refused_when_part_of_it_is_missing_or_unreadable()
    {
        var absent = Path.Join(_dir.Path, "own", "absent.json");
        Assert.Contains(absent, Assert.Throws<InvalidDataException>(() => ManagedProjects.LoadWhole(Base, absent)).Message, StringComparison.Ordinal);
        Assert.Contains(absent, Assert.Throws<InvalidDataException>(() => ManagedProjects.LoadWhole(absent)).Message, StringComparison.Ordinal);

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

        File.Delete(Path.Join(_dir.Path, "base", EstateScopes.FileName));
        Assert.Equal(["new-org"], EstateScopes.Beside(Base, Own).Orgs);
    }

    [Fact]
    public void An_overlay_folder_that_should_hold_the_scopes_but_does_not_is_refused()
    {
        var error = Assert.Throws<InvalidDataException>(() => EstateScopes.Beside(Base, Own));

        Assert.StartsWith(Path.Join(_dir.Path, "own", EstateScopes.FileName) + ": missing", error.Message, StringComparison.Ordinal);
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

    [Fact]
    public void The_overlays_policies_stand_alone_when_the_checkout_has_none()
    {
        var absent = Path.Join(_dir.Path, "base", RepoPolicies.FileName);
        var own = Write("own", RepoPolicies.FileName, "{\"profiles\": {\"open\": {\"repos\": [\"app\"], \"required_checks\": [\"build\"]}}}");

        Assert.Equal(["build"], RepoPolicies.Load(absent, own).RequiredChecks("app"));
        Assert.Empty(RepoPolicies.Load(absent, Path.Join(_dir.Path, "own", "absent.json")).RequiredChecks("app"));
    }

    [Theory]
    [InlineData("\"site\"")]
    [InlineData("[7]")]
    public void Vercel_names_the_overlay_got_wrong_are_an_error(string names)
    {
        var path = Write("own", ManagedProjects.FileName, $$"""{"projects": [{"name": "app", "repo": "git@github.com:acme/app.git", "vercel": {{names}}}]}""");

        Assert.True(Refuses(() => _ = VercelProjects.LoadClaims(Base, Own), path));
    }

    // Every reader of the overlay's project list.
    private IReadOnlyList<(string Name, Action Read)> Readers =>
    [
        ("projects", () => _ = ManagedProjects.Load(Base, Own)),
        ("whole projects", () => _ = ManagedProjects.LoadWhole(Base, Own)),
        ("packages", () => _ = PackageBindings.Load(Base, Own)),
        ("url owners", () => _ = UrlOwners.Load(Base, Own)),
        ("vercel claims", () => _ = VercelProjects.LoadClaims(Base, Own)),
        ("vercel repos", () => _ = VercelProjects.LoadRepoSlugs(Base, Own)),
        ("orca layout", () => _ = OrcaLayout.LoadDeclared(Base, Own)),
        ("review queue", () => _ = new QueueGitHub(new FakeGitHub(), () => Own).Repositories(Base)),
        ("estate cards", () => _ = EstateCatalogue.Load(Base, _dir.Path, _dir.Path, Own)),
    ];

    private static bool Refuses(Action read, string path)
    {
        var error = Record.Exception(read);
        return error is InvalidDataException or VercelClaimException && error.Message.StartsWith($"{path}: ", StringComparison.Ordinal);
    }

    [Fact]
    public void Retiring_a_project_in_the_overlay_takes_it_out_of_every_reader()
    {
        _ = Write("own", ManagedProjects.FileName, """{"projects": []}""");
        _ = Write("own", ManagedProjects.ArchivedFileName, """{"projects": [{"name": "APP", "repo": "git@github.com:acme/app.git"}]}""");

        Assert.Equal(["@acme/lib"], PackageBindings.Load(Base, Own).Select(binding => binding.Spec.Name));
        Assert.Equal(["acme/lib"], new QueueGitHub(new FakeGitHub(), () => Own).Repositories(Base));
        Assert.Equal(["lib"], VercelProjects.LoadClaims(Base, Own).Select(claim => claim.Project));
        Assert.Equal(["lib"], VercelProjects.LoadRepoSlugs(Base, Own).Select(pair => pair.Key));
        Assert.Null(UrlOwners.Load(Base, Own).ClaimFor(8005));
        Assert.Equal([("lib", false), ("APP", true)], OrcaLayout.LoadDeclared(Base, Own).Select(project => (project.Name, project.Archived)));
    }

    [Theory]
    [InlineData("""{"project": []}""")]
    [InlineData("""{"projects": [], "projects": []}""")]
    [InlineData("""{"projects": [{"name": "app"}]}""")]
    [InlineData("""{"projects": [null]}""")]
    [InlineData("{ not json")]
    public void Every_reader_refuses_a_malformed_overlay_list(string json)
    {
        var path = Write("own", ManagedProjects.FileName, json);

        Assert.Empty(Readers.Where(reader => !Refuses(reader.Read, path)).Select(reader => reader.Name));
    }

    [Fact]
    public void Every_reader_refuses_a_malformed_overlay_archive()
    {
        var path = Write("own", ManagedProjects.ArchivedFileName, """{"projects": [{"repo": "git@github.com:acme/app.git"}]}""");

        Assert.Empty(Readers.Where(reader => !Refuses(reader.Read, path)).Select(reader => reader.Name));
    }

    [Fact]
    public void Every_reader_refuses_an_overlay_list_it_cannot_read()
    {
        // A folder where the file belongs: there, but not readable as a file on any platform.
        File.Delete(Own);
        _ = _dir.Folder(Path.Join("own", ManagedProjects.FileName));

        Assert.Empty(Readers.Where(reader => !Refuses(reader.Read, Own)).Select(reader => reader.Name));
    }

    [Fact]
    public void An_overlay_file_that_cannot_be_read_is_an_error_not_an_absent_one()
    {
        var policies = Write("base", RepoPolicies.FileName, """{"profiles": {}}""");
        var orca = Write("base", OrcaPolicy.FileName, """{"repos": {}}""");
        _ = Write("base", EstateScopes.FileName, """{"personal": {"owners": ["acme"], "orgs": []}}""");
        var (ownPolicies, ownOrca, ownScopes) =
            (_dir.Folder(Path.Join("own", RepoPolicies.FileName)), _dir.Folder(Path.Join("own", OrcaPolicy.FileName)), _dir.Folder(Path.Join("own", EstateScopes.FileName)));

        Assert.True(Refuses(() => _ = RepoPolicies.Load(policies, ownPolicies), ownPolicies));
        Assert.True(Refuses(() => _ = OrcaPolicy.Load(orca, ownOrca), ownOrca));
        Assert.True(Refuses(() => _ = EstateScopes.Beside(Base, Own), ownScopes));
    }

    [Fact]
    public void An_overlay_entry_with_a_field_of_the_wrong_type_names_the_field()
    {
        var path = Write("own", ManagedProjects.FileName, """{"projects": [{"name": "app", "repo": "git@github.com:acme/app.git", "description": 7}]}""");

        var error = Assert.Throws<InvalidDataException>(() => ManagedProjects.Load(Base, path));

        Assert.Equal($"{path}: $.projects[0].description: the value has the wrong type", error.Message);
    }

    [Fact]
    public void A_badge_file_the_overlay_got_wrong_is_an_error()
    {
        var own = Write("own", OrcaPolicy.FileName, """{"repos": {"app": 7}}""");

        Assert.True(Refuses(() => _ = EstateCatalogue.Load(Base, _dir.Path, _dir.Path, Own), own));
    }

    [Theory]
    [InlineData("""{"profiles": {"open": null}}""", "$.profiles.open")]
    [InlineData("""{"profiles": {"open": {"repos": ["app", null]}}}""", "$.profiles.open.repos[1]")]
    [InlineData("""{"owner_profiles": {"acme": null}}""", "$.owner_profiles.acme")]
    [InlineData("""{"repo_overrides": {"acme/app": null}}""", "$.repo_overrides['acme/app']")]
    [InlineData("""{"language_presets": {"go": null}}""", "$.language_presets.go")]
    [InlineData("""{"github_apps": {"bot": null}}""", "$.github_apps.bot")]
    [InlineData("""{"github_apps": {"bot": {"accounts": {"acme": null}}}}""", "$.github_apps.bot.accounts.acme")]
    [InlineData("""{"github_apps": {"bot": {"accounts": {"acme": {"disallow_repos": [null]}}}}}""", "$.github_apps.bot.accounts.acme.disallow_repos[0]")]
    public void A_null_in_the_overlays_policies_is_named(string json, string place)
    {
        var policies = Write("base", RepoPolicies.FileName, """{"profiles": {"open": {"repos": ["app"]}}}""");
        var own = Write("own", RepoPolicies.FileName, json);

        var error = Assert.Throws<InvalidDataException>(() => RepoPolicies.Load(policies, own));

        Assert.Equal($"{own}: {place}: expected a value, found null", error.Message);
    }

    [Fact]
    public void A_checkout_list_the_review_queue_cannot_parse_is_named()
    {
        _ = Write("base", ManagedProjects.FileName, """{"projects": [{"repo": 7}]}""");

        var error = Assert.ThrowsAny<System.Text.Json.JsonException>(() => new QueueGitHub(new FakeGitHub()).Repositories(Base));

        Assert.StartsWith($"{Base}: ", error.Message, StringComparison.Ordinal);
    }
}
