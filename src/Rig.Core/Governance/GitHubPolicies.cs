namespace Rig.Core.Governance;

/// <summary>The merge and feature settings a repo carries on GitHub (<c>repo_settings</c>), set by one <c>PATCH repos/&lt;repo&gt;</c>.</summary>
/// <param name="DeleteBranchOnMerge">Delete a PR's branch once it merges.</param>
/// <param name="AllowSquashMerge">Allow squash merges.</param>
/// <param name="AllowMergeCommit">Allow merge commits.</param>
/// <param name="AllowRebaseMerge">Allow rebase merges.</param>
/// <param name="AllowAutoMerge">Allow auto-merge.</param>
/// <param name="HasIssues">Enable or disable GitHub Issues; null leaves it ungoverned.</param>
/// <param name="HasPullRequests">Enable or disable GitHub Pull Requests; null leaves it ungoverned.</param>
/// <param name="HasWiki">Enable or disable the GitHub Wiki; null leaves it ungoverned.</param>
/// <param name="HasProjects">Enable or disable GitHub Projects; null leaves it ungoverned.</param>
/// <param name="HasDiscussions">Enable or disable GitHub Discussions; null leaves it ungoverned.</param>
public sealed record MergeSettings(
    bool DeleteBranchOnMerge = true,
    bool AllowSquashMerge = true,
    bool AllowMergeCommit = false,
    bool AllowRebaseMerge = false,
    bool AllowAutoMerge = true,
    bool? HasIssues = null,
    bool? HasPullRequests = null,
    bool? HasWiki = null,
    bool? HasProjects = null,
    bool? HasDiscussions = null)
{
    /// <summary>Squash only, branches deleted on merge, auto-merge allowed; feature toggles ungoverned.</summary>
    public static MergeSettings Default { get; } = new();
}

/// <summary>One label of the taxonomy (<c>labels</c>).</summary>
/// <param name="Name">Its name.</param>
/// <param name="Color">Six hex digits, without <c>#</c>.</param>
/// <param name="Description">Its description.</param>
public sealed record LabelSpec(string Name, string Color, string Description);

/// <summary>A declared deployment environment and its approval gate (<c>environments</c>).</summary>
/// <param name="Name">The key it sits under.</param>
/// <param name="WaitTimer">Minutes a job waits before it may deploy.</param>
/// <param name="Reviewers">Logins that must approve a job deploying to it.</param>
public sealed record EnvironmentPolicy(string Name, int WaitTimer, IReadOnlyList<string> Reviewers);

/// <summary>The Vercel account facts the deployment-creation audit reads (<c>vercel</c>).</summary>
/// <param name="TeamId">The Vercel team the projects live in; empty when not declared.</param>
/// <param name="WindowDays">How many days of observed deployments the audit weighs.</param>
public sealed record VercelGatingRules(string TeamId = "", int WindowDays = 3)
{
    /// <summary>No team, a three-day window.</summary>
    public static VercelGatingRules Default { get; } = new();
}

/// <summary>A repo's GitHub Pages policy (<c>pages</c>).</summary>
/// <param name="Enabled">Whether Pages should be on.</param>
/// <param name="BuildType"><c>workflow</c> or <c>legacy</c>.</param>
/// <param name="Cname">The custom domain, or null for the default one.</param>
/// <param name="HttpsEnforced">Whether HTTPS is enforced.</param>
public sealed record PagesPolicy(bool Enabled = false, string BuildType = "workflow", string? Cname = null, bool HttpsEnforced = true)
{
    /// <summary>Pages off.</summary>
    public static PagesPolicy Default { get; } = new();
}
