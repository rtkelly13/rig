using Rig.Core.Memory;
using Rig.Core.Tests.Fakes;

namespace Rig.Core.Tests.Memory;

/// <summary><see cref="MemoryAttribution"/> over process trees built by hand: who owns what, instances, children and findings.</summary>
public sealed class MemoryAttributionTests
{
    private const long Megabyte = 1024 * 1024;
    private const string Claude = "/Users/me/.local/share/claude/versions/2.1.332";
    private const string Orca = "/Applications/Orca.app/Contents/MacOS/Orca";
    private const string Chrome = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
    private const string Renderer =
        "/Applications/Google Chrome.app/Contents/Frameworks/Google Chrome Framework.framework/Versions/157.0.8103.79/Helpers/"
        + "Google Chrome Helper (Renderer).app/Contents/MacOS/Google Chrome Helper (Renderer)";

    private static readonly MemoryRules Rules = MemoryRules.Default();

    [Fact]
    public void An_agent_session_under_a_terminal_app_is_its_own_family_and_the_shell_beside_it_is_the_apps()
    {
        var probe = new FakeMemoryProbe()
            .Add(100, 1, Orca, 400)
            .Add(101, 100, "/bin/zsh", 10)
            .Add(102, 101, Claude, 500)
            .Add(103, 102, "/opt/homebrew/bin/node", 80, "/Users/me/.npm/_npx/abc/node_modules/.bin/ok mcp");

        var report = MemoryAttribution.Attribute(probe.Read(), Rules);

        var claude = Family(report, "Claude Code");
        Assert.Equal(FamilySource.Rule, claude.Source);
        Assert.Equal(580 * Megabyte, claude.FootprintBytes);
        var session = Assert.Single(claude.Instances);
        Assert.Equal(102, session.Pid);
        Assert.Equal([new ChildUsage("OpenKnowledge MCP", true, 1, 80 * Megabyte)], session.Children);

        var orca = Family(report, "Orca");
        Assert.Equal(FamilySource.App, orca.Source);
        Assert.Equal(2, orca.Processes);
        Assert.Equal([new ChildUsage("zsh", false, 1, 10 * Megabyte)], Assert.Single(orca.Instances).Children);
        Assert.Equal(990 * Megabyte, report.MeasuredBytes);
    }

    [Fact]
    public void Browser_helpers_roll_up_to_the_browser_even_when_it_runs_from_a_code_signing_clone()
    {
        const string clone = "/private/var/folders/x/X/com.google.Chrome.code_sign_clone/code_sign_clone.A/Google Chrome.app.bundle/Contents/MacOS/Google Chrome";
        var probe = new FakeMemoryProbe()
            .Add(200, 1, clone, 500)
            .Add(201, 200, Renderer, 300)
            .Add(202, 200, Renderer, 200)
            .Add(203, 1, Renderer.Replace("Google Chrome Helper (Renderer)", "chrome_crashpad_handler", StringComparison.Ordinal), 2);

        var report = MemoryAttribution.Attribute(probe.Read(), Rules);

        var chrome = Family(report, "Chrome");
        Assert.Equal(4, chrome.Processes);
        Assert.Equal([(200, 3), (203, 1)], chrome.Instances.Select(instance => (instance.Pid, instance.Processes)));
        Assert.DoesNotContain(report.Findings, finding => finding.Kind == FindingKind.Builds);
    }

    [Fact]
    public void An_mcp_server_whose_session_is_gone_is_an_orphan_and_a_finding()
    {
        var probe = new FakeMemoryProbe().Add(300, 1, "/opt/homebrew/bin/node", 90, "/x/node_modules/@inkeep/open-knowledge/dist/cli.mjs mcp");

        var report = MemoryAttribution.Attribute(probe.Read(), Rules);

        Assert.Equal(FamilySource.Orphan, Family(report, "OpenKnowledge MCP").Source);
        var finding = Assert.Single(report.Findings);
        Assert.Equal((FindingKind.Orphans, "OpenKnowledge MCP", 90 * Megabyte), (finding.Kind, finding.Family, finding.Bytes));
    }

    [Fact]
    public void A_parent_cycle_ends_the_walk_instead_of_looping()
    {
        var probe = new FakeMemoryProbe().Add(400, 401, "/usr/bin/a", 1).Add(401, 400, "/usr/bin/b", 1);

        var report = MemoryAttribution.Attribute(probe.Read(), Rules);

        Assert.Equal(2, report.Processes);
        Assert.Equal(2, report.Families.Sum(family => family.Processes));
    }

    [Fact]
    public void Without_parents_every_process_is_its_own_instance()
    {
        var probe = new FakeMemoryProbe { HasParents = false }.Add(500, 0, Chrome, 100).Add(501, 0, Renderer, 50);

        var chrome = Family(MemoryAttribution.Attribute(probe.Read(), Rules), "Chrome");

        Assert.Equal(2, chrome.Instances.Count);
    }

    [Fact]
    public void Without_parents_a_child_rule_is_its_named_family_not_an_orphan()
    {
        var probe = new FakeMemoryProbe { HasParents = false }.Add(600, 0, "/usr/local/bin/obsidian-mcp", 40);

        var report = MemoryAttribution.Attribute(probe.Read(), Rules);

        Assert.Equal(FamilySource.Rule, Family(report, "Obsidian MCP").Source);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Pressure_swap_repeated_children_and_builds_are_findings()
    {
        var probe = new FakeMemoryProbe
        {
            System = new SystemMemory(8L << 30, 64 * Megabyte, 3L << 30, 6L << 30, 8L << 30, PressureLevel.Warning, "macOS 27.2.1"),
        };
        foreach (var (pid, version) in new[] { (10, "2.1.330"), (20, "2.1.332"), (30, "2.1.332") })
        {
            probe.Add(pid, 1, $"/Users/me/.local/share/claude/versions/{version}", 500)
                .Add(pid + 1, pid, "/opt/homebrew/bin/node", 100, "/x/node_modules/@inkeep/open-knowledge/dist/cli.mjs mcp");
        }

        var report = MemoryAttribution.Attribute(probe.Read(), Rules);

        Assert.Equal(
            [FindingKind.Pressure, FindingKind.Swap, FindingKind.RepeatedChild, FindingKind.Builds],
            report.Findings.Select(finding => finding.Kind));
        var repeated = report.Findings[2];
        Assert.Equal(300 * Megabyte, repeated.Bytes);
        Assert.Equal("OpenKnowledge MCP runs separately under 3 of 3 Claude Code instances, 300 MB together", repeated.Message);
        Assert.StartsWith("Claude Code runs 2 builds", report.Findings[3].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/Users/me/.local/share/claude/versions/2.1.332", "2.1.332")]
    [InlineData(Renderer, "Google Chrome")]
    [InlineData("/private/var/folders/x/Google Chrome.app.bundle/Contents/MacOS/Google Chrome", "Google Chrome")]
    [InlineData("/usr/local/bin/tool", "/usr/local/bin/tool")]
    public void A_build_is_the_app_bundle_else_the_version_else_the_path(string path, string build) =>
        Assert.Equal(build, MemoryAttribution.Build(path));

    [Theory]
    [InlineData(812L * 1024 * 1024, "812 MB")]
    [InlineData(3L * 1024 * 1024 * 1024 + 400L * 1024 * 1024, "3.4 GB")]
    public void Sizes_use_the_largest_unit_above_one(long bytes, string text) => Assert.Equal(text, MemoryAttribution.Size(bytes));

    private static FamilyUsage Family(MemoryReport report, string name) => Assert.Single(report.Families, family => family.Name == name);
}
