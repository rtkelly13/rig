using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Rig.Core.Policy;

namespace Rig.Core.Devenv;

/// <summary>Whether a hook script is wired into Claude Code's settings and the installed copy is current.</summary>
public enum HookScriptState
{
    /// <summary>Wired, and the installed script matches the bundled one.</summary>
    Current = 0,

    /// <summary>No hook of the event runs the script.</summary>
    NotWired = 1,

    /// <summary>Wired, but the script is not installed.</summary>
    ScriptMissing = 2,

    /// <summary>Wired, but the installed script differs from the bundled one.</summary>
    ScriptOutdated = 3,
}

/// <summary>
/// A Node hook script bundled in Rig.Core, copied to <c>~/.claude/hooks/</c> and wired into <c>~/.claude/settings.json</c>
/// under one hook event. An existing install is recognised by the script's file name, from any folder.
/// </summary>
/// <remarks>
/// A script rig alone installs (<paramref name="OwnsPath"/>) is checked where the registered command runs it, and setup
/// points a command that runs a copy elsewhere back at rig's. Another script, which other tools may also install, is
/// left where it was registered and checked at rig's own path.
/// </remarks>
/// <param name="Marker">The script's file name, which is also how an existing install is recognised.</param>
/// <param name="Resource">The script's manifest resource name in Rig.Core.</param>
/// <param name="Event">The hook event, e.g. <c>SessionEnd</c>.</param>
/// <param name="Matcher">The tool matcher for tool events, e.g. <c>Bash</c>; null for none.</param>
/// <param name="TimeoutSeconds">The hook's timeout.</param>
/// <param name="OwnsPath">Whether only rig installs the script, so a registered copy elsewhere is replaced by rig's.</param>
public sealed class ClaudeHookScript(string Marker, string Resource, string Event, string? Matcher, int TimeoutSeconds, bool OwnsPath = false)
{
    private static readonly HashSet<string> NodeExecutables = new(["node", "node.exe"], StringComparer.Ordinal);

    private readonly BundledScript _bundled = new(Resource);

    /// <summary>The script's file name, which is also how an existing install is recognised.</summary>
    public string Marker { get; } = Marker;

    /// <summary>The hook event the script is wired under.</summary>
    public string Event { get; } = Event;

    /// <summary>The hook's timeout in seconds.</summary>
    public int TimeoutSeconds { get; } = TimeoutSeconds;

    /// <summary>The bundled script, with LF line endings.</summary>
    public ReadOnlySpan<byte> Script => _bundled.Bytes;

    /// <summary>The bundled script itself, to install somewhere other than Claude Code's hooks folder.</summary>
    public BundledScript Bundled => _bundled;

    /// <summary>Where the hook script is installed under <paramref name="home"/>.</summary>
    public string HookPath(string home) => Path.Join(home, ".claude", "hooks", Marker);

    /// <summary>The hook command line: forward slashes, so Git Bash and PowerShell agree, then any <paramref name="arguments"/>.</summary>
    public static string Command(string hookPath, params string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(hookPath);
        ArgumentNullException.ThrowIfNull(arguments);
        return string.Join(' ', [$"node \"{hookPath.Replace('\\', '/')}\"", .. arguments]);
    }

    /// <summary>Whether the script at <paramref name="hookPath"/> matches the bundled one, line endings aside.</summary>
    public bool ScriptCurrent(string hookPath) => _bundled.Current(hookPath);

    /// <summary>Copies the bundled script to <paramref name="hookPath"/>; throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot.</summary>
    public void InstallScript(string hookPath) => _bundled.Install(hookPath);

    /// <summary>
    /// Whether <paramref name="command"/> executes this script, from any folder: <c>node [flags] &lt;path&gt; [args]</c> or
    /// the script path alone, quoted or not, with Windows or POSIX separators. A command that only passes the file name
    /// as an argument (<c>echo session-ledger.mjs</c>) does not count.
    /// </summary>
    public bool Runs(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return ScriptOf(command) is { } script && BaseName(script) == Marker;
    }

    // The script a hook command executes, with forward slashes: the first non-flag argument after node, else the command
    // itself; null when the command does not split.
    private static string? ScriptOf(string command)
    {
        IReadOnlyList<string> tokens;
        try
        {
            tokens = Shlex.Split(command.Replace('\\', '/'));
        }
        catch (FormatException)
        {
            return null;
        }

        if (tokens.Count == 0)
        {
            return null;
        }

        return NodeExecutables.Contains(BaseName(tokens[0]).ToLowerInvariant())
            ? tokens.Skip(1).FirstOrDefault(t => !t.StartsWith('-', StringComparison.Ordinal)) ?? string.Empty
            : tokens[0];
    }

    /// <summary>
    /// Adds the hook to <paramref name="settings"/> in place unless one is already wired, and returns the change lines. A
    /// <c>hooks</c> value that isn't an object, or an event value that isn't a list, is the user's own shape: it is left
    /// alone rather than overwritten. For a script rig owns, a wired command that runs a copy somewhere else is replaced by
    /// <paramref name="command"/>.
    /// </summary>
    public IReadOnlyList<string> Merge(JsonObject settings, string command)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var hooks = settings.ContainsKey("hooks") ? settings["hooks"] as JsonObject : [];
        var groups = hooks is null ? null : hooks.ContainsKey(Event) ? hooks[Event] as JsonArray : [];
        if (hooks is null || groups is null)
        {
            return [];
        }

        var wired = Wired(groups, Matcher).ToList();
        if (wired.Count > 0)
        {
            if (!OwnsPath || wired.Any(hook => ScriptOf(Text(hook["command"])!) == ScriptOf(command)))
            {
                return [];
            }

            wired[0]["command"] = command;
            return [$"~ hooks.{Event}: {command}"];
        }

        hooks[Event] ??= groups;
        settings["hooks"] ??= hooks;
        var group = new JsonObject();
        if (Matcher is not null)
        {
            group["matcher"] = Matcher;
        }

        group["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = command, ["timeout"] = TimeoutSeconds });
        groups.Add(group);
        return [$"+ hooks.{Event}: {command}"];
    }

    /// <summary>
    /// Whether the hook is wired into <paramref name="settings"/> and its script is current: the script the registered
    /// command runs for a script rig owns, otherwise the one at <paramref name="hookPath"/>.
    /// </summary>
    public HookScriptState State(JsonObject settings, string hookPath)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var groups = settings["hooks"] is JsonObject hooks && hooks[Event] is JsonArray found ? found : null;
        var wired = groups is null ? null : Wired(groups, Matcher).FirstOrDefault();
        if (wired is null)
        {
            return HookScriptState.NotWired;
        }

        var script = OwnsPath ? ScriptOf(Text(wired["command"])!)! : hookPath;
        return !File.Exists(script) ? HookScriptState.ScriptMissing
            : !ScriptCurrent(script) ? HookScriptState.ScriptOutdated
            : HookScriptState.Current;
    }

    /// <summary>Whether a hook group in <paramref name="groups"/> whose matcher covers this script's tool already runs it.</summary>
    public bool HasHook(JsonArray groups) => HasHook(groups, Matcher);

    /// <summary>
    /// Whether a hook group in <paramref name="groups"/> whose matcher covers <paramref name="tool"/> runs this script. A
    /// group covers a tool when it has no matcher, an empty one or <c>*</c>, or a matcher pattern the tool name matches in
    /// full, as Claude Code reads it; a null <paramref name="tool"/> is an event without tools, which every group covers.
    /// </summary>
    public bool HasHook(JsonArray groups, string? tool)
    {
        ArgumentNullException.ThrowIfNull(groups);
        return Wired(groups, tool).Any();
    }

    // The hooks, in groups covering tool, whose command runs this script.
    private IEnumerable<JsonObject> Wired(JsonArray groups, string? tool) => groups
        .OfType<JsonObject>()
        .Where(group => Covers(group["matcher"], tool))
        .Select(group => group["hooks"])
        .OfType<JsonArray>()
        .SelectMany(hooks => hooks.OfType<JsonObject>())
        .Where(hook => Text(hook["command"]) is { } command && Runs(command));

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static bool Covers(JsonNode? matcher, string? tool)
    {
        if (tool is null || matcher is null)
        {
            return true;
        }

        if (matcher is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
        {
            return false;
        }

        var pattern = value.GetValue<string>();
        if (pattern.Length == 0 || pattern == "*" || pattern == tool)
        {
            return true;
        }

        try
        {
            return Regex.IsMatch(tool, $"^(?:{pattern})$", RegexOptions.None, TimeSpan.FromMilliseconds(100));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string BaseName(string path) => path[(path.LastIndexOf('/', StringComparison.Ordinal) + 1)..];
}

/// <summary>How <c>devenv doctor</c> and <c>devenv claude --check</c> word a <see cref="HookScriptState"/>.</summary>
public static class HookScriptStates
{
    /// <summary>How <c>devenv doctor</c> and <c>devenv claude --check</c> describe <paramref name="state"/>.</summary>
    public static string Describe(this HookScriptState state) => state switch
    {
        HookScriptState.Current => "installed",
        HookScriptState.NotWired => "not wired in settings.json",
        HookScriptState.ScriptMissing => "script missing",
        _ => "script out of date",
    };
}
