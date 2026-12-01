using System.Text.Json.Nodes;

namespace Rig.Core.Devenv;

/// <summary>
/// The session-ledger <c>SessionEnd</c> hook for Claude Code. <c>session-ledger.mjs</c> (embedded here) is copied to
/// <c>~/.claude/hooks/</c> and wired into <c>~/.claude/settings.json</c> under <c>hooks.SessionEnd</c>. On every
/// session end it writes <c>~/.claude/session-ends/&lt;session_id&gt;.json</c> (or <c>$CLAUDE_SESSION_LEDGER_DIR</c>)
/// with the reason the session ended.
/// </summary>
/// <remarks>
/// The workspace repo's devenv installs the same script to the same path and recognises an existing install by the
/// same rule: any <c>SessionEnd</c> hook whose script file is named <c>session-ledger.mjs</c>. Either installer can
/// run first and neither adds a second entry. The bundled script is kept byte-identical to the workspace copy.
/// </remarks>
public static class SessionLedger
{
    /// <summary>The script's file name, which is also how an existing install is recognised.</summary>
    public const string Marker = "session-ledger.mjs";

    /// <summary>
    /// The hook's timeout in seconds. SessionEnd hooks share a 1.5 s budget unless a hook asks for more; a cold Node
    /// start on Windows can take most of that.
    /// </summary>
    public const int TimeoutSeconds = 5;

    /// <summary>The hook script.</summary>
    public static readonly ClaudeHookScript Hook = new(Marker, "Rig.Core.Devenv.session-ledger.mjs", "SessionEnd", null, TimeoutSeconds);

    /// <summary>The bundled script, with LF line endings.</summary>
    public static ReadOnlySpan<byte> Script => Hook.Script;

    /// <summary>Where the hook script is installed under <paramref name="home"/>.</summary>
    public static string HookPath(string home) => Hook.HookPath(home);

    /// <summary>The hook command line: forward slashes, so Git Bash and PowerShell agree.</summary>
    public static string Command(string hookPath) => ClaudeHookScript.Command(hookPath);

    /// <summary>Whether the script at <paramref name="hookPath"/> matches the bundled one, line endings aside.</summary>
    public static bool ScriptCurrent(string hookPath) => Hook.ScriptCurrent(hookPath);

    /// <summary>Copies the bundled script to <paramref name="hookPath"/>.</summary>
    public static void InstallScript(string hookPath) => Hook.InstallScript(hookPath);

    /// <summary>Whether <paramref name="command"/> executes the ledger script, from any folder.</summary>
    public static bool RunsLedger(string command) => Hook.Runs(command);

    /// <summary>Adds the ledger hook to <paramref name="settings"/> unless one is already wired, and returns the change lines.</summary>
    public static IReadOnlyList<string> Merge(JsonObject settings, string command) => Hook.Merge(settings, command);

    /// <summary>Whether the hook is wired into <paramref name="settings"/> and the script at <paramref name="hookPath"/> is current.</summary>
    public static HookScriptState State(JsonObject settings, string hookPath) => Hook.State(settings, hookPath);

    /// <summary>Whether any hook group in <paramref name="groups"/> already runs the session ledger.</summary>
    public static bool HasHook(JsonArray groups) => Hook.HasHook(groups);
}
