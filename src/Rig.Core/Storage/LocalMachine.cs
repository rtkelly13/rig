using System.Globalization;
using Microsoft.Data.Sqlite;
using Rig.Core.Workspace;

namespace Rig.Core.Storage;

/// <summary>
/// This database's own identity and the <c>machine_role</c> row it is allowed to write.
/// A row for any other <c>machine_id</c> can sit in the same table later; reading and writing the role never touch it.
/// </summary>
public static class LocalMachine
{
    /// <summary>The role recorded for this machine, or <see cref="MachineRole.Unset"/> when the file or the row is absent.</summary>
    public static MachineRole Role(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!File.Exists(path))
        {
            return MachineRole.Unset;
        }

        using var connection = RigDatabase.Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT machine_role.role FROM machine_role
            JOIN local_machine ON local_machine.machine_id = machine_role.machine_id
            WHERE local_machine.id = 1
            """;
        return (command.ExecuteScalar() as string) switch
        {
            "personal" => MachineRole.Personal,
            "factory" => MachineRole.Factory,
            _ => MachineRole.Unset,
        };
    }

    /// <summary>The stored role when this machine has one, otherwise <paramref name="fallback"/>.</summary>
    public static MachineRole Effective(string? path, MachineRole fallback) =>
        path is not null && Role(path) is var stored && stored != MachineRole.Unset ? stored : fallback;

    /// <summary>
    /// Every machine this database knows. A <see cref="MachineRole.Factory"/> row is a member of the fleet.
    /// The local row is the only one this process may write. A missing file is an empty list and is not created.
    /// </summary>
    public static IReadOnlyList<MachineMember> Machines(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!File.Exists(path))
        {
            return [];
        }

        using var connection = RigDatabase.Open(path);
        using var local = connection.CreateCommand();
        local.CommandText = "SELECT machine_id FROM local_machine WHERE id = 1";
        var mine = local.ExecuteScalar() as string;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT machine_id, role FROM machine_role ORDER BY machine_id";
        using var reader = command.ExecuteReader();
        var members = new List<MachineMember>();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            var role = reader.GetString(1) switch
            {
                "personal" => MachineRole.Personal,
                "factory" => MachineRole.Factory,
                _ => MachineRole.Unset,
            };
            members.Add(new MachineMember(id, role, mine is not null && id == mine));
        }

        return members;
    }

    /// <summary>Record <paramref name="role"/> for this machine only. The row is created on first write.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="role"/> is <see cref="MachineRole.Unset"/>.</exception>
    public static void SetRole(string path, MachineRole role, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(clock);
        if (role is not (MachineRole.Personal or MachineRole.Factory))
        {
            throw new ArgumentOutOfRangeException(nameof(role), role, "The role is personal or factory.");
        }

        using var connection = RigDatabase.Open(path, clock);
        using var transaction = connection.BeginTransaction();
        var id = Ensure(connection, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO machine_role(machine_id, role, updated_at) VALUES ($id, $role, $at)
            ON CONFLICT(machine_id) DO UPDATE SET role = excluded.role, updated_at = excluded.updated_at
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$role", role == MachineRole.Personal ? "personal" : "factory");
        command.Parameters.AddWithValue("$at", clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>The next <c>local/&lt;machine&gt;/&lt;sequence&gt;</c> key. The sequence advances in <paramref name="transaction"/>.</summary>
    internal static string NextEventKey(SqliteConnection connection, SqliteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        var id = Ensure(connection, transaction);
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE local_machine SET event_seq = event_seq + 1 WHERE id = 1";
        update.ExecuteNonQuery();
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT event_seq FROM local_machine WHERE id = 1";
        var seq = (long)read.ExecuteScalar()!;
        return $"local/{id}/{seq.ToString("D10", CultureInfo.InvariantCulture)}";
    }

    // The one identity row. A missing row gets a new id; an existing row is kept.
    private static string Ensure(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT machine_id FROM local_machine WHERE id = 1";
        if (read.ExecuteScalar() is string existing)
        {
            return existing;
        }

        var id = Guid.NewGuid().ToString("N");
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO local_machine(id, machine_id, event_seq) VALUES (1, $id, 0)";
        insert.Parameters.AddWithValue("$id", id);
        insert.ExecuteNonQuery();
        return id;
    }
}

/// <summary>One machine recorded in <c>machine_role</c>.</summary>
/// <param name="MachineId">The stable id. A peer's id is not this database's.</param>
/// <param name="Role">The role that machine recorded for itself.</param>
/// <param name="Local">Whether this is the database's own row. This process writes only that row.</param>
public sealed record MachineMember(string MachineId, MachineRole Role, bool Local);
