using System.CommandLine;
using System.Text.Json;
using Rig.Cli.Memory;
using Rig.Core.Memory;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;

namespace Rig.Cli.Tests.Memory;

/// <summary><c>rig memory</c> end to end over a fake probe and a temp <c>rig.db</c>: output and exit codes.</summary>
public sealed class MemoryCommandTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly StringWriter _out = new();
    private readonly FakeMemoryProbe _probe = new();
    private Func<MemoryRules> _rules = MemoryRules.Default;

    public void Dispose()
    {
        _out.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task A_clean_report_lists_families_and_exits_zero()
    {
        _probe.Add(10, 1, "/Users/me/.local/share/claude/versions/2.1.332", 500).Add(11, 10, "/bin/zsh", 5).Add(50, 1, "/usr/bin/lone", 1);

        Assert.Equal(0, await Run("memory", "report", "--instances"));

        var text = _out.ToString();
        Assert.Contains("macOS 27.2.1 (26B131): pressure normal", text, StringComparison.Ordinal);
        Assert.Contains("505 MB  Claude Code  (1 instance, 2 processes)", text, StringComparison.Ordinal);
        Assert.Contains("pid 10: zsh 5 MB", text, StringComparison.Ordinal);
        Assert.Contains("pid 50\n", text, StringComparison.Ordinal);
        Assert.EndsWith("No findings.\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Findings_exit_one_and_the_json_carries_them()
    {
        _probe.Add(30, 1, "/opt/homebrew/bin/node", 90, "/x/@inkeep/open-knowledge/dist/cli.mjs mcp");

        Assert.Equal(1, await Run("memory", "report", "--json"));

        using var json = JsonDocument.Parse(_out.ToString());
        Assert.Equal("orphans", json.RootElement.GetProperty("findings")[0].GetProperty("kind").GetString());
        Assert.Equal("normal", json.RootElement.GetProperty("system").GetProperty("pressure").GetString());
        Assert.Equal("OpenKnowledge MCP", json.RootElement.GetProperty("families")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Record_stores_a_sample_that_history_shows()
    {
        _probe.Add(10, 1, "/Users/me/.local/share/claude/versions/2.1.332", 500);

        Assert.Equal(0, await Run("memory", "record"));
        Assert.StartsWith("recorded: pressure normal, 500 MB measured across 1 process", _out.ToString(), StringComparison.Ordinal);
        _out.GetStringBuilder().Clear();

        Assert.Equal(0, await Run("memory", "history"));
        Assert.Contains("1 sample, pressured 0", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("Claude Code 500 MB", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Families_past_top_fold_into_one_line_and_many_children_into_a_count()
    {
        _probe.Unreadable = 3;
        _probe.Add(10, 1, "/Users/me/.local/share/claude/versions/2.1.332", 500);
        foreach (var child in Enumerable.Range(0, 6))
        {
            _probe.Add(20 + child, 10, $"/usr/bin/tool{child}", 10);
        }

        _probe.Add(40, 1, "/usr/bin/other-a", 7).Add(41, 1, "/usr/bin/other-b", 3);

        Assert.Equal(0, await Run("memory", "report", "--top", "1", "--instances"));

        var text = _out.ToString();
        Assert.Contains("(3 unreadable, not counted)", text, StringComparison.Ordinal);
        Assert.Contains(", +2 more", text, StringComparison.Ordinal);
        Assert.Contains("10 MB  2 other families", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_process_tree_the_report_says_so_and_history_has_json()
    {
        _probe.HasParents = false;
        _probe.Add(10, 0, "node", 50);

        Assert.Equal(0, await Run("memory", "report"));
        Assert.Contains("no process tree on this platform", _out.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Run("memory", "record"));
        _out.GetStringBuilder().Clear();

        Assert.Equal(0, await Run("memory", "history", "--json", "--top", "1"));
        using var json = JsonDocument.Parse(_out.ToString());
        var day = Assert.Single(json.RootElement.EnumerateArray().ToList());
        Assert.Equal(1, day.GetProperty("samples").GetInt32());
        Assert.Equal("node", day.GetProperty("families")[0].GetProperty("family").GetString());
    }

    [Fact]
    public async Task A_group_named_alone_is_the_parsers_missing_subcommand_error()
    {
        Assert.Equal(2, await Run("memory"));
    }

    [Fact]
    public async Task An_empty_history_says_how_to_start_one()
    {
        Assert.Equal(0, await Run("memory", "history"));

        Assert.StartsWith("No samples recorded yet", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_rules_and_arguments_exit_two()
    {
        Assert.Equal(2, await Run("memory", "history", "--days", "0"));
        Assert.Equal(2, await Run("memory", "history", "--days", "2147483647"));

        _rules = () => MemoryRules.Parse("memory.json", "null");
        Assert.Equal(2, await Run("memory", "report"));
        Assert.Contains("rig memory: memory.json", _out.ToString(), StringComparison.Ordinal);
    }

    private Task<int> Run(params string[] args) =>
        new MemoryCommand(new MemoryHost(_probe, () => _rules(), new MemorySampleStore(Path.Join(_temp.Path, "rig.db"))), _out, _out)
            .Build()
            .Parse(args)
            .InvokeAsync(new InvocationConfiguration { Output = _out, Error = _out }, TestContext.Current.CancellationToken);
}
