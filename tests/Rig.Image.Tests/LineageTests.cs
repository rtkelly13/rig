using Rig.Image.Lineage;

namespace Rig.Image.Tests;

/// <summary>Unit tests for the image-generation RL decision lineage graph, Mermaid export, and interactive HTML visualizer.</summary>
public sealed class LineageTests
{
    [Fact]
    public void Graph_computes_layers_tracks_winners_and_discards_and_roundtrips_json()
    {
        var graph = LineageGraph.Create("rtkelly-labs", "Physically buildable 3D burnt-ember emblem")
            .WithNode(new LineageNode("root", "Baseline Raster", "reference", "ref.jpg", NodeStatus.Branched, "Escher impossible"))
            .WithNode(
                new LineageNode("opt-c", "Option C N=5", "parametric", "c.svg", NodeStatus.Exploring, Scores: new Dictionary<string, double> { ["paths"] = 93 }),
                [new LineageEdge("root", "opt-c", "remodel", "True 3D cubic trefoil")])
            .WithNode(
                new LineageNode("opt-b", "Solomon X-Weave", "parametric", "b.svg", NodeStatus.Discarded, "Jarring shading and odd curvature"),
                [new LineageEdge("root", "opt-b", "branch", "4-corner X-weave")])
            .WithDecision("opt-c", NodeStatus.Branched, "Needs chunkier 32px bars", new Dictionary<string, double> { ["reward"] = 0.78 })
            .WithNode(
                new LineageNode("c-n4", "Compact N=4 Ember", "parametric", "c-n4.svg", NodeStatus.Promoted, "Winner: zero clipping, crisp 16px/32px", new Dictionary<string, double> { ["paths"] = 60, ["reward"] = 0.96 }),
                [new LineageEdge("opt-c", "c-n4", "compact", "N=5 -> N=4, burnt ember")]);

        var roundTripped = LineageGraph.FromJson(graph.ToJson());
        var layers = roundTripped.ComputeLayers();

        Assert.Equal(0, layers["root"]);
        Assert.Equal(1, layers["opt-c"]);
        Assert.Equal(1, layers["opt-b"]);
        Assert.Equal(2, layers["c-n4"]);

        var path = roundTripped.AncestorLineage("c-n4");
        Assert.Equal(["root", "opt-c", "c-n4"], path.Select(n => n.Id).ToArray());

        var discarded = roundTripped.DiscardedNodes();
        Assert.Single(discarded);
        Assert.Equal("opt-b", discarded[0].Id);

        var winners = roundTripped.WinningNodes();
        Assert.Single(winners);
        Assert.Equal("c-n4", winners[0].Id);

        var mermaid = roundTripped.ExportMermaid();
        Assert.Contains("flowchart LR", mermaid, StringComparison.Ordinal);
        Assert.Contains("★ PROMOTED", mermaid, StringComparison.Ordinal);
        Assert.Contains("✕ DISCARDED", mermaid, StringComparison.Ordinal);

        var html = LineageVisualizer.RenderHtml(roundTripped);
        Assert.Contains("rtkelly-labs — Image Lineage Graph", html, StringComparison.Ordinal);
        Assert.Contains("Winning Trajectory Only", html, StringComparison.Ordinal);
        Assert.Contains("Compact N=4 Ember", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Graph_rejects_cycles_self_loops_duplicate_ids_and_unknown_nodes()
    {
        var baseGraph = LineageGraph.Create("test")
            .WithNode(new LineageNode("a", "A", "parametric"));

        Assert.Throws<InvalidDataException>(() => baseGraph.WithNode(new LineageNode("a", "Dup", "parametric")));
        Assert.Throws<InvalidDataException>(() => baseGraph.WithNode(new LineageNode("b", "B", "parametric"), [new LineageEdge("missing", "b", "branch")]));
        Assert.Throws<InvalidDataException>(() => new LineageGraph("test", null, [new LineageNode("a", "A", "parametric")], [new LineageEdge("a", "a", "loop")]));

        LineageNode[] nodes = [new("a", "A", "parametric"), new("b", "B", "parametric")];
        LineageEdge[] cyclicEdges = [new("a", "b", "branch"), new("b", "a", "cycle")];
        Assert.Throws<InvalidDataException>(() => new LineageGraph("test", null, nodes, cyclicEdges));

        Assert.Throws<KeyNotFoundException>(() => baseGraph.WithDecision("nope", NodeStatus.Discarded));
        Assert.Throws<KeyNotFoundException>(() => baseGraph.AncestorLineage("nope"));
    }

    [Fact]
    public void Visualizer_never_places_graph_values_in_markup()
    {
        const string hostile = "<img src=x onerror=alert(1)>";
        var graph = LineageGraph.Create(hostile, hostile)
            .WithNode(new LineageNode("a", hostile, hostile, hostile, DecisionReason: hostile));

        var html = LineageVisualizer.RenderHtml(graph);

        Assert.DoesNotContain(hostile, html, StringComparison.Ordinal);
        // The page may assign innerHTML only from its own constants and counters, never from a node.
        Assert.DoesNotContain("${n.label}</", html, StringComparison.Ordinal);
        Assert.DoesNotContain("el.innerHTML", html, StringComparison.Ordinal);
        Assert.DoesNotContain("insp.innerHTML", html, StringComparison.Ordinal);
    }
}
