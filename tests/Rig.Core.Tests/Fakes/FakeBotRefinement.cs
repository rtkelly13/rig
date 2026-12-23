using Rig.Core.Bots;

namespace Rig.Core.Tests.Fakes;

/// <summary>An <see cref="IPacketRunner"/> fake that records calls and answers via a delegate.</summary>
public sealed class FakePacketRunner(Func<EvalPacket, string, PacketOutput> answer) : IPacketRunner
{
    /// <summary>Every evaluated packet id and policy content in call order.</summary>
    public List<(string PacketId, EvalSplit Split, string PolicyContent)> Calls { get; } = [];

    /// <inheritdoc />
    public Task<PacketOutput> RunAsync(EvalPacket packet, string policyContent, CancellationToken cancellationToken = default)
    {
        Calls.Add((packet.Id, packet.Split, policyContent));
        return Task.FromResult(answer(packet, policyContent));
    }
}

/// <summary>An <see cref="ICandidateProposer"/> fake that records every <see cref="ProposalContext"/> and pops scripted proposals.</summary>
public sealed class FakeCandidateProposer(params CandidateProposal?[] proposals) : ICandidateProposer
{
    private readonly Queue<CandidateProposal?> _queue = new(proposals);

    /// <summary>Every context passed to the proposer, useful for verifying held-out packets are never leaked.</summary>
    public List<ProposalContext> Contexts { get; } = [];

    /// <inheritdoc />
    public Task<CandidateProposal?> ProposeAsync(ProposalContext context, CancellationToken cancellationToken = default)
    {
        Contexts.Add(context);
        return Task.FromResult(_queue.Count > 0 ? _queue.Dequeue() : null);
    }
}

/// <summary>An <see cref="IClaimCollector"/> fake returning fixed claims for a target.</summary>
public sealed class FakeClaimCollector(string id, params ReviewClaim[] claims) : IClaimCollector
{
    /// <inheritdoc />
    public string Id { get; } = id;

    /// <summary>Targets observed by this collector.</summary>
    public List<ReviewTarget> Targets { get; } = [];

    /// <inheritdoc />
    public Task<IReadOnlyList<ReviewClaim>> CollectAsync(ReviewTarget target, CancellationToken cancellationToken = default)
    {
        Targets.Add(target);
        return Task.FromResult<IReadOnlyList<ReviewClaim>>(claims);
    }
}

/// <summary>An <see cref="IDecisionClassifier"/> fake answering via a delegate.</summary>
public sealed class FakeDecisionClassifier(
    Func<IReadOnlyList<ReviewClaim>, IReadOnlyList<(string ClaimAId, string ClaimBId)>, ClassificationBatch> classify)
    : IDecisionClassifier
{
    /// <inheritdoc />
    public Task<ClassificationBatch> ClassifyAsync(
        IReadOnlyList<ReviewClaim> claims,
        IReadOnlyList<(string ClaimAId, string ClaimBId)> candidatePairs,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(classify(claims, candidatePairs));
}

/// <summary>An <see cref="IDiscourseVoter"/> fake capturing anonymized prompts and returning scripted votes.</summary>
public sealed class FakeDiscourseVoter(Func<AnonymizedDiscoursePrompt, IReadOnlyList<DiscourseVote>> vote) : IDiscourseVoter
{
    /// <summary>Every anonymized prompt sent to Stage 3 discourse.</summary>
    public List<AnonymizedDiscoursePrompt> Prompts { get; } = [];

    /// <inheritdoc />
    public Task<IReadOnlyList<DiscourseVote>> VoteAsync(
        AnonymizedDiscoursePrompt prompt,
        CancellationToken cancellationToken = default)
    {
        Prompts.Add(prompt);
        return Task.FromResult(vote(prompt));
    }
}

/// <summary>An in-memory <see cref="IMemoryStore"/> fake backed by <see cref="MemoryGraph"/>.</summary>
public sealed class FakeMemoryStore(string id = "fake-memory", TimeProvider? clock = null) : IMemoryStore
{
    private readonly List<MemoryItem> _items = [];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private int _seq;

    /// <inheritdoc />
    public string Id { get; } = id;

    /// <inheritdoc />
    public Task<IReadOnlyList<MemoryItem>> QueryAsync(MemoryQuery query, CancellationToken cancellationToken = default)
    {
        if (query.ReadyOnly)
        {
            return Task.FromResult(MemoryGraph.ReadyItems(_items, query.Repo, query.Limit));
        }

        IReadOnlyList<MemoryItem> all =
        [
            .. _items
                .Where(i => string.IsNullOrWhiteSpace(query.Repo) || string.Equals(i.Repo, query.Repo, StringComparison.OrdinalIgnoreCase))
                .Take(Math.Max(1, query.Limit)),
        ];
        return Task.FromResult(all);
    }

    /// <inheritdoc />
    public Task<MemoryItem> UpsertAsync(MemoryWriteRequest request, CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        var itemId = string.IsNullOrWhiteSpace(request.Id) ? $"mem-{++_seq:x8}" : request.Id;
        var item = new MemoryItem(
            itemId,
            request.Repo,
            request.Title,
            request.Priority,
            MemoryStatus.Open,
            request.Tags ?? [],
            request.Edges ?? [],
            Notes: request.Notes,
            CreatedAt: now,
            UpdatedAt: now);
        _items.RemoveAll(i => string.Equals(i.Id, itemId, StringComparison.OrdinalIgnoreCase));
        _items.Add(item);
        return Task.FromResult(item);
    }

    /// <inheritdoc />
    public Task<bool> ClaimAsync(string itemId, string workerId, CancellationToken cancellationToken = default)
    {
        var idx = _items.FindIndex(i => string.Equals(i.Id, itemId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || _items[idx].Status != MemoryStatus.Open)
        {
            return Task.FromResult(false);
        }

        _items[idx] = _items[idx] with { Status = MemoryStatus.InProgress, ClaimedBy = workerId, UpdatedAt = _clock.GetUtcNow() };
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<bool> CloseAsync(string itemId, string resolution, CancellationToken cancellationToken = default)
    {
        var idx = _items.FindIndex(i => string.Equals(i.Id, itemId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || _items[idx].Status == MemoryStatus.Closed)
        {
            return Task.FromResult(false);
        }

        _items[idx] = _items[idx] with { Status = MemoryStatus.Closed, Notes = resolution, UpdatedAt = _clock.GetUtcNow() };
        return Task.FromResult(true);
    }
}

/// <summary>An <see cref="ISoftwareFactory"/> fake supplying fixed test doubles.</summary>
public sealed class FakeSoftwareFactory(
    IReadOnlyList<IClaimCollector> collectors,
    IDecisionClassifier classifier,
    IDiscourseVoter? voter = null,
    IMemoryStore? memoryStore = null)
    : ISoftwareFactory
{
    /// <inheritdoc />
    public IReadOnlyList<IClaimCollector> CreateCollectors(FactoryManifest manifest) => collectors;

    /// <inheritdoc />
    public IDecisionClassifier CreateClassifier(FactoryManifest manifest) => classifier;

    /// <inheritdoc />
    public IDiscourseVoter? CreateDiscourseVoter(FactoryManifest manifest) => voter;

    /// <inheritdoc />
    public IMemoryStore? CreateMemoryStore(FactoryManifest manifest, TrustZone trustZone = TrustZone.PublicSdlc) => memoryStore;
}
