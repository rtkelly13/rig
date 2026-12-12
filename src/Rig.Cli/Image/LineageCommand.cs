using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Image;

/// <summary>
/// <c>rig image lineage</c>: manage and visualize an image-generation decision graph (layers of candidates,
/// branching mutations, reward scores, promoted/kept winners, and discarded dead ends with reasons).
/// </summary>
/// <remarks>
/// Planned extraction: slated to be exported into the standalone <c>offcut</c> project alongside
/// <c>Rig.Image.Lineage</c>.
/// </remarks>
[CliCommand(Parent = typeof(ImageCommand), Name = "lineage", Description = "Track image-generation exploration graphs: layers of candidates, decisions, discards, Mermaid and RL-style HTML views.")]
internal sealed class LineageCommand(ICliHandler<LineageCommand> handler)
{
    /// <summary>A group named without a verb is a usage error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

    /// <summary><c>rig image lineage init</c>: create a new lineage graph JSON file.</summary>
    [CliCommand(Name = "init", Description = "Initialize an empty image-generation lineage graph JSON file.")]
    internal sealed class InitCommand(ICliHandler<InitCommand> handler)
    {
        /// <summary>Path to the lineage JSON file to create.</summary>
        [CliOption(Name = "--file", Aliases = ["-f"], Required = true, Description = "Lineage JSON file path.")]
        public string File { get; set; } = string.Empty;

        /// <summary>Project or exploration series name.</summary>
        [CliOption(Name = "--project", Aliases = ["-p"], Required = true, Description = "Project or exploration name.")]
        public string Project { get; set; } = string.Empty;

        /// <summary>Optional design objective or vision prose.</summary>
        [CliOption(Name = "--goal", Required = false, Description = "Optional design goal or prompt vision.")]
        public string? Goal { get; set; }

        /// <summary>Creates the lineage file.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig image lineage add</c>: append a candidate node and optional parent edge(s).</summary>
    [CliCommand(Name = "add", Description = "Add a candidate node (with optional parent edges, parameters, scores, and decision status) to a lineage graph.")]
    internal sealed class AddCommand(ICliHandler<AddCommand> handler)
    {
        /// <summary>Lineage JSON file path.</summary>
        [CliOption(Name = "--file", Aliases = ["-f"], Required = true, Description = "Lineage JSON file path.")]
        public string File { get; set; } = string.Empty;

        /// <summary>Unique node slug.</summary>
        [CliOption(Name = "--id", Required = true, Description = "Unique node identifier.")]
        public string Id { get; set; } = string.Empty;

        /// <summary>Human-readable label for the card.</summary>
        [CliOption(Name = "--label", Required = true, Description = "Short title displayed on the graph card.")]
        public string Label { get; set; } = string.Empty;

        /// <summary>Generator family (reference, parametric, diffusion, vtracer, hybrid, manual).</summary>
        [CliOption(Name = "--generator", Required = false, Description = "Generator kind (parametric, diffusion, reference, vtracer, hybrid, manual).")]
        public string Generator { get; set; } = "parametric";

        /// <summary>Optional parent node ID(s) (comma-separated or repeated).</summary>
        [CliOption(Name = "--parent", Required = false, Description = "Parent node ID(s) to connect incoming edge(s) from.")]
        public string[] Parents { get; set; } = [];

        /// <summary>Mutation verb for incoming edges.</summary>
        [CliOption(Name = "--action", Required = false, Description = "Edge action verb (branch, refine, recolor, reangle, hybridize, promote).")]
        public string Action { get; set; } = "branch";

        /// <summary>Optional short mutation delta description.</summary>
        [CliOption(Name = "--delta", Required = false, Description = "Concise summary of what changed from parent to child.")]
        public string? Delta { get; set; }

        /// <summary>Optional path to the image/SVG asset.</summary>
        [CliOption(Name = "--asset", Required = false, Description = "Path to the SVG/PNG asset (relative to the HTML output).")]
        public string? Asset { get; set; }

        /// <summary>Initial status (exploring, branched, discarded, kept, promoted).</summary>
        [CliOption(Name = "--status", Required = false, Description = "Initial decision status (exploring, branched, discarded, kept, promoted).")]
        public string Status { get; set; } = "exploring";

        /// <summary>Optional critique or decision reason.</summary>
        [CliOption(Name = "--reason", Required = false, Description = "Human or VLM critique / decision rationale.")]
        public string? Reason { get; set; }

        /// <summary>Optional numeric reward/evaluation metrics as <c>key=value</c>.</summary>
        [CliOption(Name = "--score", Required = false, Description = "Numeric reward or metric in key=value form (repeatable).")]
        public string[] Scores { get; set; } = [];

        /// <summary>Optional generator parameters as <c>key=value</c>.</summary>
        [CliOption(Name = "--param", Required = false, Description = "Generator parameter in key=value form (repeatable).")]
        public string[] Params { get; set; } = [];

        /// <summary>Appends the node and saves the graph.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig image lineage decide</c>: record a decision (promote, reserve, discard, branch) and critique on an existing node.</summary>
    [CliCommand(Name = "decide", Description = "Update an existing node's decision status, critique reason, and optional reward scores.")]
    internal sealed class DecideCommand(ICliHandler<DecideCommand> handler)
    {
        /// <summary>Lineage JSON file path.</summary>
        [CliOption(Name = "--file", Aliases = ["-f"], Required = true, Description = "Lineage JSON file path.")]
        public string File { get; set; } = string.Empty;

        /// <summary>Node identifier to update.</summary>
        [CliOption(Name = "--id", Required = true, Description = "Node identifier to update.")]
        public string Id { get; set; } = string.Empty;

        /// <summary>New decision status (exploring, branched, discarded, kept, promoted).</summary>
        [CliOption(Name = "--status", Required = true, Description = "Decision status (exploring, branched, discarded, kept, promoted).")]
        public string Status { get; set; } = string.Empty;

        /// <summary>Critique explaining why this node was kept, reserved, promoted, or discarded.</summary>
        [CliOption(Name = "--reason", Required = false, Description = "Human or VLM critique / discard rationale.")]
        public string? Reason { get; set; }

        /// <summary>Optional numeric reward scores to merge as <c>key=value</c>.</summary>
        [CliOption(Name = "--score", Required = false, Description = "Numeric reward or metric in key=value form (repeatable).")]
        public string[] Scores { get; set; } = [];

        /// <summary>Applies the decision and saves the graph.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig image lineage render</c>: emit an interactive RL-style layered HTML graph visualization.</summary>
    [CliCommand(Name = "render", Description = "Render a lineage JSON graph as a self-contained interactive RL-style HTML visualization.")]
    internal sealed class RenderCommand(ICliHandler<RenderCommand> handler)
    {
        /// <summary>Lineage JSON file path.</summary>
        [CliOption(Name = "--file", Aliases = ["-f"], Required = true, Description = "Lineage JSON file path.")]
        public string File { get; set; } = string.Empty;

        /// <summary>Output HTML file path.</summary>
        [CliOption(Name = "--out", Aliases = ["-o"], Required = false, Description = "Output HTML file path (defaults to replacing .json with .html).")]
        public string? Out { get; set; }

        /// <summary>Renders the HTML visualization.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig image lineage mermaid</c>: export a Mermaid flowchart for Obsidian vault notes or PRs.</summary>
    [CliCommand(Name = "mermaid", Description = "Export a lineage graph as a Mermaid flowchart LR diagram.")]
    internal sealed class MermaidCommand(ICliHandler<MermaidCommand> handler)
    {
        /// <summary>Lineage JSON file path.</summary>
        [CliOption(Name = "--file", Aliases = ["-f"], Required = true, Description = "Lineage JSON file path.")]
        public string File { get; set; } = string.Empty;

        /// <summary>Optional output file path; prints to stdout when omitted.</summary>
        [CliOption(Name = "--out", Aliases = ["-o"], Required = false, Description = "Optional file path to write the Mermaid diagram to.")]
        public string? Out { get; set; }

        /// <summary>Exports Mermaid syntax.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig image lineage show</c>: print a terminal summary of layers, winners, discarded memory, or one node's lineage path.</summary>
    [CliCommand(Name = "show", Description = "Show layers, promoted/reserved winners, discarded dead-end reasons, or the ancestor path to one node.")]
    internal sealed class ShowCommand(ICliHandler<ShowCommand> handler)
    {
        /// <summary>Lineage JSON file path.</summary>
        [CliOption(Name = "--file", Aliases = ["-f"], Required = true, Description = "Lineage JSON file path.")]
        public string File { get; set; } = string.Empty;

        /// <summary>Optional node ID to trace back to the root.</summary>
        [CliOption(Name = "--node", Required = false, Description = "Trace the ancestor lineage leading to this node ID.")]
        public string? Node { get; set; }

        /// <summary>Prints the lineage summary.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
