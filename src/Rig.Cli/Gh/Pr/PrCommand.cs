#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rig.Cli.Commands;
using Rig.Core.Processes;
using Rig.Core.Text;

namespace Rig.Cli.Gh.Pr;

/// <summary>Queues a squash auto-merge on the PR: <c>gh pr merge &lt;n&gt; --auto --squash</c>.</summary>
internal delegate Task<Ran> AutoMerger(RepoSlug repo, int number, CancellationToken cancellationToken);

/// <summary>
/// <c>rig gh pr wait|land</c>: wait for a pull request to land, and stop with the reason as soon as it cannot. Exit
/// codes: 0 merged, 1 blocked (someone has to act), 2 GitHub could not be read or the merge could not be queued, 3 timed
/// out while the PR was still moving. Progress goes to standard error, the final report to standard output.
/// </summary>
/// <summary>The pull request a <c>rig gh pr</c> command acts on.</summary>
internal sealed record PrTarget(RepoSlug Repo, int Number);

internal sealed partial class PrCommand(
    LandingGitHub github, OriginReader origin, AutoMerger merge, LandingWait waiter, TextWriter output, TextWriter error)
{
    /// <summary>The guide both commands point at.</summary>
    public const string Guide = "docs/git/waiting-for-a-pr.md";

    private const string Stops = """
        Stops at once, exit 1, with one of these reasons:
          check_failed              a required check failed or was cancelled
          unresolved_threads        review threads are open and the rules require them resolved; lists them
          changes_requested         a reviewer asked for changes
          review_required           a required review has not been given
          conflicts                 the branch conflicts with its base
          draft, closed             the PR is a draft, or was closed without merging

        Stops, exit 1, once the state has lasted --settle:
          blocked, behind           BLOCKED or BEHIND with no check pending and none of the causes above
          auto_merge_off            auto-merge is off and it is not in the merge queue, even if checks still run
          removed_from_merge_queue  it was in the merge queue and left without merging

        While it waits, stderr gets one line each time what it waits on changes: the running checks, the
        required checks that have not reported yet (reason checks_not_reported), the merge-queue position.
        It looks again 5s after a change, slowing to every 60s while nothing changes; each line names the
        real gap, and a "still ..." line repeats every 5m while nothing changes. Required checks unreported
        for 5m with nothing running get a hint that GitHub Actions may not have dispatched them.

        Exit codes:
          0  merged
          1  blocked: someone has to act, and the reason says what
          2  GitHub could not be read{0}
          3  --timeout passed while it was still moving
        """;

    private const string WaitNotes = """
        Use this instead of a loop over `gh pr view` or `gh pr checks --watch`. Those wait for ever on a PR that is
        blocked by anything other than a failed check, such as an unresolved review thread. Read-only.


        """ + Stops + """


        Examples:
          rig gh pr wait 141                           this clone's PR 141
          rig gh pr wait 141 --repo owner/name --json  one JSON report on stdout, for an agent
          rig gh pr wait 141 --timeout 0               look once: can this land as it stands?

        Guide: 
        """ + Guide;

    private const string LandNotes = """
        The one command for "merge this when it is ready". It runs `gh pr merge <PR> --auto --squash`, then waits as
        `rig gh pr wait` does. It skips the queueing when the PR is already merged, has auto-merge on or is in the
        merge queue. Branch protection still gates the merge. It refuses a PR whose base is not the default branch:
        pull request CI runs only there, so a stacked PR lands once the PRs below it have.

        It merges, so it never guesses the repository from this clone's origin: name it with --repo, or give the
        PR's URL (what `gh pr create` prints) in place of the number.


        """ + Stops + """


        Examples:
          rig gh pr land 141 --repo owner/name
          rig gh pr land https://github.com/owner/name/pull/141
          rig gh pr land 141 --repo owner/name --json

        Guide:
        """ + Guide;

    private const string MissingRepo = """
        rig gh pr land merges, so it does not guess the repository from this clone's origin. Name it either way:
          rig gh pr land <number> --repo owner/name
          rig gh pr land https://github.com/owner/name/pull/<number>
        """;

    /// <summary>The real <see cref="AutoMerger"/>, through <paramref name="proc"/>.</summary>
    public static AutoMerger GhMerge(IProc proc) => (repo, number, cancellationToken) =>
        proc.RunAsync(
            new ProcRequest(["gh", "pr", "merge", number.ToString(CultureInfo.InvariantCulture), "--auto", "--squash", "--repo", repo.FullName])
            {
                Timeout = GhApi.DefaultTimeout,
            },
            cancellationToken);

    /// <summary>Seconds in <c>45m</c>, <c>2h</c> or <c>90s</c>; a bare number is minutes. Null when <paramref name="text"/> is none of those.</summary>
    public static TimeSpan? ParseDuration(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var found = Duration().Match(text);
        if (!found.Success || !int.TryParse(found.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            return null;
        }

        return found.Groups["unit"].Value switch
        {
            "s" => TimeSpan.FromSeconds(n),
            "h" => TimeSpan.FromHours(n),
            _ => TimeSpan.FromMinutes(n),
        };
    }

    /// <summary>
    /// The PR <c>land</c> acts on: a number with <c>--repo owner/name</c>, or a PR URL, with or without a <c>--repo</c> that
    /// agrees with it. Never the clone's origin. On failure the target is null and the problem says why.
    /// </summary>
    public static (PrTarget? Target, string Problem) LandTarget(string pr, string? repo)
    {
        ArgumentNullException.ThrowIfNull(pr);
        var named = repo is null ? null : RepoSlug.FromPath(repo);
        if (repo is not null && named is null)
        {
            return (null, $"Cannot tell which repo: pass --repo owner/name ({QuotedText.Str(repo)} is not one)");
        }

        if (int.TryParse(pr, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
        {
            return named is null ? (null, MissingRepo.TrimEnd()) : (new PrTarget(named, number), string.Empty);
        }

        if (PullUrl(pr) is not { } fromUrl)
        {
            return (null, $"Expected a pull request number or URL such as https://github.com/owner/name/pull/123, not {QuotedText.Str(pr)}");
        }

        if (named is not null && named.Key != fromUrl.Repo.Key)
        {
            return (null, $"--repo {named} does not match the repo in the PR URL, {fromUrl.Repo}: drop --repo or make them agree");
        }

        return (fromUrl, string.Empty);
    }

    /// <summary>The repo and number in <c>https://github.com/owner/name/pull/123</c> (trailing segments such as <c>/files</c> allowed), or null.</summary>
    private static PrTarget? PullUrl(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !RepoSlug.GitHubHosts.Contains(uri.Host.ToLowerInvariant()))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Trim('/').Split('/');
        if (segments.Length < 4 || segments[2] != "pull"
            || !int.TryParse(segments[3], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0)
        {
            return null;
        }

        return RepoSlug.FromPath($"{segments[0]}/{segments[1]}") is { } slug ? new PrTarget(slug, number) : null;
    }

    /// <summary>The <c>rig gh pr</c> command group.</summary>
    public Command Build()
    {
        var pr = new Command("pr", "Land a pull request: wait for the merge, and stop with the reason as soon as it cannot happen.");
        pr.Subcommands.Add(BuildCommand(
            "wait",
            "Wait for the PR to merge, or stop with the reason as soon as it cannot land without someone acting.",
            WaitNotes.Replace("{0}", string.Empty, StringComparison.Ordinal),
            queue: false));
        pr.Subcommands.Add(BuildCommand(
            "land",
            "Queue a squash auto-merge, then wait for the PR to merge or stop with the reason it cannot.",
            LandNotes.Replace("{0}", ", or the merge could not be queued", StringComparison.Ordinal),
            queue: true));
        return pr;
    }

    private NotedCommand BuildCommand(string name, string description, string notes, bool queue)
    {
        var repo = new Option<string?>("--repo")
        {
            Description = queue
                ? "owner/name; required unless the PR is given as a URL. Never taken from this clone's origin."
                : "owner/name; defaults to this clone's origin.",
        };
        var timeout = new Option<string>("--timeout")
        {
            Description = "Give up after this long: 45m, 2h, 90s; a bare number is minutes. 0 looks once and reports.",
            DefaultValueFactory = _ => "60m",
        };
        var settle = new Option<string>("--settle")
        {
            Description = "How long a state GitHub gives no cause for must last before the wait stops; GitHub lags between "
                + "the last check passing and merging.",
            DefaultValueFactory = _ => "30s",
        };
        var json = new Option<bool>("--json") { Description = "Print the final report as one JSON document on stdout." };
        var command = new NotedCommand(name, description, notes);
        Resolver resolve;
        if (queue)
        {
            var pr = new Argument<string>("pr") { Description = "Pull request number with --repo, or its URL: https://github.com/owner/name/pull/123." };
            command.Add(pr);
            resolve = (parsed, ct) => ResolveLandAsync(parsed.GetValue(pr)!, parsed.GetValue(repo), ct);
        }
        else
        {
            var pr = new Argument<int>("pr") { Description = "Pull request number." };
            command.Add(pr);
            resolve = async (parsed, ct) =>
                await GhTarget.ResolveAsync(parsed.GetValue(repo), origin, error, ct).ConfigureAwait(false) is { } slug
                    ? new PrTarget(slug, parsed.GetValue(pr))
                    : null;
        }

        command.Add(repo);
        command.Add(timeout);
        command.Add(settle);
        command.Add(json);
        command.SetAction((parsed, ct) => RunAsync(
            new Args(parsed.GetValue(timeout)!, parsed.GetValue(settle)!, parsed.GetValue(json), queue),
            ct2 => resolve(parsed, ct2),
            ct));
        return command;
    }

    private async Task<PrTarget?> ResolveLandAsync(string pr, string? repo, CancellationToken cancellationToken)
    {
        var (target, problem) = LandTarget(pr, repo);
        if (target is null)
        {
            await error.WriteLineAsync(problem, cancellationToken).ConfigureAwait(false);
        }

        return target;
    }

    private async Task<int> RunAsync(Args args, Func<CancellationToken, Task<PrTarget?>> resolve, CancellationToken cancellationToken)
    {
        if (ParseDuration(args.Timeout) is not { } timeout || ParseDuration(args.Settle) is not { } settle)
        {
            await error.WriteLineAsync("Expected a duration such as 45m, 2h or 90s for --timeout and --settle.", cancellationToken).ConfigureAwait(false);
            return (int)Outcome.Error;
        }

        if (await resolve(cancellationToken).ConfigureAwait(false) is not { Repo: var repo, Number: var number })
        {
            return (int)Outcome.Error;
        }

        var label = $"{repo}#{number.ToString(CultureInfo.InvariantCulture)}";
        Rules? rules = null;
        async Task<Observation> Observe(CancellationToken ct)
        {
            var seen = await github.ObserveAsync(repo, number, rules, ct).ConfigureAwait(false);
            rules = seen.Rules;
            return seen;
        }

        if (args.Queue && !await QueueAsync(repo, number, label, Observe, cancellationToken).ConfigureAwait(false))
        {
            return (int)Outcome.Error;
        }

        var result = await waiter.RunAsync(
            Observe,
            new Pace { Timeout = timeout, Settle = settle },
            tick => error.WriteLineAsync(Progress(label, tick)),
            cancellationToken).ConfigureAwait(false);
        var report = Report.Of(repo, number, result);
        if (args.Json)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(report, JsonOutputOptions.SnakeCaseIndented), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await PrintAsync(label, report).ConfigureAwait(false);
        }

        return (int)result.Outcome;
    }

    /// <summary>Queues auto-merge unless the PR already has it, is queued or is not open. False after a reported failure.</summary>
    private async Task<bool> QueueAsync(RepoSlug repo, int pr, string label, Observer observe, CancellationToken cancellationToken)
    {
        Snapshot first;
        try
        {
            first = (await observe(cancellationToken).ConfigureAwait(false)).Snapshot;
        }
        catch (GitHubException problem)
        {
            await error.WriteLineAsync(problem.Message, cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (first.State != "OPEN")
        {
            return true;
        }

        // A stacked PR lands only once it sits on the default branch: merging it into its parent's branch would skip the
        // CI that stacked PRs do not get (docs/git/stacked-pull-requests.md). Checked before the already-queued exemption,
        // because a merge someone else queued would skip that CI too.
        if (first.DefaultBranch.Length > 0 && first.Base != first.DefaultBranch)
        {
            var queued = first switch
            {
                { Queue: not null } => $" It is already in the merge queue for '{first.Base}': remove it from the queue on GitHub.",
                { AutoMerge: true } => $" Auto-merge into '{first.Base}' is already on: cancel it with `gh pr merge {pr.ToString(CultureInfo.InvariantCulture)} --repo {repo} --disable-auto`.",
                _ => string.Empty,
            };
            await error.WriteLineAsync(
                $"{label} is based on '{first.Base}', not '{first.DefaultBranch}': land the PRs below it first, then rebase it onto "
                + $"origin/{first.DefaultBranch} and push so its CI runs.{queued}",
                cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (first.Queue is not null || (first.AutoMerge && string.Equals(first.AutoMergeMethod, "SQUASH", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var ran = await merge(repo, pr, cancellationToken).ConfigureAwait(false);
        if (!ran.Ok)
        {
            var err = ran.Err.Trim();
            await error.WriteLineAsync($"Could not queue auto-merge: {(err.Length > 0 ? err : $"gh exited {ran.Code}")}", cancellationToken).ConfigureAwait(false);
            return false;
        }

        await error.WriteLineAsync($"{label}: queued squash auto-merge", cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task PrintAsync(string label, Report report)
    {
        var waited = Clock(TimeSpan.FromSeconds(report.WaitedSeconds));
        if (report.Outcome == "merged")
        {
            await output.WriteLineAsync($"{label}: merged after {waited}").ConfigureAwait(false);
            return;
        }

        if (report.Reason == Reason.GitHubError)
        {
            await error.WriteLineAsync($"{label}: {report.Message}").ConfigureAwait(false);
            return;
        }

        await output.WriteLineAsync($"{label}: {report.Outcome.ToUpperInvariant()} ({report.Reason}) after {waited}: {report.Message}")
            .ConfigureAwait(false);
        if (report.Reason != Reason.UnresolvedThreads)
        {
            return;
        }

        foreach (var thread in report.UnresolvedThreads)
        {
            await output.WriteLineAsync($"  {thread.Id}  {thread.Location}  @{thread.Author}").ConfigureAwait(false);
            await output.WriteLineAsync($"      {thread.Summary}").ConfigureAwait(false);
        }

        await output.WriteLineAsync(string.Create(
            CultureInfo.InvariantCulture,
            $"Resolve each once its fix is pushed: rig gh threads resolve {report.Pr} <thread> --sha <fix> --repo {report.Repo}"))
            .ConfigureAwait(false);
    }

    /// <summary>One progress line: a change, or a heartbeat that says how long nothing has changed. Both name the real pause.</summary>
    private static string Progress(string label, Tick tick) => tick.Unchanged > TimeSpan.Zero
        ? string.Create(
            CultureInfo.InvariantCulture,
            $"{label} [{Clock(tick.Elapsed)}] still {tick.Message} (unchanged for {Clock(tick.Unchanged)}; next look in {tick.NextPoll.TotalSeconds:0}s)")
        : string.Create(CultureInfo.InvariantCulture, $"{label} [{Clock(tick.Elapsed)}] {tick.Message} (next look in {tick.NextPoll.TotalSeconds:0}s)");

    private static string Clock(TimeSpan elapsed) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}");

    [GeneratedRegex(@"^\s*(?<n>\d+)\s*(?<unit>[smh]?)\s*$")]
    private static partial Regex Duration();

    private sealed record Args(string Timeout, string Settle, bool Json, bool Queue);

    /// <summary>Reads the repo and PR number a command acts on, or writes why it cannot and returns null.</summary>
    private delegate Task<PrTarget?> Resolver(ParseResult parsed, CancellationToken cancellationToken);

    /// <summary>An unresolved thread as the report lists it.</summary>
    private sealed record ReportedThread(string Id, string Location, string Author, string Summary, string Url);

    /// <summary>The final answer, as <c>--json</c> prints it (snake_case).</summary>
    private sealed record Report(
        string Repo,
        int Pr,
        string Url,
        string Outcome,
        string Reason,
        string Message,
        int WaitedSeconds,
        int Polls,
        string MergeState,
        bool AutoMerge,
        int? QueuePosition,
        IReadOnlyList<string> PendingChecks,
        IReadOnlyList<string> FailedChecks,
        IReadOnlyList<ReportedThread> UnresolvedThreads)
    {
        public static Report Of(RepoSlug repo, int number, WaitResult result)
        {
            var seen = result.Last;
            var pr = seen?.Snapshot;
            return new Report(
                repo.FullName,
                number,
                pr?.Url ?? string.Empty,
                result.Outcome.ToString().ToLowerInvariant(),
                result.Reason,
                result.Message,
                (int)result.Waited.TotalSeconds,
                result.Polls,
                pr?.MergeState ?? string.Empty,
                pr?.AutoMerge ?? false,
                pr?.Queue?.Position,
                seen is null ? [] : LandingModel.PendingChecks(seen),
                seen is null ? [] : LandingModel.FailedChecks(seen),
                [.. (seen?.Threads ?? []).Select(t => new ReportedThread(t.Id, t.Location, t.Author, t.Summary, t.Url))]);
        }
    }
}
