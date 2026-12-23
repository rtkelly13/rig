using System.Globalization;
using System.Text;
using Rig.Core.Processes;
using Rig.Core.Services;

namespace Rig.Core.Jobs;

/// <summary>What the tick agent starts, where it logs, and what it is given, on macOS and Linux.</summary>
/// <param name="Rig">The published <c>rig</c>: the launch folder's on macOS, so an Accessibility grant survives installs; <c>current</c>'s on Linux.</param>
/// <param name="WorkingDirectory">The runtime copy that <paramref name="Rig"/> sits in.</param>
/// <param name="LogDir">Where the scheduler writes the agent's own stdout and stderr: the jobs folder.</param>
/// <param name="Environment">Variables the agent starts rig with; the scheduler's own environment is nearly empty.</param>
public sealed record JobsAgentSpec(string Rig, string WorkingDirectory, string LogDir, IReadOnlyDictionary<string, string> Environment)
{
    /// <summary>The command the agent runs every <see cref="Job.TickMinutes"/>.</summary>
    public IReadOnlyList<string> Command => [Rig, "jobs", "run", "--trigger", "tick", "--scheduled"];

    // DOTNET_ROOT because the published rig needs an installed .NET, and only finds one outside the default folder
    // (mise's, a per-user install) through it.
    private static readonly string[] Inherited = ["PATH", "LOCALAPPDATA", "XDG_DATA_HOME", "DOTNET_ROOT"];

    /// <summary>
    /// What the agent starts rig with: the code root and home, which the runtime copy cannot work out from where it sits,
    /// the trace folder, and the installing shell's own <c>PATH</c>, app-data overrides and <c>DOTNET_ROOT</c> when set.
    /// </summary>
    /// <param name="codeRoot">The folder every repo is cloned into.</param>
    /// <param name="home">The home folder.</param>
    /// <param name="traceHome">Where rig writes its traces.</param>
    /// <param name="read">Reads a variable of the installing shell.</param>
    public static IReadOnlyDictionary<string, string> EnvironmentFor(string codeRoot, string home, string traceHome, Func<string, string?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        KeyValuePair<string, string>[] fixedVariables =
        [
            new("CODE_ROOT", codeRoot),
            new("HOME", home),
            new(JobsSite.TraceHomeVariable, traceHome),
        ];
        var inherited = Inherited
            .Select(name => new KeyValuePair<string, string>(name, read(name) ?? string.Empty))
            .Where(variable => variable.Value.Length > 0);
        return new Dictionary<string, string>([.. fixedVariables, .. inherited], StringComparer.Ordinal);
    }
}

/// <summary>Whether the tick agent is there, and whether it starts the rig it should.</summary>
public enum JobsAgentState
{
    /// <summary>Not installed.</summary>
    Missing = 0,

    /// <summary>Installed, running <see cref="JobsAgentSpec.Command"/>.</summary>
    Current = 1,

    /// <summary>Installed, but starting a different command: an older install, or one written by hand.</summary>
    Elsewhere = 2,
}

/// <summary>
/// The scheduler entry that runs the jobs' tick on macOS (a LaunchAgent) or Linux (a systemd user timer). Only the tick:
/// the sign-in run and the display guard are Windows tasks.
/// </summary>
public interface IJobsAgent
{
    /// <summary>What <c>jobs status</c> and <c>install</c> call it.</summary>
    string Name { get; }

    /// <summary>The files <see cref="InstallAsync"/> writes, by path, for <c>install --dry-run</c>.</summary>
    IReadOnlyList<(string Path, string Text)> Render(JobsAgentSpec spec);

    /// <summary>Whether it is installed and runs <paramref name="spec"/>'s command.</summary>
    Task<JobsAgentState> StateAsync(JobsAgentSpec spec, CancellationToken cancellationToken = default);

    /// <summary>Writes it and (re)loads it, replacing an earlier one; throws <see cref="ProcException"/> when the scheduler refuses.</summary>
    Task InstallAsync(JobsAgentSpec spec, CancellationToken cancellationToken = default);

    /// <summary>Stops and deletes it; false when it was not installed.</summary>
    Task<bool> RemoveAsync(CancellationToken cancellationToken = default);
}

/// <summary>The tick as a LaunchAgent, <c>~/Library/LaunchAgents/dev.rtkelly.rig.jobs.plist</c>.</summary>
/// <param name="launchd">Resolves launchd in the user's GUI domain, once it is needed.</param>
/// <param name="agentsDir">The LaunchAgents folder.</param>
public sealed class LaunchdJobsAgent(Func<CancellationToken, Task<Launchd>> launchd, string agentsDir) : IJobsAgent
{
    /// <summary>The agent's label, kept from the plist that was written by hand before rig wrote it.</summary>
    public const string Label = "dev.rtkelly.rig.jobs";

    private string PlistPath => Path.Join(agentsDir, Label + ".plist");

    /// <inheritdoc />
    public string Name => Label;

    /// <summary>The plist: a background, low-priority run at load and every <see cref="Job.TickMinutes"/>.</summary>
    public static byte[] Plist(JobsAgentSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return Services.Plist.Render(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["EnvironmentVariables"] = spec.Environment.ToDictionary(pair => pair.Key, object (pair) => pair.Value, StringComparer.Ordinal),
            ["Label"] = Label,
            ["LowPriorityIO"] = true,
            ["Nice"] = 10,
            ["ProcessType"] = "Background",
            ["ProgramArguments"] = spec.Command.ToArray(),
            ["RunAtLoad"] = true,
            ["StandardErrorPath"] = Path.Join(spec.LogDir, "launchd-error.log"),
            ["StandardOutPath"] = Path.Join(spec.LogDir, "launchd.log"),
            ["StartInterval"] = Job.TickMinutes * 60,
            ["WorkingDirectory"] = spec.WorkingDirectory,
        });
    }

    /// <inheritdoc />
    public IReadOnlyList<(string Path, string Text)> Render(JobsAgentSpec spec) => [(PlistPath, new UTF8Encoding(false).GetString(Plist(spec)))];

    /// <inheritdoc />
    public async Task<JobsAgentState> StateAsync(JobsAgentSpec spec, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (!File.Exists(PlistPath))
        {
            return JobsAgentState.Missing;
        }

        var installed = Services.Plist.ProgramArguments(await File.ReadAllTextAsync(PlistPath, cancellationToken).ConfigureAwait(false));
        return installed.SequenceEqual(spec.Command, StringComparer.Ordinal) ? JobsAgentState.Current : JobsAgentState.Elsewhere;
    }

    /// <inheritdoc />
    public async Task InstallAsync(JobsAgentSpec spec, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        Directory.CreateDirectory(spec.LogDir);
        var agent = await launchd(cancellationToken).ConfigureAwait(false);
        await agent.LoadAsync(PlistPath, Plist(spec), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> RemoveAsync(CancellationToken cancellationToken = default) =>
        File.Exists(PlistPath) && await (await launchd(cancellationToken).ConfigureAwait(false)).RemoveAsync(PlistPath, cancellationToken).ConfigureAwait(false);
}

/// <summary>The tick as a systemd user timer and the oneshot service it starts, under <c>~/.config/systemd/user</c>.</summary>
/// <param name="proc">Runs <c>systemctl --user</c>.</param>
/// <param name="unitsDir">The user units folder.</param>
public sealed class SystemdJobsAgent(IProc proc, string unitsDir) : IJobsAgent
{
    /// <summary>The units' shared name: <c>rig-jobs.service</c> and <c>rig-jobs.timer</c>.</summary>
    public const string Unit = "rig-jobs";

    private const string ExecStart = "ExecStart=";

    private string ServicePath => Path.Join(unitsDir, Unit + ".service");

    private string TimerPath => Path.Join(unitsDir, Unit + ".timer");

    /// <inheritdoc />
    public string Name => Unit + ".timer";

    /// <summary>The user units folder systemd reads: under <c>XDG_CONFIG_HOME</c> when set, else <c>~/.config</c>.</summary>
    public static string UnitsDir(string? xdgConfigHome, string home) =>
        Path.Join(xdgConfigHome is { Length: > 0 } config ? config : Path.Join(home, ".config"), "systemd", "user");

    /// <summary>
    /// The oneshot service: one tick, niced, at idle IO priority, appending to the jobs folder's logs. The command is
    /// <see cref="ExecLine"/>; paths taken whole only have <c>%</c> doubled.
    /// </summary>
    public static string Service(JobsAgentSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return new StringBuilder()
            .Append("[Unit]\nDescription=rig jobs tick\n\n[Service]\nType=oneshot\n")
            .Append(ExecStart).Append(ExecLine(spec.Command)).Append('\n')
            .Append("WorkingDirectory=").Append(Escape(spec.WorkingDirectory)).Append('\n')
            .AppendJoin(string.Empty, spec.Environment.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"Environment={Quote($"{pair.Key}={pair.Value}")}\n"))
            .Append("Nice=10\nIOSchedulingClass=idle\n")
            .Append("StandardOutput=append:").Append(Escape(Path.Join(spec.LogDir, "systemd.log"))).Append('\n')
            .Append("StandardError=append:").Append(Escape(Path.Join(spec.LogDir, "systemd-error.log"))).Append('\n')
            .ToString();
    }

    /// <summary>
    /// The timer: once a minute after the user's manager starts (at once when that has passed, as on install), then
    /// <see cref="Job.TickMinutes"/> after the last run finished, so a long tick never shortens the gap to the next. The
    /// service has no [Install]; the timer is what is enabled.
    /// </summary>
    public static string Timer() =>
        "[Unit]\nDescription=rig jobs tick every " + Job.TickMinutes.ToString(CultureInfo.InvariantCulture) + " minutes\n\n"
        + "[Timer]\nOnStartupSec=1min\nOnUnitInactiveSec=" + Job.TickMinutes.ToString(CultureInfo.InvariantCulture) + "min\n\n"
        + "[Install]\nWantedBy=timers.target\n";

    /// <summary>
    /// An <c>ExecStart=</c> command line: every word <see cref="Quote"/>d, and <c>$</c> doubled in the arguments only.
    /// systemd expands variables in the arguments but takes the executable path literally, so a doubled <c>$</c> there would
    /// name a path that does not exist.
    /// </summary>
    public static string ExecLine(IReadOnlyList<string> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return string.Join(' ', command.Select((word, index) => index == 0 ? Quote(word) : Quote(word).Replace("$", "$$", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A value as systemd reads it: <c>%</c> doubled (a specifier otherwise), and double-quoted with <c>\</c> and <c>"</c>
    /// escaped when it holds whitespace, a quote or a backslash.
    /// </summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var escaped = Escape(value);
        return escaped.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'' or '\\')
            ? "\"" + escaped.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : escaped;
    }

    // Specifiers only: a path after `append:` or `WorkingDirectory=` is taken whole, so it is not quoted.
    private static string Escape(string value) => value.Replace("%", "%%", StringComparison.Ordinal);

    /// <inheritdoc />
    public IReadOnlyList<(string Path, string Text)> Render(JobsAgentSpec spec) => [(ServicePath, Service(spec)), (TimerPath, Timer())];

    /// <inheritdoc />
    public async Task<JobsAgentState> StateAsync(JobsAgentSpec spec, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ServicePath) || !File.Exists(TimerPath))
        {
            return JobsAgentState.Missing;
        }

        var lines = await File.ReadAllLinesAsync(ServicePath, cancellationToken).ConfigureAwait(false);
        var expected = Service(spec).Split('\n').First(line => line.StartsWith(ExecStart, StringComparison.Ordinal));
        return lines.Contains(expected, StringComparer.Ordinal) ? JobsAgentState.Current : JobsAgentState.Elsewhere;
    }

    /// <inheritdoc />
    public async Task InstallAsync(JobsAgentSpec spec, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        Directory.CreateDirectory(spec.LogDir);
        Directory.CreateDirectory(unitsDir);
        var utf8 = new UTF8Encoding(false);
        await File.WriteAllTextAsync(ServicePath, Service(spec), utf8, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(TimerPath, Timer(), utf8, cancellationToken).ConfigureAwait(false);
        await SystemctlAsync(["daemon-reload"], cancellationToken).ConfigureAwait(false);
        await SystemctlAsync(["enable", "--now", Name], cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> RemoveAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ServicePath) && !File.Exists(TimerPath))
        {
            return false;
        }

        // A timer that systemd has already forgotten fails to disable, which is fine; stopping the timer leaves a running
        // tick alone, so the service is stopped too, and a failure there stops removal.
        _ = await proc.RunAsync(new ProcRequest(["systemctl", "--user", "disable", "--now", Name]), cancellationToken).ConfigureAwait(false);
        await SystemctlAsync(["stop", Unit + ".service"], cancellationToken).ConfigureAwait(false);
        File.Delete(TimerPath);
        File.Delete(ServicePath);
        await SystemctlAsync(["daemon-reload"], cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task SystemctlAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        string[] argv = ["systemctl", "--user", .. arguments];
        (await proc.RunAsync(new ProcRequest(argv), cancellationToken).ConfigureAwait(false)).EnsureOk(argv);
    }
}
