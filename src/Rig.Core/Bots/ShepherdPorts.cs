using System.Globalization;
using System.Text.Json;
using Rig.Core.Bots.Machines;
using Rig.Core.Processes;

namespace Rig.Core.Bots;

/// <summary>One failing required check observed on a pull request.</summary>
/// <param name="Name">Check or workflow name.</param>
/// <param name="Conclusion">Failure conclusion (for example, <c>FAILURE</c>).</param>
/// <param name="Summary">Short diagnostic summary.</param>
public sealed record ShepherdCheckFailure(string Name, string Conclusion, string Summary);

/// <summary>One unresolved review thread observed on a pull request.</summary>
/// <param name="ThreadId">Opaque GitHub review thread identifier.</param>
/// <param name="ReviewerLogin">Thread author login.</param>
/// <param name="Path">File path the thread is anchored to.</param>
/// <param name="Line">Optional line number.</param>
/// <param name="Body">Thread comment body.</param>
/// <param name="IsResolved">Whether the thread is already resolved.</param>
/// <param name="IsDisputedOrDesignCall">Whether the comment is disputed or requests a design decision.</param>
public sealed record ShepherdReviewThread(
    string ThreadId,
    string ReviewerLogin,
    string Path,
    int? Line,
    string Body,
    bool IsResolved,
    bool IsDisputedOrDesignCall = false);

/// <summary>Observed GitHub state of one pull request targeted by the shepherd.</summary>
/// <param name="PullRequest">Target pull request metadata.</param>
/// <param name="HeadSha">Current head commit SHA.</param>
/// <param name="BaseBranch">Target base branch name.</param>
/// <param name="HasConflict">Whether the pull request has merge conflicts with its base branch.</param>
/// <param name="IsQueuedToLand">Whether auto-merge / landing queue is enabled.</param>
/// <param name="IsLandingHead">Whether this PR is the single oldest queued landing head in its repository.</param>
/// <param name="RepositoryHasMergeQueue">Whether the repository uses a native GitHub merge queue.</param>
/// <param name="FailedChecks">Failing required checks on <paramref name="HeadSha"/>.</param>
/// <param name="UnresolvedThreads">Open unresolved review threads on the pull request.</param>
public sealed record ShepherdPullRequestSnapshot(
    PullRequestTarget PullRequest,
    string HeadSha,
    string BaseBranch,
    bool HasConflict,
    bool IsQueuedToLand,
    bool IsLandingHead,
    bool RepositoryHasMergeQueue,
    IReadOnlyList<ShepherdCheckFailure> FailedChecks,
    IReadOnlyList<ShepherdReviewThread> UnresolvedThreads);

/// <summary>Result of pushing a fix or landing-head rebase onto the leased pull request branch.</summary>
/// <param name="CommitSha">The pushed commit SHA on GitHub.</param>
/// <param name="BranchName">The branch pushed to.</param>
public sealed record PushBranchResult(string CommitSha, string BranchName);

/// <summary>GitHub port for the Shepherd vertical slice.</summary>
public interface IShepherdGitHubPort
{
    /// <summary>Reads the current pull request snapshot (head SHA, checks, threads, conflict and queue state).</summary>
    Task<ShepherdPullRequestSnapshot> ReadSnapshotAsync(string repository, int pullRequestNumber, CancellationToken cancellationToken = default);

    /// <summary>Pushes a diff previously produced by <see cref="IShepherdSandboxPort.ProduceChangeAsync"/> onto the leased non-default, non-fork PR branch.</summary>
    Task<PushBranchResult> PushPrBranchAsync(
        PullRequestTarget pullRequest,
        string diffPatch,
        string commitMessage,
        CancellationToken cancellationToken = default);

    /// <summary>Resolves an allowlisted automated reviewer's thread on a non-fork PR, citing <paramref name="fixCommitSha"/>.</summary>
    Task ResolveThreadAsync(
        PullRequestTarget pullRequest,
        string threadId,
        string fixCommitSha,
        string summary,
        CancellationToken cancellationToken = default);

    /// <summary>Sets or clears a single label (such as <c>stop-updating</c>) on the leased pull request.</summary>
    Task ApplyLabelAsync(
        PullRequestTarget pullRequest,
        string label,
        LabelAction action,
        CancellationToken cancellationToken = default);

    /// <summary>Rebases the single landing head PR onto its base branch and pushes with <c>--force-with-lease</c>.</summary>
    Task<PushBranchResult> RebaseLandingHeadAsync(
        PullRequestTarget pullRequest,
        CancellationToken cancellationToken = default);
}

/// <summary>Input to a credential-free <c>ProduceChange</c> sandbox run.</summary>
public sealed record SandboxProduceRequest(
    string WorkItemId,
    WorkTarget Target,
    string HeadSha,
    string PromptSummary,
    IReadOnlyList<string> FrozenCommands,
    IReadOnlyList<string> AllowedMounts);

/// <summary>Output of a credential-free <c>ProduceChange</c> sandbox run.</summary>
public sealed record SandboxProduceResult(
    string DiffHash,
    string DiffPatch,
    IReadOnlyList<string> TouchedPaths,
    string? ProducerQuestion = null);

/// <summary>Input to a fresh, clean <c>VerifyEvidence</c> sandbox run.</summary>
public sealed record SandboxVerifyRequest(
    string WorkItemId,
    WorkTarget Target,
    string DiffHash,
    string DiffPatch,
    IReadOnlyList<string> FrozenCommands,
    string? ExpectedTestFileHash);

/// <summary>Output of a fresh <c>VerifyEvidence</c> sandbox run.</summary>
public sealed record SandboxVerifyResult(
    bool Passed,
    string Receipt,
    IReadOnlyList<string> CommandsExecuted,
    string? ObservedTestFileHash);

/// <summary>
/// Sandbox port for <c>ProduceChange</c> and <c>VerifyEvidence</c>. Implementations must never pass GitHub tokens
/// or network access into producer or verifier containers.
/// </summary>
public interface IShepherdSandboxPort
{
    /// <summary>Produces a candidate diff in a credential-free, network-isolated container.</summary>
    Task<SandboxProduceResult> ProduceChangeAsync(SandboxProduceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Verifies a candidate diff in a fresh, clean, network-isolated container.</summary>
    Task<SandboxVerifyResult> VerifyEvidenceAsync(SandboxVerifyRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Rootless Podman implementation of <see cref="IShepherdSandboxPort"/> enforcing <c>--network=none</c>,
/// <c>--read-only</c>, <c>--cap-drop=ALL</c>, and stripping every GitHub/credential environment variable so ZERO
/// GitHub tokens ever enter <c>ProduceChange</c> or <c>VerifyEvidence</c> containers.
/// </summary>
public sealed class PodmanShepherdSandbox : IShepherdSandboxPort
{
    /// <summary>Environment variables explicitly stripped from every sandbox container invocation.</summary>
    public static readonly IReadOnlyList<string> StrippedCredentialEnvVars =
    [
        "GITHUB_TOKEN",
        "GH_TOKEN",
        "GH_ENTERPRISE_TOKEN",
        "GITHUB_APP_PRIVATE_KEY",
        "RIG_FACTORY_KEY",
        "GIT_ASKPASS",
        "SSH_AUTH_SOCK",
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private readonly IProc _proc;
    private readonly string _containerImage;
    private readonly string _podmanExecutable;

    /// <summary>Creates a rootless Podman sandbox adapter.</summary>
    public PodmanShepherdSandbox(
        IProc proc,
        string containerImage = "ghcr.io/rtkelly-labs/rig-factory-sandbox:latest",
        string podmanExecutable = "podman")
    {
        ArgumentNullException.ThrowIfNull(proc);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerImage);
        ArgumentException.ThrowIfNullOrWhiteSpace(podmanExecutable);
        _proc = proc;
        _containerImage = containerImage;
        _podmanExecutable = podmanExecutable;
    }

    /// <summary>Builds the exact rootless Podman <see cref="ProcRequest"/> for <c>ProduceChange</c>.</summary>
    public ProcRequest BuildProduceRequest(SandboxProduceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        List<string> argv =
        [
            _podmanExecutable,
            "run",
            "--rm",
            "--network=none",
            "--read-only",
            "--cap-drop=ALL",
            "--security-opt=no-new-privileges",
            "--tmpfs",
            "/tmp:rw,noexec,nosuid,size=256m",
            "-i",
        ];

        foreach (var mount in request.AllowedMounts)
        {
            if (string.IsNullOrWhiteSpace(mount))
            {
                continue;
            }

            argv.Add("--volume");
            argv.Add(mount);
        }

        argv.Add(_containerImage);
        argv.Add("produce");

        return new ProcRequest(argv)
        {
            Unset = StrippedCredentialEnvVars,
            StdinText = JsonSerializer.Serialize(request, JsonOptions),
        };
    }

    /// <summary>Builds the exact rootless Podman <see cref="ProcRequest"/> for <c>VerifyEvidence</c>.</summary>
    public ProcRequest BuildVerifyRequest(SandboxVerifyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string[] argv =
        [
            _podmanExecutable,
            "run",
            "--rm",
            "--network=none",
            "--read-only",
            "--cap-drop=ALL",
            "--security-opt=no-new-privileges",
            "--tmpfs",
            "/tmp:rw,noexec,nosuid,size=256m",
            "-i",
            _containerImage,
            "verify",
        ];

        return new ProcRequest(argv)
        {
            Unset = StrippedCredentialEnvVars,
            StdinText = JsonSerializer.Serialize(request, JsonOptions),
        };
    }

    /// <inheritdoc />
    public async Task<SandboxProduceResult> ProduceChangeAsync(SandboxProduceRequest request, CancellationToken cancellationToken = default)
    {
        var procRequest = BuildProduceRequest(request);
        var ran = await _proc.RunAsync(procRequest, cancellationToken).ConfigureAwait(false);
        ran.EnsureOk(procRequest.Argv);

        return JsonSerializer.Deserialize<SandboxProduceResult>(ran.Out, JsonOptions)
            ?? throw new InvalidDataException("Podman produce sandbox returned empty output.");
    }

    /// <inheritdoc />
    public async Task<SandboxVerifyResult> VerifyEvidenceAsync(SandboxVerifyRequest request, CancellationToken cancellationToken = default)
    {
        var procRequest = BuildVerifyRequest(request);
        var ran = await _proc.RunAsync(procRequest, cancellationToken).ConfigureAwait(false);
        ran.EnsureOk(procRequest.Argv);

        return JsonSerializer.Deserialize<SandboxVerifyResult>(ran.Out, JsonOptions)
            ?? throw new InvalidDataException("Podman verify sandbox returned empty output.");
    }
}

/// <summary>
/// <c>gh</c>/<c>git</c>-backed implementation of <see cref="IShepherdGitHubPort"/> through <see cref="IProc"/>.
/// Enforces non-default-branch and non-fork guards before every mutating operation.
/// </summary>
public sealed class GhShepherdGitHubPort : IShepherdGitHubPort
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IProc _proc;
    private readonly string? _workingDirectory;

    /// <summary>Creates a GitHub adapter backed by <paramref name="proc"/>.</summary>
    public GhShepherdGitHubPort(IProc proc, string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(proc);
        _proc = proc;
        _workingDirectory = workingDirectory;
    }

    /// <inheritdoc />
    public async Task<ShepherdPullRequestSnapshot> ReadSnapshotAsync(
        string repository,
        int pullRequestNumber,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pullRequestNumber);

        string[] argv =
        [
            "gh",
            "pr",
            "view",
            pullRequestNumber.ToString(CultureInfo.InvariantCulture),
            "--repo",
            repository,
            "--json",
            "headRefName,headRefOid,baseRefName,isCrossRepository,mergeable,autoMergeRequest,statusCheckRollup,author",
        ];

        var ran = await _proc.RunAsync(new ProcRequest(argv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        ran.EnsureOk(argv);

        var pr = JsonSerializer.Deserialize<PrViewWire>(ran.Out, JsonOptions)
            ?? throw new InvalidDataException($"gh pr view returned empty output for {repository}#{pullRequestNumber}.");

        var authorLogin = pr.Author?.Login ?? string.Empty;
        var isDependencyBot = authorLogin.Contains("renovate", StringComparison.OrdinalIgnoreCase)
            || authorLogin.Contains("dependabot", StringComparison.OrdinalIgnoreCase);
        var target = new PullRequestTarget(
            Repository: repository,
            Number: pullRequestNumber,
            BranchName: pr.HeadRefName ?? string.Empty,
            DefaultBranchName: string.IsNullOrWhiteSpace(pr.BaseRefName) ? "main" : pr.BaseRefName,
            IsFork: pr.IsCrossRepository,
            IsDependencyBotPr: isDependencyBot);

        var failedChecks = (pr.StatusCheckRollup ?? [])
            .Where(check => check.Conclusion is not null
                && (check.Conclusion.Equals("FAILURE", StringComparison.OrdinalIgnoreCase)
                    || check.Conclusion.Equals("ERROR", StringComparison.OrdinalIgnoreCase)
                    || check.Conclusion.Equals("TIMED_OUT", StringComparison.OrdinalIgnoreCase)))
            .Select(check => new ShepherdCheckFailure(
                check.Name ?? "check",
                check.Conclusion!,
                check.DetailsUrl ?? check.Conclusion!))
            .ToList();

        var threads = await ReadUnresolvedThreadsAsync(repository, pullRequestNumber, cancellationToken).ConfigureAwait(false);

        return new ShepherdPullRequestSnapshot(
            PullRequest: target,
            HeadSha: pr.HeadRefOid ?? string.Empty,
            BaseBranch: target.DefaultBranchName,
            HasConflict: string.Equals(pr.Mergeable, "CONFLICTING", StringComparison.OrdinalIgnoreCase),
            IsQueuedToLand: pr.AutoMergeRequest is not null,
            IsLandingHead: pr.AutoMergeRequest is not null,
            RepositoryHasMergeQueue: false,
            FailedChecks: failedChecks,
            UnresolvedThreads: threads);
    }

    /// <inheritdoc />
    public async Task<PushBranchResult> PushPrBranchAsync(
        PullRequestTarget pullRequest,
        string diffPatch,
        string commitMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        ArgumentException.ThrowIfNullOrWhiteSpace(commitMessage);

        EnsureMutablePullRequestBranch(pullRequest);

        if (!string.IsNullOrWhiteSpace(diffPatch))
        {
            string[] applyArgv = ["git", "apply", "--index", "-"];
            var applied = await _proc.RunAsync(
                new ProcRequest(applyArgv) { WorkingDirectory = _workingDirectory, StdinText = diffPatch },
                cancellationToken).ConfigureAwait(false);
            applied.EnsureOk(applyArgv);
        }

        string[] commitArgv = ["git", "commit", "-m", commitMessage];
        var committed = await _proc.RunAsync(new ProcRequest(commitArgv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        committed.EnsureOk(commitArgv);

        string[] revArgv = ["git", "rev-parse", "HEAD"];
        var rev = await _proc.RunAsync(new ProcRequest(revArgv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        rev.EnsureOk(revArgv);
        var sha = rev.Out.Trim();

        string[] pushArgv = ["git", "push", "--force-with-lease", "origin", $"HEAD:{pullRequest.BranchName}"];
        var pushed = await _proc.RunAsync(new ProcRequest(pushArgv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        pushed.EnsureOk(pushArgv);

        return new PushBranchResult(sha, pullRequest.BranchName);
    }

    /// <inheritdoc />
    public async Task ResolveThreadAsync(
        PullRequestTarget pullRequest,
        string threadId,
        string fixCommitSha,
        string summary,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentException.ThrowIfNullOrWhiteSpace(fixCommitSha);

        EnsureMutablePullRequestBranch(pullRequest);

        var replyBody = string.IsNullOrWhiteSpace(summary)
            ? $"Fixed in commit `{fixCommitSha}`."
            : $"Fixed in commit `{fixCommitSha}`: {summary}";

        string[] replyArgv =
        [
            "gh",
            "api",
            "graphql",
            "-f",
            "query=mutation($thread:ID!,$body:String!){addPullRequestReviewThreadReply(input:{pullRequestReviewThreadId:$thread,body:$body}){comment{url}}}",
            "-f",
            $"thread={threadId}",
            "-f",
            $"body={replyBody}",
        ];
        var replied = await _proc.RunAsync(new ProcRequest(replyArgv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        replied.EnsureOk(replyArgv);

        string[] resolveArgv =
        [
            "gh",
            "api",
            "graphql",
            "-f",
            "query=mutation($thread:ID!){resolveReviewThread(input:{threadId:$thread}){thread{id isResolved}}}",
            "-f",
            $"thread={threadId}",
        ];
        var resolved = await _proc.RunAsync(new ProcRequest(resolveArgv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        resolved.EnsureOk(resolveArgv);
    }

    /// <inheritdoc />
    public async Task ApplyLabelAsync(
        PullRequestTarget pullRequest,
        string label,
        LabelAction action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);

        var flag = action == LabelAction.Set ? "--add-label" : "--remove-label";
        string[] argv =
        [
            "gh",
            "pr",
            "edit",
            pullRequest.Number.ToString(CultureInfo.InvariantCulture),
            "--repo",
            pullRequest.Repository,
            flag,
            label,
        ];
        var ran = await _proc.RunAsync(new ProcRequest(argv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        ran.EnsureOk(argv);
    }

    /// <inheritdoc />
    public async Task<PushBranchResult> RebaseLandingHeadAsync(
        PullRequestTarget pullRequest,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        EnsureMutablePullRequestBranch(pullRequest);

        string[] rebaseArgv = ["git", "rebase", $"origin/{pullRequest.DefaultBranchName}"];
        var rebased = await _proc.RunAsync(new ProcRequest(rebaseArgv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        rebased.EnsureOk(rebaseArgv);

        string[] revArgv = ["git", "rev-parse", "HEAD"];
        var rev = await _proc.RunAsync(new ProcRequest(revArgv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        rev.EnsureOk(revArgv);
        var sha = rev.Out.Trim();

        string[] pushArgv = ["git", "push", "--force-with-lease", "origin", $"HEAD:{pullRequest.BranchName}"];
        var pushed = await _proc.RunAsync(new ProcRequest(pushArgv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        pushed.EnsureOk(pushArgv);

        return new PushBranchResult(sha, pullRequest.BranchName);
    }

    private async Task<IReadOnlyList<ShepherdReviewThread>> ReadUnresolvedThreadsAsync(
        string repository,
        int pullRequestNumber,
        CancellationToken cancellationToken)
    {
        var parts = repository.Split('/', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            return [];
        }

        string[] argv =
        [
            "gh",
            "api",
            "graphql",
            "-f",
            "query=query($owner:String!,$name:String!,$number:Int!){repository(owner:$owner,name:$name){pullRequest(number:$number){reviewThreads(first:50){nodes{id isResolved path line comments(first:1){nodes{author{login} body}}}}}}}",
            "-f",
            $"owner={parts[0]}",
            "-f",
            $"name={parts[1]}",
            "-F",
            $"number={pullRequestNumber.ToString(CultureInfo.InvariantCulture)}",
        ];
        var ran = await _proc.RunAsync(new ProcRequest(argv) { WorkingDirectory = _workingDirectory }, cancellationToken).ConfigureAwait(false);
        if (!ran.Ok || string.IsNullOrWhiteSpace(ran.Out))
        {
            return [];
        }

        var response = JsonSerializer.Deserialize<ThreadsGraphQlWire>(ran.Out, JsonOptions);
        var nodes = response?.Data?.Repository?.PullRequest?.ReviewThreads?.Nodes ?? [];
        var list = new List<ShepherdReviewThread>();
        foreach (var node in nodes)
        {
            if (node.IsResolved || string.IsNullOrWhiteSpace(node.Id))
            {
                continue;
            }

            var first = node.Comments?.Nodes?.FirstOrDefault();
            var login = first?.Author?.Login ?? "ghost";
            list.Add(new ShepherdReviewThread(
                node.Id,
                login,
                node.Path ?? string.Empty,
                node.Line,
                first?.Body ?? string.Empty,
                IsResolved: false));
        }

        return list;
    }

    private static void EnsureMutablePullRequestBranch(PullRequestTarget pullRequest)
    {
        if (pullRequest.IsFork)
        {
            throw new InvalidOperationException($"Refusing to mutate fork pull request {pullRequest.Repository}#{pullRequest.Number}.");
        }

        if (pullRequest.IsDefaultBranch)
        {
            throw new InvalidOperationException($"Refusing to mutate default branch '{pullRequest.BranchName}' on {pullRequest.Repository}.");
        }
    }

    private sealed record PrAuthorWire(string? Login);

    private sealed record PrCheckWire(string? Name, string? Conclusion, string? DetailsUrl);

    private sealed record PrViewWire(
        string? HeadRefName,
        string? HeadRefOid,
        string? BaseRefName,
        bool IsCrossRepository,
        string? Mergeable,
        JsonElement? AutoMergeRequest,
        List<PrCheckWire>? StatusCheckRollup,
        PrAuthorWire? Author);

    private sealed record ThreadAuthorWire(string? Login);

    private sealed record ThreadCommentWire(ThreadAuthorWire? Author, string? Body);

    private sealed record ThreadCommentsWire(List<ThreadCommentWire>? Nodes);

    private sealed record ThreadNodeWire(string? Id, bool IsResolved, string? Path, int? Line, ThreadCommentsWire? Comments);

    private sealed record ThreadListWire(List<ThreadNodeWire>? Nodes);

    private sealed record ThreadPrWire(ThreadListWire? ReviewThreads);

    private sealed record ThreadRepoWire(ThreadPrWire? PullRequest);

    private sealed record ThreadDataWire(ThreadRepoWire? Repository);

    private sealed record ThreadsGraphQlWire(ThreadDataWire? Data);
}
