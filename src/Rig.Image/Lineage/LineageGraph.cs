using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rig.Image.Lineage;

/// <summary>Lifecycle disposition of a node inside an image-generation decision graph.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NodeStatus>))]
public enum NodeStatus
{
    /// <summary>Active candidate still under evaluation.</summary>
    Exploring,

    /// <summary>Intermediate winner that spawned child refinements.</summary>
    Branched,

    /// <summary>Pruned dead end kept for negative-signal lineage (why it was rejected).</summary>
    Discarded,

    /// <summary>Strong candidate kept for another project or future cut.</summary>
    Kept,

    /// <summary>Final winning candidate promoted as the canonical asset.</summary>
    Promoted,
}

/// <summary>One immutable image-generation candidate or reference node in a lineage graph.</summary>
/// <param name="Id">Unique short slug identifying this node (for example <c>v1-option-c</c>).</param>
/// <param name="Label">Human-readable title shown on graph cards.</param>
/// <param name="Generator">How this image was produced (<c>reference</c>, <c>parametric</c>, <c>diffusion</c>, <c>vtracer</c>, <c>hybrid</c>, <c>manual</c>).</param>
/// <param name="AssetPath">Path to the SVG/PNG/mesh artifact (relative to the graph file or repo root).</param>
/// <param name="Status">Decision disposition (exploring, branched, discarded, kept, promoted).</param>
/// <param name="DecisionReason">Human or VLM critique explaining why this node was kept, branched, or discarded.</param>
/// <param name="Scores">Optional numeric reward/evaluation metrics (for example <c>reward</c>, <c>ssim</c>, <c>paths</c>, <c>aspect</c>).</param>
/// <param name="Parameters">Optional generator inputs (prompt, seed, palette, lattice parameters, camera FOV).</param>
/// <param name="CreatedUtc">ISO-8601 UTC timestamp when this node was recorded.</param>
public sealed record LineageNode(
    string Id,
    string Label,
    string Generator,
    string? AssetPath = null,
    NodeStatus Status = NodeStatus.Exploring,
    string? DecisionReason = null,
    IReadOnlyDictionary<string, double>? Scores = null,
    IReadOnlyDictionary<string, string>? Parameters = null,
    string? CreatedUtc = null);

/// <summary>A directed mutation edge from a parent candidate to a child candidate.</summary>
/// <param name="FromId">Parent node identifier.</param>
/// <param name="ToId">Child node identifier.</param>
/// <param name="Action">Short mutation verb (for example <c>branch</c>, <c>recolor</c>, <c>reangle</c>, <c>refine</c>, <c>hybridize</c>, <c>promote</c>).</param>
/// <param name="Delta">Optional concise summary of what changed across this transition.</param>
public sealed record LineageEdge(
    string FromId,
    string ToId,
    string Action,
    string? Delta = null);

/// <summary>
/// A directed acyclic exploration graph capturing an image-generation rollout: layers of candidates,
/// branching mutations, numeric reward scores, promoted/kept winners, and discarded dead ends with reasons.
/// Applies uniformly across parametric SVG synthesis, diffusion/VLM loops, vectorization, and manual design.
/// </summary>
/// <remarks>
/// Planned extraction: <c>Rig.Image.Lineage</c> is incubated here ahead of being exported into a standalone
/// personal project named <c>offcut</c> (which will own full discarded-artifact storage, such as content-addressed
/// raster blobs outside git, and interactive visual rollout tooling).
/// </remarks>
public sealed class LineageGraph
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Constructs a validated lineage graph.</summary>
    public LineageGraph(
        string project,
        string? goal,
        IReadOnlyList<LineageNode> nodes,
        IReadOnlyList<LineageEdge> edges)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);

        Project = project;
        Goal = goal;
        Nodes = nodes;
        Edges = edges;
        Validate();
    }

    /// <summary>Project or exploration series name (for example <c>rtkelly-labs</c>).</summary>
    public string Project { get; }

    /// <summary>Optional prose design vision / objective statement.</summary>
    public string? Goal { get; }

    /// <summary>All recorded candidate nodes in insertion order.</summary>
    public IReadOnlyList<LineageNode> Nodes { get; }

    /// <summary>All directed parent-to-child mutation edges.</summary>
    public IReadOnlyList<LineageEdge> Edges { get; }

    /// <summary>Creates an empty lineage graph for <paramref name="project"/>.</summary>
    public static LineageGraph Create(string project, string? goal = null) =>
        new(project, goal, [], []);

    /// <summary>Returns a new graph with <paramref name="node"/> appended and optional parent edges connected.</summary>
    public LineageGraph WithNode(LineageNode node, IReadOnlyList<LineageEdge>? incomingEdges = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        var nextNodes = new List<LineageNode>(Nodes.Count + 1);
        nextNodes.AddRange(Nodes);
        nextNodes.Add(node);

        var nextEdges = new List<LineageEdge>(Edges.Count + (incomingEdges?.Count ?? 0));
        nextEdges.AddRange(Edges);
        if (incomingEdges is not null)
        {
            nextEdges.AddRange(incomingEdges);
        }

        return new LineageGraph(Project, Goal, nextNodes, nextEdges);
    }

    /// <summary>Returns a new graph with <paramref name="nodeId"/> updated with a new decision status and critique reason.</summary>
    public LineageGraph WithDecision(string nodeId, NodeStatus status, string? reason = null, IReadOnlyDictionary<string, double>? extraScores = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        var found = false;
        var updated = new List<LineageNode>(Nodes.Count);
        foreach (var n in Nodes)
        {
            if (!string.Equals(n.Id, nodeId, StringComparison.Ordinal))
            {
                updated.Add(n);
                continue;
            }

            found = true;
            IReadOnlyDictionary<string, double>? mergedScores = n.Scores;
            if (extraScores is not null && extraScores.Count > 0)
            {
                var dict = n.Scores is null
                    ? new Dictionary<string, double>(StringComparer.Ordinal)
                    : new Dictionary<string, double>(n.Scores, StringComparer.Ordinal);
                foreach (var (k, v) in extraScores)
                {
                    dict[k] = v;
                }

                mergedScores = dict;
            }

            updated.Add(n with
            {
                Status = status,
                DecisionReason = reason ?? n.DecisionReason,
                Scores = mergedScores,
            });
        }

        if (!found)
        {
            throw new KeyNotFoundException($"lineage node '{nodeId}' was not found in graph '{Project}'");
        }

        return new LineageGraph(Project, Goal, updated, Edges);
    }

    /// <summary>Assigns each node to its longest-path topological layer (depth 0 = roots, depth k = generation k).</summary>
    public IReadOnlyDictionary<string, int> ComputeLayers()
    {
        var parentsByChild = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var n in Nodes)
        {
            parentsByChild[n.Id] = [];
        }

        foreach (var e in Edges)
        {
            parentsByChild[e.ToId].Add(e.FromId);
        }

        var memo = new Dictionary<string, int>(StringComparer.Ordinal);
        int DepthOf(string id)
        {
            if (memo.TryGetValue(id, out var cached))
            {
                return cached;
            }

            var parents = parentsByChild[id];
            var depth = 0;
            foreach (var p in parents)
            {
                var candidate = DepthOf(p) + 1;
                if (candidate > depth)
                {
                    depth = candidate;
                }
            }

            memo[id] = depth;
            return depth;
        }

        foreach (var n in Nodes)
        {
            _ = DepthOf(n.Id);
        }

        return memo;
    }

    /// <summary>Returns all ancestor node IDs (including <paramref name="nodeId"/> itself) ordered from root toward <paramref name="nodeId"/>.</summary>
    public IReadOnlyList<LineageNode> AncestorLineage(string nodeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        var byId = Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        if (!byId.ContainsKey(nodeId))
        {
            throw new KeyNotFoundException($"lineage node '{nodeId}' was not found in graph '{Project}'");
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(nodeId);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (!visited.Add(cur))
            {
                continue;
            }

            foreach (var e in Edges)
            {
                if (string.Equals(e.ToId, cur, StringComparison.Ordinal))
                {
                    stack.Push(e.FromId);
                }
            }
        }

        var layers = ComputeLayers();
        return visited
            .OrderBy(id => layers[id])
            .ThenBy(id => id, StringComparer.Ordinal)
            .Select(id => byId[id])
            .ToList();
    }

    /// <summary>Returns every discarded node (negative-signal memory so future iterations avoid repeating pruned dead ends).</summary>
    public IReadOnlyList<LineageNode> DiscardedNodes() =>
        Nodes.Where(n => n.Status == NodeStatus.Discarded).ToList();

    /// <summary>Returns all promoted or kept winner nodes.</summary>
    public IReadOnlyList<LineageNode> WinningNodes() =>
        Nodes.Where(n => n.Status is NodeStatus.Promoted or NodeStatus.Kept).ToList();

    /// <summary>Exports this lineage graph as a Mermaid <c>flowchart LR</c> diagram ready for Markdown or Obsidian notes.</summary>
    public string ExportMermaid()
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("flowchart LR");
        var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < Nodes.Count; i++)
        {
            var n = Nodes[i];
            var safeId = $"n{i}";
            idMap[n.Id] = safeId;
            var statusTag = n.Status switch
            {
                NodeStatus.Promoted => "★ PROMOTED",
                NodeStatus.Kept => "◆ KEPT",
                NodeStatus.Discarded => "✕ DISCARDED",
                NodeStatus.Branched => "→ BRANCHED",
                _ => "○ EXPLORING",
            };
            var labelText = SanitizeMermaid($"{n.Label} ({statusTag})");
            if (!string.IsNullOrWhiteSpace(n.DecisionReason))
            {
                labelText += $" — {SanitizeMermaid(n.DecisionReason)}";
            }

            sb.AppendLine(CultureInfo.InvariantCulture, $"  {safeId}[\"{labelText}\"]");
        }

        foreach (var e in Edges)
        {
            var edgeLabel = string.IsNullOrWhiteSpace(e.Delta) ? e.Action : $"{e.Action}: {e.Delta}";
            sb.AppendLine(CultureInfo.InvariantCulture, $"  {idMap[e.FromId]} -->|\"{SanitizeMermaid(edgeLabel)}\"| {idMap[e.ToId]}");
        }

        sb.AppendLine("  classDef promoted fill:#7c2d12,stroke:#fb923c,color:#fff7ed,stroke-width:2.5px;");
        sb.AppendLine("  classDef kept fill:#064e3b,stroke:#34d399,color:#ecfdf5,stroke-width:2px;");
        sb.AppendLine("  classDef discarded fill:#1e293b,stroke:#64748b,color:#94a3b8,stroke-dasharray:4 4;");
        sb.AppendLine("  classDef branched fill:#1e3a5f,stroke:#38bdf8,color:#e0f2fe;");
        for (var i = 0; i < Nodes.Count; i++)
        {
            var cls = Nodes[i].Status switch
            {
                NodeStatus.Promoted => "promoted",
                NodeStatus.Kept => "kept",
                NodeStatus.Discarded => "discarded",
                NodeStatus.Branched => "branched",
                _ => null,
            };
            if (cls is not null)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  class n{i} {cls};");
            }
        }

        return sb.ToString();
    }

    /// <summary>Serializes this graph to deterministic pretty-printed JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(new LineageDto(Project, Goal, Nodes, Edges), JsonOptions) + "\n";

    /// <summary>Parses and validates a lineage graph from JSON text.</summary>
    public static LineageGraph FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        LineageDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<LineageDto>(json, JsonOptions)
                ?? throw new InvalidDataException("expected a lineage JSON object, found null");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"expected a valid lineage JSON object: {exception.Message}", exception);
        }

        if (string.IsNullOrWhiteSpace(dto.Project))
        {
            throw new InvalidDataException("expected a lineage JSON object with a non-empty project");
        }

        return new LineageGraph(dto.Project, dto.Goal, dto.Nodes ?? [], dto.Edges ?? []);
    }

    private void Validate()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in Nodes)
        {
            if (string.IsNullOrWhiteSpace(n.Id))
            {
                throw new InvalidDataException("every lineage node must have a non-empty id");
            }

            if (!Enum.IsDefined(n.Status))
            {
                throw new InvalidDataException($"lineage node '{n.Id}' has unknown status '{n.Status}'");
            }

            if (!seen.Add(n.Id))
            {
                throw new InvalidDataException($"duplicate lineage node id '{n.Id}'");
            }
        }

        var adj = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var id in seen)
        {
            adj[id] = [];
        }

        foreach (var e in Edges)
        {
            if (!seen.Contains(e.FromId))
            {
                throw new InvalidDataException($"edge references unknown parent node '{e.FromId}'");
            }

            if (!seen.Contains(e.ToId))
            {
                throw new InvalidDataException($"edge references unknown child node '{e.ToId}'");
            }

            if (string.Equals(e.FromId, e.ToId, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"self-loop edge on node '{e.FromId}' is not allowed");
            }

            adj[e.FromId].Add(e.ToId);
        }

        // Cycle detection via 3-colour DFS (0 = unvisited, 1 = visiting, 2 = done).
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        void Visit(string id)
        {
            state[id] = 1;
            foreach (var next in adj[id])
            {
                var st = state.GetValueOrDefault(next, 0);
                if (st == 1)
                {
                    throw new InvalidDataException($"lineage graph contains a cycle involving '{id}' -> '{next}'");
                }

                if (st == 0)
                {
                    Visit(next);
                }
            }

            state[id] = 2;
        }

        foreach (var id in seen)
        {
            if (state.GetValueOrDefault(id, 0) == 0)
            {
                Visit(id);
            }
        }
    }

    private static string SanitizeMermaid(string text) =>
        text.Replace("\"", "'", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

    private sealed record LineageDto(
        string Project,
        string? Goal,
        IReadOnlyList<LineageNode>? Nodes,
        IReadOnlyList<LineageEdge>? Edges);
}
