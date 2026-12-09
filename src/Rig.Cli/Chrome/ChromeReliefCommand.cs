#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using Rig.Core.Chrome;
using Rig.Core.GitHub;

namespace Rig.Cli.Chrome;

/// <summary>
/// <c>rig chrome-tabs relieve</c>: when the machine is short of memory, close Chrome tabs lowest tier first and biggest
/// first, a batch at a time, until free memory is back at the target. <see cref="PressureRelief"/> holds the policy;
/// this wires it to the driver, GitHub and the memory reading.
/// </summary>
/// <param name="chrome">Opens Chrome and reaches GitHub.</param>
/// <param name="pressure">Reads memory now; null where there is no free-memory figure (everywhere but macOS today).</param>
/// <param name="holdForeground">
/// Whether an unattended run also holds the foreground window's tabs: true where closing selects each tab first
/// (Windows), so closes would flash under the user's hands.
/// </param>
/// <param name="settle">Waits between a batch and the next reading.</param>
/// <param name="say">Writes a line.</param>
internal sealed class ChromeReliefCommand(
    ChromeTabsDriver chrome,
    Func<PressureReading?>? pressure,
    bool holdForeground,
    Action<TimeSpan> settle,
    Action<string> say)
{
    /// <summary>How long a batch's memory gets to return to the system before the next reading, by default.</summary>
    public const int DefaultSettleSeconds = 10;

    /// <summary>The command.</summary>
    public Command Build()
    {
        var defaults = new ReliefOptions();
        var relieve = new Command(
            "relieve",
            "Close Chrome tabs when free memory runs low: lowest tier first, biggest first, until free memory is back at the target. [macOS]\n\n"
            + "Tabs fall in five tiers by their `rank` score (1 spent ... 5 valuable); calls, audible, pinned, active and "
            + "unidentified tabs are never closed. Starts at or below --start-percent free (or under critical pressure) and "
            + "stops at --target-percent, once the closed tabs account for the shortfall, or at --max-closes.");
        var dryRun = new Option<bool>("--dry-run") { Description = "Print the reading, the tiers and what would close, under pressure or not; close nothing." };
        var profile = new Option<string?>("--profile") { Description = "Only this profile: directory ('Profile 4') or display name." };
        var noGithub = new Option<bool>("--no-github") { Description = "Skip the GitHub lookups, so PR tabs rank on their titles alone." };
        var unattended = new Option<bool>("--unattended")
        {
            Description = "For scheduled runs: close nothing while a call is live, and hold back every window's active tab "
                + "and every PR tab GitHub did not resolve.",
        };
        var start = Percent("--start-percent", defaults.StartPercent, "Start at or below this much free memory.");
        var target = Percent("--target-percent", defaults.TargetPercent, "Free memory to get back to; above --start-percent.");
        var maxTier = new Option<int>("--max-tier")
        {
            Description = "Highest tier closed (1-5); one more under critical pressure.",
            DefaultValueFactory = _ => defaults.MaxTier,
        };
        maxTier.Validators.Add(result => Range(result, maxTier, 1, 5));
        var maxCloses = new Option<int>("--max-closes") { Description = "Most tabs one run closes.", DefaultValueFactory = _ => defaults.MaxCloses };
        maxCloses.Validators.Add(result => Range(result, maxCloses, 1, 200));
        var batch = new Option<int>("--batch") { Description = "Tabs closed between two memory readings.", DefaultValueFactory = _ => defaults.BatchSize };
        batch.Validators.Add(result => Range(result, batch, 1, 50));
        var settleSeconds = new Option<int>("--settle-seconds") { Description = "Seconds to wait between a batch and the next memory reading.", Hidden = true, DefaultValueFactory = _ => DefaultSettleSeconds };
        settleSeconds.Validators.Add(result => Range(result, settleSeconds, 0, 120));
        foreach (var option in new Option[] { dryRun, profile, noGithub, unattended, start, target, maxTier, maxCloses, batch, settleSeconds })
        {
            relieve.Options.Add(option);
        }

        relieve.SetAction((parsed, cancellationToken) => RunAsync(
            new ReliefOptions(parsed.GetValue(start), parsed.GetValue(target), parsed.GetValue(maxTier), parsed.GetValue(maxCloses), parsed.GetValue(batch)),
            parsed.GetValue(dryRun),
            parsed.GetValue(profile),
            !parsed.GetValue(noGithub),
            parsed.GetValue(unattended),
            TimeSpan.FromSeconds(parsed.GetValue(settleSeconds)),
            cancellationToken));
        return relieve;
    }

    private async Task<int> RunAsync(
        ReliefOptions options,
        bool dryRun,
        string? profile,
        bool github,
        bool unattended,
        TimeSpan wait,
        CancellationToken cancellationToken)
    {
        if (options.TargetPercent <= options.StartPercent)
        {
            say("--target-percent must be above --start-percent.");
            return 2;
        }

        // The first reading decides whether Chrome and GitHub are opened at all; Run is handed it again rather than a second reading.
        var first = pressure?.Invoke();
        var readings = 0;
        PressureReading? Pressure() => readings++ == 0 ? first : pressure!.Invoke();
        var session = new Lazy<ChromeSession>(chrome.Open);
        IReadOnlyList<ChromeWindow>? opening = null;
        var resolution = Resolution.Empty;
        if (first is { FreePercent: not null } && (dryRun || PressureRelief.Shortfall(first, options, started: false) > 0))
        {
            opening = ChromeTabsCommand.FilterProfile(session.Value.ReadWindows(), profile);
            resolution = github
                ? await PrResolver.ResolveAsync(chrome.GitHub, PrPrune.PrTabs(opening).Select(item => item.Pr).Distinct(), cancellationToken: cancellationToken).ConfigureAwait(false)
                : Resolution.Empty;
            foreach (var error in resolution.Errors)
            {
                say($"GitHub: {error}");
            }
        }

        IReadOnlyList<ChromeWindow> Read()
        {
            var windows = opening ?? ChromeTabsCommand.FilterProfile(session.Value.ReadWindows(), profile);
            opening = null;
            return windows;
        }

        var ports = new ReliefPorts(
            Pressure,
            Read,
            windows => TabRank.Rank(windows, resolution),
            unattended ? windows => Held(windows, session.Value, resolution) : null,
            windows => unattended ? Unattended.LiveCall(session.Value.Presence, windows) : null,
            (batch, windows) => Apply(batch, windows, session.Value),
            () => settle(wait),
            say);
        return PressureRelief.Run(ports, options, dryRun).Failed > 0 ? 1 : 0;
    }

    // Every window's active tab; every PR tab GitHub did not resolve (it would rank as neutral, though it may be
    // your own PR); and with holdForeground the whole foreground window.
    private HashSet<RuntimeId> Held(IReadOnlyList<ChromeWindow> windows, ChromeSession session, Resolution resolution)
    {
        var foreground = holdForeground ? session.Foreground() : (long?)null;
        var unresolved = PrPrune.PrTabs(windows)
            .Where(item => resolution.States.GetValueOrDefault(item.Pr) is not { Status: not PrStatus.Unknown })
            .Select(item => item.Tab.RuntimeId);
        return
        [
            .. windows.SelectMany(window => window.Tabs).Where(tab => tab.Selected || tab.WindowHandle == foreground).Select(tab => tab.RuntimeId),
            .. unresolved,
        ];
    }

    private static IReadOnlyList<AppliedClose> Apply(ReliefBatch batch, IReadOnlyList<ChromeWindow> windows, ChromeSession session)
    {
        var start = session.Desktops.Current();
        var order = ChromeWindow.ScreenOrder(windows, start).Select(window => window.Handle).ToList();
        try
        {
            return ClosePlans.Apply([batch], windows, session.Actions, order);
        }
        finally
        {
            session.Desktops.ReturnTo(start);
        }
    }

    private static Option<int> Percent(string name, int value, string description)
    {
        var option = new Option<int>(name) { Description = description, DefaultValueFactory = _ => value };
        option.Validators.Add(result => Range(result, option, 1, 99));
        return option;
    }

    private static void Range(System.CommandLine.Parsing.OptionResult result, Option<int> option, int low, int high)
    {
        var value = result.GetValueOrDefault<int>();
        if (value < low || value > high)
        {
            result.AddError($"{option.Name} must be between {low} and {high}.");
        }
    }
}
