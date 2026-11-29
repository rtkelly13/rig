using System.Security;
using Rig.Core.Services;

namespace Rig.Core.Runtime;

/// <summary>
/// One thing about the runtime worth a human's attention, in the shape <c>rig estate doctor</c> reports: an identifier,
/// a severity, what it is about, what is wrong and the command that resolves it. Other runtime checks (which <c>rig</c>
/// PATH runs, say) report in this shape too, so <c>rig runtime doctor</c> can list them together.
/// </summary>
/// <param name="Id">The check's identifier, such as <c>launch-stale</c>.</param>
/// <param name="Severity">How it should be treated; anything but <see cref="RuntimeSeverity.Info"/> is an open issue.</param>
/// <param name="Subject">The file, agent or identity it is about.</param>
/// <param name="Message">What is wrong, in a sentence.</param>
/// <param name="Fix">The command that resolves it, or what the human must do.</param>
/// <param name="InstallFixes">Whether <c>rig runtime install</c> acts on it.</param>
public sealed record RuntimeFinding(string Id, RuntimeSeverity Severity, string Subject, string Message, string Fix, bool InstallFixes)
{
    /// <summary>Whether it needs fixing.</summary>
    public bool Issue => Severity != RuntimeSeverity.Info;

    /// <summary>The severity as reports spell it: <c>error</c>, <c>warn</c> or <c>info</c>.</summary>
    public string SeverityName => Severity switch
    {
        RuntimeSeverity.Error => "error",
        RuntimeSeverity.Warn => "warn",
        _ => "info",
    };
}

/// <summary>How a runtime finding should be treated, spelled as <c>rig estate doctor</c> spells its severities.</summary>
public enum RuntimeSeverity
{
    /// <summary>Not set; no finding has it.</summary>
    None = 0,

    /// <summary>Something the scheduled tasks cannot run without.</summary>
    Error = 1,

    /// <summary>Worth acting on.</summary>
    Warn = 2,

    /// <summary>Worth knowing.</summary>
    Info = 3,
}

/// <summary>What the Accessibility check found for the launch copy.</summary>
public enum AccessibilityState
{
    /// <summary>Not asked: off macOS, or the launch copy is too old to answer.</summary>
    NotChecked = 0,

    /// <summary>The launch copy has Accessibility.</summary>
    Trusted = 1,

    /// <summary>The launch copy does not have Accessibility.</summary>
    Untrusted = 2,

    /// <summary>The launchd job gave no verdict in time.</summary>
    NoAnswer = 3,
}

/// <summary>The launch folder's <c>rig</c>, the one LaunchAgents start on macOS.</summary>
/// <param name="Rig">Its path.</param>
/// <param name="Exists">Whether it is there.</param>
/// <param name="Sha">The commit it was cloned from, from its <c>installed.json</c>.</param>
/// <param name="Stable">Whether it carries the local identity's signature rather than an ad-hoc one.</param>
public sealed record LaunchCopy(string Rig, bool Exists, string? Sha, bool Stable);

/// <summary>A rig LaunchAgent installed in <c>~/Library/LaunchAgents</c>.</summary>
/// <param name="Label">Its launchd label.</param>
/// <param name="Plist">Its plist.</param>
/// <param name="Arguments">Its <c>ProgramArguments</c>.</param>
public sealed record InstalledAgent(string Label, string Plist, IReadOnlyList<string> Arguments);

/// <summary>Everything <see cref="RuntimeDoctor.Plan"/> reads, gathered by the caller through its ports.</summary>
/// <param name="Root">The runtime folder.</param>
/// <param name="Current">The current copy's commit, or null when nothing is installed.</param>
/// <param name="MacOS">Whether signing, the launch copy, agents and Accessibility apply.</param>
/// <param name="Signing">The local identity's state; null off macOS.</param>
/// <param name="Launch">The launch copy; null off macOS.</param>
/// <param name="Agents">The rig LaunchAgents installed; empty off macOS.</param>
/// <param name="Accessibility">The launch copy's Accessibility trust.</param>
/// <param name="AccessibilityDetail">What the check wrote when it gave no verdict.</param>
public sealed record RuntimeFacts(
    string Root,
    string? Current,
    bool MacOS,
    SigningState? Signing = null,
    LaunchCopy? Launch = null,
    IReadOnlyList<InstalledAgent>? Agents = null,
    AccessibilityState Accessibility = AccessibilityState.NotChecked,
    string AccessibilityDetail = "");

/// <summary>
/// Turns <see cref="RuntimeFacts"/> into findings: <c>rig runtime doctor</c> lists them, and <c>rig runtime install</c>
/// acts on the ones it fixes. Pure; reading the machine is the caller's job.
/// </summary>
public static class RuntimeDoctor
{
    /// <summary>The command that fixes what install fixes.</summary>
    public const string Install = "rig runtime install";

    /// <summary>The same, when it needs a person at the keyboard.</summary>
    public const string InstallFromTerminal = "rig runtime install, from a terminal";

    /// <summary>The finding for each open issue and note, most severe first.</summary>
    public static IReadOnlyList<RuntimeFinding> Plan(RuntimeFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Current is not { Length: > 0 } current)
        {
            return [new("runtime-missing", RuntimeSeverity.Error, facts.Root, "Nothing is installed, so the scheduled tasks have no copy to run.", Install, true)];
        }

        return facts.MacOS
            ? [.. Signing(facts.Signing), .. Launch(facts, current), .. Agents(facts), .. Accessibility(facts, current)]
            : [];
    }

    /// <summary>Whether the launch copy exists and was cloned from the current copy, so it is new enough to answer the Accessibility check.</summary>
    public static bool LaunchCurrent(RuntimeFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.Current is { Length: > 0 } current && facts.Launch is { Exists: true } launch && Matches(launch.Sha, current);
    }

    /// <summary>
    /// The plist <paramref name="xml"/> with <c>ProgramArguments[0]</c> replaced by <paramref name="program"/>, every other
    /// byte kept; null when it has no <c>ProgramArguments</c> string to replace.
    /// </summary>
    public static string? Repoint(string xml, string program)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var key = xml.IndexOf("<key>ProgramArguments</key>", StringComparison.Ordinal);
        var open = key < 0 ? -1 : xml.IndexOf("<string>", key, StringComparison.Ordinal);
        var close = open < 0 ? -1 : xml.IndexOf("</string>", open, StringComparison.Ordinal);
        return close < 0 ? null : xml[..(open + "<string>".Length)] + SecurityElement.Escape(program) + xml[close..];
    }

    /// <summary>
    /// The rig LaunchAgents under <paramref name="agentsDir"/>: the jobs tick, labelled <paramref name="jobsLabel"/>, and
    /// <c>rig tools install</c>'s services, previews left out.
    /// </summary>
    public static IReadOnlyList<InstalledAgent> InstalledAgents(string agentsDir, string jobsLabel)
    {
        if (!Directory.Exists(agentsDir))
        {
            return [];
        }

        return [.. Directory.GetFiles(agentsDir, "*.plist")
            .Select(plist => (Plist: plist, Label: Path.GetFileNameWithoutExtension(plist)))
            .Where(agent => agent.Label == jobsLabel || agent.Label.StartsWith("com.rtkelly.rig.", StringComparison.Ordinal) && !agent.Label.EndsWith(".preview", StringComparison.Ordinal))
            .Order()
            .Select(agent => new InstalledAgent(agent.Label, agent.Plist, Plist.ProgramArguments(File.ReadAllText(agent.Plist))))
            .Where(agent => agent.Arguments.Count > 0)];
    }

    /// <summary>
    /// The program <paramref name="agent"/> should start, by the rule <c>jobs install</c> and <c>tools install</c> follow
    /// (<see cref="RuntimeManager.AgentCommand"/>); null when it already starts it, or starts something that rule leaves alone.
    /// </summary>
    public static string? Target(InstalledAgent agent, string root, bool launchExists)
    {
        ArgumentNullException.ThrowIfNull(agent);
        var program = agent.Arguments[0];
        var target = RuntimeManager.AgentCommand([program], root, macOs: true, _ => launchExists)[0];
        return target == program ? null : target;
    }

    private static IEnumerable<RuntimeFinding> Signing(SigningState? state) => state switch
    {
        SigningState.Missing => [new("signing-missing", RuntimeSeverity.Warn, CodeSigning.Identity,
            "There is no local code-signing identity, so each install is signed ad hoc and macOS treats it as a new program: an Accessibility grant lasts one install.",
            InstallFromTerminal + " (it creates the identity; macOS asks for your password once)", true)],
        SigningState.Untrusted => [new("signing-untrusted", RuntimeSeverity.Warn, CodeSigning.Identity,
            "The local code-signing identity is not trusted for code signing, so codesign refuses it and installs are signed ad hoc.",
            InstallFromTerminal + " (it trusts the identity; macOS asks for your password once)", true)],
        _ => [],
    };

    private static List<RuntimeFinding> Launch(RuntimeFacts facts, string current)
    {
        if (facts.Launch is not { } launch)
        {
            return [];
        }

        if (!launch.Exists)
        {
            return [new("launch-missing", RuntimeSeverity.Error, launch.Rig, "There is no launch copy, so LaunchAgents have no fixed rig to start.", Install, true)];
        }

        var findings = new List<RuntimeFinding>();
        if (!Matches(launch.Sha, current))
        {
            var launched = launch.Sha is { Length: > 0 } sha ? sha[..Math.Min(sha.Length, RuntimeManager.ShortShaLength)] : "an unknown commit";
            findings.Add(new("launch-stale", RuntimeSeverity.Warn, launch.Rig, $"The launch copy runs {launched}, not the current copy {current}.", Install, true));
        }

        if (!launch.Stable)
        {
            var ready = facts.Signing == SigningState.Ready;
            findings.Add(new("launch-unsigned", RuntimeSeverity.Warn, launch.Rig,
                "The launch copy is signed ad hoc, so macOS ties any Accessibility grant to this one build.",
                ready ? Install : "fix signing first (see signing-missing or signing-untrusted), then " + Install, ready));
        }

        return findings;
    }

    private static IEnumerable<RuntimeFinding> Agents(RuntimeFacts facts)
    {
        if (facts.Launch is not { Exists: true } launch)
        {
            return [];
        }

        return (facts.Agents ?? []).Where(agent => Target(agent, facts.Root, launchExists: true) is not null).Select(agent => new RuntimeFinding(
            "agent-not-launch",
            RuntimeSeverity.Warn,
            agent.Label,
            $"It starts {agent.Arguments[0]}, not the launch copy {launch.Rig}, so a grant on the launch copy does not reach it.",
            Install,
            true));
    }

    private static IEnumerable<RuntimeFinding> Accessibility(RuntimeFacts facts, string current) => facts.Accessibility switch
    {
        AccessibilityState.Untrusted => [new("accessibility-untrusted", RuntimeSeverity.Warn, facts.Launch?.Rig ?? "",
            "The launch copy does not have Accessibility, so the tick's Chrome and window jobs cannot work.",
            InstallFromTerminal + " (macOS asks; click Open System Settings and switch rig on)", true)],
        AccessibilityState.NoAnswer => [new("accessibility-unknown", RuntimeSeverity.Warn, facts.Launch?.Rig ?? "",
            "The Accessibility check gave no verdict" + (OneLine(facts.AccessibilityDetail) is { Length: > 0 } detail ? $": {detail}" : "."),
            "rerun rig runtime doctor; if it persists, check the launch copy starts", false)],
        AccessibilityState.NotChecked when facts.Launch is { Exists: true } launch && !Matches(launch.Sha, current) => [new("accessibility-unchecked", RuntimeSeverity.Info, launch.Rig,
            "Accessibility is checked once the launch copy is current; an older build cannot answer.", Install, true)],
        _ => [],
    };

    // The job's output on one line, so a table row stays one row.
    private static string OneLine(string text) =>
        string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    // The launch copy records the full commit; the state names the current copy by its short form.
    private static bool Matches(string? sha, string current) =>
        sha is { Length: > 0 } && (sha.StartsWith(current, StringComparison.Ordinal) || current.StartsWith(sha, StringComparison.Ordinal));
}
