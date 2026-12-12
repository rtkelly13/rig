using System.Globalization;

namespace Rig.Core.Bots;

/// <summary>
/// Bounded autonomous refinement loop:
/// <c>Measure baseline → Propose (dev only) → Constitution Guard → Dev Fast-Fail → Held-Out Gate → Judge → Ledger</c>.
/// </summary>
public sealed class RefinementLoop(
    IPacketRunner runner,
    ICandidateProposer proposer,
    TimeProvider clock)
{
    /// <summary>Evaluates <paramref name="policyContent"/> across all <paramref name="packets"/>.</summary>
    public async Task<SuiteEvaluation> EvaluateAsync(
        string label,
        string policyContent,
        IReadOnlyList<EvalPacket> packets,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(policyContent);
        ArgumentNullException.ThrowIfNull(packets);

        var verdicts = new List<PacketVerdict>(packets.Count);
        foreach (var packet in packets.OrderBy(static p => p.Id, StringComparer.Ordinal))
        {
            var output = await runner.RunAsync(packet, policyContent, cancellationToken).ConfigureAwait(false);
            verdicts.Add(RefinementEvaluator.EvaluatePacket(packet, output));
        }

        return RefinementEvaluator.Aggregate(label, policyContent, packets, verdicts);
    }

    /// <summary>
    /// Runs up to <see cref="RefinementPolicy.MaxIterations"/> isolated candidate proposals against
    /// <paramref name="packets"/> and returns the strongest winning candidate, if any.
    /// </summary>
    public async Task<RefinementRunResult> RunAsync(
        string bot,
        string policyPath,
        string baselinePolicy,
        IReadOnlyList<EvalPacket> packets,
        RefinementPolicy policy,
        IReadOnlyList<RefinementLedgerEntry>? priorLedger = null,
        Action<RefinementLedgerEntry>? onAttempt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(bot);
        ArgumentException.ThrowIfNullOrEmpty(policyPath);
        ArgumentNullException.ThrowIfNull(baselinePolicy);
        ArgumentNullException.ThrowIfNull(packets);
        ArgumentNullException.ThrowIfNull(policy);

        var devPackets = packets.Where(static p => p.Split == EvalSplit.Dev).OrderBy(static p => p.Id, StringComparer.Ordinal).ToArray();
        var heldOutPackets = packets.Where(static p => p.Split == EvalSplit.HeldOut).OrderBy(static p => p.Id, StringComparer.Ordinal).ToArray();

        var baseline = await EvaluateAsync("baseline", baselinePolicy, packets, cancellationToken).ConfigureAwait(false);
        var baselineDevVerdicts = baseline.Packets.Where(static v => v.Split == EvalSplit.Dev).ToArray();

        var rejected = new HashSet<string>(
            (priorLedger ?? [])
                .Where(e => string.Equals(e.Bot, bot, StringComparison.OrdinalIgnoreCase) && e.Decision == RefinementDecision.Reject)
                .Select(static e => e.Hypothesis),
            StringComparer.OrdinalIgnoreCase);

        var attempts = new List<RefinementLedgerEntry>();
        CandidateProposal? bestWinner = null;
        SuiteEvaluation? bestEval = null;
        RefinementComparison? bestComparison = null;

        for (var iteration = 1; iteration <= policy.MaxIterations; iteration++)
        {
            var context = new ProposalContext(
                bot,
                RefinementEvaluator.NormalizePath(policyPath),
                baselinePolicy,
                devPackets,
                baselineDevVerdicts,
                [.. rejected.OrderBy(static h => h, StringComparer.OrdinalIgnoreCase)]);

            var proposal = await proposer.ProposeAsync(context, cancellationToken).ConfigureAwait(false);
            if (proposal is null)
            {
                break;
            }

            if (rejected.Contains(proposal.Hypothesis))
            {
                var duplicateEntry = RecordEntry(
                    bot,
                    iteration,
                    proposal,
                    new RefinementComparison(
                        RefinementDecision.Reject,
                        0,
                        null,
                        0,
                        0,
                        ["hypothesis already rejected in prior run"]),
                    attempts,
                    onAttempt);
                _ = duplicateEntry;
                continue;
            }

            var violations = RefinementEvaluator.FindConstitutionViolations(proposal.ChangedPaths, policy);
            if (violations.Count > 0)
            {
                var comparison = new RefinementComparison(
                    RefinementDecision.Reject,
                    0,
                    null,
                    0,
                    0,
                    [$"immutable constitution path modified: {string.Join(", ", violations)}"]);
                _ = rejected.Add(proposal.Hypothesis);
                _ = RecordEntry(bot, iteration, proposal, comparison, attempts, onAttempt);
                continue;
            }

            // Fast-fail on dev before spending tokens on held-out packets.
            var devEval = await EvaluateAsync($"candidate-{iteration}", proposal.PolicyContent, devPackets, cancellationToken).ConfigureAwait(false);
            var devBaseline = baseline with
            {
                HeldOutScore = null,
                HardGateFailures = baselineDevVerdicts.Count(static v => v.HardGateFailed),
                TotalTokens = baselineDevVerdicts.Sum(static v => v.TokensUsed),
                Packets = baselineDevVerdicts,
            };
            var devPrecheck = RefinementEvaluator.Compare(devBaseline, devEval, policy, proposal.ChangedPaths);
            if (devPrecheck.Decision == RefinementDecision.Reject)
            {
                _ = rejected.Add(proposal.Hypothesis);
                _ = RecordEntry(bot, iteration, proposal, devPrecheck, attempts, onAttempt);
                continue;
            }

            SuiteEvaluation fullEval;
            if (heldOutPackets.Length == 0)
            {
                fullEval = devEval;
            }
            else
            {
                var heldOutEval = await EvaluateAsync($"candidate-{iteration}", proposal.PolicyContent, heldOutPackets, cancellationToken).ConfigureAwait(false);
                fullEval = RefinementEvaluator.Aggregate(
                    $"candidate-{iteration}",
                    proposal.PolicyContent,
                    packets,
                    [.. devEval.Packets, .. heldOutEval.Packets]);
            }

            var fullComparison = RefinementEvaluator.Compare(baseline, fullEval, policy, proposal.ChangedPaths);
            _ = RecordEntry(bot, iteration, proposal, fullComparison, attempts, onAttempt);

            if (fullComparison.Decision == RefinementDecision.Reject)
            {
                _ = rejected.Add(proposal.Hypothesis);
                continue;
            }

            if (bestEval is null || IsStrictlyBetter(fullEval, bestEval))
            {
                bestWinner = proposal;
                bestEval = fullEval;
                bestComparison = fullComparison;
            }
        }

        return new RefinementRunResult(bot, baseline, bestWinner, bestEval, bestComparison, attempts);
    }

    private RefinementLedgerEntry RecordEntry(
        string bot,
        int iteration,
        CandidateProposal proposal,
        RefinementComparison comparison,
        List<RefinementLedgerEntry> attempts,
        Action<RefinementLedgerEntry>? onAttempt)
    {
        var entry = new RefinementLedgerEntry(
            clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            bot,
            iteration,
            proposal.Hypothesis,
            comparison.Decision,
            comparison.DevDelta,
            comparison.HeldOutDelta,
            comparison.PromptByteDelta,
            comparison.TokenDelta,
            proposal.ChangedPaths,
            comparison.Reasons);
        attempts.Add(entry);
        onAttempt?.Invoke(entry);
        return entry;
    }

    private static bool IsStrictlyBetter(SuiteEvaluation candidate, SuiteEvaluation incumbent)
    {
        var candPrimary = candidate.HeldOutScore ?? candidate.DevScore;
        var incPrimary = incumbent.HeldOutScore ?? incumbent.DevScore;
        if (candPrimary > incPrimary + RefinementEvaluator.ScoreEpsilon)
        {
            return true;
        }

        if (Math.Abs(candPrimary - incPrimary) <= RefinementEvaluator.ScoreEpsilon)
        {
            if (candidate.DevScore > incumbent.DevScore + RefinementEvaluator.ScoreEpsilon)
            {
                return true;
            }

            if (Math.Abs(candidate.DevScore - incumbent.DevScore) <= RefinementEvaluator.ScoreEpsilon)
            {
                return candidate.PromptBytes < incumbent.PromptBytes || candidate.TotalTokens < incumbent.TotalTokens;
            }
        }

        return false;
    }
}
