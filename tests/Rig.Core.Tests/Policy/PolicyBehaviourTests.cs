using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Policy;

namespace Rig.Core.Tests.Policy;

/// <summary>
/// Promises of docs/agents/command-policy.md that the other policy tests leave open, over small policies written here.
/// </summary>
public sealed class PolicyBehaviourTests : IDisposable
{
    private static readonly string[] PermissionLists = ["allow", "ask", "deny"];

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("claude", CommandRisk.Safe, "allow")]
    [InlineData("claude", CommandRisk.Local, null)]
    [InlineData("claude", CommandRisk.External, null)]
    [InlineData("claude", CommandRisk.Denied, "deny")]
    [InlineData("antigravity", CommandRisk.Safe, "allow")]
    [InlineData("antigravity", CommandRisk.Local, null)]
    [InlineData("antigravity", CommandRisk.External, null)]
    [InlineData("antigravity", CommandRisk.Denied, "deny")]
    [InlineData("opencode", CommandRisk.Safe, "allow")]
    [InlineData("opencode", CommandRisk.Local, "ask")]
    [InlineData("opencode", CommandRisk.External, "ask")]
    [InlineData("opencode", CommandRisk.Denied, "deny")]
    [InlineData("codex", CommandRisk.Safe, "allow")]
    [InlineData("codex", CommandRisk.Local, "prompt")]
    [InlineData("codex", CommandRisk.External, "prompt")]
    [InlineData("codex", CommandRisk.Denied, "forbidden")]
    public void A_tier_reaches_each_agent_as_the_guide_s_table_says(string system, CommandRisk risk, string? effect)
    {
        var file = Sync(system, null, new CommandRule("acme run *", risk));

        Assert.Equal(effect, Effect(system, file, "acme run"));
    }

    [Theory]
    [InlineData("a; b")]
    [InlineData("a & b")]
    [InlineData("a && b")]
    [InlineData("a | b")]
    [InlineData("a || b")]
    [InlineData("a > b")]
    [InlineData("a >> b")]
    [InlineData("a < b")]
    [InlineData("a << b")]
    [InlineData("a $(b)")]
    [InlineData("a `b`")]
    [InlineData("`b`")]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    [InlineData("a 'b")]
    [InlineData("")]
    [InlineData("#a")]
    public void One_command_per_call_a_composed_line_is_not_direct(string line) => Assert.False(CommandPolicy.IsDirect(line));

    [Theory]
    [InlineData("a b")]
    [InlineData("a 'b; c'")]
    [InlineData("a b\\;c")]
    [InlineData("a $b")]
    public void A_quoted_or_escaped_operator_is_an_argument(string line) => Assert.True(CommandPolicy.IsDirect(line));

    [Theory]
    [InlineData("claude", """{"model":"mine","permissions":{"allow":["Bash(mine)",{"odd":1}],"ask":["Bash(x)"],"deny":["Bash(theirs)"]}}""")]
    [InlineData("antigravity", """{"theme":"mine","permissions":{"allow":["command(mine)"],"deny":["command(theirs)"]}}""")]
    [InlineData("opencode", """{"theme":"mine","permission":{"edit":"deny","shell":{"mine *":"allow","odd":{"nested":"ask"}},"bash":{"theirs *":"deny"},"external_directory":{"~/other/**":"allow"}}}""")]
    public void Every_setting_the_policy_does_not_own_is_kept_and_a_second_sync_changes_nothing(string system, string before)
    {
        CommandRule[] rules = [new("acme *", CommandRisk.Safe), new("wipe *", CommandRisk.Denied)];

        var after = Sync(system, before, rules);

        Assert.True(Holds(JsonNode.Parse(after), JsonNode.Parse(before)), after);
        Assert.Equal(ProjectionStatus.Unchanged, Apply(system, rules).Status);
        Assert.EndsWith("}\n", after, StringComparison.Ordinal);
    }

    [Fact]
    public void Codex_rules_outside_the_managed_block_are_kept_and_the_block_is_replaced()
    {
        var first = Sync("codex", "# mine\n", new CommandRule("acme *", CommandRisk.Safe));
        var second = Sync("codex", first + "# after\n", new CommandRule("other *", CommandRisk.Denied));

        Assert.Equal(
            """
            # mine

            # BEGIN shared-utilities policy
            prefix_rule(
                pattern=["other"],
                decision='forbidden',
                justification='Blocked by the estate policy.',
            )
            # END shared-utilities policy
            # after

            """,
            second);
        Assert.Contains("justification='Estate validation command.'", first, StringComparison.Ordinal);
    }

    [Fact]
    public void Opencode_gets_one_list_in_both_maps_from_the_fallback_to_the_denies()
    {
        var file = Sync("opencode", """{"permission":{"bash":{"mine *":"ask"}}}""", new("wipe *", CommandRisk.Denied), new("acme *", CommandRisk.Safe));

        var permission = JsonNode.Parse(file)!["permission"]!;
        Assert.Equal("""{"*":"ask","acme *":"allow","mine *":"ask","wipe *":"deny"}""", permission["shell"]!.ToJsonString());
        Assert.Equal(permission["shell"]!.ToJsonString(), permission["bash"]!.ToJsonString());
        Assert.Equal("""{"~/code/**":"allow"}""", permission["external_directory"]!.ToJsonString());
    }

    [Theory]
    [InlineData("claude", "{", null)]
    [InlineData("claude", "[]", "native config root must be an object")]
    [InlineData("claude", """{"permissions":1}""", "permissions must be an object")]
    [InlineData("claude", """{"permissions":{"deny":{}}}""", "permissions.deny must be an array")]
    [InlineData("antigravity", """{"permissions":{"allow":1}}""", "permissions.allow must be an array")]
    [InlineData("opencode", """{"permission":[]}""", "permission must be an object")]
    [InlineData("opencode", """{"permission":{"bash":1}}""", "permission.bash must be an object")]
    [InlineData("opencode", """{"permission":{"external_directory":1}}""", "permission.external_directory must be an object")]
    public void A_native_file_that_cannot_be_read_is_left_as_it_was(string system, string before, string? detail)
    {
        File.WriteAllText(Native(system), before);

        var result = Apply(system, [new CommandRule("acme *", CommandRisk.Safe)]);

        Assert.Equal((ProjectionStatus.Failed, before), (result.Status, File.ReadAllText(Native(system))));
        Assert.True(detail is null || detail == result.Detail, result.Detail);
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("opencode")]
    [InlineData("antigravity")]
    public void A_dry_run_says_it_would_write_and_does_not(string system)
    {
        var result = new NativeProjection(system, Native(system), false, "~/code").Apply(new CommandPolicy([], [new("acme *", CommandRisk.Safe)], windows: false), dryRun: true);

        Assert.Equal((ProjectionStatus.DryRun, "Would update native rules.", false), (result.Status, result.Detail, File.Exists(Native(system))));
    }

    [Theory]
    [InlineData("""{"commands":{"maybe":["a"]}}""", "commands.maybe is not a tier")]
    [InlineData("""{"commands":{"safe":null}}""", "commands.safe must be a list")]
    [InlineData("""{"commands":{"safe":[{"pattern":" "}]}}""", "a commands.safe rule must be a pattern or an object")]
    [InlineData("""{"skills":{}}""", "commands must be an object of tiers")]
    public void A_misshapen_rule_stops_the_load_and_says_where(string json, string problem)
    {
        var error = Assert.Throws<InvalidDataException>(() => CommandPolicy.Load(PolicyFiles.Write(_dir.Path, json), windows: false));

        Assert.Equal($"Malformed command policy: {problem}.", error.Message);
    }

    [Theory]
    [InlineData(CommandRisk.Safe, "safe")]
    [InlineData(CommandRisk.Local, "local")]
    [InlineData(CommandRisk.External, "external")]
    [InlineData(CommandRisk.Denied, "denied")]
    public void A_tier_s_name_reads_back_as_the_tier(CommandRisk risk, string name) =>
        Assert.Equal((name, risk), (risk.Name(), PolicyNames.ParseRisk(name)));

    [Theory]
    [InlineData(ProjectionStatus.Applied, "applied")]
    [InlineData(ProjectionStatus.Unchanged, "unchanged")]
    [InlineData(ProjectionStatus.DryRun, "dry-run")]
    [InlineData(ProjectionStatus.Unsupported, "unsupported")]
    [InlineData(ProjectionStatus.Failed, "failed")]
    public void A_status_prints_as_its_name(ProjectionStatus status, string name) => Assert.Equal(name, status.Name());

    private string Native(string system) => Path.Join(_dir.Path, system + ".native");

    private ProjectionResult Apply(string system, CommandRule[] rules) =>
        new NativeProjection(system, Native(system), false, "~/code").Apply(new CommandPolicy([], rules, windows: false), dryRun: false);

    private string Sync(string system, string? before, params CommandRule[] rules)
    {
        if (before is not null)
        {
            File.WriteAllText(Native(system), before);
        }

        Assert.Equal(ProjectionStatus.Applied, Apply(system, rules).Status);
        return File.ReadAllText(Native(system));
    }

    // What the native file says about commands starting with `prefix`, or null when it says nothing.
    private static string? Effect(string system, string file, string prefix)
    {
        if (system == "codex")
        {
            var at = file.IndexOf($"pattern=[{string.Join(", ", prefix.Split(' ').Select(w => $"\"{w}\""))}],", StringComparison.Ordinal);
            return at < 0 ? null : file[at..].Split("decision='")[1].Split('\'')[0];
        }

        var root = JsonNode.Parse(file)!;
        if (system == "opencode")
        {
            return (string?)root["permission"]!["shell"]![prefix + " *"];
        }

        var rule = system == "claude" ? $"Bash({prefix}:*)" : $"command({prefix})";
        string[] lists = [.. PermissionLists.Where(list => root["permissions"]![list] is JsonArray rules && rules.Any(r => r!.GetValueKind() == JsonValueKind.String && (string?)r == rule))];
        return lists.Length == 0 ? null : string.Join('+', lists);
    }

    // Whether everything in `part` is in `whole`: objects by key, arrays by item.
    private static bool Holds(JsonNode? whole, JsonNode? part) => part switch
    {
        JsonObject fields => whole is JsonObject all && fields.All(f => all.ContainsKey(f.Key) && Holds(all[f.Key], f.Value)),
        JsonArray items => whole is JsonArray all && items.All(item => all.Any(other => JsonNode.DeepEquals(other, item))),
        _ => JsonNode.DeepEquals(whole, part),
    };
}
