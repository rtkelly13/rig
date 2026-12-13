using Rig.Core.Markup;

namespace Rig.Core.Governance;

/// <summary>
/// Whether a repo's pull request workflows run only for pull requests based on its default branch. A stacked pull
/// request is based on its parent's branch, so it gets no CI until the PRs below it merge and it sits directly on the
/// default branch. Without the filter, every rebase at the bottom of a stack re-runs CI on every PR above it.
/// </summary>
/// <remarks>
/// The filter goes on the trigger, never on a job's <c>if:</c>. GitHub counts a skipped job as a passed required check,
/// so a stacked PR would look green without being built. With the trigger filtered, no check is reported at all. The
/// required check then stays pending until the PR is retargeted and pushed, so it cannot merge untested. See
/// docs/git/stacked-pull-requests.md.
/// </remarks>
public static class StackCiGate
{
    /// <summary>The triggers that run a workflow for a pull request, and so take the base-branch filter.</summary>
    public static readonly IReadOnlyList<string> PullRequestTriggers = ["pull_request", "pull_request_target"];

    /// <summary>
    /// <c>GATED</c> when every workflow triggered by a pull request lists only <paramref name="defaultBranch"/> under
    /// that trigger's <c>branches:</c>. Otherwise <c>UNGATED (…)</c>, naming each workflow file that is missing the
    /// filter. Read-only.
    /// </summary>
    public static HygieneResult Inspect(string repoPath, string defaultBranch)
    {
        ArgumentNullException.ThrowIfNull(repoPath);
        ArgumentException.ThrowIfNullOrEmpty(defaultBranch);
        var workflows = PullRequestWorkflows(repoPath);
        if (workflows.Count == 0)
        {
            return new("N/A (No PR Workflows)", true);
        }

        var ungated = workflows.Where(pair => pair.Workflow is not { } workflow || !Gated(workflow, defaultBranch)).Select(pair => pair.FileName).ToList();
        return ungated.Count == 0
            ? new("GATED", true)
            : new(
                $"UNGATED ({string.Join(", ", ungated)})",
                Reason: $"pull request triggers must set `branches: [{defaultBranch}]` so stacked PRs get no CI until they sit on {defaultBranch}");
    }

    // Every trigger that runs the workflow for a pull request filters on the default branch and nothing else.
    private static bool Gated(YamlMap workflow, string defaultBranch) =>
        CheckNames.Lookup(workflow, "on") is YamlMap events
        && PullRequestTriggers.Where(trigger => CheckNames.Lookup(events, trigger) is not null)
            .All(trigger => CheckNames.Lookup(events, trigger) is YamlMap filter
                && CheckNames.Lookup(filter, "branches-ignore") is null
                && Branches(CheckNames.Lookup(filter, "branches")) is [var only]
                && only == defaultBranch);

    private static List<string> Branches(YamlValue? value) => value switch
    {
        YamlList list => [.. list.Items.Select(CheckNames.KeyText)],
        YamlString single => [single.Text],
        _ => [],
    };

    // The workflows any pull request trigger names, by file name in ordinal order. A file that does not load as a
    // workflow but mentions a pull request trigger comes back with a null workflow: it cannot be shown to be gated.
    private static List<(string FileName, YamlMap? Workflow)> PullRequestWorkflows(string repoPath)
    {
        var folder = Path.Join(repoPath, ".github", "workflows");
        if (!Directory.Exists(folder))
        {
            return [];
        }

        List<string> files;
        try
        {
            files = [.. Directory.EnumerateFiles(folder).Where(file => CheckNames.IsWorkflowName(Path.GetFileName(file))).Order(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return
        [
            .. files
                .Select(file => (FileName: Path.GetFileName(file), Workflow: CheckNames.Load(file)))
                .Where(pair => pair.Workflow is { } workflow
                    ? CheckNames.Triggers(workflow).Overlaps(PullRequestTriggers)
                    : MentionsPullRequest(Path.Join(folder, pair.FileName))),
        ];
    }

    private static bool MentionsPullRequest(string file)
    {
        try
        {
            return File.ReadAllText(file).Contains("pull_request", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
