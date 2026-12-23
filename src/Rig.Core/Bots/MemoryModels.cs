using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rig.Core.Processes;
using Rig.Core.Text;

namespace Rig.Core.Bots;

/// <summary>Lifecycle status of one estate memory work item.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MemoryStatus>))]
public enum MemoryStatus
{
    /// <summary>Created and awaiting execution or triage.</summary>
    Open,

    /// <summary>Claimed by a worker or human.</summary>
    InProgress,

    /// <summary>Explicitly marked blocked.</summary>
    Blocked,

    /// <summary>Completed or resolved.</summary>
    Closed,
}

/// <summary>Directed dependency or provenance edge between two estate memory items.</summary>
/// <param name="Kind">Relationship type: <c>blocks</c>, <c>blocked-by</c>, <c>discovered-from</c>, <c>parent-child</c>, or <c>related</c>.</param>
/// <param name="TargetId">Hash id of the referenced item.</param>
public sealed record MemoryEdge(string Kind, string TargetId);

/// <summary>One durable cross-repo work item, hypothesis, or architectural decision in the disposable git memory store.</summary>
public sealed record MemoryItem(
    string Id,
    string Repo,
    string Title,
    string Priority,
    MemoryStatus Status,
    IReadOnlyList<string> Tags,
    IReadOnlyList<MemoryEdge> Edges,
    string? ClaimedBy = null,
    string? Notes = null,
    DateTimeOffset? CreatedAt = null,
    DateTimeOffset? UpdatedAt = null);

/// <summary>Query parameters for listing estate memory items.</summary>
public sealed record MemoryQuery(string? Repo = null, bool ReadyOnly = true, int Limit = 20);

/// <summary>Input payload for creating or updating one estate memory item.</summary>
public sealed record MemoryWriteRequest(
    string Repo,
    string Title,
    string Priority = "P2",
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<MemoryEdge>? Edges = null,
    string? Notes = null,
    string? Id = null);

/// <summary>
/// Pluggable port for dedicated, disposable git-backed estate memory (for example <c>beads_rust</c> / <c>br</c>,
/// upstream <c>beads</c> / <c>bd</c> on Dolt, or the built-in hash-ID git adapter).
/// </summary>
public interface IMemoryStore
{
    /// <summary>Stable module identifier from <c>config/factory-modules.json</c>.</summary>
    string Id { get; }

    /// <summary>Returns matching items, optionally restricted to unblocked <c>ready</c> work.</summary>
    Task<IReadOnlyList<MemoryItem>> QueryAsync(MemoryQuery query, CancellationToken cancellationToken = default);

    /// <summary>Creates or updates one item and commits it into the memory backend.</summary>
    Task<MemoryItem> UpsertAsync(MemoryWriteRequest request, CancellationToken cancellationToken = default);

    /// <summary>Atomically claims an item for <paramref name="workerId"/>; returns <see langword="false"/> if already claimed or closed.</summary>
    Task<bool> ClaimAsync(string itemId, string workerId, CancellationToken cancellationToken = default);

    /// <summary>Marks an item closed with a short resolution note.</summary>
    Task<bool> CloseAsync(string itemId, string resolution, CancellationToken cancellationToken = default);
}

/// <summary>Pure DAG readiness and collision-free hash-ID helpers for estate memory items.</summary>
public static class MemoryGraph
{
    /// <summary>Generates a collision-resistant short hash id (<c>mem-xxxxxxxx</c>) for concurrent branches.</summary>
    public static string GenerateId(string repo, string title, DateTimeOffset timestamp)
    {
        ArgumentException.ThrowIfNullOrEmpty(repo);
        ArgumentException.ThrowIfNullOrEmpty(title);
        var material = $"{repo}\n{title}\n{timestamp.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return $"mem-{Convert.ToHexStringLower(hash.AsSpan(0, 4))}";
    }

    /// <summary>
    /// Filters <paramref name="items"/> to strictly unblocked work: <see cref="MemoryStatus.Open"/> items
    /// with no open/in-progress blocker pointing at them (via <c>blocks</c> or <c>blocked-by</c> edges).
    /// </summary>
    public static IReadOnlyList<MemoryItem> ReadyItems(IReadOnlyList<MemoryItem> items, string? repo = null, int limit = 20)
    {
        ArgumentNullException.ThrowIfNull(items);
        var byId = items.ToDictionary(static i => i.Id, StringComparer.OrdinalIgnoreCase);

        // Track every item blocked by an active (non-Closed) predecessor.
        var blockedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item.Status == MemoryStatus.Closed)
            {
                continue;
            }

            foreach (var edge in item.Edges)
            {
                if (string.Equals(edge.Kind, "blocks", StringComparison.OrdinalIgnoreCase))
                {
                    blockedIds.Add(edge.TargetId);
                }
                else if (string.Equals(edge.Kind, "blocked-by", StringComparison.OrdinalIgnoreCase)
                    && (!byId.TryGetValue(edge.TargetId, out var blocker) || blocker.Status != MemoryStatus.Closed))
                {
                    blockedIds.Add(item.Id);
                }
            }
        }

        return
        [
            .. items
                .Where(i => i.Status == MemoryStatus.Open
                    && !blockedIds.Contains(i.Id)
                    && (string.IsNullOrWhiteSpace(repo) || string.Equals(i.Repo, repo, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(static i => PriorityRank(i.Priority))
                .ThenBy(static i => i.CreatedAt ?? DateTimeOffset.MinValue)
                .ThenBy(static i => i.Id, StringComparer.Ordinal)
                .Take(Math.Max(1, limit)),
        ];
    }

    private static int PriorityRank(string priority) => priority.ToUpperInvariant() switch
    {
        "P0" => 0,
        "P1" => 1,
        "P2" => 2,
        "P3" => 3,
        _ => 4,
    };
}

/// <summary>Runs an external <see cref="IMemoryStore"/> adapter over stdin/stdout JSON via <see cref="IProc"/>.</summary>
public sealed class ProcessMemoryStore(IProc proc, FactoryModuleSpec spec) : IMemoryStore
{
    private sealed record QueryEnvelope(string Op, string? Repo, bool ReadyOnly, int Limit);

    private sealed record UpsertEnvelope(string Op, MemoryWriteRequest Item);

    private sealed record ClaimEnvelope(string Op, string Id, string Worker);

    private sealed record CloseEnvelope(string Op, string Id, string Resolution);

    private sealed record BoolResult(bool Ok);

    /// <inheritdoc />
    public string Id => spec.Id;

    /// <inheritdoc />
    public async Task<IReadOnlyList<MemoryItem>> QueryAsync(MemoryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var json = await InvokeAsync(new QueryEnvelope("query", query.Repo, query.ReadyOnly, query.Limit), cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<MemoryItem[]>(json, JsonOutputOptions.SnakeCaseCompact) ?? [];
    }

    /// <inheritdoc />
    public async Task<MemoryItem> UpsertAsync(MemoryWriteRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var json = await InvokeAsync(new UpsertEnvelope("upsert", request), cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<MemoryItem>(json, JsonOutputOptions.SnakeCaseCompact)
            ?? throw new InvalidDataException($"Memory module '{spec.Id}' returned empty upsert payload.");
    }

    /// <inheritdoc />
    public async Task<bool> ClaimAsync(string itemId, string workerId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(itemId);
        ArgumentException.ThrowIfNullOrEmpty(workerId);
        var json = await InvokeAsync(new ClaimEnvelope("claim", itemId, workerId), cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<BoolResult>(json, JsonOutputOptions.SnakeCaseCompact)?.Ok ?? false;
    }

    /// <inheritdoc />
    public async Task<bool> CloseAsync(string itemId, string resolution, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(itemId);
        ArgumentNullException.ThrowIfNull(resolution);
        var json = await InvokeAsync(new CloseEnvelope("close", itemId, resolution), cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<BoolResult>(json, JsonOutputOptions.SnakeCaseCompact)?.Ok ?? false;
    }

    private async Task<string> InvokeAsync<T>(T payload, CancellationToken cancellationToken)
    {
        var stdin = JsonSerializer.Serialize(payload, JsonOutputOptions.SnakeCaseCompact);
        var ran = await proc.RunAsync(
            new ProcRequest(spec.Argv) { StdinText = stdin, Timeout = TimeSpan.FromSeconds(spec.TimeoutSeconds) },
            cancellationToken).ConfigureAwait(false);
        if (ran.Code != 0)
        {
            var detail = string.IsNullOrWhiteSpace(ran.Err) ? $"exit {ran.Code}" : ran.Err.Trim();
            throw new InvalidOperationException($"Memory module '{spec.Id}' failed: {detail}");
        }

        return string.IsNullOrWhiteSpace(ran.Out) ? "[]" : ran.Out;
    }
}
