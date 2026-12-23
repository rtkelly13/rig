using Rig.Core.Memory;
using Rig.Core.Text;

namespace Rig.Core.Tests.Memory;

/// <summary><see cref="MemoryRules"/>: built-in rules, backward-compatible optional budgets/capture, and strict validation.</summary>
public sealed class MemoryRulesTests
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    private const string Valid = """
        {
          "families": [ { "name": "Agent", "match": ["/agent"] }, { "name": "Tool", "match": ["tool-mcp"], "child": true } ],
          "thresholds": { "swap_used_gb": 4, "repeated_child_instances": 3, "builds": 2 },
          "retention_days": 30,
          "recorded_families": 10
        }
        """;

    private const string WithBudgetAndCapture = """
        {
          "families": [ { "name": "Orca", "match": ["/Orca.app/", "/orca/daemon-host/"], "budget_gb": 2.5, "budget_percent": 30 } ],
          "thresholds": { "swap_used_gb": 4, "repeated_child_instances": 3, "builds": 2 },
          "retention_days": 30,
          "recorded_families": 10,
          "capture": { "cooldown_hours": 6, "max_retained_bundles": 20, "top_processes": 5 }
        }
        """;

    [Fact]
    public void The_built_in_rules_load_with_orca_budget_and_capture_defaults()
    {
        var rules = MemoryRules.Default();

        Assert.Contains(rules.Families, family => family.Name == "Claude Code" && !family.Child);
        Assert.Contains(rules.Families, family => family.Name == "OpenKnowledge MCP" && family.Child);

        var orca = rules.RuleByName("orca");
        Assert.NotNull(orca);
        Assert.Contains("/Orca.app/", orca.Match);
        Assert.Contains("/orca/daemon-host/", orca.Match);
        Assert.Equal((2.5, 30d), (orca.BudgetGb, orca.BudgetPercent));
        Assert.Equal((6d, 20, 5), (rules.EffectiveCapture.CooldownHours, rules.EffectiveCapture.MaxRetainedBundles, rules.EffectiveCapture.TopProcesses));
    }

    [Fact]
    public void Legacy_rules_without_budget_or_capture_parse_with_defaults_and_effective_budget_picks_tighter_limit()
    {
        var legacy = MemoryRules.Parse("legacy.json", Valid);
        Assert.Null(legacy.Capture);
        Assert.Equal(6d, legacy.EffectiveCapture.CooldownHours);
        Assert.Null(legacy.Families[0].EffectiveBudget(8 * Gigabyte));

        var both = new FamilyRule("Orca", ["/Orca.app/"], BudgetGb: 2.5, BudgetPercent: 30);
        Assert.Equal(((long)(8 * Gigabyte * 0.30), "30% of 8.0 GB"), both.EffectiveBudget(8 * Gigabyte)!.Value);
        Assert.Equal(((long)(2.5 * Gigabyte), "2.5 GB"), both.EffectiveBudget(64 * Gigabyte)!.Value);
        Assert.Equal(((long)(2.5 * Gigabyte), "2.5 GB"), both.EffectiveBudget(0)!.Value);
        Assert.Equal(((long)(2.0 * Gigabyte), "2 GB"), new FamilyRule("Abs", ["/abs"], BudgetGb: 2.0).EffectiveBudget(8 * Gigabyte)!.Value);
        Assert.Null(new FamilyRule("Pct", ["/pct"], BudgetPercent: 25).EffectiveBudget(0));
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

    [Theory]
    [InlineData("\"budget_gb\": 2.5", "\"budget_gb\": 0")]
    [InlineData("\"budget_percent\": 30", "\"budget_percent\": 101")]
    [InlineData("\"cooldown_hours\": 6", "\"cooldown_hours\": 0")]
    [InlineData("\"max_retained_bundles\": 20", "\"max_retained_bundles\": 0")]
    [InlineData("\"top_processes\": 5", "\"top_processes\": 0")]
    public void Invalid_budget_or_capture_fields_are_rejected(string from, string to)
    {
        var failure = Assert.Throws<JsonInputException>(() => MemoryRules.Parse("full.json", WithBudgetAndCapture.Replace(from, to, StringComparison.Ordinal)));

        Assert.Contains("full.json", failure.Message, StringComparison.Ordinal);
    }
}
