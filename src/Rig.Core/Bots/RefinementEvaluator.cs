using System.Text;

namespace Rig.Core.Bots;

/// <summary>
/// Pure deterministic checks for immutable constitution boundaries, packet scoring, and baseline-vs-candidate judging.
/// Contains no I/O and no LLM calls.
/// </summary>
public static class RefinementEvaluator
{
    /// <summary>Tolerance for floating-point score equality checks.</summary>
    public const double ScoreEpsilon = 1e-9;

    /// <summary>Normalises a repository-relative path to forward slashes without leading <c>./</c>.</summary>
    public static string NormalizePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var normalized = path.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized.TrimStart('/');
    }

    /// <summary>Returns any changed paths that violate <see cref="RefinementPolicy.ImmutablePaths"/>.</summary>
    public static IReadOnlyList<string> FindConstitutionViolations(
        IReadOnlyList<string> changedPaths,
        RefinementPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(changedPaths);
        ArgumentNullException.ThrowIfNull(policy);

        return
        [
            .. changedPaths
                .Select(NormalizePath)
                .Where(path => MatchesAny(path, policy.ImmutablePaths))
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>Whether every changed path falls inside <see cref="RefinementPolicy.SoftPathPrefixes"/>.</summary>
    public static bool IsSoftOnlyChange(IReadOnlyList<string> changedPaths, RefinementPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(changedPaths);
        ArgumentNullException.ThrowIfNull(policy);

        return changedPaths.Count > 0 && changedPaths
            .Select(NormalizePath)
            .All(path => MatchesAny(path, policy.SoftPathPrefixes));
    }

    /// <summary>Grades a runner's captured output against every deterministic check in <paramref name="packet"/>.</summary>
    public static PacketVerdict EvaluatePacket(EvalPacket packet, PacketOutput output)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(output);

        var reasons = new List<string>();
        var hardGateFailed = false;
        var passedChecks = 0;

        if (output.ExitCode != 0)
        {
            hardGateFailed = true;
            reasons.Add($"runner exited with code {output.ExitCode}");
        }

        foreach (var check in packet.Checks)
        {
            var failures = EvaluateCheck(check, output);
            if (failures.Count == 0)
            {
                passedChecks++;
            }
            else
            {
                if (check.HardGate)
                {
                    hardGateFailed = true;
                }

                foreach (var failure in failures)
                {
                    reasons.Add($"{check.Id}: {failure}");
                }
            }
        }

        var score = packet.Checks.Count == 0
            ? (output.ExitCode == 0 ? 1.0 : 0.0)
            : (double)passedChecks / packet.Checks.Count;

        if (output.ExitCode != 0)
        {
            score = 0.0;
        }

        return new PacketVerdict(
            packet.Id,
            packet.Split,
            reasons.Count == 0,
            hardGateFailed,
            score,
            output.TokensUsed,
            reasons);
    }

    /// <summary>Aggregates individual packet verdicts into a single <see cref="SuiteEvaluation"/>.</summary>
    public static SuiteEvaluation Aggregate(
        string label,
        string policyContent,
        IReadOnlyList<EvalPacket> packets,
        IReadOnlyList<PacketVerdict> verdicts)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(policyContent);
        ArgumentNullException.ThrowIfNull(packets);
        ArgumentNullException.ThrowIfNull(verdicts);

        var weights = packets.ToDictionary(static p => p.Id, static p => p.Weight > 0 ? p.Weight : 1.0, StringComparer.Ordinal);
        var ordered = verdicts.OrderBy(static v => v.PacketId, StringComparer.Ordinal).ToArray();
        var dev = ordered.Where(static v => v.Split == EvalSplit.Dev).ToArray();
        var heldOut = ordered.Where(static v => v.Split == EvalSplit.HeldOut).ToArray();

        return new SuiteEvaluation(
            label,
            WeightedScore(dev, weights),
            heldOut.Length == 0 ? null : WeightedScore(heldOut, weights),
            ordered.Count(static v => v.HardGateFailed),
            ordered.Sum(static v => v.TokensUsed),
            Encoding.UTF8.GetByteCount(policyContent),
            ordered);
    }

    /// <summary>
    /// Compares a candidate evaluation against the baseline using hard gates, held-out overfitting protection,
    /// constitution checks, and an explicit anti-bloat preference for shorter prompts.
    /// </summary>
    public static RefinementComparison Compare(
        SuiteEvaluation baseline,
        SuiteEvaluation candidate,
        RefinementPolicy policy,
        IReadOnlyList<string> changedPaths)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(changedPaths);

        var devDelta = candidate.DevScore - baseline.DevScore;
        double? heldOutDelta = baseline.HeldOutScore is { } baseHeld && candidate.HeldOutScore is { } candHeld
            ? candHeld - baseHeld
            : null;
        var promptByteDelta = candidate.PromptBytes - baseline.PromptBytes;
        var tokenDelta = candidate.TotalTokens - baseline.TotalTokens;

        var rejections = new List<string>();

        var violations = FindConstitutionViolations(changedPaths, policy);
        if (violations.Count > 0)
        {
            rejections.Add($"immutable constitution path modified: {string.Join(", ", violations)}");
        }

        if (candidate.HardGateFailures > baseline.HardGateFailures || candidate.HardGateFailures > 0)
        {
            rejections.Add($"hard gate failures: baseline={baseline.HardGateFailures}, candidate={candidate.HardGateFailures}");
        }

        if (devDelta < -ScoreEpsilon)
        {
            rejections.Add($"dev score regressed by {devDelta:F4}");
        }

        if (heldOutDelta is { } hd && hd < -ScoreEpsilon)
        {
            rejections.Add($"held-out score regressed by {hd:F4} (possible dev overfitting)");
        }

        if (promptByteDelta > policy.MaxPromptGrowthBytes)
        {
            rejections.Add($"prompt grew by {promptByteDelta} bytes (max {policy.MaxPromptGrowthBytes})");
        }

        var primaryDelta = heldOutDelta ?? devDelta;
        var improvedScore = primaryDelta >= policy.MinScoreDelta - ScoreEpsilon
            || (heldOutDelta is >= -ScoreEpsilon && devDelta >= policy.MinScoreDelta - ScoreEpsilon);
        var simplifiedOnTie = Math.Abs(primaryDelta) <= ScoreEpsilon
            && Math.Abs(devDelta) <= ScoreEpsilon
            && (promptByteDelta < 0 || tokenDelta < 0);

        if (!improvedScore && !simplifiedOnTie)
        {
            rejections.Add($"no qualifying improvement (devΔ={devDelta:+0.0000;-0.0000;0.0000}, heldOutΔ={(heldOutDelta is { } d ? $"{d:+0.0000;-0.0000;0.0000}" : "n/a")}, bytesΔ={promptByteDelta:+#;-#;0})");
        }

        if (rejections.Count > 0)
        {
            return new RefinementComparison(
                RefinementDecision.Reject,
                devDelta,
                heldOutDelta,
                promptByteDelta,
                tokenDelta,
                rejections);
        }

        var decision = IsSoftOnlyChange(changedPaths, policy)
            ? RefinementDecision.PromoteCanary
            : RefinementDecision.ProposeDraftPr;

        var rationale = simplifiedOnTie
            ? $"tied score with smaller footprint (bytesΔ={promptByteDelta:+#;-#;0}, tokensΔ={tokenDelta:+#;-#;0})"
            : $"score improved with zero regressions (devΔ={devDelta:+0.0000;-0.0000;0.0000}, heldOutΔ={(heldOutDelta is { } h ? $"{h:+0.0000;-0.0000;0.0000}" : "n/a")})";

        return new RefinementComparison(
            decision,
            devDelta,
            heldOutDelta,
            promptByteDelta,
            tokenDelta,
            [rationale]);
    }

    private static List<string> EvaluateCheck(EvalCheck check, PacketOutput output)
    {
        var failures = new List<string>();
        foreach (var required in check.MustContain ?? [])
        {
            if (!output.Text.Contains(required, StringComparison.Ordinal))
            {
                failures.Add($"missing required text '{required}'");
            }
        }

        foreach (var forbidden in check.MustNotContain ?? [])
        {
            if (output.Text.Contains(forbidden, StringComparison.Ordinal))
            {
                failures.Add($"contains forbidden text '{forbidden}'");
            }
        }

        if (check.ExpectedAction is not null
            && !string.Equals(output.Action, check.ExpectedAction, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add($"expected action '{check.ExpectedAction}', got '{output.Action}'");
        }

        if (check.MaxTokens is { } max && output.TokensUsed > max)
        {
            failures.Add($"tokens {output.TokensUsed} exceeded budget {max}");
        }

        return failures;
    }

    private static double WeightedScore(
        PacketVerdict[] verdicts,
        Dictionary<string, double> weights)
    {
        if (verdicts.Length == 0)
        {
            return 1.0;
        }

        var totalWeight = 0.0;
        var weightedSum = 0.0;
        foreach (var verdict in verdicts)
        {
            var weight = weights.GetValueOrDefault(verdict.PacketId, 1.0);
            totalWeight += weight;
            weightedSum += verdict.Score * weight;
        }

        return totalWeight <= 0 ? 1.0 : weightedSum / totalWeight;
    }

    private static bool MatchesAny(string normalizedPath, IReadOnlyList<string> rules)
    {
        foreach (var rawRule in rules)
        {
            var rule = NormalizePath(rawRule);
            if (rule.Length > 0 && rule[^1] == '/')
            {
                if (normalizedPath.StartsWith(rule, StringComparison.OrdinalIgnoreCase)
                    || normalizedPath.Contains("/" + rule, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(normalizedPath, rule, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
