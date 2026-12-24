namespace Rig.Core.Devenv;

/// <summary>
/// The build gate's pre-tool-call hook. <c>build-gate.mjs</c> (embedded here) is copied to <c>~/.claude/hooks/</c> and
/// wired under <c>hooks.PreToolUse</c> for the shell tool. Before every shell command it asks the rig web host whether
/// the command is a build and, if it is, waits for a free build slot (<see cref="Memory.BuildGate"/>); after ten minutes
/// it blocks the command with the reason. A missing or older host lets every command through.
/// </summary>
public static class BuildGateHook
{
    /// <summary>
    /// The hook's timeout in seconds: the script waits up to 600 s for a slot, so the harness must not kill it first.
    /// </summary>
    public const int TimeoutSeconds = 660;

    /// <summary>The hook script, wired for Claude Code's <c>Bash</c> tool.</summary>
    public static readonly ClaudeHookScript Hook = new("build-gate.mjs", "Rig.Core.Devenv.build-gate.mjs", "PreToolUse", "Bash", TimeoutSeconds, OwnsPath: true);

    /// <summary>The hook command line, pointing the script at the web host on <paramref name="port"/>.</summary>
    public static string Command(string hookPath, int port) =>
        ClaudeHookScript.Command(hookPath, port.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
