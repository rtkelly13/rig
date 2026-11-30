using System.CommandLine;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Cli.Rendering;
using Rig.Core.Jobs;
using Rig.Core.Processes;
using Rig.Core.Roots;
using Rig.Core.Runtime;
using Rig.Core.Services;
using Rig.Core.Text;

namespace Rig.Cli.Runtime;

/// <summary>Where <c>rig runtime</c> keeps its copies and which checkout it installs from.</summary>
/// <param name="Root">The runtime folder, normally <c>&lt;app data&gt;/runtime</c>.</param>
/// <param name="Checkout">The checkout this CLI runs from, or the runtime copy it runs from.</param>
/// <param name="Home">The home folder the <c>rig</c> shim goes under.</param>
/// <param name="Windows">Whether the shim is <c>rig.cmd</c> and links are junctions.</param>
/// <param name="Proc">Runs git, uv, dotnet and the copy's own checks.</param>
/// <param name="Clock">The clock <c>installed.json</c> stamps its time with.</param>
/// <param name="MacOS">Whether copies are signed with the local identity and cloned to the fixed launch folder.</param>
/// <param name="Mac">What signing, LaunchAgents and Accessibility need on macOS; null elsewhere.</param>
/// <param name="ReadWeb">Asks the production web host which copy it runs; null when nothing answers. Null to not ask.</param>
/// <param name="WebInstalled">Whether the web service is registered, so install may restart it. Null never restarts it.</param>
internal sealed record RuntimeHost(
    string Root,
    string Checkout,
    string Home,
    bool Windows,
    IProc Proc,
    TimeProvider Clock,
    bool MacOS = false,
    RuntimeMac? Mac = null,
    Func<CancellationToken, Task<RunningWeb?>>? ReadWeb = null,
    Func<CancellationToken, Task<bool>>? WebInstalled = null);

/// <summary>What <c>rig runtime</c> uses on macOS.</summary>
/// <param name="Launchd">Resolves the user's GUI launchd domain, once it is needed.</param>
/// <param name="LaunchSpec">What the tick agent starts: the launch folder's rig, its folder and its variables.</param>
/// <param name="Trust">Asks this process's own Accessibility trust; only the launchd-started rig calls it.</param>
/// <param name="Poll">How often a wait looks again.</param>
/// <param name="PromptWait">How long install waits, after macOS asks, for the user to switch rig on.</param>
/// <param name="AgentsDir">Where installed LaunchAgents' plists live, <c>~/Library/LaunchAgents</c>.</param>
/// <param name="Interactive">Whether a person is at the terminal (stdin and stdout both a terminal), so install may ask.</param>
/// <param name="Input">The terminal, read while install waits so Enter checks again at once.</param>
/// <param name="Recheck">How often install checks again while it waits for the switch.</param>
internal sealed record RuntimeMac(
    Func<CancellationToken, Task<Launchd>> Launchd,
    Func<JobsAgentSpec> LaunchSpec,
    IAccessibilityTrust Trust,
    TimeSpan Poll,
    TimeSpan PromptWait,
    string AgentsDir,
    Func<bool> Interactive,
    TextReader Input,
    TimeSpan Recheck);

/// <summary>
/// <c>rig runtime</c>: the pinned copy of one commit that the scheduled tasks run from. Exit codes: 0 success, 1 the install, rollback or
/// status failed (or, for <c>doctor</c>, an issue is open), 2 there is no checkout to install from.
/// </summary>
/// <param name="host">Where the copies live and which checkout they come from.</param>
/// <param name="output">Where the report goes.</param>
internal sealed class RuntimeCommand(RuntimeHost host, TextWriter output)
{
    /// <summary>Where Accessibility lives in System Settings, for <c>open</c>.</summary>
    internal const string AccessibilitySettings = "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility";

    // Checking and prompting both answer at once; this covers launchd starting the job, and rig starting.
    private static readonly TimeSpan CheckWait = TimeSpan.FromSeconds(30);

    // The harnesses whose files `rig devenv` installs from a copy, so each copy brings its own.
    private static readonly string[] Harnesses = ["claude", "codex", "agy", "opencode"];

    // How long one refresh step may run.
    private static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(2);

    /// <summary>The <c>runtime</c> command, with install, rollback, status and doctor.</summary>
    public Command Build()
    {
        var statusRef = RefOption("Ref to compare against, as of the repo's last fetch.");
        var status = new Command("status", "The copy in use, the one kept for rollback, and how far the current one is behind --ref.") { statusRef };
        status.SetAction(parsed => Status(parsed.GetValue(statusRef)!));

        var installRef = RefOption("Commit to install. origin/* refs are fetched first.");
        var repo = new Option<string?>("--repo")
        {
            Description = "Checkout to take the commit from. Default: this one, or the one last installed from.",
        };
        var fetch = new Option<bool>("--fetch")
        {
            Description = "Fetch origin before resolving an origin/* ref (the default).",
        };
        var noFetch = new Option<bool>("--no-fetch") { Description = "Resolve the ref locally, without fetching." };
        var install = new Command(
            "install",
            "Build a copy of one commit, check it runs, then make it the one the scheduled tasks use.\n\n"
            + "Built from the commit itself, never the working tree, so uncommitted edits and the checked-out branch have no effect. "
            + "The copy it replaces is kept for rollback.\n\n"
            + "On macOS it then fixes what `rig runtime doctor` finds that it can: from a terminal it sets up the local signing identity "
            + "(macOS asks for your password once) and has macOS ask for Accessibility; it signs the launch copy, and points installed rig "
            + "LaunchAgents at it. Anything already right is left alone.\n\n"
            + "Then the new copy's rig refreshes the files it installs into each agent harness (`rig devenv claude`, `codex`, `agy` and "
            + "`opencode`: the hooks, the Claude settings baseline and the OpenCode policy), and restarts the web host when it is running an "
            + "older copy. A failure there exits 1 but keeps the copy. It ends with what it fixed and what remains.") { installRef, repo, fetch, noFetch };
        install.SetAction((parsed, cancellationToken) => InstallAsync(parsed.GetValue(installRef)!, parsed.GetValue(repo), !parsed.GetValue(noFetch), cancellationToken));

        var rollback = new Command(
            "rollback",
            "Point the scheduled tasks back at the previous copy (and keep the current one as the new previous), then refresh the harness files "
            + "and restart the web host from it, as install does.");
        rollback.SetAction((_, cancellationToken) => RollbackAsync(cancellationToken));

        var json = new Option<bool>("--json") { Description = "Print the findings as JSON." };
        var doctor = new Command(
            "doctor",
            "Every runtime finding, each with the command that resolves it. Read-only: it never signs, prompts or reloads anything. "
            + "Everywhere: whether the web host runs the current copy. "
            + "On macOS: the signing identity, the launch copy, installed rig LaunchAgents and the launch copy's Accessibility. "
            + "Exit codes: 0 no open issues, 1 an issue is open.") { json };
        doctor.SetAction((parsed, cancellationToken) => DoctorAsync(parsed.GetValue(json), cancellationToken));

        var prompt = new Option<bool>("--prompt") { Description = "Prompt as this process and report its trust at once.", Hidden = true };
        var check = new Option<bool>("--check") { Description = "Report this process's own trust.", Hidden = true };
        var accessibility = new Command(
            "accessibility",
            "Internal: what `rig runtime doctor` and `rig runtime install` have launchd run, so macOS sees the launch copy rather than the terminal.")
        {
            prompt,
            check,
        };
        accessibility.Hidden = true;
        accessibility.SetAction((parsed, cancellationToken) => AccessibilityAsync(parsed.GetValue(prompt), parsed.GetValue(check), cancellationToken));

        return new Command("runtime", "The pinned copy of this repo that the scheduled tasks run from.")
        {
            status,
            install,
            rollback,
            doctor,
            accessibility,
        };
    }

    private static Option<string> RefOption(string description) =>
        new("--ref") { Description = description, DefaultValueFactory = _ => "origin/main" };

    private RuntimeManager Manager => new(host.Proc, host.Root, host.Clock, Signing, fixedLaunch: host.MacOS);

    private CodeSigning? Signing => host.MacOS ? new CodeSigning(host.Proc, host.Home) : null;

    /// <summary>Where the public certificate is kept for trusting: beside the runtime folder, in app data.</summary>
    private string CertificatePath => Path.Join(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(host.Root)) ?? host.Root, "signing", "rig-code-signing.pem");

    private string Platform => host.Windows ? "windows" : host.MacOS ? "macos" : "linux";

    private int Status(string refName)
    {
        try
        {
            var status = Manager.Status(refName);
            if (status.State.Current is not { Length: > 0 } current)
            {
                output.WriteLine($"Nothing installed in {host.Root}: run `rig runtime install`.");
                return 1;
            }

            output.WriteLine($"Current:  {current}  {status.Current?.Ref ?? "?"}  {status.Current?.InstalledAt ?? "?"}");
            if (status.State.Previous is { Length: > 0 } previous)
            {
                output.WriteLine($"Previous: {previous}  {status.Previous?.Ref ?? "?"}  {status.Previous?.InstalledAt ?? "?"}");
            }

            output.WriteLine($"Path:     {status.Link}");
            if (status.Behind is { } behind)
            {
                output.WriteLine($"Behind {refName}: {behind} commit(s)");
            }

            return 0;
        }
        catch (Exception error) when (error is RuntimeInstallException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            output.WriteLine($"Status failed: {error.Message}");
            return 1;
        }
    }

    private async Task<int> InstallAsync(string refName, string? explicitRepo, bool fetch, CancellationToken cancellationToken)
    {
        var (exit, before) = InstallCopy(refName, explicitRepo, fetch);
        if (before is null)
        {
            return exit;
        }

        var after = await ConvergeAsync(cancellationToken).ConfigureAwait(false);
        ReportOutcome([.. before, .. after.Acted], after.Remaining);
        return exit != 0 ? exit : after.Refreshed ? 0 : 1;
    }

    // Has the current copy's own rig refresh each harness's files and restart a web host left on an older copy. The copy
    // runs it, not this process, which may be the copy it replaced or a checkout. False when a step failed; the copy stays.
    private async Task<bool> RefreshAsync(RuntimeFacts found, CancellationToken cancellationToken)
    {
        var rig = RuntimeManager.Published(RuntimeManager.CurrentLink(host.Root), "rig", host.Windows);
        // Only a registered web service is restarted: a host started by hand is left to its owner, never turned into one.
        var restart = RuntimeDoctor.Plan(found).Any(finding => finding.Id == RuntimeDoctor.WebStale)
            && host.WebInstalled is { } installed && await installed(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string[]> lines = [.. Harnesses.Select(harness => new[] { "devenv", harness }), .. restart ? [new[] { "tools", "install", "web" }] : Array.Empty<string[]>()];
        var refreshed = true;
        foreach (var line in lines)
        {
            refreshed &= await StepAsync(rig, line, cancellationToken).ConfigureAwait(false);
        }

        return refreshed;
    }

    private async Task<bool> StepAsync(string rig, string[] line, CancellationToken cancellationToken)
    {
        var command = $"rig {string.Join(' ', line)}";
        await output.WriteLineAsync($"── {command}".AsMemory(), cancellationToken).ConfigureAwait(false);
        var ran = await host.Proc.RunAsync(new ProcRequest([rig, .. line]) { Timeout = StepTimeout }, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(ran.Out.AsMemory(), cancellationToken).ConfigureAwait(false);
        if (ran.Code == 0)
        {
            return true;
        }

        await output.WriteLineAsync($"! {command} failed (exit {ran.Code}): {ran.Err.Trim()}".AsMemory(), cancellationToken).ConfigureAwait(false);
        return false;
    }


    // Builds and points to the copy, setting up signing first when a person is here. The exit code, and the findings from
    // before it acted; no findings when it stopped short.
    private (int Exit, IReadOnlyList<RuntimeFinding>? Before) InstallCopy(string refName, string? explicitRepo, bool fetch)
    {
        try
        {
            if (ResolveRepo(explicitRepo) is not { } repo)
            {
                output.WriteLine("No repo to install from: pass --repo <rig checkout>.");
                return (2, null);
            }

            ReportMigration();
            var before = RuntimeDoctor.Plan(Gather());
            var setupFailed = host.Mac is { } mac && Signing is { } signing && signing.State() != SigningState.Ready && mac.Interactive() && !SetUpSigning(signing);
            var result = Manager.Install(repo, refName, fetch, line => output.WriteLine(line));
            var link = RuntimeManager.CurrentLink(host.Root);
            var sha = result.Sha[..Math.Min(result.Sha.Length, RuntimeManager.ShortShaLength)];
            if (!result.Changed)
            {
                output.WriteLine($"Already current: {sha} ({refName}) at {link}");
            }
            else
            {
                output.WriteLine($"Current: {sha} ({refName}) at {link}");
                if (result.Previous is { Length: > 0 } previous)
                {
                    output.WriteLine($"Previous kept for rollback: {previous}");
                }

                foreach (var name in result.Removed)
                {
                    output.WriteLine($"Removed old copy: {name}");
                }
            }

            ReportShim();
            var signingFailed = ReportSigning(result, sha);
            return (setupFailed || signingFailed ? 1 : 0, before);
        }
        catch (Exception error) when (error is RuntimeInstallException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            output.WriteLine($"Install failed: {error.Message}");
            return (1, null);
        }
    }

    // After the copy is in place: points installed agents at the launch copy and, from a terminal, has macOS ask for
    // Accessibility. Returns what it found before acting, and what remains.
    private async Task<(IReadOnlyList<RuntimeFinding> Acted, IReadOnlyList<RuntimeFinding> Remaining, bool Refreshed)> ConvergeAsync(CancellationToken cancellationToken)
    {
        var found = await WithAccessibilityAsync(await WithWebAsync(Gather(), cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        var acted = RuntimeDoctor.Plan(found);
        var accessibility = new AccessibilityAnswer(found.Accessibility, found.AccessibilityDetail, found.LingeringJob);
        if (host.Mac is { } mac)
        {
            await RepointAsync(mac, found, cancellationToken).ConfigureAwait(false);
            if (found.Accessibility == AccessibilityState.Untrusted && found.Launch is { } launch)
            {
                accessibility = await RequestAccessibilityAsync(mac, launch.Rig, cancellationToken).ConfigureAwait(false);
            }
        }

        var refreshed = await RefreshAsync(found, cancellationToken).ConfigureAwait(false);
        var remaining = RuntimeDoctor.Plan(await WithWebAsync(Gather(), cancellationToken).ConfigureAwait(false) with
        {
            Accessibility = accessibility.State,
            AccessibilityDetail = accessibility.Detail,
            LingeringJob = accessibility.Lingering,
        });
        return (acted, remaining, refreshed);
    }

    // The identity exists but did not sign: the copy is installed, yet the launch folder is not what it should be, so the
    // install exits 1 rather than leave a grant silently tied to an old build or lost to an ad-hoc one.
    private bool ReportSigning(RuntimeInstallResult result, string sha)
    {
        if (result.SigningProblem is not { } problem)
        {
            return false;
        }

        output.WriteLine(result.KeptLaunch is { } kept
            ? $"Installed {sha}, but signing failed, so the launch folder still runs {kept}: {problem}"
            : $"Installed {sha}, but signing failed, so the launch folder runs an ad-hoc build macOS treats as a new program: {problem}");
        output.WriteLine("Answer the keychain prompt with Always Allow, then rerun `rig runtime install`.");
        return true;
    }

    private void ReportOutcome(IReadOnlyList<RuntimeFinding> before, IReadOnlyList<RuntimeFinding> remaining)
    {
        var open = remaining.Select(finding => (finding.Id, finding.Subject)).ToHashSet();
        var fixedOnes = before.Where(finding => finding.Issue && !open.Contains((finding.Id, finding.Subject))).DistinctBy(finding => (finding.Id, finding.Subject)).ToList();
        foreach (var finding in fixedOnes)
        {
            output.WriteLine($"Fixed: {finding.Id} ({finding.Subject})");
        }

        var issues = remaining.Where(finding => finding.Issue).ToList();
        if (issues.Count == 0)
        {
            output.WriteLine("Runtime: no open findings.");
            return;
        }

        output.WriteLine($"Remaining ({issues.Count}):");
        output.Write(Table(issues));
    }

    private async Task<int> RollbackAsync(CancellationToken cancellationToken) =>
        !RolledBack() ? 1
        : await RefreshAsync(await WithWebAsync(Gather(), cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false) ? 0
        : 1;

    private bool RolledBack()
    {
        try
        {
            var state = Manager.Rollback(line => output.WriteLine(line));
            output.WriteLine($"Current: {state.Current} (previous: {state.Previous})");
            return true;
        }
        catch (Exception error) when (error is RuntimeInstallException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            output.WriteLine($"Rollback failed: {error.Message}");
            return false;
        }
    }

    private async Task<int> DoctorAsync(bool json, CancellationToken cancellationToken)
    {
        var findings = RuntimeDoctor.Plan(await WithAccessibilityAsync(await WithWebAsync(Gather(), cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false));
        var issues = findings.Count(finding => finding.Issue);
        if (json)
        {
            var payload = new JsonObject
            {
                ["root"] = host.Root,
                ["platform"] = Platform,
                ["issues"] = issues,
                ["findings"] = new JsonArray([.. findings.Select(finding => (JsonNode)new JsonObject
                {
                    ["id"] = finding.Id,
                    ["severity"] = finding.SeverityName,
                    ["subject"] = finding.Subject,
                    ["message"] = finding.Message,
                    ["fix"] = finding.Fix,
                    ["install_fixes"] = finding.InstallFixes,
                })]),
            };
            await output.WriteLineAsync(payload.ToJsonString(JsonOutputOptions.Indented).AsMemory(), cancellationToken).ConfigureAwait(false);
            return issues > 0 ? 1 : 0;
        }

        await output.WriteLineAsync($"Runtime doctor ({Platform})  {host.Root}".AsMemory(), cancellationToken).ConfigureAwait(false);
        if (findings.Count == 0)
        {
            await output.WriteLineAsync("✓ No findings.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 0;
        }

        await output.WriteAsync(Table(findings).AsMemory(), cancellationToken).ConfigureAwait(false);
        if (findings.Any(finding => finding.Issue && finding.InstallFixes))
        {
            await output.WriteLineAsync($"`{RuntimeDoctor.Install}` fixes the findings whose fix names it.".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return issues > 0 ? 1 : 0;
    }

    private static string Table(IEnumerable<RuntimeFinding> findings)
    {
        var table = new TextTable(null, [("severity", false), ("check", false), ("subject", false), ("finding", false)]);
        foreach (var finding in findings.OrderBy(finding => finding.Severity))
        {
            _ = table.Add(finding.SeverityName, finding.Id, finding.Subject, finding.Message);
            _ = table.Add(string.Empty, string.Empty, string.Empty, $"fix: {finding.Fix}");
        }

        return table.Render();
    }

    // What the planner reads that needs no launchd job: the current copy, and on macOS the identity, the launch copy and
    // the installed agents.
    private RuntimeFacts Gather()
    {
        var current = Read(() => Manager.ReadState().Current);
        if (host.Mac is not { } mac || Signing is not { } signing)
        {
            return new RuntimeFacts(host.Root, current, MacOS: false);
        }

        var rig = RuntimeManager.Published(RuntimeManager.LaunchFolder(host.Root), "rig", windows: false);
        var exists = File.Exists(rig);
        var launch = new LaunchCopy(rig, exists, exists ? Read(() => RuntimeManager.ReadInstalled(RuntimeManager.LaunchFolder(host.Root)).Sha) : null, exists && signing.Stable(rig));
        var agents = Read(() => RuntimeDoctor.InstalledAgents(mac.AgentsDir, LaunchdJobsAgent.Label)) ?? [];
        return new RuntimeFacts(host.Root, current, MacOS: true, signing.State(), launch, agents);
    }

    private static T? Read<T>(Func<T?> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    // Adds what the production web host answered, on every platform: it runs from a copy wherever it is installed.
    private async Task<RuntimeFacts> WithWebAsync(RuntimeFacts facts, CancellationToken cancellationToken) =>
        host.ReadWeb is { } read ? facts with { Web = await read(cancellationToken).ConfigureAwait(false) } : facts;

    // Adds the launch copy's Accessibility trust, asked through the non-prompting `--check` job. Only a current launch copy
    // is asked: an older build may not have the command.
    private async Task<RuntimeFacts> WithAccessibilityAsync(RuntimeFacts facts, CancellationToken cancellationToken)
    {
        if (host.Mac is not { } mac || facts.Launch is not { Exists: true } launch || !RuntimeDoctor.LaunchCurrent(facts))
        {
            return facts;
        }

        var answer = await HandoffAsync(mac, launch.Rig, AccessibilityHandoff.CheckMode, CheckWait, cancellationToken).ConfigureAwait(false);
        return facts with { Accessibility = answer.State, AccessibilityDetail = answer.Detail, LingeringJob = answer.Lingering };
    }

    // From a terminal, has macOS ask on the launch copy's behalf and waits for the switch; otherwise says how to.
    private async Task<AccessibilityAnswer> RequestAccessibilityAsync(RuntimeMac mac, string rig, CancellationToken cancellationToken)
    {
        if (!mac.Interactive())
        {
            await output.WriteLineAsync("Accessibility: the launch copy is not trusted; rerun `rig runtime install` from a terminal and macOS will ask.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return new(AccessibilityState.Untrusted, string.Empty, null);
        }

        await output.WriteLineAsync(
            $"Accessibility: asking macOS for {rig}, from a rig launchd starts so the request names it rather than this terminal.".AsMemory(),
            cancellationToken).ConfigureAwait(false);
        var asked = await HandoffAsync(mac, rig, AccessibilityHandoff.PromptMode, CheckWait, cancellationToken).ConfigureAwait(false);

        // Only a job that answered "not trusted" showed the dialog; one that gave no verdict asked nobody, so waiting is futile.
        var answer = asked;
        if (asked.State == AccessibilityState.Untrusted)
        {
            var waited = await AwaitGrantAsync(mac, rig, cancellationToken).ConfigureAwait(false);
            answer = waited with { Lingering = waited.Lingering ?? asked.Lingering };
        }

        await output.WriteLineAsync(
            (answer.State == AccessibilityState.Trusted
                ? "Accessibility: granted."
                : $"Accessibility: not granted yet. Switch rig on in System Settings > Privacy & Security > Accessibility (`open \"{AccessibilitySettings}\"`).").AsMemory(),
            cancellationToken).ConfigureAwait(false);
        return answer;
    }

    // Waits for the switch by asking a fresh --check job every Recheck, or at once when Enter is pressed, until rig is
    // trusted or PromptWait runs out. macOS caches a process's trust for its life, so only a new process sees the grant.
    // The terminal is read on its own thread, so the wait never blocks on it; at end of input it waits on the clock alone.
    // No wait or check runs past PromptWait, and a lingering job reported by any check is kept, not cleared by a later one.
    private async Task<AccessibilityAnswer> AwaitGrantAsync(RuntimeMac mac, string rig, CancellationToken cancellationToken)
    {
        await output.WriteLineAsync(
            ($"Accessibility: click Open System Settings and switch rig on, then press Enter "
            + $"(or wait; checking every {mac.Recheck.TotalSeconds:0}s for up to {mac.PromptWait.TotalSeconds:0}s).").AsMemory(),
            cancellationToken).ConfigureAwait(false);
        var until = host.Clock.GetUtcNow() + mac.PromptWait;
        var enter = ReadLineAsync(mac.Input);
        var answer = new AccessibilityAnswer(AccessibilityState.Untrusted, string.Empty, null);
        while (until - host.Clock.GetUtcNow() is var remaining && remaining > TimeSpan.Zero)
        {
            using var tick = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var delay = Task.Delay(remaining < mac.Recheck ? remaining : mac.Recheck, host.Clock, tick.Token);
            Task[] waits = enter is null ? [delay] : [delay, enter];
            var woke = await Task.WhenAny(waits).ConfigureAwait(false);
            await tick.CancelAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (woke == enter)
            {
                var line = await enter.ConfigureAwait(false);
                enter = line is null ? null : ReadLineAsync(mac.Input);
                if (line is null)
                {
                    continue;
                }
            }

            var left = until - host.Clock.GetUtcNow();
            if (left <= TimeSpan.Zero)
            {
                break;
            }

            var next = await HandoffAsync(mac, rig, AccessibilityHandoff.CheckMode, left < CheckWait ? left : CheckWait, cancellationToken).ConfigureAwait(false);
            answer = next with { Lingering = next.Lingering ?? answer.Lingering };
            if (answer.State == AccessibilityState.Trusted)
            {
                return answer;
            }
        }

        return answer;
    }

    // One line of the terminal, read on a dedicated background thread: Console.In blocks, even through its async methods,
    // and a pool thread parked on it would starve the pool. A closed or failed terminal reads as end of input.
    private static Task<string?> ReadLineAsync(TextReader input)
    {
        var line = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Thread(() =>
        {
            try
            {
                line.SetResult(input.ReadLine());
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                line.SetResult(null);
            }
        })
        {
            IsBackground = true,
            Name = "rig-terminal",
        };
        reader.Start();
        return line.Task;
    }

    private async Task<AccessibilityAnswer> HandoffAsync(RuntimeMac mac, string rig, string mode, TimeSpan deadline, CancellationToken cancellationToken)
    {
        try
        {
            var spec = mac.LaunchSpec();
            var handoff = new AccessibilityHandoff(await mac.Launchd(cancellationToken).ConfigureAwait(false), host.Clock, mac.Poll);
            var report = await handoff.RunAsync(rig, mode, spec.WorkingDirectory, spec.Environment, spec.LogDir, deadline, cancellationToken).ConfigureAwait(false);
            var (state, detail) = report.Trusted switch
            {
                true => (AccessibilityState.Trusted, string.Empty),
                false => (AccessibilityState.Untrusted, string.Empty),
                _ when report.Exited => (AccessibilityState.NoAnswer, $"it exited without one. {report.Output.Trim()}".Trim()),
                _ => (AccessibilityState.NoAnswer, $"nothing within {deadline.TotalSeconds:0}s. {report.Output.Trim()}".Trim()),
            };
            return new(state, detail, report.Lingering);
        }
        catch (Exception error) when (error is ProcException or IOException or UnauthorizedAccessException)
        {
            return new(AccessibilityState.NoAnswer, error.Message, null);
        }
    }

    // Points each installed rig agent that starts another copy, or starts in one install prunes, at the launch copy, program
    // and working folder in one write. A loaded agent is reloaded; one the user unloaded only has its plist changed, so this
    // never starts an agent that was stopped.
    private async Task RepointAsync(RuntimeMac mac, RuntimeFacts facts, CancellationToken cancellationToken)
    {
        if (facts.Launch is not { Exists: true })
        {
            return;
        }

        var due = (facts.Agents ?? [])
            .Select(agent => (Agent: agent, Program: RuntimeDoctor.Target(agent, host.Root, launchExists: true), Folder: RuntimeDoctor.WorkingTarget(agent, host.Root)))
            .Where(pair => pair.Program is not null || pair.Folder is not null)
            .ToList();
        if (due.Count == 0)
        {
            return;
        }

        var launchd = await mac.Launchd(cancellationToken).ConfigureAwait(false);
        foreach (var (agent, program, folder) in due)
        {
            var target = (program, folder) switch
            {
                (null, _) => $"the working folder {folder}",
                (_, null) => program,
                _ => $"{program}, starting in {folder}",
            };
            try
            {
                if (RuntimeDoctor.Repoint(await File.ReadAllTextAsync(agent.Plist, cancellationToken).ConfigureAwait(false), program, folder) is not { } updated)
                {
                    await output.WriteLineAsync($"Left {agent.Label} alone: its plist has no ProgramArguments or WorkingDirectory to change.".AsMemory(), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var bytes = new UTF8Encoding(false).GetBytes(updated);
                if (await launchd.LoadedAsync(agent.Label, cancellationToken).ConfigureAwait(false))
                {
                    await launchd.LoadAsync(agent.Plist, bytes, cancellationToken).ConfigureAwait(false);
                    await output.WriteLineAsync($"Pointed {agent.Label} at {target} and reloaded it.".AsMemory(), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await File.WriteAllBytesAsync(agent.Plist, bytes, cancellationToken).ConfigureAwait(false);
                    await output.WriteLineAsync($"Pointed {agent.Label} at {target}; it is not loaded, so it starts there when it next loads.".AsMemory(), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is ProcException or IOException or UnauthorizedAccessException)
            {
                await output.WriteLineAsync($"Could not point {agent.Label} at the launch copy: {error.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // Creates and trusts the identity while a person is here, then signs twice so any keychain question is answered now,
    // not mid-install. Never replaces an existing certificate.
    private bool SetUpSigning(CodeSigning signing)
    {
        try
        {
            var state = signing.State();
            if (state == SigningState.Missing)
            {
                output.WriteLine($"Signing: creating \"{CodeSigning.Identity}\" in {signing.Keychain}");
                signing.Create(CertificatePath);
                state = signing.State();
            }

            if (state == SigningState.Untrusted)
            {
                if (!File.Exists(CertificatePath) && !signing.Export(CertificatePath))
                {
                    output.WriteLine($"Signing setup failed: the certificate is listed but could not be exported to {CertificatePath}.");
                    return false;
                }

                output.WriteLine("Signing: trusting it for code signing only; macOS asks for your password.");
                var refused = signing.Trust(CertificatePath);
                if (refused.Length > 0)
                {
                    output.WriteLine($"Signing setup failed: {refused}");
                    return false;
                }

                state = signing.State();
            }

            if (state != SigningState.Ready)
            {
                output.WriteLine($"Signing setup failed: codesign still does not accept \"{CodeSigning.Identity}\" ({state}).");
                return false;
            }

            output.WriteLine("Signing: a trial signature. If macOS asks whether codesign may use the key, click Always Allow. "
                + "Allow lets this one signature through and every later install waits on the same question.");
            var trial = TrialSign(signing);
            if (trial.Length > 0)
            {
                output.WriteLine($"Signing setup failed: a trial signature did not hold: {trial}");
                return false;
            }

            // A second signature shows whether the answer stuck: it should pass without a dialog.
            output.WriteLine("Signing once more: this one should not ask. If it does, click Always Allow this time.");
            var again = TrialSign(signing);
            if (again.Length > 0)
            {
                output.WriteLine($"Signing setup failed: the second trial signature did not hold: {again}");
                return false;
            }

            output.WriteLine($"Signing: \"{CodeSigning.Identity}\" is ready and the trial signature holds.");
            return true;
        }
        catch (Exception error) when (error is RuntimeInstallException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            output.WriteLine($"Signing setup failed: {error.Message}");
            return false;
        }
    }

    // The launchd-started half of the Accessibility check: the job's own process answers, so TCC sees the launch copy.
    private async Task<int> AccessibilityAsync(bool prompt, bool check, CancellationToken cancellationToken)
    {
        if (host.Mac is not { } mac)
        {
            await output.WriteLineAsync("Accessibility is a macOS permission; nothing to do here.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 0;
        }

        if (check)
        {
            await output.WriteLineAsync(AccessibilityHandoff.ResultLine(mac.Trust.Trusted()).AsMemory(), cancellationToken).ConfigureAwait(false);
            return 0;
        }

        if (prompt)
        {
            return await Prompt(mac, cancellationToken).ConfigureAwait(false);
        }

        await output.WriteLineAsync("This is what launchd runs for `rig runtime doctor` and `rig runtime install`; run those instead.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return 1;
    }

    // Runs as the launchd job: prompts once and reports at once. It never waits for the switch: macOS caches a process's
    // trust for its life, so this process would not see the grant; install checks again from fresh processes instead.
    private async Task<int> Prompt(RuntimeMac mac, CancellationToken cancellationToken)
    {
        await output.WriteLineAsync(AccessibilityHandoff.ResultLine(mac.Trust.Prompt()).AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    // Signs a scratch copy of a system binary while the user is here, so any keychain prompt appears now, not mid-install.
    private static string TrialSign(CodeSigning signing)
    {
        var scratch = Path.Join(Path.GetTempPath(), $"rig-signing-trial-{Guid.NewGuid():N}");
        try
        {
            File.Copy("/usr/bin/true", scratch);
            var failure = signing.Sign(scratch);
            return failure.Length > 0 ? failure : signing.Stable(scratch) ? "" : "codesign reports a hash-based requirement";
        }
        finally
        {
            File.Delete(scratch);
        }
    }

    // Copies state from the app-data folder's pre-rename name, so the first install into the renamed folder keeps rig.db,
    // the jobs state and the logs. The old folder and its runtime copies stay until the tasks no longer use them.
    // TODO(2027-01-31): delete with the rest of the shared-utilities -> rig migration (AppDataMigration, the legacy task names) once every machine has run `rig runtime install` and `rig jobs install`.
    private void ReportMigration()
    {
        if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(host.Root)) is not { } appData)
        {
            return;
        }

        var result = AppDataMigration.CopyLegacy(appData);
        if (result.Legacy is null || result.Copied.Count == 0 && result.Failed.Count == 0)
        {
            return;
        }

        output.WriteLine($"Copied from {result.Legacy}: {string.Join(", ", result.Copied)}");
        if (result.Kept.Count > 0)
        {
            output.WriteLine($"Kept (already in {appData}): {string.Join(", ", result.Kept)}");
        }

        foreach (var failure in result.Failed)
        {
            output.WriteLine($"Not copied: {failure}");
        }

        output.WriteLine($"Run `rig jobs install` next to move the scheduled tasks; then {result.Legacy} can be deleted.");
    }

    internal void ReportShim()
    {
        var path = RigShim.PathFor(host.Home, host.Windows);
        var shown = path.Replace('\\', '/');
        try
        {
            switch (RigShim.Install(path, host.Root, host.Windows))
            {
                case ShimOutcome.Written:
                    output.WriteLine($"rig on PATH: {shown} runs the current copy");
                    break;
                case ShimOutcome.Unchanged:
                    output.WriteLine($"rig on PATH: {shown}");
                    break;
                default:
                    output.WriteLine($"Left {shown} alone: rig did not write it, so `rig` may not be this copy.");
                    break;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"rig on PATH: could not write {shown}: {error.Message}");
        }
    }

    // The repo to install from: the explicit one, this checkout when it is not a runtime copy, or the one last installed from.
    private string? ResolveRepo(string? explicitRepo)
    {
        if (explicitRepo is not null)
        {
            return explicitRepo;
        }

        var manager = Manager;
        if (!RuntimeManager.RunningCopy(host.Checkout, host.Root) && FindCheckout(host.Checkout) is { } checkout)
        {
            return checkout;
        }

        return manager.ReadState().Repo is { Length: > 0 } recorded ? recorded : null;
    }

    // The rig checkout containing `start`: its pyproject.toml names the project.
    internal static string? FindCheckout(string start)
    {
        for (var directory = Path.GetFullPath(start); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            var pyproject = Path.Join(directory, "pyproject.toml");
            if (!File.Exists(pyproject))
            {
                continue;
            }

            var text = File.ReadAllText(pyproject);
            if (text.Contains("name = \"rig\"", StringComparison.Ordinal) || text.Contains("name = \"shared-utilities\"", StringComparison.Ordinal))
            {
                return directory;
            }
        }

        return null;
    }

    /// <summary>What one Accessibility handoff found.</summary>
    /// <param name="State">The launch copy's trust.</param>
    /// <param name="Detail">What the job wrote when it gave no verdict.</param>
    /// <param name="Lingering">The job's label when its bootout did not finish in time.</param>
    private sealed record AccessibilityAnswer(AccessibilityState State, string Detail, string? Lingering);
}
