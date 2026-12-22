using System.Security.Cryptography;
using System.Text;

namespace Rig.Core.Factory;

/// <summary>What one daily pull does with the watermark it just read.</summary>
public enum DailyObservation
{
    /// <summary>The watermark matches the last one this bot recorded for the target. No item starts.</summary>
    Unchanged,

    /// <summary>The watermark moved, and the pull named no gate. The host records it and starts nothing.</summary>
    Recorded,

    /// <summary>The watermark moved, and the pull named a gate. The host starts that item.</summary>
    Start,
}

/// <summary>
/// The daily pull. It compares an opaque watermark and, when the pull named a gate, derives the work-item id.
/// Webhooks stay off. The same watermark is the same item.
/// </summary>
public static class DailyCheck
{
    /// <summary>Decides whether this pull starts an item.</summary>
    /// <param name="previous">The watermark recorded for this bot and target. Null when nothing has been recorded.</param>
    /// <param name="watermark">The watermark this pull read.</param>
    /// <param name="namedGate">True when the pull named one fix gate.</param>
    /// <returns>Unchanged, recorded, or start.</returns>
    public static DailyObservation Decide(string? previous, string watermark, bool namedGate)
    {
        ArgumentException.ThrowIfNullOrEmpty(watermark);
        if (string.Equals(previous, watermark, StringComparison.Ordinal))
        {
            return DailyObservation.Unchanged;
        }

        return namedGate ? DailyObservation.Start : DailyObservation.Recorded;
    }

    /// <summary>The work-item id for one observation. The same inputs return the same id.</summary>
    /// <param name="bot">The bot id.</param>
    /// <param name="target">The repository.</param>
    /// <param name="pull">The pull request, when the gate names one.</param>
    /// <param name="watermark">The watermark.</param>
    /// <param name="gate">The gate name, when one was named.</param>
    /// <param name="trigger">The trigger name.</param>
    /// <returns>Sixteen lowercase hex characters.</returns>
    public static string WorkId(string bot, string target, string? pull, string watermark, string? gate, string trigger)
    {
        ArgumentException.ThrowIfNullOrEmpty(bot);
        ArgumentException.ThrowIfNullOrEmpty(target);
        ArgumentException.ThrowIfNullOrEmpty(watermark);
        ArgumentException.ThrowIfNullOrEmpty(trigger);
        var material = string.Join('\n', bot, target, pull ?? string.Empty, watermark, gate ?? string.Empty, trigger);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }
}
