using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Processes;
using Rig.Core.Roots;
using Rig.Core.Storage;

namespace Rig.Core.Estate;

/// <summary>An Orca paired environment reported by <c>orca environment list --json</c>.</summary>
/// <param name="Id">Stable environment identifier.</param>
/// <param name="Name">Human-readable name or address (for example <c>100.66.13.122</c>).</param>
public sealed record PairedEnvironment(string Id, string Name);

/// <summary>A repository registered in Orca on a remote paired environment.</summary>
/// <param name="Id">Orca repository id on that host.</param>
/// <param name="Name">Display name (for example <c>Proofmark</c> or <c>rig</c>).</param>
/// <param name="Path">Checkout path on the remote host.</param>
public sealed record RemoteOrcaRepo(string Id, string Name, string Path);

/// <summary>A worktree already present on a remote paired environment.</summary>
/// <param name="Repo">Repository display name.</param>
/// <param name="Branch">Normalized short branch name (empty when detached).</param>
/// <param name="DisplayName">Workspace display name.</param>
public sealed record RemoteOrcaWorktree(string Repo, string Branch, string DisplayName);

/// <summary>An installed agent reported by <c>orca agent installed --json</c>.</summary>
/// <param name="Id">Agent id passed to <c>--agent</c> (for example <c>claude</c>, <c>codex</c>, <c>antigravity</c>).</param>
/// <param name="IsDefault">Whether this agent is the host's default.</param>
public sealed record InstalledOrcaAgent(string Id, bool IsDefault);

/// <summary>The primary agent session recorded on a local Orca worktree.</summary>
/// <param name="AgentType">Agent id (for example <c>claude</c>, <c>codex</c>, <c>antigravity</c>, <c>opencode2</c>).</param>
/// <param name="State">Reported state (<c>working</c>, <c>done</c>, <c>waiting</c>, etc.).</param>
/// <param name="Title">Conversation or task title.</param>
/// <param name="LastSummary">Short excerpt of the last assistant message.</param>
public sealed record LocalAgentInfo(string AgentType, string State, string Title, string LastSummary);

/// <summary>All facts gathered for one local Orca worktree before triage.</summary>
/// <param name="WorktreeId">Exact Orca worktree id (<c>&lt;repoId&gt;::&lt;path&gt;</c>).</param>
/// <param name="Repo">Repository display name.</param>
/// <param name="DisplayName">Workspace display name.</param>
/// <param name="Path">Local checkout path on disk.</param>
/// <param name="Branch">Normalized short branch name (empty when detached).</param>
/// <param name="IsMainWorktree">Whether this is the repository's primary checkout.</param>
/// <param name="IsArchived">Whether the worktree is already archived in Orca.</param>
/// <param name="Status">Worktree status (<c>working</c>, <c>active</c>, <c>inactive</c>, etc.).</param>
/// <param name="Unread">Whether the workspace is marked unread.</param>
/// <param name="LiveTerminalCount">Number of live PTYs attached to the workspace.</param>
/// <param name="LinkedPrNumber">Linked GitHub PR number, if any.</param>
/// <param name="LinkedPrState">Linked GitHub PR state (<c>open</c>, <c>draft</c>, <c>merged</c>, <c>closed</c>), if any.</param>
/// <param name="Comment">Workspace comment.</param>
/// <param name="Agent">Primary agent session, if any.</param>
/// <param name="PathExists">Whether <paramref name="Path"/> currently exists on disk.</param>
/// <param name="DirtyFiles">Count of uncommitted changes (<c>git status --porcelain</c>); null when not checked or unavailable.</param>
/// <param name="UnpushedCommits">Count of commits on HEAD reachable from no remote; null when not checked or unavailable.</param>
/// <param name="HasRemoteBranch">Whether <c>origin/&lt;branch&gt;</c> exists locally.</param>
/// <param name="IsCurrentWorktree">Whether this command is running inside <paramref name="Path"/>.</param>
public sealed record LocalSessionSnapshot(
    string WorktreeId,
    string Repo,
    string DisplayName,
    string Path,
    string Branch,
    bool IsMainWorktree,
    bool IsArchived,
    string Status,
    bool Unread,
    int LiveTerminalCount,
    int? LinkedPrNumber,
    string? LinkedPrState,
    string Comment,
    LocalAgentInfo? Agent,
    bool PathExists,
    int? DirtyFiles,
    int? UnpushedCommits,
    bool HasRemoteBranch,
    bool IsCurrentWorktree);

/// <summary>Snapshot of the target paired environment used during triage.</summary>
/// <param name="Environment">Target environment selector passed to <c>--environment</c>.</param>
/// <param name="Repos">Repositories registered on the target host.</param>
/// <param name="Worktrees">Existing worktrees on the target host.</param>
/// <param name="Agents">Agents installed on the target host.</param>
public sealed record TargetHostState(
    string Environment,
    IReadOnlyList<RemoteOrcaRepo> Repos,
    IReadOnlyList<RemoteOrcaWorktree> Worktrees,
    IReadOnlyList<InstalledOrcaAgent> Agents);

/// <summary>Options controlling how local sessions are classified for offloading.</summary>
/// <param name="IncludeAll">Include inactive sessions without agents, unread markers, or open/finished PRs.</param>
/// <param name="IncludeWorking">Allow offloading sessions whose agent is currently working.</param>
/// <param name="SourceIsMacOs">Whether the source host is macOS (enables macOS host-bound heuristics).</param>
/// <param name="SourceRole">This machine's recorded role (<c>personal</c>, <c>factory</c>, or <c>unset</c>).</param>
public sealed record SessionTriagePolicy(
    bool IncludeAll = false,
    bool IncludeWorking = false,
    bool SourceIsMacOs = true,
    MachineRole SourceRole = MachineRole.Unset);

/// <summary>Triage verdict for one local Orca session.</summary>
/// <param name="Session">The local session snapshot that was judged.</param>
/// <param name="Verdict"><c>move</c>, <c>push-then-move</c>, <c>remove</c>, <c>already-remote</c>, or <c>keep</c>.</param>
/// <param name="Reason">Machine- and human-readable explanation for the verdict.</param>
/// <param name="TargetEnvironment">Target environment name/id when offloading, else null.</param>
/// <param name="TargetRepoId">Matched Orca repository id on the target host, if any.</param>
/// <param name="RecommendedAgent">Agent id to launch on the target host, or null to create the worktree without an agent.</param>
/// <param name="HandoffPrompt">Prompt delivered to the remote agent on offload, or null.</param>
/// <param name="Outcome">Result after <c>--apply</c>: <c>moved</c>, <c>moved-and-removed</c>, <c>skipped</c>, <c>failed</c>, or null during dry run.</param>
/// <param name="RemoteWorktreeId">Created worktree id on the target host after <c>--apply</c>, if any.</param>
/// <param name="Detail">Extra detail from apply (error message or remote agent handle).</param>
/// <param name="FactoryWork">True when the session appears to be software-factory or bot-fleet work that belongs on a factory machine.</param>
public sealed record SessionDecision(
    LocalSessionSnapshot Session,
    string Verdict,
    string Reason,
    string? TargetEnvironment = null,
    string? TargetRepoId = null,
    string? RecommendedAgent = null,
    string? HandoffPrompt = null,
    string? Outcome = null,
    string? RemoteWorktreeId = null,
    string? Detail = null,
    bool FactoryWork = false)
{
    /// <summary>True when this session is scheduled to be offloaded on <c>--apply</c>.</summary>
    public bool Actionable => Verdict is SessionTriage.Move or SessionTriage.PushThenMove;

    /// <summary>True when an apply step failed for this session.</summary>
    public bool Failed => Outcome == "failed";
}

/// <summary>Result of creating a worktree on a paired Orca environment.</summary>
/// <param name="WorktreeId">Created Orca worktree id on the target host.</param>
/// <param name="AgentHandle">Launched agent handle (chat or terminal), if any.</param>
public sealed record RemoteWorktreeCreated(string WorktreeId, string? AgentHandle);

/// <summary>Seam over the <c>orca</c> CLI for reading local and paired-environment sessions and applying offloads.</summary>
public interface IOrcaSessionBridge
{
    /// <summary>Lists saved paired Orca environments.</summary>
    Task<IReadOnlyList<PairedEnvironment>> ListEnvironmentsAsync(CancellationToken cancellationToken = default);

    /// <summary>Lists all local Orca worktrees and their agent sessions (retrying if truncated).</summary>
    Task<IReadOnlyList<LocalSessionSnapshot>> ListLocalSessionsAsync(string workingDirectory, CancellationToken cancellationToken = default);

    /// <summary>Reads registered repos, worktrees, and installed agents from <paramref name="environment"/>.</summary>
    Task<TargetHostState> ReadTargetHostAsync(string environment, CancellationToken cancellationToken = default);

    /// <summary>Creates a worktree (and optional agent session) on <paramref name="environment"/>.</summary>
    Task<RemoteWorktreeCreated> CreateRemoteWorktreeAsync(
        string environment,
        string repoId,
        string name,
        string branch,
        string baseBranch,
        int? prNumber,
        string? agent,
        string? prompt,
        CancellationToken cancellationToken = default);

    /// <summary>Removes a local worktree through Orca (<c>orca worktree rm</c>).</summary>
    Task<bool> RemoveLocalWorktreeAsync(string worktreeId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Pure classification and planning rules for triaging local Orca sessions and deciding which ones can be offloaded
/// to a paired Orca machine.
/// </summary>
public static class SessionTriage
{
    /// <summary>Verdict: ready to create on the target host immediately.</summary>
    public const string Move = "move";

    /// <summary>Verdict: clean local branch needs <c>git push -u origin &lt;branch&gt;</c> before moving.</summary>
    public const string PushThenMove = "push-then-move";

    /// <summary>Verdict: linked PR is already merged or closed; remove locally via <c>rig estate orca-worktrees</c>.</summary>
    public const string Remove = "remove";

    /// <summary>Verdict: a worktree for the same repo and branch already exists on the target host.</summary>
    public const string AlreadyRemote = "already-remote";

    /// <summary>Verdict: stays on this machine.</summary>
    public const string Keep = "keep";

    private static readonly string[] MacHostBoundTokens =
    [
        "macos",
        "mac-os",
        "apfs",
        "disk-space",
        "disk space",
        "tailscale",
        "google drive",
        "shared-drive",
        "shared drive",
        "chrome-tab",
        "chrome tab",
        "finder",
        "spotlight",
        "keychain",
        "launchagent",
        "accessibility",
        "applescript",
        "homebrew",
        "[local]",
    ];

    private static readonly string[] FactoryWorkTokens =
    [
        "factory",
        "bot-fleet",
        "bot fleet",
        "bot-landscape",
        "grok-bot",
        "grok bot",
        "omarchy",
    ];

    /// <summary>Display priority for verdicts: actionable offloads first, removals next, keeps last.</summary>
    public static int VerdictRank(string verdict) => verdict switch
    {
        Move => 0,
        PushThenMove => 1,
        AlreadyRemote => 2,
        Remove => 3,
        Keep => 4,
        _ => 5,
    };

    /// <summary>Judges one local session against <paramref name="target"/> and <paramref name="policy"/>.</summary>
    public static SessionDecision Judge(LocalSessionSnapshot session, TargetHostState? target, SessionTriagePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(policy);

        if (session.IsCurrentWorktree)
        {
            return new SessionDecision(session, Keep, "current-worktree");
        }

        if (session.IsMainWorktree)
        {
            return new SessionDecision(session, Keep, "main-worktree");
        }

        if (session.IsArchived)
        {
            return new SessionDecision(session, Keep, "archived");
        }

        var working = IsWorking(session);
        if (working && !policy.IncludeWorking)
        {
            return new SessionDecision(session, Keep, "working (pass --include-working to offload active sessions)");
        }

        var finishedPr = string.Equals(session.LinkedPrState, "merged", StringComparison.OrdinalIgnoreCase)
            || string.Equals(session.LinkedPrState, "closed", StringComparison.OrdinalIgnoreCase);
        if (finishedPr)
        {
            if (session.DirtyFiles is > 0)
            {
                return new SessionDecision(session, Keep, $"pr-{session.LinkedPrState}-but-dirty ({session.DirtyFiles} uncommitted)");
            }

            return new SessionDecision(
                session,
                Remove,
                $"PR #{session.LinkedPrNumber} is {session.LinkedPrState}; remove via `rig estate orca-worktrees --all --apply`");
        }

        if (!policy.IncludeAll && !IsRelevant(session))
        {
            return new SessionDecision(session, Keep, "idle-no-activity");
        }

        if (policy.SourceIsMacOs && IsHostBound(session, out var marker))
        {
            return new SessionDecision(session, Keep, $"host-bound ({marker})");
        }

        if (target is null)
        {
            return new SessionDecision(session, Keep, "no-target (pass --to <environment>)");
        }

        if (string.IsNullOrWhiteSpace(session.Branch))
        {
            return new SessionDecision(session, Keep, "detached-head");
        }

        if (target.Worktrees.Any(w =>
            string.Equals(w.Repo, session.Repo, StringComparison.OrdinalIgnoreCase)
            && string.Equals(w.Branch, session.Branch, StringComparison.Ordinal)))
        {
            return new SessionDecision(
                session,
                AlreadyRemote,
                $"branch already checked out on {target.Environment}",
                TargetEnvironment: target.Environment);
        }

        var remoteRepo = target.Repos.FirstOrDefault(r =>
            string.Equals(r.Name, session.Repo, StringComparison.OrdinalIgnoreCase));
        if (remoteRepo is null)
        {
            return new SessionDecision(
                session,
                Keep,
                $"missing-remote-repo ({session.Repo} is not registered on {target.Environment})",
                TargetEnvironment: target.Environment);
        }

        if (!session.PathExists)
        {
            return new SessionDecision(session, Remove, "local folder missing; remove via `rig estate orca-worktrees --all --apply`");
        }

        if (session.DirtyFiles is null)
        {
            return new SessionDecision(
                session,
                Keep,
                "git-status-failed (could not verify working tree cleanliness)",
                TargetEnvironment: target.Environment,
                TargetRepoId: remoteRepo.Id);
        }

        if (session.DirtyFiles > 0)
        {
            return new SessionDecision(
                session,
                Keep,
                $"dirty ({session.DirtyFiles} uncommitted file(s) — commit or shelve before moving)",
                TargetEnvironment: target.Environment,
                TargetRepoId: remoteRepo.Id);
        }

        if (session.HasRemoteBranch && session.UnpushedCommits is null)
        {
            return new SessionDecision(
                session,
                Keep,
                "git-rev-list-failed (could not verify commits ahead of origin branch)",
                TargetEnvironment: target.Environment,
                TargetRepoId: remoteRepo.Id);
        }

        var factoryWork = IsFactoryWork(session);
        var agent = PickRemoteAgent(session.Agent?.AgentType, target.Agents);
        var prompt = BuildHandoffPrompt(session);
        var needsPush = session.UnpushedCommits is > 0 || !session.HasRemoteBranch;
        var factoryPrefix = factoryWork && policy.SourceRole != MachineRole.Factory ? "factory/bot work; " : string.Empty;
        if (needsPush)
        {
            var reason = session.UnpushedCommits is > 0
                ? $"{factoryPrefix}{session.UnpushedCommits} local commit(s) to push before moving to {target.Environment}"
                : $"{factoryPrefix}branch not on origin yet; push before moving to {target.Environment}";
            return new SessionDecision(
                session,
                PushThenMove,
                reason,
                TargetEnvironment: target.Environment,
                TargetRepoId: remoteRepo.Id,
                RecommendedAgent: agent,
                HandoffPrompt: prompt,
                FactoryWork: factoryWork);
        }

        return new SessionDecision(
            session,
            Move,
            $"{factoryPrefix}clean and pushed; ready to move to {target.Environment}",
            TargetEnvironment: target.Environment,
            TargetRepoId: remoteRepo.Id,
            RecommendedAgent: agent,
            HandoffPrompt: prompt,
            FactoryWork: factoryWork);
    }

    /// <summary>Plans and orders verdicts across every <paramref name="sessions"/> entry.</summary>
    public static IReadOnlyList<SessionDecision> Plan(
        IEnumerable<LocalSessionSnapshot> sessions,
        TargetHostState? target,
        SessionTriagePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(policy);
        return [.. sessions
            .Select(session => Judge(session, target, policy))
            .Where(decision => policy.IncludeAll || decision.Reason != "idle-no-activity")
            .OrderBy(decision => VerdictRank(decision.Verdict))
            .ThenByDescending(decision => decision.FactoryWork)
            .ThenBy(decision => decision.Session.Repo, StringComparer.OrdinalIgnoreCase)
            .ThenBy(decision => decision.Session.DisplayName, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Whether <paramref name="session"/> has active/recent work worth triaging by default.</summary>
    public static bool IsRelevant(LocalSessionSnapshot session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return IsWorking(session)
            || session.Unread
            || session.LiveTerminalCount > 0
            || session.Agent is not null
            || string.Equals(session.LinkedPrState, "open", StringComparison.OrdinalIgnoreCase)
            || string.Equals(session.LinkedPrState, "draft", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether <paramref name="session"/> is currently executing an agent or command.</summary>
    public static bool IsWorking(LocalSessionSnapshot session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return string.Equals(session.Status, "working", StringComparison.OrdinalIgnoreCase)
            || string.Equals(session.Agent?.State, "working", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether <paramref name="session"/> appears bound to the local macOS machine.</summary>
    public static bool IsHostBound(LocalSessionSnapshot session, out string matchedToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var haystack = string.Join(
            ' ',
            session.DisplayName,
            session.Branch,
            session.Comment,
            session.Agent?.Title ?? string.Empty);
        foreach (var token in MacHostBoundTokens)
        {
            if (haystack.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                matchedToken = token;
                return true;
            }
        }

        matchedToken = string.Empty;
        return false;
    }

    /// <summary>Whether <paramref name="session"/> appears to be software-factory or bot-fleet work.</summary>
    public static bool IsFactoryWork(LocalSessionSnapshot session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var haystack = string.Join(
            ' ',
            session.DisplayName,
            session.Branch,
            session.Comment,
            session.Agent?.Title ?? string.Empty);
        return FactoryWorkTokens.Any(token => haystack.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Picks the remote agent id matching <paramref name="localAgent"/> if installed, else the remote default.</summary>
    public static string? PickRemoteAgent(string? localAgent, IReadOnlyList<InstalledOrcaAgent> remoteAgents)
    {
        ArgumentNullException.ThrowIfNull(remoteAgents);
        if (string.IsNullOrWhiteSpace(localAgent) || remoteAgents.Count == 0)
        {
            return null;
        }

        var exact = remoteAgents.FirstOrDefault(a => string.Equals(a.Id, localAgent, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact.Id;
        }

        return remoteAgents.FirstOrDefault(a => a.IsDefault)?.Id ?? remoteAgents[0].Id;
    }

    /// <summary>Builds a concise handoff prompt so the remote agent can resume seamlessly.</summary>
    public static string? BuildHandoffPrompt(LocalSessionSnapshot session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Agent is null)
        {
            return null;
        }

        var parts = new List<string>
        {
            $"Continue work offloaded from this user's laptop on branch `{session.Branch}` in `{session.Repo}` (`{session.DisplayName}`).",
        };
        if (session.LinkedPrNumber is { } pr)
        {
            parts.Add($"Linked PR: #{pr} ({session.LinkedPrState ?? "open"}).");
        }

        if (!string.IsNullOrWhiteSpace(session.Agent.Title))
        {
            parts.Add($"Previous task: {session.Agent.Title.Trim()}.");
        }

        if (!string.IsNullOrWhiteSpace(session.Agent.LastSummary))
        {
            parts.Add($"Last status on laptop: {session.Agent.LastSummary.Trim()}");
        }

        parts.Add("Inspect `git status`, `git log -n 5`, and any linked PR/checks before taking the next step.");
        return string.Join(" ", parts);
    }

    /// <summary>Strips a leading <c>refs/heads/</c> prefix from an Orca branch string.</summary>
    public static string ShortBranch(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch))
        {
            return string.Empty;
        }

        const string prefix = "refs/heads/";
        return branch.StartsWith(prefix, StringComparison.Ordinal) ? branch[prefix.Length..] : branch;
    }
}

/// <summary>Gathers git state for local Orca sessions and executes approved offloads.</summary>
/// <param name="bridge">Talks to local and remote Orca runtimes.</param>
/// <param name="git">Inspects cleanliness, unpushed commits, and pushes branches before offload.</param>
public sealed class SessionOffload(IOrcaSessionBridge bridge, Git git)
{
    private static readonly TimeSpan PushTimeout = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Enriches <paramref name="sessions"/> with live git state (dirty files, unpushed commits, remote tracking ref)
    /// for each non-main worktree that exists on disk.
    /// </summary>
    public async Task<IReadOnlyList<LocalSessionSnapshot>> EnrichGitStateAsync(
        IReadOnlyList<LocalSessionSnapshot> sessions,
        IReadOnlySet<string>? repoFilter,
        SessionTriagePolicy policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(policy);
        var result = new List<LocalSessionSnapshot>(sessions.Count);
        foreach (var session in sessions)
        {
            if (repoFilter is { Count: > 0 } && !repoFilter.Contains(session.Repo))
            {
                continue;
            }

            if (session.IsMainWorktree || session.IsArchived || !session.PathExists)
            {
                result.Add(session);
                continue;
            }

            var finishedPr = string.Equals(session.LinkedPrState, "merged", StringComparison.OrdinalIgnoreCase)
                || string.Equals(session.LinkedPrState, "closed", StringComparison.OrdinalIgnoreCase);
            if (!policy.IncludeAll && !finishedPr && !SessionTriage.IsRelevant(session))
            {
                result.Add(session);
                continue;
            }

            result.Add(await InspectGitAsync(session, cancellationToken).ConfigureAwait(false));
        }

        return result;
    }

    /// <summary>
    /// Applies every <see cref="SessionDecision.Actionable"/> item in <paramref name="plan"/>: re-verifies clean git
    /// state, pushes if needed, creates the remote worktree (and agent session), and optionally removes the local copy.
    /// </summary>
    public async Task<IReadOnlyList<SessionDecision>> ApplyAsync(
        IReadOnlyList<SessionDecision> plan,
        bool removeLocal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var updated = new List<SessionDecision>(plan.Count);
        foreach (var item in plan)
        {
            if (!item.Actionable || item.TargetEnvironment is null || item.TargetRepoId is null)
            {
                updated.Add(item);
                continue;
            }

            updated.Add(await ApplyOneAsync(item, removeLocal, cancellationToken).ConfigureAwait(false));
        }

        return updated;
    }

    private async Task<SessionDecision> ApplyOneAsync(SessionDecision item, bool removeLocal, CancellationToken cancellationToken)
    {
        var fresh = await InspectGitAsync(item.Session, cancellationToken).ConfigureAwait(false);
        if (!fresh.PathExists)
        {
            return item with { Outcome = "skipped", Detail = "local worktree path no longer exists" };
        }

        if (fresh.DirtyFiles is null)
        {
            return item with { Outcome = "failed", Detail = "git status failed; refusing to offload with unknown working tree state" };
        }

        if (fresh.DirtyFiles > 0)
        {
            return item with { Outcome = "skipped", Detail = $"worktree became dirty ({fresh.DirtyFiles} uncommitted file(s))" };
        }

        if (fresh.HasRemoteBranch && fresh.UnpushedCommits is null)
        {
            return item with { Outcome = "failed", Detail = "git rev-list failed; refusing to offload without verifying branch commits" };
        }

        if (item.Verdict == SessionTriage.PushThenMove || fresh.UnpushedCommits is > 0 || !fresh.HasRemoteBranch)
        {
            var pushed = await git.RunAsync(
                fresh.Path,
                ["push", "-u", "origin", fresh.Branch],
                PushTimeout,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!pushed.Ok)
            {
                var err = (pushed.Err + "\n" + pushed.Out).Trim();
                return item with { Outcome = "failed", Detail = $"git push failed: {err}" };
            }
        }

        RemoteWorktreeCreated created;
        try
        {
            created = await bridge.CreateRemoteWorktreeAsync(
                item.TargetEnvironment!,
                item.TargetRepoId!,
                SafeWorktreeName(fresh),
                fresh.Branch,
                $"origin/{fresh.Branch}",
                fresh.LinkedPrNumber,
                item.RecommendedAgent,
                item.HandoffPrompt,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or Orca.OrcaUnavailableException)
        {
            return item with { Outcome = "failed", Detail = e.Message };
        }

        if (!removeLocal)
        {
            return item with
            {
                Outcome = "moved",
                RemoteWorktreeId = created.WorktreeId,
                Detail = created.AgentHandle is { Length: > 0 } h ? $"agent {h}" : "worktree created",
            };
        }

        if (SessionTriage.IsWorking(fresh))
        {
            return item with
            {
                Outcome = "moved",
                RemoteWorktreeId = created.WorktreeId,
                Detail = "kept local worktree because agent was working",
            };
        }

        try
        {
            var removed = await bridge.RemoveLocalWorktreeAsync(fresh.WorktreeId, cancellationToken).ConfigureAwait(false);
            return item with
            {
                Outcome = removed ? "moved-and-removed" : "moved",
                RemoteWorktreeId = created.WorktreeId,
                Detail = removed ? "moved and removed local copy" : "moved; local removal still in progress",
            };
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or Orca.OrcaUnavailableException)
        {
            return item with
            {
                Outcome = "moved",
                RemoteWorktreeId = created.WorktreeId,
                Detail = $"moved, but local removal failed: {e.Message}",
            };
        }
    }

    private async Task<LocalSessionSnapshot> InspectGitAsync(LocalSessionSnapshot session, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(session.Path))
        {
            return session with { PathExists = false };
        }

        var status = await git.RunAsync(session.Path, ["status", "--porcelain"], cancellationToken: cancellationToken).ConfigureAwait(false);
        int? dirty = status.Ok ? (status.Lines?.Count ?? 0) : null;

        var hasRemote = false;
        if (!string.IsNullOrWhiteSpace(session.Branch))
        {
            var remoteRef = await git.RunAsync(
                session.Path,
                ["show-ref", "--verify", "--quiet", $"refs/remotes/origin/{session.Branch}"],
                cancellationToken: cancellationToken).ConfigureAwait(false);
            hasRemote = remoteRef.Ok;
        }

        IReadOnlyList<string> revListArgs = hasRemote
            ? ["rev-list", "--count", $"refs/remotes/origin/{session.Branch}..HEAD"]
            : ["rev-list", "--count", "HEAD", "--not", "--remotes"];
        var revList = await git.RunAsync(session.Path, revListArgs, cancellationToken: cancellationToken).ConfigureAwait(false);
        int? unpushed = revList.Ok && int.TryParse(revList.OutOrEmpty, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? count
            : null;

        return session with
        {
            PathExists = true,
            DirtyFiles = dirty,
            UnpushedCommits = unpushed,
            HasRemoteBranch = hasRemote,
        };
    }

    private static string SafeWorktreeName(LocalSessionSnapshot session)
    {
        var candidate = !string.IsNullOrWhiteSpace(session.DisplayName)
            ? session.DisplayName
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(session.Path));
        return string.IsNullOrWhiteSpace(candidate) ? session.Branch.Replace('/', '-') : candidate;
    }
}

/// <summary>Implements <see cref="IOrcaSessionBridge"/> by invoking the installed <c>orca</c> CLI with <c>--json</c>.</summary>
/// <param name="proc">Runs the <c>orca</c> CLI.</param>
/// <param name="executable">Explicit path to the <c>orca</c> CLI; resolved automatically when null.</param>
public sealed class OrcaSessionCli(IProc proc, string? executable = null) : IOrcaSessionBridge
{
    private const int InitialPsLimit = 500;
    private static readonly TimeSpan CliTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan CreateTimeout = TimeSpan.FromSeconds(120);

    /// <summary>Resolves the <c>orca</c> CLI executable for this host.</summary>
    public static string ResolveExecutable(Func<string, string?>? environment = null)
    {
        var env = environment ?? Environment.GetEnvironmentVariable;
        if (env("ORCA_CLI_COMMAND") is { Length: > 0 } fromEnv)
        {
            return fromEnv;
        }

        if (OperatingSystem.IsMacOS())
        {
            const string macBundle = "/Applications/Orca.app/Contents/Resources/bin/orca";
            if (File.Exists(macBundle))
            {
                return macBundle;
            }
        }

        return OperatingSystem.IsLinux() ? "orca-ide" : "orca";
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PairedEnvironment>> ListEnvironmentsAsync(CancellationToken cancellationToken = default)
    {
        var root = await RunJsonAsync(["environment", "list", "--json"], cancellationToken).ConfigureAwait(false);
        return ParseEnvironments(root);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LocalSessionSnapshot>> ListLocalSessionsAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        var root = await RunJsonAsync(["worktree", "ps", "--limit", InitialPsLimit.ToString(CultureInfo.InvariantCulture), "--json"], cancellationToken).ConfigureAwait(false);
        var (truncated, total, sessions) = ParseLocalSessions(root, workingDirectory);
        if (truncated && total > sessions.Count)
        {
            root = await RunJsonAsync(["worktree", "ps", "--limit", total.ToString(CultureInfo.InvariantCulture), "--json"], cancellationToken).ConfigureAwait(false);
            (_, _, sessions) = ParseLocalSessions(root, workingDirectory);
        }

        return sessions;
    }

    /// <inheritdoc />
    public async Task<TargetHostState> ReadTargetHostAsync(string environment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var reposJson = await RunJsonAsync(["repo", "list", "--environment", environment, "--json"], cancellationToken).ConfigureAwait(false);
        var psJson = await RunJsonAsync(["worktree", "ps", "--environment", environment, "--limit", InitialPsLimit.ToString(CultureInfo.InvariantCulture), "--json"], cancellationToken).ConfigureAwait(false);
        var agentsJson = await RunJsonAsync(["agent", "installed", "--environment", environment, "--json"], cancellationToken).ConfigureAwait(false);
        return new TargetHostState(
            environment,
            ParseRemoteRepos(reposJson),
            ParseRemoteWorktrees(psJson),
            ParseInstalledAgents(agentsJson));
    }

    /// <inheritdoc />
    public async Task<RemoteWorktreeCreated> CreateRemoteWorktreeAsync(
        string environment,
        string repoId,
        string name,
        string branch,
        string baseBranch,
        int? prNumber,
        string? agent,
        string? prompt,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string>
        {
            "worktree", "create",
            "--environment", environment,
            "--repo", $"id:{repoId}",
            "--name", name,
            "--branch", branch,
            "--base-branch", baseBranch,
            "--no-parent",
        };
        if (prNumber is { } pr)
        {
            args.Add("--pr");
            args.Add(pr.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(agent))
        {
            args.Add("--agent");
            args.Add(agent);
            if (!string.IsNullOrWhiteSpace(prompt))
            {
                args.Add("--prompt");
                args.Add(prompt);
            }
        }

        args.Add("--json");
        var root = await RunJsonAsync(args, cancellationToken, CreateTimeout).ConfigureAwait(false);
        var result = ResultObject(root, "worktree create");
        var worktreeId = Text(result, "worktreeId")
            ?? Text(result["worktree"] as JsonObject, "id")
            ?? Text(result["worktree"] as JsonObject, "worktreeId")
            ?? string.Empty;
        var handle = Text(result["launch"]?["outcome"] as JsonObject, "handle")
            ?? Text(result, "agentTerminalHandle");
        return new RemoteWorktreeCreated(worktreeId, handle);
    }

    /// <inheritdoc />
    public async Task<bool> RemoveLocalWorktreeAsync(string worktreeId, CancellationToken cancellationToken = default)
    {
        var root = await RunJsonAsync(["worktree", "rm", "--worktree", $"id:{worktreeId}", "--json"], cancellationToken).ConfigureAwait(false);
        var result = ResultObject(root, "worktree rm");
        return Bool(result, "removed") || Bool(result, "removing");
    }

    /// <summary>Parses <c>orca environment list --json</c> output.</summary>
    public static IReadOnlyList<PairedEnvironment> ParseEnvironments(JsonObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var list = ResultObject(root, "environment list")["environments"] as JsonArray ?? [];
        var envs = new List<PairedEnvironment>();
        foreach (var item in list.OfType<JsonObject>())
        {
            var id = Text(item, "id");
            var name = Text(item, "name");
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
            {
                envs.Add(new PairedEnvironment(id, name));
            }
        }

        return envs;
    }

    /// <summary>Parses <c>orca worktree ps --json</c> output into local snapshots.</summary>
    public static (bool Truncated, int TotalCount, IReadOnlyList<LocalSessionSnapshot> Sessions) ParseLocalSessions(
        JsonObject root, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(root);
        var result = ResultObject(root, "worktree ps");
        var truncated = Bool(result, "truncated");
        var total = Int(result, "totalCount") ?? 0;
        var resolvedCwd = string.IsNullOrWhiteSpace(workingDirectory) ? string.Empty : PathResolution.Resolve(workingDirectory);
        var list = result["worktrees"] as JsonArray ?? [];
        var sessions = new List<LocalSessionSnapshot>(list.Count);
        foreach (var wt in list.OfType<JsonObject>())
        {
            if (Text(wt, "workspaceKind") is { Length: > 0 } kind && !string.Equals(kind, "git", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var worktreeId = Text(wt, "worktreeId") ?? string.Empty;
            var path = Text(wt, "path") ?? string.Empty;
            var pr = wt["linkedPR"] as JsonObject;
            var agents = wt["agents"] as JsonArray;
            var primary = PickPrimaryAgent(agents);
            var isCurrent = !string.IsNullOrEmpty(resolvedCwd)
                && !string.IsNullOrEmpty(path)
                && PathResolution.IsUnder(resolvedCwd, PathResolution.Resolve(path));
            sessions.Add(new LocalSessionSnapshot(
                WorktreeId: worktreeId,
                Repo: Text(wt, "repo") ?? string.Empty,
                DisplayName: Text(wt, "displayName") ?? string.Empty,
                Path: path,
                Branch: SessionTriage.ShortBranch(Text(wt, "branch")),
                IsMainWorktree: Bool(wt, "isMainWorktree"),
                IsArchived: Bool(wt, "isArchived"),
                Status: Text(wt, "status") ?? "inactive",
                Unread: Bool(wt, "unread"),
                LiveTerminalCount: Int(wt, "liveTerminalCount") ?? 0,
                LinkedPrNumber: Int(pr, "number"),
                LinkedPrState: Text(pr, "state"),
                Comment: Text(wt, "comment") ?? string.Empty,
                Agent: primary,
                PathExists: !string.IsNullOrEmpty(path) && Directory.Exists(path),
                DirtyFiles: null,
                UnpushedCommits: null,
                HasRemoteBranch: false,
                IsCurrentWorktree: isCurrent));
        }

        return (truncated, total, sessions);
    }

    /// <summary>Parses <c>orca repo list --json</c> output.</summary>
    public static IReadOnlyList<RemoteOrcaRepo> ParseRemoteRepos(JsonObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var list = ResultObject(root, "repo list")["repos"] as JsonArray ?? [];
        var repos = new List<RemoteOrcaRepo>();
        foreach (var item in list.OfType<JsonObject>())
        {
            var id = Text(item, "id");
            var name = Text(item, "displayName");
            var path = Text(item, "path") ?? string.Empty;
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
            {
                repos.Add(new RemoteOrcaRepo(id, name, path));
            }
        }

        return repos;
    }

    /// <summary>Parses <c>orca worktree ps --environment ... --json</c> output.</summary>
    public static IReadOnlyList<RemoteOrcaWorktree> ParseRemoteWorktrees(JsonObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var list = ResultObject(root, "worktree ps")["worktrees"] as JsonArray ?? [];
        var items = new List<RemoteOrcaWorktree>();
        foreach (var wt in list.OfType<JsonObject>())
        {
            items.Add(new RemoteOrcaWorktree(
                Text(wt, "repo") ?? string.Empty,
                SessionTriage.ShortBranch(Text(wt, "branch")),
                Text(wt, "displayName") ?? string.Empty));
        }

        return items;
    }

    /// <summary>Parses <c>orca agent installed --json</c> output.</summary>
    public static IReadOnlyList<InstalledOrcaAgent> ParseInstalledAgents(JsonObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var list = ResultObject(root, "agent installed")["agents"] as JsonArray ?? [];
        var agents = new List<InstalledOrcaAgent>();
        foreach (var item in list.OfType<JsonObject>())
        {
            if (Text(item, "id") is { Length: > 0 } id)
            {
                agents.Add(new InstalledOrcaAgent(id, Bool(item, "default")));
            }
        }

        return agents;
    }

    private async Task<JsonObject> RunJsonAsync(List<string> args, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var cli = executable ?? ResolveExecutable();
        var ran = await proc.RunAsync(new ProcRequest([cli, .. args]) { Timeout = timeout ?? CliTimeout }, cancellationToken).ConfigureAwait(false);
        var raw = ran.Out.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            var err = ran.Err.Trim();
            throw new Orca.OrcaUnavailableException(string.IsNullOrEmpty(err) ? $"orca {args[0]} failed (exit {ran.Code})" : err);
        }

        JsonObject root;
        try
        {
            root = JsonNode.Parse(raw) as JsonObject
                ?? throw new Orca.OrcaUnavailableException($"orca {args[0]} returned non-object JSON");
        }
        catch (JsonException e)
        {
            throw new Orca.OrcaUnavailableException($"orca {args[0]} returned invalid JSON: {e.Message}", e);
        }

        if (!Bool(root, "ok"))
        {
            var msg = Text(root["error"] as JsonObject, "message") ?? $"orca {args[0]} returned ok=false";
            throw new Orca.OrcaUnavailableException(msg);
        }

        return root;
    }

    private static LocalAgentInfo? PickPrimaryAgent(JsonArray? agents)
    {
        if (agents is null || agents.Count == 0)
        {
            return null;
        }

        var objects = agents.OfType<JsonObject>().ToList();
        if (objects.Count == 0)
        {
            return null;
        }

        var chosen = objects.FirstOrDefault(a => string.Equals(Text(a, "state"), "working", StringComparison.OrdinalIgnoreCase))
            ?? objects[0];
        return new LocalAgentInfo(
            AgentType: Text(chosen, "agentType") ?? string.Empty,
            State: Text(chosen, "state") ?? string.Empty,
            Title: Text(chosen, "conversationName") ?? Text(chosen, "taskTitle") ?? Text(chosen, "displayName") ?? string.Empty,
            LastSummary: Text(chosen, "lastAssistantMessage") ?? string.Empty);
    }

    private static JsonObject ResultObject(JsonObject root, string command) =>
        root["result"] as JsonObject
        ?? throw new Orca.OrcaUnavailableException($"orca {command} response missing result object");

    private static string? Text(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static bool Bool(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<bool>(out var flag) && flag;

    private static int? Int(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;
}
