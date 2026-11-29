using Rig.Core.Memory;
using Rig.Core.Text;

namespace Rig.Core.Tests.Memory;

/// <summary><see cref="MemoryRules"/>: the built-in rules load, and invalid rules fail naming the file and path.</summary>
public sealed class MemoryRulesTests
{
    private const string Valid = """
        {
          "families": [ { "name": "Agent", "match": ["/agent"] }, { "name": "Tool", "match": ["tool-mcp"], "child": true } ],
          "thresholds": { "swap_used_gb": 4, "repeated_child_instances": 3, "builds": 2 },
          "retention_days": 30,
          "recorded_families": 10
        }
        """;

    [Fact]
    public void The_built_in_rules_load()
    {
        var rules = MemoryRules.Default();

        Assert.Contains(rules.Families, family => family.Name == "Claude Code" && !family.Child);
        Assert.Contains(rules.Families, family => family.Name == "OpenKnowledge MCP" && family.Child);
    }

    [Fact]
    public void The_first_matching_rule_wins_ignoring_case()
    {
        var rules = MemoryRules.Parse("rules.json", Valid);

        Assert.Equal("Tool", rules.RuleFor(new ProcessUsage(1, 0, "/bin/node", "TOOL-MCP --stdio", 0))?.Name);
        Assert.Null(rules.RuleFor(new ProcessUsage(1, 0, "/bin/zsh", "", 0)));
    }

    [Theory]
    [InlineData("\"retention_days\": 30", "\"retention_days\": 30, \"extra\": 1")]
    [InlineData("\"match\": [\"/agent\"]", "\"match\": []")]
    [InlineData("\"builds\": 2", "\"builds\": 1")]
    [InlineData("\"recorded_families\": 10", "\"recorded_families\": 0")]
    [InlineData("\"swap_used_gb\": 4", "\"swap_used_gb\": \"4\"")]
    [InlineData("\"match\": [\"/agent\"]", "\"match\": [null]")]
    [InlineData("\"families\": [", "\"families\": [ null,")]
    public void Invalid_rules_name_the_file(string from, string to)
    {
        var failure = Assert.Throws<JsonInputException>(() => MemoryRules.Parse("rules.json", Valid.Replace(from, to, StringComparison.Ordinal)));

        Assert.Contains("rules.json", failure.Message, StringComparison.Ordinal);
    }
}
