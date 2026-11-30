using System.Text;
using System.Text.Json.Nodes;
using Rig.Core.Devenv;

namespace Rig.Core.Tests.Devenv;

/// <summary><see cref="BuildGateHarnesses"/>: the build gate wired into Codex, Antigravity and OpenCode beside what is already there.</summary>
public sealed class BuildGateHarnessesTests
{
    private const string Command = "node \"/home/me/.gemini/hooks/build-gate.mjs\" 8090";

    [Fact]
    public void Agy_gets_a_named_entry_once_and_other_entries_are_kept()
    {
        var hooks = new JsonObject { ["orca-status"] = new JsonObject { ["Stop"] = new JsonArray() } };

        Assert.Equal([$"+ rig-build-gate.PreToolUse: {Command}"], BuildGateHarnesses.MergeAgy(hooks, Command));
        Assert.Empty(BuildGateHarnesses.MergeAgy(hooks, Command));

        Assert.True(hooks.ContainsKey("orca-status"));
        var group = hooks[BuildGateHarnesses.AgyName]!["PreToolUse"]![0]!;
        Assert.Equal(("run_command", Command, 660), ((string?)group["matcher"], (string?)group["hooks"]![0]!["command"], (int?)group["hooks"]![0]!["timeout"]));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("\"\"", true)]
    [InlineData("\"*\"", true)]
    [InlineData("\"Bash\"", true)]
    [InlineData("\"Edit|Bash\"", true)]
    [InlineData("\"Ba.*\"", true)]
    [InlineData("\"Read\"", false)]
    [InlineData("\"Bash2\"", false)]
    [InlineData("\"[\"", false)]
    [InlineData("3", false)]
    public void Only_a_group_whose_matcher_covers_bash_counts_as_the_gate(string? matcher, bool wired)
    {
        var group = new JsonObject { ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = Command }) };
        if (matcher is not null)
        {
            group["matcher"] = JsonNode.Parse(matcher);
        }

        var settings = new JsonObject { ["hooks"] = new JsonObject { ["PreToolUse"] = new JsonArray(group) } };

        Assert.Equal(wired, BuildGateHook.Hook.HasHook(settings["hooks"]!["PreToolUse"]!.AsArray()));
        Assert.Equal(wired ? [] : [$"+ hooks.PreToolUse: {Command}"], BuildGateHook.Hook.Merge(settings, Command));
        Assert.NotEqual(HookScriptState.NotWired, BuildGateHook.Hook.State(settings, "/nowhere/build-gate.mjs"));
    }

    [Fact]
    public void A_gate_registered_at_another_path_is_checked_there_and_pointed_back_at_rigs_copy()
    {
        using var dir = new TempDir();
        var custom = Path.Join(dir.Path, "custom", "build-gate.mjs");
        var managed = Path.Join(dir.Path, "hooks", "build-gate.mjs");
        BuildGateHook.Hook.InstallScript(managed);
        Directory.CreateDirectory(Path.GetDirectoryName(custom)!);
        File.WriteAllText(custom, "// an older copy\n");
        var settings = new JsonObject();
        _ = BuildGateHook.Hook.Merge(settings, BuildGateHook.Command(custom, 8090));

        Assert.Equal(HookScriptState.ScriptOutdated, BuildGateHook.Hook.State(settings, managed));
        Assert.Equal([$"~ hooks.PreToolUse: {BuildGateHook.Command(managed, 8090)}"], BuildGateHook.Hook.Merge(settings, BuildGateHook.Command(managed, 8090)));
        Assert.Single(settings["hooks"]!["PreToolUse"]!.AsArray());
        Assert.Equal(HookScriptState.Current, BuildGateHook.Hook.State(settings, managed));
        Assert.Empty(BuildGateHook.Hook.Merge(settings, BuildGateHook.Command(managed, 8090)));
    }

    [Fact]
    public void Agy_entry_that_drifted_is_put_back()
    {
        var hooks = new JsonObject { [BuildGateHarnesses.AgyName] = new JsonObject { ["PreToolUse"] = new JsonArray() } };

        Assert.Equal([$"~ rig-build-gate.PreToolUse: {Command}"], BuildGateHarnesses.MergeAgy(hooks, Command));
    }

    [Fact]
    public void Agy_state_needs_the_entry_and_a_current_script()
    {
        using var dir = new TempDir();
        var script = Path.Join(dir.Path, "build-gate.mjs");
        var hooks = new JsonObject();

        Assert.Equal(HookScriptState.NotWired, BuildGateHarnesses.AgyState(hooks, script));
        _ = BuildGateHarnesses.MergeAgy(hooks, ClaudeHookScript.Command(script));
        Assert.Equal(HookScriptState.ScriptMissing, BuildGateHarnesses.AgyState(hooks, script));
        BuildGateHook.Hook.InstallScript(script);
        Assert.Equal(HookScriptState.Current, BuildGateHarnesses.AgyState(hooks, script));
    }

    [Fact]
    public void Opencode_keeps_the_script_out_of_the_plugins_folder_the_plugin_imports_from()
    {
        var files = BuildGateHarnesses.OpencodeFiles("/home/me");

        Assert.Equal(
            [Path.Join("/home/me", ".config", "opencode", "build-gate.mjs"), Path.Join("/home/me", ".config", "opencode", "plugins", "rig-build-gate.js")],
            files.Select(file => file.Path));
        Assert.Contains("from \"../build-gate.mjs\"", Encoding.UTF8.GetString(files[1].Source.Bytes), StringComparison.Ordinal);
    }
}
