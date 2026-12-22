using Microsoft.Data.Sqlite;

namespace Rig.Core.Storage;

/// <summary>One row of <c>factory_plan</c>. The words are the host's. This type does not interpret them.</summary>
/// <param name="WorkId">The work-item id.</param>
/// <param name="Kind">The kind word the host stored.</param>
/// <param name="BotId">The bot id.</param>
/// <param name="Target">The repository.</param>
/// <param name="Watermark">The watermark.</param>
/// <param name="Pull">The pull request, when one was stored.</param>
/// <param name="Gate">The gate word, when one was stored.</param>
/// <param name="Author">The author word, when one was stored.</param>
/// <param name="Observation">The observation word.</param>
/// <param name="Applied">True when a batch has taken this row.</param>
/// <param name="Position">Gather order. A clip reads pending rows in this order.</param>
public sealed record FactoryPlanRow(
    string WorkId,
    string Kind,
    string BotId,
    string Target,
    string Watermark,
    string? Pull,
    string? Gate,
    string? Author,
    string Observation,
    bool Applied,
    int Position);

/// <summary>
/// The gathered plan in <c>rig.db</c> (migration <c>009_factory_plan</c>). Each call opens the database,
/// migrates it, and closes it. Replacing the plan drops the previous gather. Marking a row applied leaves the rest.
/// </summary>
/// <param name="dbPath">This machine's <c>rig.db</c>.</param>
public sealed class FactoryPlans(string dbPath)
{
    /// <summary>Replaces the stored plan with <paramref name="rows"/>.</summary>
    /// <param name="rows">The new gather, in position order.</param>
    public void Replace(IReadOnlyList<FactoryPlanRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM factory_plan";
            _ = delete.ExecuteNonQuery();
        }

        foreach (var row in rows)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText =
                "INSERT INTO factory_plan (work_id, kind, bot_id, target, watermark, pull, gate, author, observation, applied, position) " +
                "VALUES ($work, $kind, $bot, $target, $watermark, $pull, $gate, $author, $observation, $applied, $position)";
            insert.Parameters.AddWithValue("$work", row.WorkId);
            insert.Parameters.AddWithValue("$kind", row.Kind);
            insert.Parameters.AddWithValue("$bot", row.BotId);
            insert.Parameters.AddWithValue("$target", row.Target);
            insert.Parameters.AddWithValue("$watermark", row.Watermark);
            insert.Parameters.AddWithValue("$pull", (object?)row.Pull ?? DBNull.Value);
            insert.Parameters.AddWithValue("$gate", (object?)row.Gate ?? DBNull.Value);
            insert.Parameters.AddWithValue("$author", (object?)row.Author ?? DBNull.Value);
            insert.Parameters.AddWithValue("$observation", row.Observation);
            insert.Parameters.AddWithValue("$applied", row.Applied ? 1 : 0);
            insert.Parameters.AddWithValue("$position", row.Position);
            _ = insert.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Every stored row, in gather order.</summary>
    /// <returns>The rows. Empty when the plan has not been written.</returns>
    public IReadOnlyList<FactoryPlanRow> Read()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT work_id, kind, bot_id, target, watermark, pull, gate, author, observation, applied, position " +
            "FROM factory_plan ORDER BY position";
        using var reader = command.ExecuteReader();
        var rows = new List<FactoryPlanRow>();
        while (reader.Read())
        {
            rows.Add(new FactoryPlanRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetString(8),
                reader.GetInt64(9) != 0,
                reader.GetInt32(10)));
        }

        return rows;
    }

    /// <summary>Marks <paramref name="workIds"/> applied. An id that is not stored is ignored.</summary>
    /// <param name="workIds">The rows a batch took.</param>
    public void MarkApplied(IReadOnlyList<string> workIds)
    {
        ArgumentNullException.ThrowIfNull(workIds);
        if (workIds.Count == 0)
        {
            return;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (var workId in workIds)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE factory_plan SET applied = 1 WHERE work_id = $work";
            command.Parameters.AddWithValue("$work", workId);
            _ = command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private SqliteConnection Open() => RigDatabase.Open(dbPath);
}
