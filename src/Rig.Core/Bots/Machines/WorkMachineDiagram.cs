using System.Text;

namespace Rig.Core.Bots.Machines;

/// <summary>Result of checking a markdown document against the generated work-machine diagram.</summary>
/// <param name="IsMatch">Whether the generated block in the document matches <see cref="WorkMachineDiagram.Render"/>.</param>
/// <param name="Message">Human-readable summary or line-by-line diff when <paramref name="IsMatch"/> is <see langword="false"/>.</param>
public sealed record DiagramCheckResult(bool IsMatch, string Message);

/// <summary>
/// Pure Mermaid <c>stateDiagram-v2</c> generator and drift checker for <see cref="WorkMachineDefinition.Transitions"/>.
/// </summary>
public static class WorkMachineDiagram
{
    /// <summary>Opening HTML comment marker in <c>docs/factory/machines.md</c>.</summary>
    public const string StartMarker = "<!-- generated:work-machine -->";

    /// <summary>Closing HTML comment marker in <c>docs/factory/machines.md</c>.</summary>
    public const string EndMarker = "<!-- /generated:work-machine -->";

    /// <summary>Renders the fenced Mermaid <c>stateDiagram-v2</c> block from <see cref="WorkMachineDefinition.Transitions"/>.</summary>
    public static string Render()
    {
        var sb = new StringBuilder();
        sb.Append("```mermaid\n");
        sb.Append("stateDiagram-v2\n");
        foreach (var transition in WorkMachineDefinition.Transitions)
        {
            var from = transition.From is { } source ? source.ToString() : "[*]";
            sb.Append("    ").Append(from).Append(" --> ").Append(transition.To).Append(" : ").Append(transition.Label).Append('\n');
        }

        sb.Append("```");
        return sb.ToString();
    }

    /// <summary>
    /// Verifies that the region between <see cref="StartMarker"/> and <see cref="EndMarker"/> in
    /// <paramref name="markdown"/> matches <see cref="Render"/>.
    /// </summary>
    public static DiagramCheckResult CheckDocument(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        var startIndex = normalized.IndexOf(StartMarker, StringComparison.Ordinal);
        if (startIndex < 0)
        {
            return new DiagramCheckResult(false, $"Missing start marker '{StartMarker}'.");
        }

        var contentStart = startIndex + StartMarker.Length;
        var endIndex = normalized.IndexOf(EndMarker, contentStart, StringComparison.Ordinal);
        if (endIndex < 0)
        {
            return new DiagramCheckResult(false, $"Missing end marker '{EndMarker}'.");
        }

        var actual = normalized[contentStart..endIndex].Trim('\n');
        var expected = Render();
        if (actual.Equals(expected, StringComparison.Ordinal))
        {
            return new DiagramCheckResult(true, "Work-machine Mermaid diagram matches the machine definition.");
        }

        return new DiagramCheckResult(false, BuildDiff(actual, expected));
    }

    private static string BuildDiff(string actual, string expected)
    {
        var actualLines = actual.Split('\n');
        var expectedLines = expected.Split('\n');
        var max = Math.Max(actualLines.Length, expectedLines.Length);
        var sb = new StringBuilder();
        sb.Append("Work-machine Mermaid diagram differs from WorkMachineDefinition:\n");
        for (var i = 0; i < max; i++)
        {
            var hasActual = i < actualLines.Length;
            var hasExpected = i < expectedLines.Length;
            if (hasActual && hasExpected && actualLines[i].Equals(expectedLines[i], StringComparison.Ordinal))
            {
                continue;
            }

            sb.Append("line ").Append(i + 1).Append(":\n");
            if (hasActual)
            {
                sb.Append("  - ").Append(actualLines[i]).Append('\n');
            }

            if (hasExpected)
            {
                sb.Append("  + ").Append(expectedLines[i]).Append('\n');
            }
        }

        return sb.ToString().TrimEnd('\n');
    }
}
