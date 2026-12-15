using System.Globalization;
using Microsoft.Data.Sqlite;
using Rig.Core.Storage;

namespace Rig.Core.Memory;

/// <summary>One day of samples, summarised.</summary>
/// <param name="Date">The local date.</param>
/// <param name="OsVersions">The operating system versions sampled that day; two means an upgrade happened.</param>
/// <param name="Samples">How many samples.</param>
/// <param name="PressuredShare">The share of samples at warning or critical pressure, 0 to 1.</param>
/// <param name="AverageCompressedBytes">The compressor's average size.</param>
/// <param name="AverageSwapUsedBytes">Average swap in use.</param>
/// <param name="PeakSwapUsedBytes">The most swap in use in any sample.</param>
/// <param name="AverageMeasuredBytes">The measured processes' average footprint together.</param>
/// <param name="Families">The largest families by average footprint (a sample a family is absent from counts as zero).</param>
public sealed record MemoryDay(
    DateOnly Date,
    IReadOnlyList<string> OsVersions,
    int Samples,
    double PressuredShare,
    long AverageCompressedBytes,
    long AverageSwapUsedBytes,
    long PeakSwapUsedBytes,
    long AverageMeasuredBytes,
    IReadOnlyList<FamilyAverage> Families);

/// <summary>A family's average footprint over a day.</summary>
/// <param name="Family">The family.</param>
/// <param name="AverageBytes">Its footprint averaged over every sample that day.</param>
public sealed record FamilyAverage(string Family, long AverageBytes);

/// <summary>
/// Memory samples in the <c>memory_samples</c> and <c>memory_families</c> tables of <c>rig.db</c> (migration
/// <c>005_memory_samples</c>). Each call opens the database through <see cref="RigDatabase.Open"/> and closes it again.
/// </summary>
/// <param name="dbPath">The database file.</param>
/// <param name="clock">Stamps samples and decides what is old; the system clock when null.</param>
public sealed class MemorySampleStore(string dbPath, TimeProvider? clock = null)
{
    private const string Stamp = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Stores <paramref name="report"/> with its <paramref name="families"/> largest families, then prunes samples older than <paramref name="retentionDays"/>.</summary>
    /// <returns>How many old samples were pruned.</returns>
    public int Record(MemoryReport report, int families, int retentionDays)
    {
        ArgumentNullException.ThrowIfNull(report);
        var now = _clock.GetUtcNow();
        using var connection = RigDatabase.Open(dbPath, _clock);
        using var transaction = connection.BeginTransaction();
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText =
                "INSERT INTO memory_samples (at, os_version, total_bytes, free_bytes, compressed_bytes, swap_used_bytes, swap_total_bytes, "
                + "pressure, processes, unreadable, measured_bytes) VALUES ($at, $os, $total, $free, $compressed, $swap, $swapTotal, "
                + "$pressure, $processes, $unreadable, $measured); SELECT last_insert_rowid();";
            var system = report.System;
            insert.Parameters.AddWithValue("$at", now.UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$os", system.OsVersion);
            insert.Parameters.AddWithValue("$total", system.TotalBytes);
            insert.Parameters.AddWithValue("$free", system.FreeBytes);
            insert.Parameters.AddWithValue("$compressed", system.CompressedBytes);
            insert.Parameters.AddWithValue("$swap", system.SwapUsedBytes);
            insert.Parameters.AddWithValue("$swapTotal", system.SwapTotalBytes);
            insert.Parameters.AddWithValue("$pressure", (int)system.Pressure);
            insert.Parameters.AddWithValue("$processes", report.Processes);
            insert.Parameters.AddWithValue("$unreadable", report.Unreadable);
            insert.Parameters.AddWithValue("$measured", report.MeasuredBytes);
            var id = (long)insert.ExecuteScalar()!;
            foreach (var family in report.Families.Take(families))
            {
                using var row = connection.CreateCommand();
                row.Transaction = transaction;
                row.CommandText =
                    "INSERT INTO memory_families (sample_id, family, instances, processes, footprint_bytes) VALUES ($id, $family, $instances, $processes, $bytes)";
                row.Parameters.AddWithValue("$id", id);
                row.Parameters.AddWithValue("$family", family.Name);
                row.Parameters.AddWithValue("$instances", family.Instances.Count);
                row.Parameters.AddWithValue("$processes", family.Processes);
                row.Parameters.AddWithValue("$bytes", family.FootprintBytes);
                row.ExecuteNonQuery();
            }
        }

        int pruned;
        using (var prune = connection.CreateCommand())
        {
            prune.Transaction = transaction;
            prune.CommandText = "DELETE FROM memory_samples WHERE at < $cutoff";
            prune.Parameters.AddWithValue("$cutoff", now.AddDays(-retentionDays).UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture));
            pruned = prune.ExecuteNonQuery();
        }

        transaction.Commit();
        return pruned;
    }

    /// <summary>The last <paramref name="days"/> local days that hold samples, oldest first, each with its <paramref name="top"/> largest families.</summary>
    public IReadOnlyList<MemoryDay> History(int days, int top)
    {
        var zone = _clock.LocalTimeZone;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), zone).DateTime);
        var first = today.AddDays(1 - days);
        var cutoff = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(first.ToDateTime(TimeOnly.MinValue)));
        using var connection = RigDatabase.Open(dbPath, _clock);
        using var snapshot = connection.BeginTransaction(deferred: true); // one read snapshot, so a concurrent prune cannot split it
        var samples = Samples(snapshot, cutoff.UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture), zone);
        var families = Families(snapshot, [.. samples.Keys]);
        return [.. samples.Values
            .GroupBy(sample => sample.Date)
            .OrderBy(day => day.Key)
            .Select(day => Day(day.Key, [.. day], families, top))];
    }

    private static MemoryDay Day(DateOnly date, IReadOnlyList<Sample> samples, ILookup<long, (string Family, long Bytes)> families, int top) =>
        new(
            date,
            [.. samples.Select(sample => sample.OsVersion).Distinct(StringComparer.Ordinal)],
            samples.Count,
            samples.Count(sample => sample.Pressure is PressureLevel.Warning or PressureLevel.Critical) / (double)samples.Count,
            (long)samples.Average(sample => sample.CompressedBytes),
            (long)samples.Average(sample => sample.SwapUsedBytes),
            samples.Max(sample => sample.SwapUsedBytes),
            (long)samples.Average(sample => sample.MeasuredBytes),
            [.. samples
                .SelectMany(sample => families[sample.Id])
                .GroupBy(row => row.Family)
                .Select(group => new FamilyAverage(group.Key, group.Sum(row => row.Bytes) / samples.Count))
                .OrderByDescending(family => family.AverageBytes)
                .ThenBy(family => family.Family, StringComparer.Ordinal)
                .Take(top)]);

    private static Dictionary<long, Sample> Samples(SqliteTransaction snapshot, string cutoff, TimeZoneInfo zone)
    {
        using var command = snapshot.Connection!.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText =
            "SELECT id, at, os_version, compressed_bytes, swap_used_bytes, pressure, measured_bytes FROM memory_samples WHERE at >= $cutoff ORDER BY at";
        command.Parameters.AddWithValue("$cutoff", cutoff);
        using var reader = command.ExecuteReader();
        var samples = new Dictionary<long, Sample>();
        while (reader.Read())
        {
            var at = DateTimeOffset.ParseExact(reader.GetString(1), Stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            samples[reader.GetInt64(0)] = new Sample(
                reader.GetInt64(0),
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime),
                reader.GetString(2),
                reader.GetInt64(3),
                reader.GetInt64(4),
                (PressureLevel)reader.GetInt32(5),
                reader.GetInt64(6));
        }

        return samples;
    }

    private static ILookup<long, (string Family, long Bytes)> Families(SqliteTransaction snapshot, IReadOnlyList<long> ids)
    {
        if (ids.Count == 0)
        {
            return Array.Empty<(long, string, long)>().ToLookup(row => row.Item1, row => (row.Item2, row.Item3));
        }

        using var command = snapshot.Connection!.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = "SELECT sample_id, family, footprint_bytes FROM memory_families WHERE sample_id >= $low";
        command.Parameters.AddWithValue("$low", ids.Min());
        using var reader = command.ExecuteReader();
        var rows = new List<(long Id, string Family, long Bytes)>();
        while (reader.Read())
        {
            rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2)));
        }

        return rows.ToLookup(row => row.Id, row => (row.Family, row.Bytes));
    }

    private sealed record Sample(long Id, DateOnly Date, string OsVersion, long CompressedBytes, long SwapUsedBytes, PressureLevel Pressure, long MeasuredBytes);
}
