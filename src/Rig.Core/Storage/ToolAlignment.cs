using Rig.Core.Workspace;

namespace Rig.Core.Storage;

/// <summary>One line of a fleet tool comparison.</summary>
/// <param name="Text">The line to print.</param>
/// <param name="Drift">Whether the line is an install or catalog difference. An unreported machine is not drift.</param>
public sealed record FleetLine(string Text, bool Drift);

/// <summary>
/// Compares this machine's tool snapshot with the other factory machines. A factory machine with no tool rows has
/// not reported. A missing id is a catalog difference only against a machine that has reported, because each report
/// replaces that machine's rows with the whole catalog it saw.
/// </summary>
public static class ToolAlignment
{
    /// <summary>
    /// The fleet section. Member order is kept. <paramref name="localId"/> is this machine and is never a peer.
    /// No other factory machine yields <c>fleet only-this</c> when <paramref name="factory"/> is set, and
    /// <c>fleet none</c> otherwise.
    /// </summary>
    public static IReadOnlyList<FleetLine> FleetLines(
        bool factory,
        string localId,
        IReadOnlyList<ToolObservation> mine,
        IReadOnlyList<MachineMember> members,
        IReadOnlyList<MachineTool> stored)
    {
        ArgumentNullException.ThrowIfNull(localId);
        ArgumentNullException.ThrowIfNull(mine);
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(stored);
        var peers = members.Where(member => member.Role == MachineRole.Factory && !member.Local && member.MachineId != localId).ToArray();
        if (peers.Length == 0)
        {
            return [new FleetLine(factory ? "fleet only-this" : "fleet none", false)];
        }

        var lines = new List<FleetLine>();
        var mineIds = mine.Select(tool => tool.ToolId).ToHashSet(StringComparer.Ordinal);
        foreach (var peer in peers)
        {
            var rows = stored.Where(row => row.MachineId == peer.MachineId).ToArray();
            if (rows.Length == 0)
            {
                lines.Add(new FleetLine($"fleet {peer.MachineId} unreported", false));
                continue;
            }

            var before = lines.Count;
            var byId = rows.ToDictionary(row => row.ToolId, row => row.Present, StringComparer.Ordinal);
            foreach (var tool in mine)
            {
                if (!byId.TryGetValue(tool.ToolId, out var present))
                {
                    lines.Add(new FleetLine($"fleet {peer.MachineId} catalog {tool.ToolId}", true));
                }
                else if (present != tool.Present)
                {
                    lines.Add(new FleetLine($"fleet {peer.MachineId} install {tool.ToolId} here={(tool.Present ? 1 : 0)} there={(present ? 1 : 0)}", true));
                }
            }

            foreach (var row in rows.Where(row => !mineIds.Contains(row.ToolId)).OrderBy(row => row.ToolId, StringComparer.Ordinal))
            {
                lines.Add(new FleetLine($"fleet {peer.MachineId} catalog {row.ToolId}", true));
            }

            if (lines.Count == before)
            {
                lines.Add(new FleetLine($"fleet {peer.MachineId} match", false));
            }
        }

        return lines;
    }
}
