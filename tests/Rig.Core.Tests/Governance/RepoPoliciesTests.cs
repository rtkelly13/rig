using System.Text.Json.Nodes;
using Rig.Core.Governance;

namespace Rig.Core.Tests.Governance;

/// <summary>Reading <c>config/repo_policies.json</c> and resolving a repo's languages and entries from its layers.</summary>
public sealed class RepoPoliciesTests : IDisposable
{
    private const string Policy = """
        {
          "defaults": {
            "gitignore_entries": [{"name": "temp", "comment": "Temp", "write": ["temp/"]}],
            "agents_md_hygiene": {"bespoke_agent_files": ["GEMINI.md"]}
          },
          "profiles": {
            "labs": {"repos": ["lake"], "languages": ["DotNet"], "agents_md_hygiene": {}},
            "bare": {"repos": ["plain"], "gitignore_entries": []}
          },
          "owner_profiles": {"labs-org": "labs"},
          "repo_overrides": {
            "rig": {"languages": ["py", "node"], "gitignore_entries": [{"write": ["x/"], "satisfied_by": ["y"], "match_mode": "all"}]}
          },
          "language_presets": {
            "python": {"name": "Python", "aliases": ["PY"], "detect_files": ["pyproject.toml", "*.pyproj"],
                       "gitignore_entries": [{"name": "pyc", "write": ["__pycache__/"]}, {"name": "temp", "write": ["ignored/"]}]},
            "dotnet": {"name": ".NET", "aliases": ["csharp"], "detect_files": ["*.sln", "*.csproj"],
                       "gitignore_entries": [{"name": "bin", "write": ["bin/"]}]},
            "node": {"detect_files": ["package.json"]}
          }
        }
        """;

    private readonly TempDir _dir = new();

    private static RepoPolicies Parsed => RepoPolicies.Parse(Policy, "policy.json");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void A_missing_or_unparseable_file_requires_nothing()
    {
        var garbled = _dir.File("bad.json");
        File.WriteAllText(garbled, "{ not json");

        Assert.Same(RepoPolicies.Empty, RepoPolicies.Load(Path.Join(_dir.Path, "absent.json")));
        Assert.Same(RepoPolicies.Empty, RepoPolicies.Load(garbled));
    }

    [Fact]
    public void Profiles_are_listed_in_the_file_order_with_their_repos_and_policy_files()
    {
        var policies = RepoPolicies.Parse(
            """{"profiles": {"oss": {"repos": ["a", "b"], "policies": ["ai_policy"]}, "work": {"repos": ["c"]}}}""", "policy.json");

        Assert.Equal(
            [("oss", "a,b", "ai_policy"), ("work", "c", "")],
            policies.Profiles.Select(p => (p.Name, string.Join(',', p.Repos), string.Join(',', p.Policies))));
    }

    [Fact]
    public void A_profile_policies_entry_must_be_a_list_of_strings() =>
        Assert.Contains(
            "Path: $.profiles.oss.policies",
            Assert.Throws<InvalidDataException>(() => RepoPolicies.Parse("""{"profiles": {"oss": {"policies": "ai_policy"}}}""", "p")).Message,
            StringComparison.Ordinal);

    [Theory]
    [InlineData("[]", "$")]
    [InlineData("""{"profiles": []}""", "Path: $.profiles")]
    [InlineData("""{"defaults": {"languages": "py"}}""", "Path: $.defaults.languages")]
    [InlineData("""{"defaults": {"gitignore_entries": {}}}""", "Path: $.defaults.gitignore_entries")]
    [InlineData("""{"defaults": {"gitignore_entries": [{"write": ["a"], "match_mode": "some"}]}}""", "match_mode 'some' is neither 'any' nor 'all'")]
    [InlineData("""{"defaults": {"agents_md_hygiene": []}}""", "Path: $.defaults.agents_md_hygiene")]
    [InlineData("""{"owner_profiles": {"b": "nope", "a": "gone"}}""", "owner_profiles names undeclared profile(s): a -> gone, b -> nope")]
    [InlineData("""{"defaults": {"agents_md_hygiene": {"claude_md": "copy"}}}""", "claude_md 'copy' is not one of symlink, absent, any")]
    [InlineData("""{"defaults": {"agents_md_hygiene": {"max_lines": "ten"}}}""", "Path: $.defaults.agents_md_hygiene.max_lines")]
    [InlineData("""{"defaults": {"agents_md_hygiene": {"check_paths": 1}}}""", "Path: $.defaults.agents_md_hygiene.check_paths")]
    [InlineData("""{"defaults": {"repo_selection": []}}""", "Path: $.defaults.repo_selection")]
    [InlineData("""{"defaults": {"repo_selection": {"exempt": "yes"}}}""", "Path: $.defaults.repo_selection.exempt")]
    [InlineData("""{"defaults": {"expected_owner": 3}}""", "expected_owner is not a string")]
    public void A_file_of_the_wrong_shape_is_refused(string json, string why)
    {
        var file = _dir.File("policy.json");
        File.WriteAllText(file, json);

        var error = Assert.Throws<InvalidDataException>(() => RepoPolicies.Load(file));

        Assert.StartsWith(file, error.Message, StringComparison.Ordinal);
        Assert.Contains(why, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("py", "python")]
    [InlineData(" Python ", "python")]
    [InlineData("CSharp", "dotnet")]
    [InlineData(".net", "dotnet")]
    [InlineData("Go", "go")]
    public void A_language_normalizes_to_its_preset(string given, string id) => Assert.Equal(id, Parsed.NormalizeLanguage(given));

    [Fact]
    public void Languages_come_from_the_caller_then_the_policy_then_the_files()
    {
        var repo = _dir.Folder("repo");
        _ = _dir.File("repo/backend/Api.csproj");
        _ = _dir.File("repo/node_modules/x/pyproject.toml");
        _ = _dir.File("repo/package.json");

        Assert.Equal(["python", "dotnet"], Parsed.ResolveLanguages("o/rig", repo, ["py, csharp", "python", " "]));
        Assert.Equal(["python", "node"], Parsed.ResolveLanguages("o/rig", repo));
        Assert.Equal(["dotnet"], Parsed.ResolveLanguages("labs/LAKE", repo));
        Assert.Equal(["dotnet", "node"], Parsed.ResolveLanguages("o/other", repo));
        Assert.Empty(Parsed.ResolveLanguages("o/other", Path.Join(_dir.Path, "absent")));
    }

    [Fact]
    public void Entries_are_the_layer_s_own_then_each_language_s_new_ones()
    {
        var defaults = Parsed.GitignoreEntries("o/other", languages: ["python"]);
        var overridden = Assert.Single(Parsed.GitignoreEntries("o/rig", languages: ["node"]));

        Assert.Equal(["temp", "pyc"], defaults.Select(e => e.Name));
        Assert.Equal("x/", overridden.Name);
        Assert.Equal(["y"], overridden.SatisfiedBy);
        Assert.True(overridden.MatchAll);
        Assert.Empty(Parsed.GitignoreEntries("plain", languages: []));
    }

    [Fact]
    public void Bespoke_files_resolve_like_any_key_and_a_bare_hygiene_block_means_the_defaults()
    {
        Assert.Equal(["GEMINI.md"], Parsed.BespokeAgentFilesFor("o/rig"));
        Assert.Equal(BespokeAgentFiles.Defaults, Parsed.BespokeAgentFilesFor("lake"));
        Assert.Equal(BespokeAgentFiles.Defaults, RepoPolicies.Empty.BespokeAgentFilesFor("x"));
    }

    [Fact]
    public void Presets_keep_the_file_s_order_and_default_their_name()
    {
        Assert.Equal(["python", "dotnet", "node"], Parsed.Presets.Select(p => p.Id));
        Assert.Equal("node", Parsed.Presets[2].Name);
        Assert.Equal(["py"], Parsed.Presets[0].Aliases);
    }

    [Fact]
    public void The_checked_in_policy_parses()
    {
        var policies = RepoPolicies.Load(Path.Join(Path.GetDirectoryName(RepoTemp.Root), "config", RepoPolicies.FileName));

        Assert.Contains(policies.Presets, p => p.Id == "python");
        Assert.Contains(policies.GitignoreEntries("rtkelly13/rig"), e => e.Name == "temp");
    }

    private static string Checkout => Path.GetDirectoryName(RepoTemp.Root)!;

    private static RepoPolicies Shipped => RepoPolicies.Load(Path.Join(Checkout, "config", RepoPolicies.FileName));

    [Fact]
    public void The_checked_in_required_checks_are_ones_the_workflows_declare()
    {
        // A required check no pull_request job reports makes every PR unmergeable.
        Assert.Equal(["ci"], Shipped.RequiredChecks("rtkelly13/rig"));
        Assert.Contains("ci", CheckNames.DiscoverPrCheckNames(Checkout).Keys);
        Assert.Equal(["ci", "regression"], Shipped.RequiredChecks("umbound/design-system"));
        Assert.Equal(["build"], Shipped.RequiredChecks("docs"));
        Assert.Equal(["ci"], Shipped.RequiredChecks("umbound/foundations"));
    }

    [Fact]
    public void No_checked_in_required_checks_list_is_empty_or_repeats_a_check()
    {
        var file = JsonNode.Parse(File.ReadAllText(Path.Join(Checkout, "config", RepoPolicies.FileName)))!.AsObject();
        var layers = new List<(string Where, JsonNode? Layer)> { ("defaults", file["defaults"]) };
        layers.AddRange(file["profiles"]!.AsObject().Select(p => ($"profile {p.Key}", p.Value)));
        layers.AddRange(file["repo_overrides"]!.AsObject().Select(p => ($"override {p.Key}", p.Value)));

        foreach (var (where, layer) in layers)
        {
            if (layer?["required_checks"] is JsonArray checks)
            {
                var names = checks.Select(c => c!.GetValue<string>()).ToList();
                Assert.True(names.Count > 0, $"{where}: a ruleset with no required checks gates nothing");
                Assert.True(names.Distinct(StringComparer.Ordinal).Count() == names.Count, $"{where}: {string.Join(", ", names)}");
            }
        }
    }

    [Fact]
    public void The_checked_in_labs_profile_governs_the_org_and_exempts_the_demos()
    {
        Assert.Superset(new HashSet<string>(["design-system", "foundations", "Parquet.SourceGenerator", "Parquet.TypeProvider"]), Shipped.ReposForOrg("umbound").ToHashSet());
        Assert.Contains(".github", Shipped.ReposForOrg("rtkelly-labs"));
        Assert.Equal("umbound", Shipped.CopyrightHolder("design-system"));
        foreach (var demo in new[] { "MySQLEFConcurrencyBug", "AWSBatch-MapReduce" })
        {
            var decision = RepoSelection.ShouldManage(Shipped.SelectionRules(demo), Shipped.IsRegistered(demo), isFork: false, "ADMIN");
            Assert.False(decision.Managed, demo);
            Assert.Contains("exempt", decision.Reason, StringComparison.Ordinal);
        }

        Assert.True(RepoSelection.ShouldManage(Shipped.SelectionRules("docs"), Shipped.IsRegistered("docs"), isFork: false, "ADMIN").Managed);
    }

    private const string Identity = """
        {
          "defaults": {"repo_selection": {"manage_forks": true}, "agents_md_hygiene": {"max_lines": 50}},
          "profiles": {
            "labs": {"repos": ["Lake.NET"], "expected_owner": "rtkelly-labs", "allowed_owners": ["rtkelly-labs"],
                     "repo_selection": {"exempt": true}, "agents_md_hygiene": {"claude_md": "absent"}},
            "loose": {"repos": [], "expected_owner": null}
          },
          "owner_profiles": {"RTKELLY-LABS": "labs", "else": "loose"},
          "repo_overrides": {"lake.net": {"agents_md_hygiene": {"max_lines": 7}}}
        }
        """;

    private static RepoPolicies Owners => RepoPolicies.Parse(Identity, "policy.json");

    [Fact]
    public void Owners_default_to_the_personal_accounts_and_none_is_expected()
    {
        Assert.Equal(["rtkelly13", "rtkelly-labs", "umbound"], RepoPolicies.Empty.AllowedOwners("x"));
        Assert.Null(RepoPolicies.Empty.ExpectedOwner("x"));
    }

    [Theory]
    [InlineData("lake.net")]
    [InlineData("someone/LAKE.NET")]
    [InlineData("rtkelly-labs/unlisted")]
    public void A_profile_or_its_owner_supplies_identity(string key)
    {
        Assert.Equal(["rtkelly-labs"], Owners.AllowedOwners(key));
        Assert.Equal("rtkelly-labs", Owners.ExpectedOwner(key));
    }

    [Fact]
    public void An_owner_profile_supplies_identity_only_and_a_null_owner_declares_none()
    {
        Assert.False(Owners.IsRegistered("rtkelly-labs/unlisted"));
        Assert.Equal(RepoSelectionRules.Default with { ManageForks = true }, Owners.SelectionRules("rtkelly-labs/unlisted"));
        Assert.Equal(50, Owners.AgentsMd("rtkelly-labs/unlisted").MaxLines);
        Assert.Null(Owners.ExpectedOwner("else/thing"));
        Assert.Null(Owners.ExpectedOwner("nobody/thing"));
    }

    [Fact]
    public void Registration_selection_and_hygiene_resolve_by_bare_name()
    {
        Assert.True(Owners.IsRegistered("o/lake.NET"));
        Assert.Equal(new RepoSelectionRules(Exempt: true), Owners.SelectionRules("lake.net"));
        Assert.Equal((7, "any"), (Owners.AgentsMd("lake.net").MaxLines, Owners.AgentsMd("lake.net").ClaudeMd));
        Assert.Equal(RepoSelectionRules.Default, RepoPolicies.Empty.SelectionRules("x"));
        Assert.Same(AgentsMdRules.Default, RepoPolicies.Empty.AgentsMd("x"));
    }

    [Fact]
    public void Overlay_merges_profiles_overrides_presets_and_apps_and_fails_closed_on_bad_overlay()
    {
        var baseFile = _dir.File("base/repo_policies.json");
        var overlayFile = _dir.File("overlay/repo_policies.json");
        File.WriteAllText(baseFile, """
            {
              "defaults": {"expected_owner": "acme", "expected_base_branch": "main"},
              "profiles": {
                "labs": {"repos": ["alpha"], "expected_owner": "acme-labs", "required_checks": ["build"]}
              },
              "owner_profiles": {"acme-labs": "labs"},
              "repo_overrides": {
                "alpha": {"script_ban": {"allowed_exceptions": ["keep.sh"]}}
              },
              "language_presets": {
                "dotnet": {"detect_files": ["*.csproj"]}
              },
              "github_apps": {
                "coderabbitai": {
                  "name": "CodeRabbit",
                  "accounts": {
                    "acme": {"required": false, "all_repos": true, "disallow_repos": ["public-skip"]},
                    "acme-labs": {"required": true, "all_repos": true, "disallow_repos": [".github"]}
                  }
                }
              }
            }
            """);
        File.WriteAllText(overlayFile, """
            {
              "profiles": {
                "labs": {"repos": ["beta"]},
                "private_workspace": {"repos": ["home", "vault"], "required_checks": ["ci"]}
              },
              "repo_overrides": {
                "alpha": {"required_checks": ["ci"]},
                "vault": {"required_checks": ["lint"]}
              },
              "language_presets": {
                "custom": {"detect_files": ["*.custom"]}
              },
              "github_apps": {
                "coderabbitai": {
                  "accounts": {
                    "acme": {"disallow_repos": ["vault"]}
                  }
                }
              }
            }
            """);

        var loaded = RepoPolicies.Load(baseFile, overlayFile);

        Assert.True(loaded.IsRegistered("alpha"));
        Assert.True(loaded.IsRegistered("beta"));
        Assert.True(loaded.IsRegistered("home"));
        Assert.True(loaded.IsRegistered("vault"));
        Assert.Equal(["ci"], loaded.RequiredChecks("alpha"));
        Assert.Equal(["keep.sh"], loaded.ScriptBan("alpha").AllowedExceptions);
        Assert.Equal(["ci"], loaded.RequiredChecks("home"));
        Assert.Equal(["lint"], loaded.RequiredChecks("vault"));
        Assert.Contains(loaded.Presets, p => p.Id == "custom");
        Assert.True(loaded.IsAppDisallowed("acme/public-skip", "acme", "coderabbitai"));
        Assert.True(loaded.IsAppDisallowed("acme/vault", "acme", "coderabbitai"));
        Assert.True(loaded.IsAppDisallowed("acme-labs/.github", "acme-labs", "coderabbitai"));

        // Missing overlay leaves base intact.
        Assert.False(RepoPolicies.Load(baseFile, Path.Join(_dir.Path, "absent.json")).IsRegistered("home"));

        // Corrupt overlay fails closed rather than silently dropping private protections.
        var corrupt = _dir.File("overlay/corrupt.json");
        File.WriteAllText(corrupt, "{ not valid json");
        _ = Assert.Throws<InvalidDataException>(() => RepoPolicies.Load(baseFile, corrupt));
    }
}
