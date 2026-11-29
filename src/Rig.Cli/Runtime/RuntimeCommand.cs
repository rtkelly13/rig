using System.CommandLine;
using System.Text.Json;
using Rig.Core.Jobs;
using Rig.Core.Processes;
using Rig.Core.Roots;
using Rig.Core.Runtime;
using Rig.Core.Services;

namespace Rig.Cli.Runtime;

/// <summary>Where <c>rig runtime</c> keeps its copies and which checkout it installs from.</summary>
/// <param name="Root">The runtime folder, normally <c>&lt;app data&gt;/runtime</c>.</param>
/// <param name="Checkout">The checkout this CLI runs from, or the runtime copy it runs from.</param>
/// <param name="Home">The home folder the <c>rig</c> shim goes under.</param>
/// <param name="Windows">Whether the shim is <c>rig.cmd</c> and links are junctions.</param>
/// <param name="Proc">Runs git, uv, dotnet and the copy's own checks.</param>
/// <param name="Clock">The clock <c>installed.json</c> stamps its time with.</param>
/// <param name="MacOS">Whether copies are signed with the local identity and cloned to the fixed launch folder.</param>
/// <param name="Mac">What <c>runtime accessibility</c> needs on macOS; null elsewhere.</param>
internal sealed record RuntimeHost(string Root, string Checkout, string Home, bool Windows, IProc Proc, TimeProvider Clock, bool MacOS = false, RuntimeMac? Mac = null);

/// <summary>What <c>rig runtime accessibility</c> uses on macOS.</summary>
/// <param name="Launchd">Resolves the user's GUI launchd domain, once it is needed.</param>
/// <param name="LaunchSpec">What the tick agent starts: the launch folder's rig, its folder and its variables.</param>
/// <param name="Trust">Asks this process's own Accessibility trust; only the launchd-started rig calls it.</param>
/// <param name="Poll">How often a wait looks again.</param>
/// <param name="PromptWait">How long <c>--prompt</c> waits for the user to switch rig on.</param>
internal sealed record RuntimeMac(
    Func<CancellationToken, Task<Launchd>> Launchd,
    Func<JobsAgentSpec> LaunchSpec,
    IAccessibilityTrust Trust,
    TimeSpan Poll,
    TimeSpan PromptWait);

/// <summary>
/// <c>rig runtime</c>: the pinned copy of one commit that the scheduled tasks run from. Exit codes: 0 success, 1 the install, rollback or
/// status failed, 2 there is no checkout to install from.
/// </summary>
/// <param name="host">Where the copies live and which checkout they come from.</param>
/// <param name="output">Where the report goes.</param>
internal sealed class RuntimeCommand(RuntimeHost host, TextWriter output)
{
    /// <summary>Where Accessibility lives in System Settings, for <c>open</c>.</summary>
    internal const string AccessibilitySettings = "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility";

    // The default report only reads trust, so launchd's job answers at once.
    private static readonly TimeSpan CheckWait = TimeSpan.FromSeconds(30);

    // Beyond the prompt's own wait: launchd starting the job, and rig starting.
    private static readonly TimeSpan HandoffSlack = TimeSpan.FromSeconds(30);

    /// <summary>The <c>runtime</c> command, with install, rollback and status.</summary>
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
            + "The copy it replaces is kept for rollback.") { installRef, repo, fetch, noFetch };
        install.SetAction(parsed => Install(parsed.GetValue(installRef)!, parsed.GetValue(repo), !parsed.GetValue(noFetch)));

        var rollback = new Command("rollback", "Point the scheduled tasks back at the previous copy (and keep the current one as the new previous).");
        rollback.SetAction(_ => Rollback());

        var signingSetup = new Command(
            "signing-setup",
            "macOS: create the local code-signing certificate and trust it for code signing, so each install's rig keeps the same "
            + "signature and an Accessibility grant survives reinstalls. Run it yourself: macOS asks for your password once. "
            + "Safe to rerun; it never replaces the certificate, since a new one means granting again.");
        signingSetup.SetAction(_ => SigningSetup());

        var request = new Option<bool>("--request")
        {
            Description = "Ask macOS to add the launch folder's rig to Accessibility and offer to open System Settings. "
                + "The request comes from a rig launchd starts, so the grant lands on that rig, not on this terminal.",
        };
        var prompt = new Option<bool>("--prompt")
        {
            Description = "Prompt as this process and wait for the grant; what --request has launchd run.",
            Hidden = true,
        };
        var check = new Option<bool>("--check")
        {
            Description = "Report this process's own trust; what the default report has launchd run.",
            Hidden = true,
        };
        var accessibility = new Command(
            "accessibility",
            "macOS: whether the launch folder's rig, the one the jobs agent starts, has Accessibility, and which binary needs it. "
            + "Exit codes: 0 trusted, 1 not trusted or the check failed. Scheduled ticks never prompt; --request is the only way rig asks.")
        {
            request,
            prompt,
            check,
        };
        accessibility.SetAction((parsed, cancellationToken) =>
            Accessibility(parsed.GetValue(request), parsed.GetValue(prompt), parsed.GetValue(check), cancellationToken));

        return new Command("runtime", "The pinned copy of this repo that the scheduled tasks run from.")
        {
            status,
            install,
            rollback,
            signingSetup,
            accessibility,
        };
    }

    private static Option<string> RefOption(string description) =>
        new("--ref") { Description = description, DefaultValueFactory = _ => "origin/main" };

    private RuntimeManager Manager => new(host.Proc, host.Root, host.Clock, Signing, fixedLaunch: host.MacOS);

    private CodeSigning? Signing => host.MacOS ? new CodeSigning(host.Proc, host.Home) : null;

    /// <summary>Where the public certificate is kept for trusting: beside the runtime folder, in app data.</summary>
    private string CertificatePath => Path.Join(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(host.Root)) ?? host.Root, "signing", "rig-code-signing.pem");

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

    private int Install(string refName, string? explicitRepo, bool fetch)
    {
        try
        {
            if (ResolveRepo(explicitRepo) is not { } repo)
            {
                output.WriteLine("No repo to install from: pass --repo <rig checkout>.");
                return 2;
            }

            ReportMigration();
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
            return ReportSigning(result, sha);
        }
        catch (Exception error) when (error is RuntimeInstallException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            output.WriteLine($"Install failed: {error.Message}");
            return 1;
        }
    }

    // The identity exists but did not sign: the copy is installed, yet the launch folder is not what it should be, so the
    // install exits 1 rather than leave a grant silently tied to an old build or lost to an ad-hoc one.
    private int ReportSigning(RuntimeInstallResult result, string sha)
    {
        if (result.SigningProblem is not { } problem)
        {
            return 0;
        }

        output.WriteLine(result.KeptLaunch is { } kept
            ? $"Installed {sha}, but signing failed, so the launch folder still runs {kept}: {problem}"
            : $"Installed {sha}, but signing failed, so the launch folder runs an ad-hoc build macOS treats as a new program: {problem}");
        output.WriteLine("Answer the keychain prompt with Always Allow (or rerun `rig runtime signing-setup`), then rerun `rig runtime install`.");
        return 1;
    }

    private int Rollback()
    {
        try
        {
            var state = Manager.Rollback(line => output.WriteLine(line));
            output.WriteLine($"Current: {state.Current} (previous: {state.Previous})");
            return 0;
        }
        catch (Exception error) when (error is RuntimeInstallException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            output.WriteLine($"Rollback failed: {error.Message}");
            return 1;
        }
    }

    private int SigningSetup()
    {
        if (Signing is not { } signing)
        {
            output.WriteLine("Code signing is only needed on macOS; nothing to do.");
            return 0;
        }

        try
        {
            var state = signing.State();
            if (state == SigningState.Missing)
            {
                output.WriteLine($"Creating \"{CodeSigning.Identity}\" in {signing.Keychain}");
                signing.Create(CertificatePath);
                state = signing.State();
            }

            if (state == SigningState.Untrusted)
            {
                if (!File.Exists(CertificatePath) && !signing.Export(CertificatePath))
                {
                    output.WriteLine($"Signing setup failed: the certificate is listed but could not be exported to {CertificatePath}.");
                    return 1;
                }

                output.WriteLine("Trusting it for code signing only: macOS asks for your password.");
                var refused = signing.Trust(CertificatePath);
                if (refused.Length > 0)
                {
                    output.WriteLine($"Signing setup failed: {refused}");
                    return 1;
                }

                state = signing.State();
            }

            if (state != SigningState.Ready)
            {
                output.WriteLine($"Signing setup failed: codesign still does not accept \"{CodeSigning.Identity}\" ({state}).");
                return 1;
            }

            output.WriteLine($"Identity ready: \"{CodeSigning.Identity}\"");
            output.WriteLine("Trial signing: if macOS asks whether codesign may use the key, click Always Allow. "
                + "Allow lets this one signature through and every later install waits on the same question.");
            var trial = TrialSign(signing);
            if (trial.Length > 0)
            {
                output.WriteLine($"Signing setup failed: a trial signature did not hold: {trial}");
                return 1;
            }

            // A second signature shows whether the answer stuck: it should pass without a dialog.
            output.WriteLine("Signing once more: this one should not ask. If it does, click Always Allow this time.");
            var again = TrialSign(signing);
            if (again.Length > 0)
            {
                output.WriteLine($"Signing setup failed: the second trial signature did not hold: {again}");
                return 1;
            }

            output.WriteLine("Trial signature holds: the requirement names the certificate, not the build.");
            output.WriteLine($"Next: `rig runtime install` signs the copy and clones it to {RuntimeManager.LaunchFolder(host.Root)}; "
                + "launch agents that need Accessibility start rig from there, and you grant it once.");
            return 0;
        }
        catch (Exception error) when (error is RuntimeInstallException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            output.WriteLine($"Signing setup failed: {error.Message}");
            return 1;
        }
    }

    private async Task<int> Accessibility(bool request, bool prompt, bool check, CancellationToken cancellationToken)
    {
        if (host.Mac is not { } mac)
        {
            await output.WriteLineAsync("Accessibility is a macOS permission; nothing to do here.", cancellationToken).ConfigureAwait(false);
            return 0;
        }

        if (check)
        {
            await output.WriteLineAsync(AccessibilityHandoff.ResultLine(mac.Trust.Trusted()), cancellationToken).ConfigureAwait(false);
            return 0;
        }

        if (prompt)
        {
            return await Prompt(mac, cancellationToken).ConfigureAwait(false);
        }

        var spec = mac.LaunchSpec();
        if (!File.Exists(spec.Rig))
        {
            await output.WriteLineAsync($"No launch copy at {spec.Rig}: run `rig runtime install` first.", cancellationToken).ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync($"Binary: {spec.Rig}", cancellationToken).ConfigureAwait(false);
        if (Signing?.Stable(spec.Rig) != true)
        {
            await output.WriteLineAsync("It is not signed with the local identity, so a grant lasts only until the next install: "
                + "run `rig runtime signing-setup`, then `rig runtime install`.", cancellationToken).ConfigureAwait(false);
        }

        if (StaleLaunch() is { } stale)
        {
            await output.WriteLineAsync($"The launch folder runs {stale.Launched}, not the current copy {stale.Current}; a build from before "
                + "this command cannot answer it. Fix signing (`rig runtime signing-setup`), then rerun `rig runtime install`.", cancellationToken).ConfigureAwait(false);
        }

        if (request)
        {
            await output.WriteLineAsync("Asking macOS from a rig that launchd starts, so the request names that rig rather than this terminal. "
                + "When the dialog appears, click Open System Settings and switch rig on.", cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var handoff = new AccessibilityHandoff(await mac.Launchd(cancellationToken).ConfigureAwait(false), host.Clock, mac.Poll);
            var deadline = request ? mac.PromptWait + HandoffSlack : CheckWait;
            var report = await handoff.RunAsync(
                spec.Rig, request ? "--prompt" : "--check", spec.WorkingDirectory, spec.Environment, spec.LogDir, deadline, cancellationToken).ConfigureAwait(false);
            return ReportAccessibility(report, request, deadline);
        }
        catch (Exception error) when (error is ProcException or IOException or UnauthorizedAccessException)
        {
            await output.WriteLineAsync($"Accessibility check failed: {error.Message}", cancellationToken).ConfigureAwait(false);
            return 1;
        }
    }

    // A launch folder kept on an older build after a signing failure: it may predate `runtime accessibility` itself.
    private (string Launched, string Current)? StaleLaunch()
    {
        try
        {
            var current = Manager.ReadState().Current;
            var launched = RuntimeManager.ReadInstalled(RuntimeManager.LaunchFolder(host.Root)).Sha;
            return current is { Length: > 0 } && launched is { Length: > 0 } && !launched.StartsWith(current, StringComparison.Ordinal)
                ? (launched[..Math.Min(launched.Length, RuntimeManager.ShortShaLength)], current)
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private int ReportAccessibility(AccessibilityReport report, bool request, TimeSpan deadline)
    {
        switch (report.Trusted)
        {
            case true:
                output.WriteLine("Trusted: it has Accessibility.");
                return 0;
            case false when request:
                output.WriteLine("Not trusted yet. In System Settings > Privacy & Security > Accessibility, switch rig on "
                    + $"(`open \"{AccessibilitySettings}\"` opens it), then run `rig runtime accessibility` to check.");
                return 1;
            case false:
                output.WriteLine("Not trusted: it needs Accessibility. Run `rig runtime accessibility --request`; scheduled ticks never ask.");
                return 1;
            default:
                output.WriteLine($"No answer from the launchd job within {deadline.TotalSeconds:0}s.");
                if (report.Output.Trim() is { Length: > 0 } text)
                {
                    output.WriteLine(text);
                }

                return 1;
        }
    }

    // Runs as the launchd job: prompts once, then waits for the switch so the verdict reflects the user's answer.
    private async Task<int> Prompt(RuntimeMac mac, CancellationToken cancellationToken)
    {
        if (mac.Trust.Prompt())
        {
            await output.WriteLineAsync(AccessibilityHandoff.ResultLine(true), cancellationToken).ConfigureAwait(false);
            return 0;
        }

        await output.WriteLineAsync($"Asked macOS; waiting up to {mac.PromptWait.TotalSeconds:0}s for rig to be switched on.", cancellationToken).ConfigureAwait(false);
        var until = host.Clock.GetUtcNow() + mac.PromptWait;
        while (!mac.Trust.Trusted() && host.Clock.GetUtcNow() < until)
        {
            await Task.Delay(mac.Poll, host.Clock, cancellationToken).ConfigureAwait(false);
        }

        await output.WriteLineAsync(AccessibilityHandoff.ResultLine(mac.Trust.Trusted()), cancellationToken).ConfigureAwait(false);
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
}
