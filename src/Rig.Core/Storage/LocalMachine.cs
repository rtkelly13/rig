using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Rig.Core.Storage;

/// <summary>
/// This database's own identity and the rows it is allowed to write: its <c>machine_role</c> and its <c>machine_tools</c>.
/// A row for any other <c>machine_id</c> can sit in the same tables later. Writing the role or the tools never touches it.
/// </summary>
public static class LocalMachine
{
    /// <summary>
    /// The role recorded for this machine, or <see cref="MachineRole.Unset"/> when the file or the row is absent.
    /// Opening the file applies pending migrations.
    /// </summary>
    public static MachineRole Role(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!File.Exists(path))
        {
            return MachineRole.Unset;
        }

        using var connection = RigDatabase.Open(path);
        return Stored(connection);
    }

    /// <summary>
    /// The role recorded for this machine, without creating the file or applying migrations.
    /// A missing file, or a database that has no <c>local_machine</c> and <c>machine_role</c> tables yet, is
    /// <see cref="MachineRole.Unset"/> and the file is left as it was.
    /// </summary>
    public static MachineRole ReadRole(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!File.Exists(path))
        {
            return MachineRole.Unset;
        }

        using var connection = OpenReadOnly(path);
        if (!RoleTables(connection))
        {
            return MachineRole.Unset;
        }

        return Stored(connection);
    }

    /// <summary>The stored role when this machine has one, otherwise <paramref name="fallback"/>. The read applies pending migrations.</summary>
    public static MachineRole Effective(string? path, MachineRole fallback) => Effective(path, fallback, migrate: true);

    /// <summary>
    /// The stored role when this machine has one, otherwise <paramref name="fallback"/>.
    /// When <paramref name="migrate"/> is false, pending migrations are not applied: a database with no role tables yet
    /// stays as it is and <paramref name="fallback"/> is the role.
    /// </summary>
    public static MachineRole Effective(string? path, MachineRole fallback, bool migrate) =>
        path is not null && (migrate ? Role(path) : ReadRole(path)) is var stored && stored != MachineRole.Unset ? stored : fallback;

    /// <summary>
    /// This database's own <c>machine_id</c>, or null when the file or the identity row is absent.
    /// A missing file is not created. A <c>machine_role</c> row is not required.
    /// </summary>
    public static string? Id(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!File.Exists(path))
        {
            return null;
        }

        using var connection = RigDatabase.Open(path);
        using var local = connection.CreateCommand();
        local.CommandText = "SELECT machine_id FROM local_machine WHERE id = 1";
        return local.ExecuteScalar() as string;
    }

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

    /// <summary>
    /// Every tool snapshot this database holds. A missing file is an empty list and is not created.
    /// </summary>
    public static IReadOnlyList<MachineTool> Tools(string path)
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
        command.CommandText = "SELECT machine_id, tool_id, present FROM machine_tools ORDER BY machine_id, tool_id";
        using var reader = command.ExecuteReader();
        var rows = new List<MachineTool>();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            rows.Add(new MachineTool(id, reader.GetString(1), reader.GetInt64(2) != 0, mine is not null && id == mine));
        }

        return rows;
    }

    /// <summary>
    /// Replace this machine's tool rows with <paramref name="observed"/>. The snapshot is the whole catalog just seen:
    /// a tool that is no longer in it is deleted here. Rows for any other <c>machine_id</c> stay. The database and
    /// this machine's id are created on first write. Returns that id.
    /// </summary>
    public static string RecordTools(string path, IReadOnlyList<ToolObservation> observed, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(observed);
        ArgumentNullException.ThrowIfNull(clock);
        using var connection = RigDatabase.Open(path, clock);
        using var transaction = connection.BeginTransaction();
        var id = Ensure(connection, transaction);
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM machine_tools WHERE machine_id = $id";
            delete.Parameters.AddWithValue("$id", id);
            delete.ExecuteNonQuery();
        }

        var at = clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture);
        foreach (var tool in observed)
        {
            ArgumentNullException.ThrowIfNull(tool);
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO machine_tools(machine_id, tool_id, present, observed_at) VALUES ($id, $tool, $present, $at)
                """;
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$tool", tool.ToolId);
            insert.Parameters.AddWithValue("$present", tool.Present ? 1 : 0);
            insert.Parameters.AddWithValue("$at", at);
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
        return id;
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

    // The role joined to this database's own id. The caller has already opened the connection.
    private static MachineRole Stored(SqliteConnection connection)
    {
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

    private static bool RoleTables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('local_machine', 'machine_role')";
        return (long)command.ExecuteScalar()! == 2;
    }

    // A read that cannot create the file, change its journal mode, or apply a migration.
    private static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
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

/// <summary>One catalog tool as this machine just observed it. The table stores the id and whether it was present.</summary>
/// <param name="ToolId">The catalog id.</param>
/// <param name="Present">Whether the tool was on the PATH or installed by the package manager.</param>
public sealed record ToolObservation(string ToolId, bool Present);

/// <summary>One stored tool snapshot.</summary>
/// <param name="MachineId">The machine that recorded it.</param>
/// <param name="ToolId">The catalog id.</param>
/// <param name="Present">Whether that machine recorded the tool as present.</param>
/// <param name="Local">Whether this is the database's own row. This process replaces only those rows.</param>
public sealed record MachineTool(string MachineId, string ToolId, bool Present, bool Local);
