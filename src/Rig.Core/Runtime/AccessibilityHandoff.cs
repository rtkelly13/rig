using Rig.Core.Services;

namespace Rig.Core.Runtime;

/// <summary>What the launchd-started rig reported, and everything it wrote.</summary>
/// <param name="Trusted">Whether it is trusted; null when it exited without a verdict or reported nothing before the deadline.</param>
/// <param name="Output">Its stdout and stderr, for a report that went wrong.</param>
/// <param name="Exited">Whether the wait ended because the job exited, rather than on a verdict or the deadline.</param>
/// <param name="Lingering">
/// The job's label when <c>launchctl bootout</c> did not finish within <see cref="AccessibilityHandoff.UnloadWait"/>: its
/// plist and log are gone, but launchd may still hold the job. Null when it was booted out.
/// </param>
public sealed record AccessibilityReport(bool? Trusted, string Output, bool Exited = false, string? Lingering = null);

/// <summary>
/// Runs the hidden <c>rig runtime accessibility --check</c> or <c>--prompt</c> as a one-shot launchd job, so macOS sees the launch
/// folder's rig itself rather than the terminal that asked: TCC credits a terminal's children to the terminal. The plist
/// lives beside the jobs state, never in <c>~/Library/LaunchAgents</c>, so a crash cannot leave it to run at every sign-in,
/// and it is booted out and deleted however the wait ends.
/// </summary>
/// <param name="launchd">The user's GUI launchd domain.</param>
/// <param name="clock">Times the wait.</param>
/// <param name="poll">How often the job's output is read.</param>
public sealed class AccessibilityHandoff(Launchd launchd, TimeProvider clock, TimeSpan poll)
{
    /// <summary>The prefix of every job label; each handoff appends its own id, so two at once never replace each other.</summary>
    public const string Label = "dev.rtkelly.rig.accessibility";

    /// <summary>The mode that only reads trust and never shows a dialog: all <c>rig runtime doctor</c> uses.</summary>
    public const string CheckMode = "--check";

    /// <summary>The mode that has macOS ask, then waits for the switch: only an interactive <c>rig runtime install</c> uses it.</summary>
    public const string PromptMode = "--prompt";

    /// <summary>How long removing the job may take before the plist and log are deleted regardless.</summary>
    public static readonly TimeSpan UnloadWait = TimeSpan.FromSeconds(10);

    /// <summary>The line the job ends with: this prefix, then <see cref="TrustedWord"/> or <see cref="UntrustedWord"/>.</summary>
    public const string ResultPrefix = "accessibility: ";

    /// <summary>The verdict for a trusted rig.</summary>
    public const string TrustedWord = "trusted";

    /// <summary>The verdict for an untrusted rig.</summary>
    public const string UntrustedWord = "not trusted";

    /// <summary>The line the job ends with.</summary>
    public static string ResultLine(bool trusted) => ResultPrefix + (trusted ? TrustedWord : UntrustedWord);

    /// <summary>The one-shot plist for job <paramref name="label"/>: <paramref name="rig"/> <c>runtime accessibility</c> <paramref name="mode"/>, run once at load.</summary>
    public static byte[] Plist(string label, string rig, string mode, string workingDirectory, IReadOnlyDictionary<string, string> environment, string output)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return Services.Plist.Render(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["EnvironmentVariables"] = environment.ToDictionary(pair => pair.Key, object (pair) => pair.Value, StringComparer.Ordinal),
            ["Label"] = label,
            ["ProgramArguments"] = new[] { rig, "runtime", "accessibility", mode },
            ["RunAtLoad"] = true,
            ["StandardErrorPath"] = output,
            ["StandardOutPath"] = output,
            ["WorkingDirectory"] = workingDirectory,
        });
    }

    /// <summary>Starts the job, waits for its verdict until it exits or <paramref name="deadline"/> passes, then removes it.</summary>
    /// <param name="rig">The launch folder's rig, the one the tick agent starts.</param>
    /// <param name="mode"><c>--check</c> or <c>--prompt</c>.</param>
    /// <param name="workingDirectory">The folder the job runs in.</param>
    /// <param name="environment">The job's variables, as the tick agent's.</param>
    /// <param name="folder">Where the plist and the job's output go while it runs.</param>
    /// <param name="deadline">How long to wait for the verdict.</param>
    /// <param name="cancellationToken">Stops the wait; the job is still removed.</param>
    /// <exception cref="Processes.ProcException"><c>launchctl bootstrap</c> refused the job.</exception>
    public async Task<AccessibilityReport> RunAsync(
        string rig,
        string mode,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        string folder,
        TimeSpan deadline,
        CancellationToken cancellationToken = default)
    {
        var label = $"{Label}.{Guid.NewGuid():N}";
        var plist = Path.Join(folder, label + ".plist");
        var output = Path.Join(folder, label + ".log");
        Directory.CreateDirectory(folder);
        File.Delete(output);
        AccessibilityReport report;
        bool booted;
        try
        {
            await launchd.LoadAsync(plist, Plist(label, rig, mode, workingDirectory, environment, output), cancellationToken).ConfigureAwait(false);
            report = await WaitAsync(label, output, deadline, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            booted = await RemoveAsync(plist, output).ConfigureAwait(false);
        }

        return booted ? report : report with { Lingering = label };
    }

    private async Task<AccessibilityReport> WaitAsync(string label, string output, TimeSpan deadline, CancellationToken cancellationToken)
    {
        var until = clock.GetUtcNow() + deadline;
        while (true)
        {
            var text = File.Exists(output) ? await File.ReadAllTextAsync(output, cancellationToken).ConfigureAwait(false) : string.Empty;
            if (Verdict(text) is { } trusted)
            {
                return new AccessibilityReport(trusted, text);
            }

            // A job that has exited writes nothing more: read what it left once and stop, rather than wait out the
            // deadline. An older launch copy that has no such command ends here at once.
            if (await launchd.ExitedAsync(label, cancellationToken).ConfigureAwait(false))
            {
                var last = File.Exists(output) ? await File.ReadAllTextAsync(output, cancellationToken).ConfigureAwait(false) : string.Empty;
                return new AccessibilityReport(Verdict(last), last, Exited: true);
            }

            if (clock.GetUtcNow() >= until)
            {
                return new AccessibilityReport(null, text);
            }

            await Task.Delay(poll, clock, cancellationToken).ConfigureAwait(false);
        }
    }

    // Boots the job out, giving up after UnloadWait so a hung launchctl cannot hang the doctor, and deletes the plist and
    // log either way; false when the bootout did not finish in time.
    private async Task<bool> RemoveAsync(string plist, string output)
    {
        using var unload = new CancellationTokenSource(UnloadWait, clock);
        try
        {
            await launchd.UnloadAsync(plist, unload.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (unload.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            File.Delete(plist);
            File.Delete(output);
        }
    }

    // The verdict line, once the job has written it; anything else after the prefix is no verdict at all.
    private static bool? Verdict(string text) =>
        text.Split('\n').Select(line => line.Trim()).LastOrDefault(line => line.StartsWith(ResultPrefix, StringComparison.Ordinal))?[ResultPrefix.Length..] switch
        {
            TrustedWord => true,
            UntrustedWord => false,
            _ => null,
        };
}
