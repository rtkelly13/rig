using System.Globalization;
using Rig.Core.Storage;

namespace Rig.Core.Chrome;

/// <summary>
/// The tabs relief closed, in the <c>relief_closes</c> table of <c>rig.db</c> (migration <c>007_relief_closes</c>), so a
/// run can hold to <see cref="ReliefOptions.DailyCloses"/> across ticks. Each call opens the database and closes it again.
/// </summary>
/// <param name="dbPath">The database file.</param>
/// <param name="clock">Stamps runs and decides what falls in the last day; the system clock when null.</param>
public sealed class ReliefLedger(string dbPath, TimeProvider? clock = null)
{
    private const string Stamp = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>How many tabs relief closed in the last 24 hours.</summary>
    public int ClosedInLastDay()
    {
        using var connection = RigDatabase.Open(dbPath, _clock);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(SUM(closed), 0) FROM relief_closes WHERE at >= $since";
        command.Parameters.AddWithValue("$since", _clock.GetUtcNow().AddDays(-1).UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture));
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Records a run that closed <paramref name="closed"/> tabs on <paramref name="trigger"/>; a run that closed none leaves no row.</summary>
    public void Record(int closed, ReliefTrigger trigger)
    {
        if (closed <= 0)
        {
            return;
        }

        using var connection = RigDatabase.Open(dbPath, _clock);
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO relief_closes (at, closed, trigger) VALUES ($at, $closed, $trigger)";
        command.Parameters.AddWithValue("$at", _clock.GetUtcNow().UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$closed", closed);
        command.Parameters.AddWithValue("$trigger", trigger.ToString().ToLowerInvariant());
        command.ExecuteNonQuery();
    }
}
