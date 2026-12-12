using System.Globalization;

namespace Rig.Core.Bots;

/// <summary>Input passed to every silent collector in Stage 1.</summary>
public sealed record ReviewTarget(string Repo, string Ref, string? DiffContent = null);

/// <summary>Stage 1 silent collector: inspects code/diffs and returns normalized claims without posting to GitHub.</summary>
public interface IClaimCollector
{
    /// <summary>Stable collector module id.</summary>
    string Id { get; }

    /// <summary>Collects normalized review claims for <paramref name="target"/>.</summary>
    Task<IReadOnlyList<ReviewClaim>> CollectAsync(ReviewTarget target, CancellationToken cancellationToken = default);
}

/// <summary>Stage 2 fast decision classifier (Jev / Kev / local ONNX) for correlation and binary pass/fail gates.</summary>
public interface IDecisionClassifier
{
    /// <summary>Correlates nearby claim pairs and returns binary pass/fail probabilities for every claim.</summary>
    Task<ClassificationBatch> ClassifyAsync(
        IReadOnlyList<ReviewClaim> claims,
        IReadOnlyList<(string ClaimAId, string ClaimBId)> candidatePairs,
        CancellationToken cancellationToken = default);
}

/// <summary>Stage 3 bounded anonymized cross-examiner invoked only for ambiguous or contradictory clusters.</summary>
public interface IDiscourseVoter
{
    /// <summary>Casts one anonymized vote (CONCUR, WITHDRAW, or MAINTAIN_DISSENT with a settling experiment).</summary>
    Task<IReadOnlyList<DiscourseVote>> VoteAsync(
        AnonymizedDiscoursePrompt prompt,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 4-stage silent-collector quorum engine:
/// blind collection → Jev/Kev correlation &amp; binary gates → weighted quorum → bounded 1-round anonymized dissent.
/// </summary>
public sealed class QuorumEngine(
    IReadOnlyList<IClaimCollector> collectors,
    IDecisionClassifier classifier,
    IDiscourseVoter? discourseVoter = null)
{
    /// <summary>Runs the full quorum review pipeline for <paramref name="target"/>.</summary>
    public async Task<QuorumReviewResult> ReviewAsync(
        ReviewTarget target,
        QuorumPolicy policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(policy);

        // Stage 1: blind parallel collection (collectors never see each other's output).
        var collected = new List<ReviewClaim>();
        foreach (var collector in collectors)
        {
            var claims = await collector.CollectAsync(target, cancellationToken).ConfigureAwait(false);
            foreach (var claim in claims)
            {
                collected.Add(claim);
            }
        }

        if (collected.Count == 0)
        {
            return new QuorumReviewResult(target.Repo, target.Ref, 0, [], [], [], 0);
        }

        var ordered = collected.OrderBy(static c => c.Id, StringComparer.Ordinal).ToArray();
        var pairs = CandidatePairs(ordered, policy.ProximityLines);

        // Stage 2: fast decision-model correlation & binary pass/fail scoring.
        var classified = await classifier.ClassifyAsync(ordered, pairs, cancellationToken).ConfigureAwait(false);
        var scoreById = classified.Scores.ToDictionary(static s => s.ClaimId, StringComparer.Ordinal);
        var groups = ClusterClaims(ordered, classified.Correlations, policy.SuppressThreshold);

        var published = new List<QuorumCluster>();
        var splits = new List<QuorumCluster>();
        var suppressed = new List<QuorumCluster>();
        var discourseCalls = 0;

        for (var i = 0; i < groups.Count; i++)
        {
            var (claims, contradictory) = groups[i];
            var clusterId = $"C{(i + 1).ToString("D3", CultureInfo.InvariantCulture)}";
            var (cluster, calledDiscourse) = await ResolveClusterAsync(
                clusterId,
                claims,
                contradictory,
                scoreById,
                policy,
                cancellationToken).ConfigureAwait(false);

            if (calledDiscourse)
            {
                discourseCalls++;
            }

            switch (cluster.Outcome)
            {
                case ClusterOutcome.Consensus:
                    published.Add(cluster);
                    break;
                case ClusterOutcome.SplitDissent:
                    splits.Add(cluster);
                    break;
                default:
                    suppressed.Add(cluster);
                    break;
            }
        }

        return new QuorumReviewResult(target.Repo, target.Ref, ordered.Length, published, splits, suppressed, discourseCalls);
    }

    private async Task<(QuorumCluster Cluster, bool CalledDiscourse)> ResolveClusterAsync(
        string clusterId,
        ReviewClaim[] claims,
        bool contradictory,
        Dictionary<string, ClaimGateScore> scoreById,
        QuorumPolicy policy,
        CancellationToken cancellationToken)
    {
        var hasDeterministic = claims.Any(static c => c.Kind == CollectorKind.Deterministic);
        var distinctFamilies = claims
            .Select(static c => c.ModelFamily)
            .Where(static f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var llmFamilies = claims
            .Where(static c => c.Kind == CollectorKind.Llm)
            .Select(static c => c.ModelFamily)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        var weight = (hasDeterministic ? policy.DeterministicWeight : 0) + (llmFamilies * policy.LlmFamilyWeight);
        var maxSeverity = BestSeverity(claims);

        var scores = claims
            .Select(c => scoreById.TryGetValue(c.Id, out var s) ? s : new ClaimGateScore(c.Id, 0.5, 0.5, 0.0))
            .ToArray();
        var actionable = scores.Max(static s => s.ActionableProbability);
        var evidence = scores.Max(static s => s.HasEvidenceProbability);
        var nitpick = scores.Min(static s => s.NitpickOnlyProbability);

        // Clear high-confidence consensus (zero Stage 3 cost).
        if (!contradictory
            && weight >= policy.PublishWeightThreshold
            && (hasDeterministic || (actionable >= policy.HighConfidenceThreshold
                && evidence >= policy.HighConfidenceThreshold
                && nitpick <= policy.SuppressThreshold)))
        {
            return (BuildCluster(
                clusterId,
                ClusterOutcome.Consensus,
                weight,
                distinctFamilies,
                maxSeverity,
                actionable,
                contradictory,
                claims,
                [],
                [$"cleared quorum (weight={weight}, actionable={actionable:F2})"]), false);
        }

        // Clear low-signal noise / style nitpick without deterministic proof (zero Stage 3 cost).
        if (!hasDeterministic
            && !contradictory
            && (actionable <= policy.SuppressThreshold
                || evidence <= policy.SuppressThreshold
                || nitpick >= policy.HighConfidenceThreshold))
        {
            return (BuildCluster(
                clusterId,
                ClusterOutcome.Suppressed,
                weight,
                distinctFamilies,
                maxSeverity,
                actionable,
                contradictory,
                claims,
                [],
                [$"suppressed by binary gate (actionable={actionable:F2}, evidence={evidence:F2}, nitpick={nitpick:F2})"]), false);
        }

        // Stage 3: Ambiguous band, contradictory claims, or single-source high-severity -> bounded 1-round anonymized discourse.
        if (discourseVoter is null || policy.MaxDiscourseRounds <= 0)
        {
            var fallback = contradictory ? ClusterOutcome.SplitDissent : ClusterOutcome.Suppressed;
            return (BuildCluster(
                clusterId,
                fallback,
                weight,
                distinctFamilies,
                maxSeverity,
                actionable,
                contradictory,
                claims,
                [],
                ["ambiguous cluster with no discourse voter configured"]), false);
        }

        var anonymized = new AnonymizedDiscoursePrompt(
            clusterId,
            claims[0].File,
            contradictory,
            [
                .. claims.Select(static (c, idx) => new AnonymizedClaim(
                    $"Reviewer {(char)('A' + (idx % 26))}",
                    c.Severity,
                    c.Category,
                    c.Claim,
                    c.Evidence)),
            ]);

        var votes = await discourseVoter.VoteAsync(anonymized, cancellationToken).ConfigureAwait(false);
        var concurs = votes.Count(static v => v.Vote == DiscourseVoteKind.Concur);
        var withdraws = votes.Count(static v => v.Vote == DiscourseVoteKind.Withdraw);
        var dissents = votes.Count(static v => v.Vote == DiscourseVoteKind.MaintainDissent);

        if (dissents > 0)
        {
            return (BuildCluster(
                clusterId,
                ClusterOutcome.SplitDissent,
                weight + concurs,
                distinctFamilies,
                maxSeverity,
                actionable,
                contradictory,
                claims,
                votes,
                [$"explicit dissent after 1 anonymized round (concur={concurs}, dissent={dissents}, withdraw={withdraws})"]), true);
        }

        if (concurs > 0 && weight + concurs >= policy.PublishWeightThreshold)
        {
            return (BuildCluster(
                clusterId,
                ClusterOutcome.Consensus,
                weight + concurs,
                distinctFamilies,
                maxSeverity,
                actionable,
                contradictory,
                claims,
                votes,
                [$"upgraded to quorum via 1-round discourse (concur={concurs}, weight={weight + concurs})"]), true);
        }

        return (BuildCluster(
            clusterId,
            ClusterOutcome.Suppressed,
            weight,
            distinctFamilies,
            maxSeverity,
            actionable,
            contradictory,
            claims,
            votes,
            [$"withdrawn or insufficient support after discourse (concur={concurs}, withdraw={withdraws})"]), true);
    }

    private static QuorumCluster BuildCluster(
        string clusterId,
        ClusterOutcome outcome,
        int weight,
        string[] distinctFamilies,
        string maxSeverity,
        double actionable,
        bool contradictory,
        ReviewClaim[] claims,
        IReadOnlyList<DiscourseVote> votes,
        IReadOnlyList<string> reasons)
    {
        var experiments = votes
            .Where(static v => !string.IsNullOrWhiteSpace(v.SettlingExperiment))
            .Select(static v => v.SettlingExperiment!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return new QuorumCluster(
            clusterId,
            outcome,
            weight,
            distinctFamilies,
            maxSeverity,
            actionable,
            contradictory,
            claims,
            votes,
            experiments,
            reasons);
    }

    private static (string ClaimAId, string ClaimBId)[] CandidatePairs(ReviewClaim[] claims, int proximityLines)
    {
        var pairs = new List<(string, string)>();
        for (var i = 0; i < claims.Length; i++)
        {
            for (var j = i + 1; j < claims.Length; j++)
            {
                if (!string.Equals(claims[i].File, claims[j].File, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var distance = LineDistance(claims[i], claims[j]);
                if (distance <= proximityLines)
                {
                    pairs.Add((claims[i].Id, claims[j].Id));
                }
            }
        }

        return [.. pairs];
    }

    private static int LineDistance(ReviewClaim a, ReviewClaim b) =>
        a.EndLine < b.StartLine ? b.StartLine - a.EndLine
        : b.EndLine < a.StartLine ? a.StartLine - b.EndLine
        : 0;

    private static List<(ReviewClaim[] Claims, bool Contradictory)> ClusterClaims(
        ReviewClaim[] claims,
        IReadOnlyList<ClaimCorrelation> correlations,
        double minConfidence)
    {
        var parent = claims.ToDictionary(static c => c.Id, static c => c.Id, StringComparer.Ordinal);
        var contradictoryPairs = new HashSet<(string, string)>();

        string Find(string id)
        {
            while (!string.Equals(parent[id], id, StringComparison.Ordinal))
            {
                parent[id] = parent[parent[id]];
                id = parent[id];
            }

            return id;
        }

        void Union(string a, string b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (!string.Equals(ra, rb, StringComparison.Ordinal))
            {
                parent[rb] = ra;
            }
        }

        foreach (var corr in correlations)
        {
            if (corr.Confidence <= minConfidence || !parent.ContainsKey(corr.ClaimAId) || !parent.ContainsKey(corr.ClaimBId))
            {
                continue;
            }

            if (corr.Relation is ClaimRelation.Duplicate or ClaimRelation.SameRootCause or ClaimRelation.Contradictory)
            {
                Union(corr.ClaimAId, corr.ClaimBId);
                if (corr.Relation == ClaimRelation.Contradictory)
                {
                    _ = contradictoryPairs.Add((corr.ClaimAId, corr.ClaimBId));
                }
            }
        }

        var byRoot = claims
            .GroupBy(c => Find(c.Id), StringComparer.Ordinal)
            .OrderBy(static g => g.Select(static c => c.Id).Min(StringComparer.Ordinal), StringComparer.Ordinal);

        var result = new List<(ReviewClaim[], bool)>();
        foreach (var group in byRoot)
        {
            var members = group.OrderBy(static c => c.Id, StringComparer.Ordinal).ToArray();
            var ids = members.Select(static c => c.Id).ToHashSet(StringComparer.Ordinal);
            var hasContradiction = contradictoryPairs.Any(p => ids.Contains(p.Item1) && ids.Contains(p.Item2));
            result.Add((members, hasContradiction));
        }

        return result;
    }

    private static string BestSeverity(ReviewClaim[] claims) =>
        claims
            .Select(static c => c.Severity)
            .OrderBy(static s => SeverityRank(s))
            .First();

    private static int SeverityRank(string severity) => severity.ToUpperInvariant() switch
    {
        "P0" => 0,
        "P1" => 1,
        "P2" => 2,
        "P3" => 3,
        _ => 4,
    };
}
