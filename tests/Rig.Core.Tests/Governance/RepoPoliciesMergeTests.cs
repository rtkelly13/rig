using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Config;
using Rig.Core.Governance;

namespace Rig.Core.Tests.Governance;

/// <summary>Laying a machine's own <c>repo_policies.json</c> over the checkout's, field by field.</summary>
public sealed class RepoPoliciesMergeTests
{
    // Every field a policy layer can declare, once in the checkout's file and once, different, in the machine's own.
    private const string Shared = """
        {
          "languages": ["dotnet"],
          "gitignore_entries": [{"name": "temp", "write": ["temp/"]}],
          "agents_md_hygiene": {"max_lines": 120},
          "repo_selection": {"manage_forks": false},
          "allowed_owners": ["acme"],
          "expected_owner": "acme",
          "expected_base_branch": "main",
          "repo_settings": {"allow_auto_merge": true},
          "labels": [{"name": "bug"}],
          "environments": {"release": {"wait_timer": 0}},
          "required_checks": ["build"],
          "merge_queue": true,
          "require_pull_request": true,
          "require_linear_history": true,
          "pages": {"enabled": true},
          "copyright_holder": "Acme",
          "contact_email": "hello@acme.test",
          "license": {"type": "MIT"},
          "branch_cleanup": {"enabled": true},
          "script_ban": {"enabled": true},
          "vercel": {"window_days": 3}
        }
        """;

    private const string Own = """
        {
          "languages": ["node"],
          "gitignore_entries": [],
          "agents_md_hygiene": {"max_lines": 90},
          "repo_selection": {"exempt": true},
          "allowed_owners": ["other"],
          "expected_owner": null,
          "expected_base_branch": "trunk",
          "repo_settings": {"allow_auto_merge": false},
          "labels": [],
          "environments": {"preview": {"wait_timer": 5}},
          "required_checks": [],
          "merge_queue": false,
          "require_pull_request": false,
          "require_linear_history": false,
          "pages": {"enabled": false},
          "copyright_holder": "Other",
          "contact_email": "hello@other.test",
          "license": {"type": "Apache-2.0"},
          "branch_cleanup": {"enabled": false},
          "script_ban": {"enabled": false},
          "vercel": {"window_days": 7}
        }
        """;

    [Fact]
    public void The_layers_tested_here_declare_every_field_there_is()
    {
        var fields = EstateConfigJsonContext.Default.PolicyLayerConfig.Properties.Select(property => property.Name).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(fields, Fields(Shared));
        Assert.Equal(fields, Fields(Own));
    }

    [Theory]
    [InlineData(Own, Own)]
    [InlineData("{}", Shared)]
    public void A_layer_field_is_the_overlays_when_it_declares_one_and_the_checkouts_when_it_does_not(string overlay, string expected)
    {
        var merged = RepoPolicies.Merge(File(Layers(Shared)), File(Layers(overlay)));

        AssertJson(expected, JsonSerializer.Serialize(merged.Defaults, EstateConfigJsonContext.Default.PolicyLayerConfig));
        AssertJson(expected, JsonSerializer.Serialize(merged.RepoOverrides!["app"], EstateConfigJsonContext.Default.PolicyLayerConfig));
        AssertJson(expected, JsonSerializer.Serialize(merged.Profiles!["apps"], EstateConfigJsonContext.Default.PolicyProfileConfig));
    }

    [Fact]
    public void Either_file_may_leave_every_section_out()
    {
        var full = File(Layers(Shared));

        Assert.Equal(Json(full.Defaults), Json(RepoPolicies.Merge(full, new()).Defaults));
        Assert.Equal(Json(full.Defaults), Json(RepoPolicies.Merge(new(), full).Defaults));
        Assert.Equal(["apps"], RepoPolicies.Merge(new(), full).Profiles!.Keys);
        Assert.Empty(RepoPolicies.Merge(new(), new()).Profiles!);
    }

    [Fact]
    public void A_shared_profile_keeps_both_files_repos_and_the_overlays_policies()
    {
        var merged = RepoPolicies.Merge(
            File("""{"profiles": {"apps": {"repos": ["one", "two"], "policies": ["license"]}, "bare": {"policies": ["ai_policy"]}}}"""),
            File("""{"profiles": {"apps": {"repos": ["acme/two", "three"], "policies": ["pages"]}, "bare": {}}}"""));

        Assert.Equal(["one", "acme/two", "three"], merged.Profiles!["apps"].Repos);
        Assert.Equal(["pages"], merged.Profiles["apps"].Policies);
        Assert.Null(merged.Profiles["bare"].Repos);
        Assert.Equal(["ai_policy"], merged.Profiles["bare"].Policies);
    }

    [Fact]
    public void An_override_reaches_its_repo_however_either_file_spells_it()
    {
        var merged = RepoPolicies.Merge(
            File("""{"repo_overrides": {"acme/app": {"required_checks": ["build"], "languages": ["dotnet"]}}}"""),
            File("""{"repo_overrides": {"app": {"required_checks": ["ci"]}, "lib": {"required_checks": ["lint"]}}}"""));

        Assert.Equal(["acme/app", "lib"], merged.RepoOverrides!.Keys);
        Assert.Equal(["ci"], merged.RepoOverrides["acme/app"].RequiredChecks);
        Assert.Equal(["dotnet"], merged.RepoOverrides["acme/app"].Languages);
    }

    [Fact]
    public void Owner_profiles_and_presets_take_the_overlays_entry_for_a_shared_key()
    {
        var merged = RepoPolicies.Merge(
            File("""{"owner_profiles": {"Acme": "apps"}, "language_presets": {"node": {"name": "Node"}, "rust": {"name": "Rust"}}}"""),
            File("""{"owner_profiles": {"acme": "labs"}, "language_presets": {"node": {"name": "Own node"}}}"""));

        Assert.Equal("labs", Assert.Single(merged.OwnerProfiles!).Value);
        Assert.Equal(["Own node", "Rust"], merged.LanguagePresets!.Values.Select(preset => preset.Name));
    }

    [Fact]
    public void An_app_keeps_what_the_overlay_leaves_out_and_never_loses_a_disallowed_repo()
    {
        var merged = RepoPolicies.Merge(
            File("""
                {"github_apps": {"bot": {"name": "Bot", "install_url": "https://bot.test", "config_template": "bot.yml", "accounts": {
                  "acme": {"required": true, "all_repos": true, "exclude_repos": ["a"]},
                  "labs": {"required": true, "repos": ["lab"]}}}}}
                """),
            File("""
                {"github_apps": {
                  "bot": {"name": "Own bot", "accounts": {
                    "acme": {"required": false, "disallow_repos": ["a", "b"]},
                    "labs": {"all_repos": true, "repos": []},
                    "new": {"required": true}}},
                  "other": {"install_url": "https://other.test"}}}
                """));

        AssertJson(
            """
            {"bot": {"name": "Own bot", "install_url": "https://bot.test", "config_template": "bot.yml", "accounts": {
               "acme": {"required": false, "all_repos": true, "disallow_repos": ["a", "b"]},
               "labs": {"required": true, "repos": [], "all_repos": true},
               "new": {"required": true}}},
             "other": {"install_url": "https://other.test"}}
            """,
            JsonNode.Parse(JsonSerializer.Serialize(merged, EstateConfigJsonContext.Default.RepoPoliciesConfig))!["github_apps"]!.ToJsonString());
    }

    [Fact]
    public void An_app_the_overlay_only_adds_a_repo_to_keeps_everything_else()
    {
        var merged = RepoPolicies.Merge(
            File("{\"github_apps\": {\"bot\": {\"name\": \"Bot\", \"accounts\": {\"acme\": {\"required\": true}, \"labs\": {\"disallow_repos\": [\"a\"]}, \"quiet\": {\"required\": true}}}}}"),
            File("{\"github_apps\": {\"bot\": {\"install_url\": \"https://own.test\", \"config_template\": \"own.yml\", \"accounts\": {\"acme\": {\"exclude_repos\": [\"b\"]}, \"labs\": {\"required\": false}, \"quiet\": {\"all_repos\": true}}}}}"));

        AssertJson(
            "{\"bot\": {\"name\": \"Bot\", \"install_url\": \"https://own.test\", \"config_template\": \"own.yml\", \"accounts\": {"
            + "\"acme\": {\"required\": true, \"disallow_repos\": [\"b\"]}, \"labs\": {\"required\": false, \"disallow_repos\": [\"a\"]}, \"quiet\": {\"required\": true, \"all_repos\": true}}}}",
            JsonNode.Parse(JsonSerializer.Serialize(merged, EstateConfigJsonContext.Default.RepoPoliciesConfig))!["github_apps"]!.ToJsonString());
    }

    private static string Layers(string layer) =>
        $$"""{"defaults": {{layer}}, "profiles": {"apps": {{layer}} }, "repo_overrides": {"app": {{layer}} } }""";

    private static RepoPoliciesConfig File(string json) =>
        ConfigLoader.Parse(json, "test", EstateConfigJsonContext.Default.RepoPoliciesConfig);

    private static List<string> Fields(string layer) =>
        [.. JsonNode.Parse(layer)!.AsObject().Select(pair => pair.Key).Order(StringComparer.Ordinal)];

    private static string Json(PolicyLayerConfig? layer) =>
        JsonSerializer.Serialize(layer, EstateConfigJsonContext.Default.PolicyLayerConfig);

    private static void AssertJson(string expected, string actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"expected {expected}\nfound {actual}");
}
