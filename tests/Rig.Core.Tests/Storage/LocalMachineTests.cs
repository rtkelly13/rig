using Microsoft.Data.Sqlite;
using Rig.Core.Storage;
using Rig.Core.Tests.Otel;
using Rig.Core.Workspace;

namespace Rig.Core.Tests.Storage;

/// <summary><see cref="LocalMachine"/> writes only the row for the database's own id.</summary>
public sealed class LocalMachineTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));
    private string Db => Path.Join(_temp.Path, "rig.db");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void A_missing_database_has_no_role_and_is_not_created()
    {
        Assert.Equal(MachineRole.Unset, LocalMachine.Role(Db));
        Assert.False(File.Exists(Db));
    }

    [Fact]
    public void Setting_the_role_leaves_a_peers_row_alone()
    {
        LocalMachine.SetRole(Db, MachineRole.Personal, _clock);
        using (var connection = RigDatabase.Open(Db))
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO machine_role(machine_id, role, updated_at) VALUES ('peer', 'factory', '2020-01-01T00:00:00Z')";
            insert.ExecuteNonQuery();
        }

        LocalMachine.SetRole(Db, MachineRole.Factory, _clock);

        Assert.Equal(MachineRole.Factory, LocalMachine.Role(Db));
        using var read = RigDatabase.Open(Db);
        using var command = read.CreateCommand();
        command.CommandText = "SELECT role FROM machine_role WHERE machine_id = 'peer'";
        Assert.Equal("factory", command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM local_machine";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    [Fact]
    public void The_fleet_is_the_factory_rows_and_a_missing_file_is_not_created()
    {
        Assert.Empty(LocalMachine.Machines(Db));
        Assert.False(File.Exists(Db));

        LocalMachine.SetRole(Db, MachineRole.Personal, _clock);
        using (var connection = RigDatabase.Open(Db))
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO machine_role(machine_id, role, updated_at) VALUES ('peer', 'factory', '2020-01-01T00:00:00Z')";
            insert.ExecuteNonQuery();
        }

        var members = LocalMachine.Machines(Db);

        Assert.Equal(2, members.Count);
        Assert.Equal(MachineRole.Factory, Assert.Single(members, member => member.MachineId == "peer").Role);
        Assert.False(members.Single(member => member.MachineId == "peer").Local);
        var mine = Assert.Single(members, member => member.Local);
        Assert.Equal(MachineRole.Personal, mine.Role);
        Assert.Equal(32, mine.MachineId.Length);
    }
}
