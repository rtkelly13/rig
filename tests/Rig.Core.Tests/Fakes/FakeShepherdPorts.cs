using Rig.Core.Bots;
using Rig.Core.Bots.Machines;

namespace Rig.Core.Tests.Fakes;

/// <summary>Recorded thread resolution call captured by <see cref="FakeShepherdGitHubPort"/>.</summary>
public sealed record RecordedThreadResolution(
    PullRequestTarget PullRequest,
    string ThreadId,
    string FixCommitSha,
    string Summary);

/// <summary>Recorded label mutation captured by <see cref="FakeShepherdGitHubPort"/>.</summary>
public sealed record RecordedLabelAction(
    PullRequestTarget PullRequest,
    string Label,
    LabelAction Action);

/// <summary>In-memory test double for <see cref="IShepherdGitHubPort"/>.</summary>
public sealed class FakeShepherdGitHubPort(ShepherdPullRequestSnapshot snapshot) : IShepherdGitHubPort
{
    public ShepherdPullRequestSnapshot Snapshot { get; set; } = snapshot;

    public string NextPushCommitSha { get; set; } = "fixsha1234567890";

    public int ReadSnapshotCalls { get; private set; }

    public int PushPrBranchCalls { get; private set; }

    public int RebaseLandingHeadCalls { get; private set; }

    public List<RecordedThreadResolution> ResolvedThreads { get; } = [];

    public List<RecordedLabelAction> LabelActions { get; } = [];

    public List<(PullRequestTarget PullRequest, string ExpectedHeadSha, string DiffPatch, string CommitMessage)> Pushes { get; } = [];

    public Task<ShepherdPullRequestSnapshot> ReadSnapshotAsync(
        string repository,
        int pullRequestNumber,
        CancellationToken cancellationToken = default)
    {
        ReadSnapshotCalls++;
        return Task.FromResult(Snapshot);
    }

    public Task<PushBranchResult> PushPrBranchAsync(
        PullRequestTarget pullRequest,
        string expectedHeadSha,
        string diffPatch,
        string commitMessage,
        CancellationToken cancellationToken = default)
    {
        PushPrBranchCalls++;
        Pushes.Add((pullRequest, expectedHeadSha, diffPatch, commitMessage));
        return Task.FromResult(new PushBranchResult(NextPushCommitSha, pullRequest.BranchName));
    }

    public Task ResolveThreadAsync(
        PullRequestTarget pullRequest,
        string threadId,
        string fixCommitSha,
        string summary,
        CancellationToken cancellationToken = default)
    {
        ResolvedThreads.Add(new RecordedThreadResolution(pullRequest, threadId, fixCommitSha, summary));
        return Task.CompletedTask;
    }

    public Task ApplyLabelAsync(
        PullRequestTarget pullRequest,
        string label,
        LabelAction action,
        CancellationToken cancellationToken = default)
    {
        LabelActions.Add(new RecordedLabelAction(pullRequest, label, action));
        return Task.CompletedTask;
    }

    public Task<PushBranchResult> RebaseLandingHeadAsync(
        PullRequestTarget pullRequest,
        string expectedHeadSha,
        CancellationToken cancellationToken = default)
    {
        RebaseLandingHeadCalls++;
        return Task.FromResult(new PushBranchResult(NextPushCommitSha, pullRequest.BranchName));
    }
}

/// <summary>In-memory test double for <see cref="IShepherdSandboxPort"/>.</summary>
public sealed class FakeShepherdSandboxPort : IShepherdSandboxPort
{
    public SandboxProduceResult NextProduceResult { get; set; } = new(
        DiffHash: "diff-hash-001",
        DiffPatch: "diff --git a/src/Foo.cs b/src/Foo.cs\n+fix",
        TouchedPaths: ["src/Foo.cs"]);

    public SandboxVerifyResult NextVerifyResult { get; set; } = new(
        Passed: true,
        Receipt: "verify-ok",
        CommandsExecuted: [],
        ObservedTestFileHash: null);

    public List<SandboxProduceRequest> ProduceRequests { get; } = [];

    public List<SandboxVerifyRequest> VerifyRequests { get; } = [];

    public Task<SandboxProduceResult> ProduceChangeAsync(
        SandboxProduceRequest request,
        CancellationToken cancellationToken = default)
    {
        ProduceRequests.Add(request);
        return Task.FromResult(NextProduceResult);
    }

    public Task<SandboxVerifyResult> VerifyEvidenceAsync(
        SandboxVerifyRequest request,
        CancellationToken cancellationToken = default)
    {
        VerifyRequests.Add(request);
        return Task.FromResult(NextVerifyResult);
    }
}

/// <summary>In-memory test double for <see cref="IMemoryStore"/>.</summary>
public sealed class FakeMemoryStore(string backendName = "fake-memory") : IMemoryStore
{
    public string BackendName { get; } = backendName;

    public int SyncPullCalls { get; private set; }

    public int SyncPushCalls { get; private set; }

    public List<MemoryItem> Items { get; } = [];

    public List<(string ItemId, string Note)> Notes { get; } = [];

    public Task<MemorySyncResult> SyncPullAsync(CancellationToken cancellationToken = default)
    {
        SyncPullCalls++;
        return Task.FromResult(new MemorySyncResult(true, BackendName, "pulled"));
    }

    public Task<IReadOnlyList<MemoryItem>> ListReadyAsync(string? label = null, CancellationToken cancellationToken = default)
    {
        IEnumerable<MemoryItem> result = Items;
        if (!string.IsNullOrWhiteSpace(label))
        {
            result = result.Where(item => item.Labels.Contains(label, StringComparer.OrdinalIgnoreCase));
        }

        return Task.FromResult<IReadOnlyList<MemoryItem>>([.. result]);
    }

    public Task RecordNoteAsync(string itemId, string note, CancellationToken cancellationToken = default)
    {
        Notes.Add((itemId, note));
        return Task.CompletedTask;
    }

    public Task<string> CreateFollowUpAsync(
        string title,
        string description,
        IReadOnlyList<string>? labels = null,
        CancellationToken cancellationToken = default)
    {
        var id = $"mem-{Items.Count + 1}";
        Items.Add(new MemoryItem(id, title, "open", labels ?? [], description));
        return Task.FromResult(id);
    }

    public Task<MemorySyncResult> SyncPushAsync(CancellationToken cancellationToken = default)
    {
        SyncPushCalls++;
        return Task.FromResult(new MemorySyncResult(true, BackendName, "pushed"));
    }
}
