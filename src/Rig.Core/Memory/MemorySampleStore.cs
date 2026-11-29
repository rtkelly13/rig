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
/// <param name="Cpu">The machine's CPU that day; null when no sample that day had a rate.</param>
/// <param name="CpuFamilies">The busiest families by average CPU over the samples with a rate.</param>
public sealed record MemoryDay(
    DateOnly Date,
    IReadOnlyList<string> OsVersions,
    int Samples,
    double PressuredShare,
    long AverageCompressedBytes,
    long AverageSwapUsedBytes,
    long PeakSwapUsedBytes,
    long AverageMeasuredBytes,
    IReadOnlyList<FamilyAverage> Families,
    CpuDay? Cpu,
    IReadOnlyList<FamilyCpu> CpuFamilies);

/// <summary>A day's CPU, from the samples that had a rate; each figure a share of every core, 0 to 1.</summary>
/// <param name="AverageBusy">The average share busy.</param>
/// <param name="AverageSystem">The average share in the kernel.</param>
/// <param name="PeakBusy">The busiest sample's share.</param>
public sealed record CpuDay(double AverageBusy, double AverageSystem, double PeakBusy);

/// <summary>A family's average footprint over a day.</summary>
/// <param name="Family">The family.</param>
/// <param name="AverageBytes">Its footprint averaged over every sample that day.</param>
public sealed record FamilyAverage(string Family, long AverageBytes);

/// <summary>A family's average CPU over a day.</summary>
/// <param name="Family">The family.</param>
/// <param name="AverageCores">Its CPU in cores, averaged over the samples that day with a rate.</param>
public sealed record FamilyCpu(string Family, double AverageCores);

/// <summary>
/// Memory and CPU samples in the <c>memory_samples</c> and <c>memory_families</c> tables of <c>rig.db</c> (migrations
/// <c>005_memory_samples</c> and <c>006_cpu_samples</c>), and in <c>cpu_baseline</c> each process's CPU time at the latest sample,
/// which the next one diffs against. Each call opens the database through <see cref="RigDatabase.Open"/> and closes it again.
/// </summary>
/// <param name="dbPath">The database file.</param>
/// <param name="clock">Stamps samples and decides what is old; the system clock when null.</param>
public sealed class MemorySampleStore(string dbPath, TimeProvider? clock = null)
{
    private const string Stamp = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>
    /// Stores <paramref name="report"/> with its <paramref name="families"/> largest families and as many busiest ones, keeps
    /// <paramref name="snapshot"/>'s counters as the baseline the next sample diffs against, then prunes samples older than
    /// <paramref name="retentionDays"/>.
    /// </summary>
    /// <returns>How many old samples were pruned.</returns>
    public int Record(MemorySnapshot snapshot, MemoryReport report, int families, int retentionDays)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(report);
        var now = _clock.GetUtcNow();
        using var connection = RigDatabase.Open(dbPath, _clock);
        using var transaction = connection.BeginTransaction();
        var id = InsertSample(transaction, now, snapshot.Counters, report);
        InsertFamilies(transaction, id, Recorded(report.Families, families));
        ReplaceBaseline(transaction, CpuRates.Baseline(snapshot, now));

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

    /// <summary>What the latest sample left to diff against; null when there is none, or it was stored without counters.</summary>
    public CpuBaseline? Baseline()
    {
        using var connection = RigDatabase.Open(dbPath, _clock);
        using var snapshot = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText =
            "SELECT at, awake_ns, cpu_user_ticks, cpu_system_ticks, cpu_idle_ticks, cpu_nice_ticks, swap_ins, swap_outs, compressions, "
            + "decompressions FROM memory_samples ORDER BY id DESC LIMIT 1";
        DateTimeOffset at;
        MachineCounters counters;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read() || reader.IsDBNull(1))
            {
                return null;
            }

            at = DateTimeOffset.ParseExact(reader.GetString(0), Stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            counters = new MachineCounters(
                reader.GetInt64(1),
                reader.IsDBNull(2) ? null : new CpuTicks(reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5)),
                reader.IsDBNull(6) ? null : new PagingCounters(reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8), reader.GetInt64(9)));
        }

        command.CommandText = "SELECT pid, started_ns, cpu_ns FROM cpu_baseline";
        using var rows = command.ExecuteReader();
        var processes = new Dictionary<ProcessKey, long>();
        while (rows.Read())
        {
            processes[new ProcessKey(rows.GetInt32(0), rows.GetInt64(1))] = rows.GetInt64(2);
        }

        return new CpuBaseline(at, counters, processes);
    }

    /// <summary>
    /// The machine counters of the latest <paramref name="count"/> samples, oldest first; null for a sample stored without
    /// them. Swap rates over recent intervals come from these.
    /// </summary>
    public IReadOnlyList<MachineCounters?> RecentCounters(int count)
    {
        using var connection = RigDatabase.Open(dbPath, _clock);
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT awake_ns, swap_ins, swap_outs, compressions, decompressions FROM memory_samples ORDER BY id DESC LIMIT $count";
        command.Parameters.AddWithValue("$count", count);
        using var reader = command.ExecuteReader();
        var counters = new List<MachineCounters?>();
        while (reader.Read())
        {
            counters.Add(reader.IsDBNull(0)
                ? null
                : new MachineCounters(
                    reader.GetInt64(0),
                    null,
                    reader.IsDBNull(1) ? null : new PagingCounters(reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4))));
        }

        counters.Reverse();
        return counters;
    }

    /// <summary>The last <paramref name="days"/> local days that hold samples, oldest first, each with its <paramref name="top"/> largest and busiest families.</summary>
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

    /// <summary>The families a sample keeps: the <paramref name="count"/> largest by footprint, then as many busiest by CPU not already among them.</summary>
    public static IReadOnlyList<FamilyUsage> Recorded(IReadOnlyList<FamilyUsage> families, int count) =>
        [.. families.Take(count)
            .Concat(families.Where(family => family.CpuCores > 0).OrderByDescending(family => family.CpuCores).Take(count))
            .DistinctBy(family => family.Name)];

    private static long InsertSample(SqliteTransaction transaction, DateTimeOffset now, MachineCounters? counters, MemoryReport report)
    {
        using var insert = transaction.Connection!.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText =
            "INSERT INTO memory_samples (at, os_version, total_bytes, free_bytes, compressed_bytes, swap_used_bytes, swap_total_bytes, "
            + "pressure, processes, unreadable, measured_bytes, awake_ns, cpu_user_ticks, cpu_system_ticks, cpu_idle_ticks, cpu_nice_ticks, "
            + "swap_ins, swap_outs, compressions, decompressions, interval_ns, cpu_user, cpu_system) VALUES ($at, $os, $total, $free, "
            + "$compressed, $swap, $swapTotal, $pressure, $processes, $unreadable, $measured, $awake, $user, $system, $idle, $nice, "
            + "$swapIns, $swapOuts, $compressions, $decompressions, $interval, $cpuUser, $cpuSystem); SELECT last_insert_rowid();";
        var system = report.System;
        var ticks = counters?.Ticks;
        var paging = counters?.Paging;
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
        insert.Parameters.AddWithValue("$awake", Nullable(counters?.AwakeNanoseconds));
        insert.Parameters.AddWithValue("$user", Nullable(ticks?.User));
        insert.Parameters.AddWithValue("$system", Nullable(ticks?.System));
        insert.Parameters.AddWithValue("$idle", Nullable(ticks?.Idle));
        insert.Parameters.AddWithValue("$nice", Nullable(ticks?.Nice));
        insert.Parameters.AddWithValue("$swapIns", Nullable(paging?.SwapIns));
        insert.Parameters.AddWithValue("$swapOuts", Nullable(paging?.SwapOuts));
        insert.Parameters.AddWithValue("$compressions", Nullable(paging?.Compressions));
        insert.Parameters.AddWithValue("$decompressions", Nullable(paging?.Decompressions));
        insert.Parameters.AddWithValue("$interval", Nullable(report.Cpu?.IntervalNanoseconds));
        insert.Parameters.AddWithValue("$cpuUser", Nullable(report.Cpu?.User));
        insert.Parameters.AddWithValue("$cpuSystem", Nullable(report.Cpu?.System));
        return (long)insert.ExecuteScalar()!;
    }

    private static void InsertFamilies(SqliteTransaction transaction, long id, IReadOnlyList<FamilyUsage> families)
    {
        using var row = transaction.Connection!.CreateCommand();
        row.Transaction = transaction;
        row.CommandText =
            "INSERT INTO memory_families (sample_id, family, instances, processes, footprint_bytes, cpu_cores) "
            + "VALUES ($id, $family, $instances, $processes, $bytes, $cores)";
        var family = row.Parameters.Add("$family", SqliteType.Text);
        var instances = row.Parameters.Add("$instances", SqliteType.Integer);
        var processes = row.Parameters.Add("$processes", SqliteType.Integer);
        var bytes = row.Parameters.Add("$bytes", SqliteType.Integer);
        var cores = row.Parameters.Add("$cores", SqliteType.Real);
        row.Parameters.AddWithValue("$id", id);
        foreach (var usage in families)
        {
            family.Value = usage.Name;
            instances.Value = usage.Instances.Count;
            processes.Value = usage.Processes;
            bytes.Value = usage.FootprintBytes;
            cores.Value = Nullable(usage.CpuCores);
            row.ExecuteNonQuery();
        }
    }

    // Only the latest sample's processes are kept: the next sample diffs against them and nothing older is needed.
    private static void ReplaceBaseline(SqliteTransaction transaction, CpuBaseline? baseline)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM cpu_baseline";
        command.ExecuteNonQuery();
        if (baseline is null)
        {
            return;
        }

        command.CommandText = "INSERT INTO cpu_baseline (pid, started_ns, cpu_ns) VALUES ($pid, $started, $cpu)";
        var pid = command.Parameters.Add("$pid", SqliteType.Integer);
        var started = command.Parameters.Add("$started", SqliteType.Integer);
        var cpu = command.Parameters.Add("$cpu", SqliteType.Integer);
        foreach (var (key, nanoseconds) in baseline.Processes)
        {
            pid.Value = key.Pid;
            started.Value = key.StartedNanoseconds;
            cpu.Value = nanoseconds;
            command.ExecuteNonQuery();
        }
    }

    private static object Nullable<T>(T? value)
        where T : struct => value is { } present ? present : DBNull.Value;

    private static MemoryDay Day(DateOnly date, IReadOnlyList<Sample> samples, ILookup<long, FamilyRow> families, int top)
    {
        var rated = samples.Where(sample => sample.CpuUser is not null).ToList();
        return new(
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
                .Take(top)],
            rated.Count == 0
                ? null
                : new CpuDay(
                    rated.Average(sample => sample.CpuUser!.Value + sample.CpuSystem!.Value),
                    rated.Average(sample => sample.CpuSystem!.Value),
                    rated.Max(sample => sample.CpuUser!.Value + sample.CpuSystem!.Value)),
            rated.Count == 0
                ? []
                : [.. rated
                    .SelectMany(sample => families[sample.Id])
                    .Where(row => row.Cores is not null)
                    .GroupBy(row => row.Family)
                    .Select(group => new FamilyCpu(group.Key, group.Sum(row => row.Cores!.Value) / rated.Count))
                    .OrderByDescending(family => family.AverageCores)
                    .ThenBy(family => family.Family, StringComparer.Ordinal)
                    .Take(top)]);
    }

    private static Dictionary<long, Sample> Samples(SqliteTransaction snapshot, string cutoff, TimeZoneInfo zone)
    {
        using var command = snapshot.Connection!.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText =
            "SELECT id, at, os_version, compressed_bytes, swap_used_bytes, pressure, measured_bytes, cpu_user, cpu_system "
            + "FROM memory_samples WHERE at >= $cutoff ORDER BY at";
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
                reader.GetInt64(6),
                reader.IsDBNull(7) ? null : reader.GetDouble(7),
                reader.IsDBNull(8) ? null : reader.GetDouble(8));
        }

        return samples;
    }

    private static ILookup<long, FamilyRow> Families(SqliteTransaction snapshot, IReadOnlyList<long> ids)
    {
        if (ids.Count == 0)
        {
            return Array.Empty<FamilyRow>().ToLookup(row => row.Id);
        }

        using var command = snapshot.Connection!.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = "SELECT sample_id, family, footprint_bytes, cpu_cores FROM memory_families WHERE sample_id >= $low";
        command.Parameters.AddWithValue("$low", ids.Min());
        using var reader = command.ExecuteReader();
        var rows = new List<FamilyRow>();
        while (reader.Read())
        {
            rows.Add(new FamilyRow(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetDouble(3)));
        }

        return rows.ToLookup(row => row.Id);
    }

    private sealed record FamilyRow(long Id, string Family, long Bytes, double? Cores);

    private sealed record Sample(
        long Id,
        DateOnly Date,
        string OsVersion,
        long CompressedBytes,
        long SwapUsedBytes,
        PressureLevel Pressure,
        long MeasuredBytes,
        double? CpuUser,
        double? CpuSystem);
}
