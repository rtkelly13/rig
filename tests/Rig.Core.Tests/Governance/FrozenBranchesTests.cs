using System.Text.Json.Nodes;
using Rig.Core.Governance;
using Rig.Core.Tests.Fakes;
using Rig.Core.Text;

namespace Rig.Core.Tests.Governance;

/// <summary>
/// <c>frozen_branches</c>: branch patterns, wildcards included, that a managed ruleset lets be created and then
/// never updated, force-pushed or deleted.
/// </summary>
public sealed class FrozenBranchesTests
{
    private const string Slug = "acme/widget";

    private static readonly FrozenBranchesResource Resource = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepoPolicies Policy(params string[] patterns) => RepoPolicies.Parse(
        new JsonObject
        {
            ["defaults"] = new JsonObject { ["expected_owner"] = "acme", ["allowed_owners"] = new JsonArray("acme") },
            ["repo_overrides"] = new JsonObject { ["widget"] = new JsonObject { ["frozen_branches"] = new JsonArray([.. patterns.Select(JsonNode (p) => p)]) } },
        },
        "policy.json");

    private static Target Widget => new(Path.GetTempPath(), Slug);

    private static string Live(params string[] patterns) => JsonOutput.Line(FrozenBranchesResource.Payload(patterns));

    private static List<(string Method, string Route, string? Body)> Writes(FakeGitHub api) =>
        [.. api.Calls.Where(c => c.Method != "GET").Select(c => (c.Method, c.Route, c.Body))];

    [Fact]
    public void A_pattern_with_wildcards_becomes_a_branch_ref_the_ruleset_covers()
    {
        var payload = FrozenBranchesResource.Payload(["fixture/**", "release/*", "v1"]);

        Assert.Equal(
            ["refs/heads/fixture/**", "refs/heads/release/*", "refs/heads/v1"],
            payload["conditions"]!["ref_name"]!["include"]!.AsArray().Select(r => (string)r!));
        Assert.Equal(["update", "deletion", "non_fast_forward"], payload["rules"]!.AsArray().Select(r => (string)r!["type"]!));
        Assert.Empty(payload["bypass_actors"]!.AsArray());
        Assert.Equal("active", (string)payload["enforcement"]!);
    }

    [Fact]
    public async Task A_repo_that_declares_none_is_not_read_and_plans_nothing()
    {
        var api = new FakeGitHub();

        var planned = await Resource.PlanAsync(Policy(), api, Widget, Token);

        Assert.Empty(planned.Changes);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task A_missing_ruleset_is_created_with_the_declared_patterns()
    {
        var api = new FakeGitHub()
            .On("GET", $"repos/{Slug}/rulesets", """[{"id": 7, "name": "Main Branch Governance Ruleset", "enforcement": "active"}]""")
            .On("POST", $"repos/{Slug}/rulesets", "{}");

        var planned = await Resource.PlanAsync(Policy("fixture/**"), api, Widget, Token);
        var failures = await planned.Apply(Token);

        Assert.Equal([("frozen-branches", "create", "Frozen Branches Ruleset is missing")], planned.Changes.Select(c => (c.Resource, c.Action, c.Detail)));
        Assert.Empty(failures);
        Assert.Equal([("POST", $"repos/{Slug}/rulesets", (string?)Live("fixture/**"))], Writes(api));
    }

    [Fact]
    public async Task A_ruleset_that_matches_plans_nothing()
    {
        var api = new FakeGitHub()
            .On("GET", $"repos/{Slug}/rulesets", """[{"id": 9, "name": "Frozen Branches Ruleset", "enforcement": "active"}]""")
            .On("GET", $"repos/{Slug}/rulesets/9", Live("fixture/**"));

        var planned = await Resource.PlanAsync(Policy("fixture/**"), api, Widget, Token);

        Assert.Empty(planned.Changes);
    }

    [Fact]
    public async Task Drift_in_patterns_rules_or_bypass_is_put_back_in_place()
    {
        var live = FrozenBranchesResource.Payload(["fixture/*"]);
        live["rules"]!.AsArray().RemoveAt(0);
        live["bypass_actors"] = new JsonArray(new JsonObject { ["actor_id"] = 1 });
        var api = new FakeGitHub()
            .On("GET", $"repos/{Slug}/rulesets", """[{"id": 9, "name": "Frozen Branches Ruleset", "enforcement": "active"}]""")
            .On("GET", $"repos/{Slug}/rulesets/9", JsonOutput.Line(live))
            .On("PUT", $"repos/{Slug}/rulesets/9", "{}");

        var planned = await Resource.PlanAsync(Policy("fixture/**"), api, Widget, Token);
        await planned.Apply(Token);

        var change = Assert.Single(planned.Changes);
        Assert.Equal("update", change.Action);
        Assert.Equal("branch conditions differ from declared coverage; bypass actors can skip the freeze; missing rule update", change.Detail);
        Assert.Equal([("PUT", $"repos/{Slug}/rulesets/9", (string?)Live("fixture/**"))], Writes(api));
    }

    [Fact]
    public async Task A_private_repo_whose_plan_serves_no_rulesets_is_noted_and_not_written()
    {
        var api = new FakeGitHub().Fail("GET", $"repos/{Slug}/rulesets", "Upgrade to GitHub Pro or make this repository public to enable this feature. (HTTP 403)");

        var planned = await Resource.PlanAsync(Policy("fixture/**"), api, Widget, Token);

        var change = Assert.Single(planned.Changes);
        Assert.Equal(("unserved", Change.Note), (change.Action, change.Kind));
        Assert.Contains("not protected", change.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("fixture /**")]
    [InlineData("refs/heads/fixture/**")]
    [InlineData("**")]
    [InlineData("*")]
    [InlineData("~DEFAULT_BRANCH")]
    public void A_pattern_that_is_not_a_branch_pattern_or_would_freeze_everything_is_refused(string pattern)
    {
        var error = Assert.Throws<InvalidDataException>(() => Policy(pattern));

        Assert.Contains("frozen_branches", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_plan_walks_frozen_branches_after_the_main_ruleset() =>
        Assert.Equal(
            ["ruleset", "frozen-branches"],
            GovernancePlan.Resources.Select(r => r.Name).SkipWhile(name => name != "ruleset").Take(2));
}
