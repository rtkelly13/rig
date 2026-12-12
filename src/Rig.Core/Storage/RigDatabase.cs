using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Rig.Core.Storage;

/// <summary>The shared rig SQLite database and the numbered migrations.</summary>
public static class RigDatabase
{
    private sealed record Migration(int Version, string Name, string Sql);

    private static readonly Migration[] Migrations =
    [
        new(1, "001_initial_schema", """
            CREATE TABLE IF NOT EXISTS job_runs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                job_name TEXT NOT NULL, trigger TEXT NOT NULL, environment TEXT NOT NULL,
                started_at TEXT NOT NULL, finished_at TEXT, status TEXT NOT NULL, exit_code INTEGER, output TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_job_runs_started_at ON job_runs(started_at DESC);
            CREATE TABLE IF NOT EXISTS optical_presets (
                id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, project TEXT NOT NULL,
                ior REAL NOT NULL, dispersion REAL NOT NULL, roughness REAL NOT NULL, thickness REAL NOT NULL,
                distortion REAL NOT NULL, caustic_color TEXT NOT NULL, created_at TEXT NOT NULL
            );
            """),
        new(2, "002_triage", """
            CREATE TABLE IF NOT EXISTS triage_items (
                repo TEXT NOT NULL, number INTEGER NOT NULL, payload TEXT NOT NULL, PRIMARY KEY (repo, number)
            );
            CREATE TABLE IF NOT EXISTS triage_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT, repo TEXT NOT NULL, number INTEGER NOT NULL,
                at TEXT NOT NULL, action TEXT NOT NULL, head TEXT NOT NULL, note TEXT NOT NULL,
                actor TEXT NOT NULL DEFAULT 'local', source_key TEXT UNIQUE,
                FOREIGN KEY (repo, number) REFERENCES triage_items(repo, number)
            );
            CREATE INDEX IF NOT EXISTS triage_event_item ON triage_events(repo, number, id);
            """),
        new(3, "003_feature_flags", """
            CREATE TABLE IF NOT EXISTS feature_flags (
                name TEXT PRIMARY KEY, enabled INTEGER NOT NULL CHECK (enabled IN (0, 1)), updated_at TEXT NOT NULL
            );
            """),
        new(4, "004_drop_optical_presets", "DROP TABLE IF EXISTS optical_presets;"),
        new(5, "005_memory_samples", """
            CREATE TABLE IF NOT EXISTS memory_samples (
                id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, os_version TEXT NOT NULL,
                total_bytes INTEGER NOT NULL, free_bytes INTEGER NOT NULL, compressed_bytes INTEGER NOT NULL,
                swap_used_bytes INTEGER NOT NULL, swap_total_bytes INTEGER NOT NULL, pressure INTEGER NOT NULL,
                processes INTEGER NOT NULL, unreadable INTEGER NOT NULL, measured_bytes INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS memory_sample_at ON memory_samples(at);
            CREATE TABLE IF NOT EXISTS memory_families (
                sample_id INTEGER NOT NULL REFERENCES memory_samples(id) ON DELETE CASCADE,
                family TEXT NOT NULL, instances INTEGER NOT NULL, processes INTEGER NOT NULL, footprint_bytes INTEGER NOT NULL,
                PRIMARY KEY (sample_id, family)
            );
            """),
        new(6, "006_machine_role", """
            CREATE TABLE local_machine (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                machine_id TEXT NOT NULL,
                event_seq INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE machine_role (
                machine_id TEXT PRIMARY KEY,
                role TEXT NOT NULL CHECK (role IN ('personal', 'factory')),
                updated_at TEXT NOT NULL
            );
            """),
        new(7, "007_machine_tools", """
            CREATE TABLE machine_tools (
                machine_id TEXT NOT NULL,
                tool_id TEXT NOT NULL,
                present INTEGER NOT NULL CHECK (present IN (0, 1)),
                observed_at TEXT NOT NULL,
                PRIMARY KEY (machine_id, tool_id)
            );
            """),
        new(8, "008_bot_brief_telemetry", """
            CREATE TABLE IF NOT EXISTS bot_clusters (
                cluster_id TEXT PRIMARY KEY,
                repo TEXT NOT NULL,
                git_ref TEXT NOT NULL,
                outcome TEXT NOT NULL,
                severity TEXT NOT NULL,
                weight INTEGER NOT NULL,
                families TEXT NOT NULL,
                summary TEXT NOT NULL,
                payload TEXT NOT NULL,
                recorded_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_bot_clusters_recorded_at ON bot_clusters(recorded_at DESC);
            CREATE TABLE IF NOT EXISTS bot_feedback (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                cluster_id TEXT NOT NULL,
                verdict TEXT NOT NULL,
                note TEXT NOT NULL,
                at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_bot_feedback_cluster ON bot_feedback(cluster_id, id);
            """),
    ];

    /// <summary>The highest migration this code knows; the schema version a fully migrated database holds.</summary>
    public static int CurrentVersion => Migrations[^1].Version;

    /// <summary>Open a WAL database, apply pending migrations, and return ownership to the caller.</summary>
    public static SqliteConnection Open(string path, TimeProvider? clock = null)
    {
        var connection = Connect(path);
        try
        {
            _ = Migrate(connection, clock ?? TimeProvider.System);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Open a WAL database without applying migrations; ownership belongs to the caller.</summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    public static SqliteConnection Connect(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 10 }.ToString());
        try
        {
            connection.Open();
            using var setup = connection.CreateCommand();
            setup.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=10000; PRAGMA foreign_keys=ON; PRAGMA synchronous=NORMAL;";
            setup.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Apply every pending migration to <paramref name="path"/> and return how many ran.</summary>
    /// <exception cref="InvalidDataException">A recorded migration name disagrees with this code's numbering.</exception>
    public static int Migrate(string path, TimeProvider? clock = null)
    {
        using var connection = Connect(path);
        return Migrate(connection, clock ?? TimeProvider.System);
    }

    /// <summary>Read the schema version and applied migrations without changing either.</summary>
    /// <remarks>The <c>schema_migrations</c> table is created when absent, so an empty database answers 0.</remarks>
    public static SchemaState Inspect(string path)
    {
        using var connection = Connect(path);
        EnsureHistoryTable(connection);
        return ReadState(connection);
    }

    /// <summary>
    /// Take a consistent online copy of <paramref name="path"/> into <paramref name="backupDirectory"/> and prune the
    /// oldest copies beyond <paramref name="maxBackups"/>. Returns the created file's path.
    /// </summary>
    /// <exception cref="FileNotFoundException">The database does not exist yet.</exception>
    public static string Backup(string path, string backupDirectory, TimeProvider clock, int maxBackups = 10)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentException.ThrowIfNullOrEmpty(backupDirectory);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBackups);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Database file does not exist: {path}", path);
        }

        _ = Directory.CreateDirectory(backupDirectory);
        var stamp = clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH-mm-ss.fff'Z'", CultureInfo.InvariantCulture);
        var destination = Path.Join(backupDirectory, $"rig_{stamp}.db");
        using (var source = Connect(path))
        using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Pooling = false }.ToString()))
        {
            target.Open();
            source.BackupDatabase(target);
        }

        Prune(backupDirectory, maxBackups);
        return destination;
    }

    /// <summary>Opens <paramref name="path"/> read-only and returns whether <c>PRAGMA integrity_check</c> answers <c>ok</c>.</summary>
    public static bool VerifyIntegrity(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 5,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check;";
            var answer = command.ExecuteScalar() as string;
            return string.Equals(answer, "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    /// <summary>
    /// Takes a consistent online SQLite snapshot of <paramref name="path"/>, computes its SHA-256 <c>ETag</c>,
    /// and returns the gzip-compressed bytes (with zero <c>-wal</c>/<c>-shm</c> sidecars).
    /// </summary>
    public static DatabaseSnapshot SnapshotGzip(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Database file does not exist: {path}", path);
        }

        var staging = Path.Join(Path.GetTempPath(), $"rig-snap-{Guid.NewGuid():N}.db");
        try
        {
            using (var source = Connect(path))
            using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = staging, Pooling = false }.ToString()))
            {
                target.Open();
                source.BackupDatabase(target);
            }

            var rawBytes = File.ReadAllBytes(staging);
            var hash = Convert.ToHexStringLower(SHA256.HashData(rawBytes));
            var etag = $"\"sha256-{hash}\"";

            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(rawBytes);
            }

            return new DatabaseSnapshot(etag, buffer.ToArray(), rawBytes.LongLength);
        }
        finally
        {
            if (File.Exists(staging))
            {
                File.Delete(staging);
            }
        }
    }

    private static int Migrate(SqliteConnection connection, TimeProvider clock)
    {
        // Hold the writer lock across the history read and every migration, including on a concurrently created DB.
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT version, name FROM schema_migrations ORDER BY version";
        var current = 0;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var version = reader.GetInt32(0);
                var known = Migrations.FirstOrDefault(m => m.Version == version);
                if (known is not null && reader.GetString(1) != known.Name)
                {
                    throw new InvalidDataException($"Database recorded version {version} as {reader.GetString(1)}, but this code numbers {known.Name} as version {version}");
                }

                current = Math.Max(current, version);
            }
        }

        var applied = 0;
        foreach (var migration in Migrations.Where(m => m.Version > current))
        {
            // SQL comes only from the private, fixed migration list above; no external input enters it.
#pragma warning disable CA2100
            command.CommandText = migration.Sql;
#pragma warning restore CA2100
            command.ExecuteNonQuery();
            command.CommandText = "INSERT INTO schema_migrations(version, name, applied_at) VALUES ($version, $name, $at)";
            command.Parameters.AddWithValue("$version", migration.Version);
            command.Parameters.AddWithValue("$name", migration.Name);
            command.Parameters.AddWithValue("$at", clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
            command.Parameters.Clear();
#pragma warning disable CA2100 // Only a version integer from the fixed migration list is interpolated.
            command.CommandText = $"PRAGMA user_version = {migration.Version.ToString(CultureInfo.InvariantCulture)}";
#pragma warning restore CA2100
            command.ExecuteNonQuery();
            applied++;
        }

        transaction.Commit();
        return applied;
    }

    private static void EnsureHistoryTable(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)";
        command.ExecuteNonQuery();
    }

    private static SchemaState ReadState(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT version, name, applied_at FROM schema_migrations ORDER BY version";
        var applied = new List<AppliedMigration>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            applied.Add(new AppliedMigration(reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
        }

        return new SchemaState(applied.Count == 0 ? 0 : applied[^1].Version, applied);
    }

    private static void Prune(string backupDirectory, int maxBackups)
    {
        var backups = Directory.GetFiles(backupDirectory, "rig_*.db")
            .OrderBy(file => File.GetLastWriteTimeUtc(file))
            .ThenBy(file => file, StringComparer.Ordinal)
            .ToArray();
        foreach (var old in backups.Take(Math.Max(0, backups.Length - maxBackups)))
        {
            File.Delete(old);
        }
    }
}

/// <summary>One migration a database records as applied.</summary>
/// <param name="Version">The migration's number.</param>
/// <param name="Name">Its stable name, <c>NNN_slug</c>.</param>
/// <param name="AppliedAt">When it was applied, as the database recorded it.</param>
public sealed record AppliedMigration(int Version, string Name, string AppliedAt);

/// <summary>What a database currently holds: its schema version and its applied migrations.</summary>
/// <param name="Version">The highest applied version, or 0 when nothing has been applied.</param>
/// <param name="Applied">Every applied migration, oldest first.</param>
public sealed record SchemaState(int Version, IReadOnlyList<AppliedMigration> Applied);

/// <summary>An online, closed, gzip-compressed SQLite database snapshot with its content ETag.</summary>
/// <param name="ETag">Quoted SHA-256 ETag of the uncompressed SQLite bytes.</param>
/// <param name="GzipBytes">Gzip-compressed SQLite file payload.</param>
/// <param name="RawBytes">Uncompressed SQLite byte length.</param>
public sealed record DatabaseSnapshot(string ETag, ReadOnlyMemory<byte> GzipBytes, long RawBytes);
