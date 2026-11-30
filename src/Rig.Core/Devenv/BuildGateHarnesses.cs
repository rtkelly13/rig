using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rig.Core.Devenv;

/// <summary>A file the build gate installs for a harness: where it goes and the bundled script it holds.</summary>
/// <param name="Path">Where the file is installed.</param>
/// <param name="Source">The bundled script it is a copy of.</param>
public sealed record GateFile(string Path, BundledScript Source);

/// <summary>
/// The build gate wired into the agent harnesses other than Claude Code (<see cref="BuildGateHook"/>), each through its
/// own pre-tool-call mechanism and all through the one script and the rig web host's queue:
///
/// | harness | config | mechanism |
/// |---|---|---|
/// | Codex | <c>~/.codex/hooks.json</c> | a <c>PreToolUse</c> command hook on <c>Bash</c>, the same shape as Claude Code's |
/// | Antigravity (agy) | <c>~/.gemini/config/hooks.json</c> | a named hook, <c>PreToolUse</c> on <c>run_command</c> |
/// | OpenCode | <c>~/.config/opencode/plugins/</c> | a plugin whose <c>execute.before</c> imports the script |
/// </summary>
public static class BuildGateHarnesses
{
    /// <summary>The name of rig's entry in Antigravity's hooks file.</summary>
    public const string AgyName = "rig-build-gate";

    /// <summary>The OpenCode plugin, which imports <c>../build-gate.mjs</c>.</summary>
    public static readonly BundledScript OpencodePlugin = new("Rig.Core.Devenv.build-gate-opencode.js");

    /// <summary>Codex's hooks file under <paramref name="home"/>.</summary>
    public static string CodexHooksPath(string home) => Path.Join(home, ".codex", "hooks.json");

    /// <summary>Where the gate script is installed for Codex.</summary>
    public static string CodexScriptPath(string home) => Path.Join(home, ".codex", "hooks", BuildGateHook.Hook.Marker);

    /// <summary>Antigravity's global hooks file under <paramref name="home"/>.</summary>
    public static string AgyHooksPath(string home) => Path.Join(home, ".gemini", "config", "hooks.json");

    /// <summary>Where the gate script is installed for Antigravity.</summary>
    public static string AgyScriptPath(string home) => Path.Join(home, ".gemini", "hooks", BuildGateHook.Hook.Marker);

    /// <summary>
    /// The files OpenCode needs: the script beside the plugins folder, so OpenCode does not load it as a plugin, and the
    /// plugin that imports it.
    /// </summary>
    public static IReadOnlyList<GateFile> OpencodeFiles(string home)
    {
        var folder = Path.Join(home, ".config", "opencode");
        return
        [
            new(Path.Join(folder, BuildGateHook.Hook.Marker), BuildGateHook.Hook.Bundled),
            new(Path.Join(folder, "plugins", "rig-build-gate.js"), OpencodePlugin),
        ];
    }

    /// <summary>
    /// Adds the gate to Codex's <paramref name="hooks"/> in place unless one is wired, and returns the change lines. The
    /// group goes last, because Codex keys its trust records by group position and an insert would move Orca's.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// <c>$.hooks</c> is present but not an object, or <c>$.hooks.PreToolUse</c> is present but not a list: nothing could
    /// be wired, so the file is left alone and the error names the path, what was expected and what was found.
    /// </exception>
    public static IReadOnlyList<string> MergeCodex(JsonObject hooks, string command)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        var problem = Unexpected(hooks, "hooks", JsonValueKind.Object, "$.hooks")
            ?? (hooks["hooks"] is JsonObject events ? Unexpected(events, BuildGateHook.Hook.Event, JsonValueKind.Array, $"$.hooks.{BuildGateHook.Hook.Event}") : null);
        return problem is null ? BuildGateHook.Hook.Merge(hooks, command) : throw new InvalidDataException(problem);
    }

    // What is wrong with parent[key] when present but not of the expected kind; null when absent or right.
    private static string? Unexpected(JsonObject parent, string key, JsonValueKind expected, string path)
    {
        var found = !parent.TryGetPropertyValue(key, out var node) ? expected : node?.GetValueKind() ?? JsonValueKind.Null;
        return found == expected ? null : $"{path} is {Kind(found)}, expected {Kind(expected)}";
    }

    private static string Kind(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "a list",
        JsonValueKind.String => "a string",
        JsonValueKind.Number => "a number",
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        _ => "null",
    };

    /// <summary>Whether the gate is wired into Codex's <paramref name="hooks"/> and the script is current.</summary>
    public static HookScriptState CodexState(JsonObject hooks, string scriptPath) => BuildGateHook.Hook.State(hooks, scriptPath);

    /// <summary>
    /// Sets rig's named entry in Antigravity's <paramref name="hooks"/> in place, and returns the change lines: none when it
    /// already runs <paramref name="command"/>. Other entries, Orca's among them, are left alone.
    /// </summary>
    public static IReadOnlyList<string> MergeAgy(JsonObject hooks, string command)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        var desired = AgyEntry(command);
        if (JsonNode.DeepEquals(hooks[AgyName], desired))
        {
            return [];
        }

        var verb = hooks.ContainsKey(AgyName) ? "~" : "+";
        hooks[AgyName] = desired;
        return [$"{verb} {AgyName}.PreToolUse: {command}"];
    }

    /// <summary>Whether rig's entry in Antigravity's <paramref name="hooks"/> runs the gate and the script is current.</summary>
    public static HookScriptState AgyState(JsonObject hooks, string scriptPath)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        var groups = hooks[AgyName] is JsonObject entry && entry["PreToolUse"] is JsonArray found ? found : null;
        return groups is null || !BuildGateHook.Hook.HasHook(groups, AgyTool) ? HookScriptState.NotWired
            : !File.Exists(scriptPath) ? HookScriptState.ScriptMissing
            : !BuildGateHook.Hook.ScriptCurrent(scriptPath) ? HookScriptState.ScriptOutdated
            : HookScriptState.Current;
    }

    // Antigravity's shell tool, which its PreToolUse matcher names.
    private const string AgyTool = "run_command";

    private static JsonObject AgyEntry(string command) => new()
    {
        ["PreToolUse"] = new JsonArray(new JsonObject
        {
            ["matcher"] = AgyTool,
            ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = command, ["timeout"] = BuildGateHook.TimeoutSeconds }),
        }),
    };
}
