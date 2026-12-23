using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rig.Core.Processes;
using Rig.Core.Text;

namespace Rig.Core.Bots;

/// <summary>Module role inside the loose stdin/stdout JSON software factory.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FactoryModuleRole>))]
public enum FactoryModuleRole
{
    /// <summary>Stage 1 silent claim collector.</summary>
    Collector,

    /// <summary>Stage 2 fast decision classifier (Jev / Kev / local ONNX).</summary>
    Classifier,

    /// <summary>Stage 3 bounded discourse voter.</summary>
    DiscourseVoter,

    /// <summary>Candidate proposer for <see cref="RefinementLoop"/>.</summary>
    Proposer,

    /// <summary>Optional platform trigger or escalation sink (systemd, Orca, Slack, gh-aw).</summary>
    Platform,

    /// <summary>Dedicated disposable git-backed estate memory store (Beads / <c>beads_rust</c> / hash-ID DAG).</summary>
    MemoryStore,
}

/// <summary>Declarative descriptor for one pluggable factory module in <c>config/factory-modules.json</c>.</summary>
public sealed record FactoryModuleSpec(
    string Id,
    FactoryModuleRole Role,
    TrustZone TrustZone,
    IReadOnlyList<string> Argv,
    CollectorKind CollectorKind = CollectorKind.Llm,
    string? ModelFamily = null,
    bool Enabled = true,
    int TimeoutSeconds = 120,
    IReadOnlyList<string>? AllowedMcp = null,
    bool PublicGitHubWrite = false,
    IReadOnlyList<string>? MountedPaths = null);

/// <summary>Top-level declarative manifest for the platform-agnostic software factory.</summary>
public sealed record FactoryManifest(
    int SchemaVersion,
    string HostMode,
    QuorumPolicy Quorum,
    IReadOnlyList<FactoryModuleSpec> Modules);

/// <summary>One finding reported by <see cref="FactoryDoctor"/>.</summary>
public sealed record FactoryDoctorFinding(string ModuleId, string Rule, string Message);

/// <summary>Abstract Factory seam decoupling <see cref="QuorumEngine"/> and <see cref="RefinementLoop"/> from any single runtime.</summary>
public interface ISoftwareFactory
{
    /// <summary>Builds all enabled Stage 1 silent collectors from <paramref name="manifest"/>.</summary>
    IReadOnlyList<IClaimCollector> CreateCollectors(FactoryManifest manifest);

    /// <summary>Builds the active Stage 2 decision classifier (or heuristic fallback when none is enabled).</summary>
    IDecisionClassifier CreateClassifier(FactoryManifest manifest);

    /// <summary>Builds the optional Stage 3 discourse voter (null when none is enabled).</summary>
    IDiscourseVoter? CreateDiscourseVoter(FactoryManifest manifest);

    /// <summary>Builds the optional git-backed estate memory store for <paramref name="trustZone"/> (null when none is enabled).</summary>
    IMemoryStore? CreateMemoryStore(FactoryManifest manifest, TrustZone trustZone = TrustZone.PublicSdlc);
}

/// <summary>Loads <see cref="FactoryManifest"/> and validates mechanical trust-zone and anti-sycophancy invariants.</summary>
public static class FactoryDoctor
{
    private static readonly string[] PrivatePathMarkers =
    [
        "obsidian-vault",
        "hearth",
        "google drive",
        "googledrive-",
    ];

    /// <summary>Reads and deserializes a <see cref="FactoryManifest"/> JSON file.</summary>
    public static FactoryManifest LoadManifest(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var raw = File.ReadAllText(path, Encoding.UTF8);
        return JsonSerializer.Deserialize<FactoryManifest>(raw, JsonOutputOptions.SnakeCaseIndented)
            ?? throw new InvalidDataException($"Empty factory manifest: {path}");
    }

    /// <summary>Validates all security, trust-zone, and anti-sycophancy invariants on <paramref name="manifest"/>.</summary>
    public static IReadOnlyList<FactoryDoctorFinding> Inspect(FactoryManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var findings = new List<FactoryDoctorFinding>();

        if (manifest.Quorum.MaxDiscourseRounds > 1)
        {
            findings.Add(new FactoryDoctorFinding(
                "quorum",
                "anti-sycophancy-round-cap",
                $"max_discourse_rounds is {manifest.Quorum.MaxDiscourseRounds}; must be <= 1 to prevent sycophantic drift and O(A*R) token blowup."));
        }

        if (manifest.Quorum.PublishWeightThreshold <= 0)
        {
            findings.Add(new FactoryDoctorFinding(
                "quorum",
                "positive-quorum-threshold",
                "publish_weight_threshold must be >= 1."));
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var module in manifest.Modules)
        {
            if (string.IsNullOrWhiteSpace(module.Id) || !seenIds.Add(module.Id))
            {
                findings.Add(new FactoryDoctorFinding(module.Id, "unique-module-id", $"Duplicate or empty module id '{module.Id}'."));
            }

            if (module.Enabled && module.Argv.Count == 0)
            {
                findings.Add(new FactoryDoctorFinding(module.Id, "non-empty-argv", "Enabled module must declare a non-empty argv."));
            }

            if (module.TrustZone == TrustZone.PublicSdlc)
            {
                if ((module.AllowedMcp ?? []).Any(static m => string.Equals(m, "open-knowledge", StringComparison.OrdinalIgnoreCase)))
                {
                    findings.Add(new FactoryDoctorFinding(
                        module.Id,
                        "zone-a-no-vault-mcp",
                        "PublicSdlc module must not attach open-knowledge MCP."));
                }

                foreach (var mount in module.MountedPaths ?? [])
                {
                    var normalized = RefinementEvaluator.NormalizePath(mount);
                    if (PrivatePathMarkers.Any(marker => normalized.Contains(marker, StringComparison.OrdinalIgnoreCase)))
                    {
                        findings.Add(new FactoryDoctorFinding(
                            module.Id,
                            "zone-a-no-private-mount",
                            $"PublicSdlc module mounts private path '{mount}'."));
                    }
                }
            }

            if (module.TrustZone == TrustZone.PrivateVault && module.PublicGitHubWrite)
            {
                findings.Add(new FactoryDoctorFinding(
                    module.Id,
                    "zone-b-no-public-write",
                    "PrivateVault module must not hold public_github_write permission."));
            }
        }

        foreach (var zoneGroup in manifest.Modules
            .Where(static m => m.Enabled && m.Role == FactoryModuleRole.MemoryStore)
            .GroupBy(static m => m.TrustZone))
        {
            if (zoneGroup.Count() > 1)
            {
                findings.Add(new FactoryDoctorFinding(
                    zoneGroup.Key.ToString(),
                    "memory-store-single-per-zone",
                    $"Multiple enabled MemoryStore modules declared for {zoneGroup.Key}; enable at most one per trust zone to prevent split-brain writes."));
            }
        }

        return findings;
    }
}

/// <summary>Default <see cref="ISoftwareFactory"/> dispatching modules over stdin/stdout JSON via <see cref="IProc"/>.</summary>
public sealed class ProcessSoftwareFactory(IProc proc) : ISoftwareFactory
{
    /// <inheritdoc />
    public IReadOnlyList<IClaimCollector> CreateCollectors(FactoryManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return
        [
            .. manifest.Modules
                .Where(static m => m.Enabled && m.Role == FactoryModuleRole.Collector)
                .Select(m => (IClaimCollector)new ProcessClaimCollector(proc, m)),
        ];
    }

    /// <inheritdoc />
    public IDecisionClassifier CreateClassifier(FactoryManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var spec = manifest.Modules.FirstOrDefault(static m => m.Enabled && m.Role == FactoryModuleRole.Classifier);
        return spec is null ? DefaultDecisionClassifier.Instance : new ProcessDecisionClassifier(proc, spec);
    }

    /// <inheritdoc />
    public IDiscourseVoter? CreateDiscourseVoter(FactoryManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var spec = manifest.Modules.FirstOrDefault(static m => m.Enabled && m.Role == FactoryModuleRole.DiscourseVoter);
        return spec is null ? null : new ProcessDiscourseVoter(proc, spec);
    }

    /// <inheritdoc />
    public IMemoryStore? CreateMemoryStore(FactoryManifest manifest, TrustZone trustZone = TrustZone.PublicSdlc)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var spec = manifest.Modules.FirstOrDefault(m => m.Enabled && m.Role == FactoryModuleRole.MemoryStore && m.TrustZone == trustZone);
        return spec is null ? null : new ProcessMemoryStore(proc, spec);
    }
}

/// <summary>Runs one external collector module via <see cref="IProc"/> and parses its <see cref="ReviewClaim"/> array.</summary>
public sealed class ProcessClaimCollector(IProc proc, FactoryModuleSpec spec) : IClaimCollector
{
    /// <inheritdoc />
    public string Id => spec.Id;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewClaim>> CollectAsync(ReviewTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var stdin = JsonSerializer.Serialize(target, JsonOutputOptions.SnakeCaseCompact);
        var ran = await proc.RunAsync(
            new ProcRequest(spec.Argv) { StdinText = stdin, Timeout = TimeSpan.FromSeconds(spec.TimeoutSeconds) },
            cancellationToken).ConfigureAwait(false);
        if (ran.Code != 0 || string.IsNullOrWhiteSpace(ran.Out))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<ReviewClaim[]>(ran.Out, JsonOutputOptions.SnakeCaseCompact) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>Runs one external Stage 2 decision-classifier module (Jev / Kev) via <see cref="IProc"/>.</summary>
public sealed class ProcessDecisionClassifier(IProc proc, FactoryModuleSpec spec) : IDecisionClassifier
{
    private sealed record PairRef(string ClaimAId, string ClaimBId);

    private sealed record ClassifierInput(IReadOnlyList<ReviewClaim> Claims, IReadOnlyList<PairRef> CandidatePairs);

    /// <inheritdoc />
    public async Task<ClassificationBatch> ClassifyAsync(
        IReadOnlyList<ReviewClaim> claims,
        IReadOnlyList<(string ClaimAId, string ClaimBId)> candidatePairs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentNullException.ThrowIfNull(candidatePairs);

        var input = new ClassifierInput(claims, [.. candidatePairs.Select(static p => new PairRef(p.ClaimAId, p.ClaimBId))]);
        var stdin = JsonSerializer.Serialize(input, JsonOutputOptions.SnakeCaseCompact);
        var ran = await proc.RunAsync(
            new ProcRequest(spec.Argv) { StdinText = stdin, Timeout = TimeSpan.FromSeconds(spec.TimeoutSeconds) },
            cancellationToken).ConfigureAwait(false);
        if (ran.Code != 0 || string.IsNullOrWhiteSpace(ran.Out))
        {
            return await DefaultDecisionClassifier.Instance.ClassifyAsync(claims, candidatePairs, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return JsonSerializer.Deserialize<ClassificationBatch>(ran.Out, JsonOutputOptions.SnakeCaseCompact)
                ?? await DefaultDecisionClassifier.Instance.ClassifyAsync(claims, candidatePairs, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return await DefaultDecisionClassifier.Instance.ClassifyAsync(claims, candidatePairs, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Runs one external Stage 3 discourse-voter module (for example Pi on Bedrock) via <see cref="IProc"/>.</summary>
public sealed class ProcessDiscourseVoter(IProc proc, FactoryModuleSpec spec) : IDiscourseVoter
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<DiscourseVote>> VoteAsync(
        AnonymizedDiscoursePrompt prompt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var stdin = JsonSerializer.Serialize(prompt, JsonOutputOptions.SnakeCaseCompact);
        var ran = await proc.RunAsync(
            new ProcRequest(spec.Argv) { StdinText = stdin, Timeout = TimeSpan.FromSeconds(spec.TimeoutSeconds) },
            cancellationToken).ConfigureAwait(false);
        if (ran.Code != 0 || string.IsNullOrWhiteSpace(ran.Out))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<DiscourseVote[]>(ran.Out, JsonOutputOptions.SnakeCaseCompact) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>Zero-cost deterministic fallback classifier when no external Jev/Kev module is enabled.</summary>
public sealed class DefaultDecisionClassifier : IDecisionClassifier
{
    /// <summary>Shared stateless instance.</summary>
    public static DefaultDecisionClassifier Instance { get; } = new();

    /// <inheritdoc />
    public Task<ClassificationBatch> ClassifyAsync(
        IReadOnlyList<ReviewClaim> claims,
        IReadOnlyList<(string ClaimAId, string ClaimBId)> candidatePairs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentNullException.ThrowIfNull(candidatePairs);

        var byId = claims.ToDictionary(static c => c.Id, StringComparer.Ordinal);
        var correlations = candidatePairs
            .Where(p => byId.TryGetValue(p.ClaimAId, out var a)
                && byId.TryGetValue(p.ClaimBId, out var b)
                && string.Equals(a.Category, b.Category, StringComparison.OrdinalIgnoreCase))
            .Select(static p => new ClaimCorrelation(p.ClaimAId, p.ClaimBId, ClaimRelation.SameRootCause, 0.85))
            .ToArray();

        var scores = claims
            .Select(static c => new ClaimGateScore(
                c.Id,
                c.Evidence.Count > 0 ? 0.90 : 0.20,
                c.Kind == CollectorKind.Deterministic || c.Severity is "P0" or "P1" ? 0.90 : 0.60,
                string.Equals(c.Category, "style", StringComparison.OrdinalIgnoreCase) ? 0.90 : 0.10))
            .ToArray();

        return Task.FromResult(new ClassificationBatch(correlations, scores));
    }
}
