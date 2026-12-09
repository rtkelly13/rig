#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Text.Json;

namespace Rig.Cli.Tests;

public sealed class CommandSurfaceTests
{
    private static Command Runs(string name, string description)
    {
        var command = new Command(name, description);
        command.SetAction(_ => 0);
        return command;
    }

    private static RootCommand Clean()
    {
        var leaf = Runs("list", "List things.");
        leaf.Options.Add(new Option<bool>("--json", "-j") { Description = "Print JSON." });
        return new RootCommand("root") { new Command("group", "A group.") { leaf }, Runs("solo", "Alone.") };
    }

    [Fact]
    public void Read_walks_the_tree_depth_first_with_paths_and_options()
    {
        var commands = CommandSurface.Read(Clean());

        Assert.Equal(["", "group", "group list", "solo"], commands.Select(c => c.Path));
        Assert.Contains(commands[0].Options, option => option is { Name: "--help", BuiltIn: true });
        Assert.False(commands[1].Runs);
        var option = Assert.Single(commands[2].Options);
        Assert.Equal(("--json", "-j", "Print JSON."), (option.Name, Assert.Single(option.Aliases), option.Description));
    }

    [Fact]
    public void A_clean_tree_has_no_findings() => Assert.Empty(CommandSurface.Check(CommandSurface.Read(Clean())));

    [Fact]
    public void Check_names_each_broken_rule()
    {
        var bad = Runs("Bad_Name", string.Empty);
        bad.Options.Add(new Option<bool>("--NoDescription"));
        bad.Options.Add(new Option<bool>("--hidden") { Hidden = true });
        bad.Aliases.Add("solo");
        var root = new RootCommand("root") { bad, Runs("solo", "Alone."), new Command("empty", "Nothing here.") };

        var rules = CommandSurface.Check(CommandSurface.Read(root)).Select(f => (f.Path, f.Rule)).ToArray();

        Assert.Equal(
            [
                ("Bad_Name", "command-description"),
                ("Bad_Name", "command-name"),
                ("Bad_Name", "option-description"),
                ("Bad_Name", "option-description"),
                ("Bad_Name", "option-name"),
                ("solo", "name-collision"),
                ("empty", "dead-end"),
            ],
            rules);
    }

    [Fact]
    public void Options_the_root_declares_are_checked()
    {
        var root = new RootCommand("root") { Runs("solo", "Alone.") };
        root.Options.Add(new Option<bool>("--Loud"));

        Assert.Equal(["option-description", "option-name"], CommandSurface.Check(CommandSurface.Read(root)).Select(f => f.Rule));
    }

    [Fact]
    public void Json_and_tree_render_every_command()
    {
        var commands = CommandSurface.Read(Clean());

        using var json = JsonDocument.Parse(CommandSurface.ToJson(commands));
        Assert.Equal("group list", json.RootElement[2].GetProperty("path").GetString());
        Assert.Equal(
            ["  group (group)  A group.", "    list  List things.", "        --json, -j  Print JSON.", "  solo  Alone."],
            CommandSurface.ToTree(commands).Where(line => !line.StartsWith("rig", StringComparison.Ordinal) && !line.StartsWith("    --", StringComparison.Ordinal)));
    }
}
