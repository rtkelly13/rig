using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Rig.Core.Storage;
using Rig.Core.Text;

namespace Rig.Core.Bots;

/// <summary>Tricorder-style human verdict recorded against a surfaced cluster.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FeedbackVerdict>))]
public enum FeedbackVerdict
{
    /// <summary>Useful finding; accepted or acted upon.</summary>
    Accept,

    /// <summary>Not useful / false positive (counts toward the 10% Tricorder noise threshold).</summary>
    Reject,

    /// <summary>Deferred temporarily without penalising collector precision.</summary>
    Snooze,
}

/// <summary>One item in the capped Daily Top-N escalation brief.</summary>
public sealed record BriefItem(
    string ClusterId,
    string Repo,
    string Ref,
    ClusterOutcome Outcome,
    string Severity,
    int Weight,
    IReadOnlyList<string> Families,
    string Summary,
    IReadOnlyList<string> SettlingExperiments,
    string RecordedAt);

/// <summary>Per-collector Tricorder precision telemetry (alerts when rejection rate exceeds 10%).</summary>
public sealed record CollectorHealth(
    string Collector,
    int Accepted,
    int Rejected,
    double RejectionRate,
    bool OverNoiseThreshold);

/// <summary>Daily Top-N escalation brief paired with collector Tricorder health.</summary>
public sealed record DailyBriefView(
    string Mode,
    int MaxItems,
    int TotalOpen,
    IReadOnlyList<BriefItem> Items,
    IReadOnlyList<CollectorHealth> CollectorHealth);

/// <summary>
/// Persists quorum review clusters and Tricorder Accept/Reject/Snooze feedback in <c>rig.db</c> (migration 6),
/// and renders the capped Daily Top-N brief in both online and read-only offline replica modes.
/// </summary>
public sealed class BriefStore(string dbPath, bool readOnly = false)
{
    /// <summary>Google Tricorder operational threshold: collectors past 10% "Not Useful" lose trust.</summary>
    public const double TricorderNoiseThreshold = 0.10;

    /// <summary>Records all published and split-dissent clusters from <paramref name="result"/>.</summary>
    public int RecordReview(QuorumReviewResult result, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(clock);
        EnsureWritable();

        var items = result.Published.Concat(result.SplitDissents).ToArray();
        if (items.Length == 0)
        {
            return 0;
        }

        var now = clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        using var connection = RigDatabase.Open(dbPath, clock);
        using var tx = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO bot_clusters(cluster_id, repo, git_ref, outcome, severity, weight, families, summary, payload, recorded_at)
            VALUES ($id, $repo, $ref, $outcome, $severity, $weight, $families, $summary, $payload, $at)
            ON CONFLICT(cluster_id) DO UPDATE SET
                outcome = excluded.outcome,
                severity = excluded.severity,
                weight = excluded.weight,
                families = excluded.families,
                summary = excluded.summary,
                payload = excluded.payload,
                recorded_at = excluded.recorded_at;
            """;

        foreach (var cluster in items)
        {
            var stableId = $"{result.Repo}@{result.Ref}:{cluster.ClusterId}";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$id", stableId);
            cmd.Parameters.AddWithValue("$repo", result.Repo);
            cmd.Parameters.AddWithValue("$ref", result.Ref);
            cmd.Parameters.AddWithValue("$outcome", cluster.Outcome.ToString());
            cmd.Parameters.AddWithValue("$severity", cluster.MaxSeverity);
            cmd.Parameters.AddWithValue("$weight", cluster.WeightedSupport);
            cmd.Parameters.AddWithValue("$families", string.Join(",", cluster.DistinctFamilies));
            cmd.Parameters.AddWithValue("$summary", cluster.Claims.Count > 0 ? cluster.Claims[0].Claim : string.Empty);
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(cluster, JsonOutputOptions.SnakeCaseCompact));
            cmd.Parameters.AddWithValue("$at", now);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
        return items.Length;
    }

    /// <summary>Appends one Tricorder verdict (<c>Accept</c>, <c>Reject</c>, or <c>Snooze</c>) for <paramref name="clusterId"/>.</summary>
    public void RecordFeedback(string clusterId, FeedbackVerdict verdict, string note, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrEmpty(clusterId);
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(clock);
        EnsureWritable();

        using var connection = RigDatabase.Open(dbPath, clock);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO bot_feedback(cluster_id, verdict, note, at) VALUES ($id, $verdict, $note, $at);";
        cmd.Parameters.AddWithValue("$id", clusterId);
        cmd.Parameters.AddWithValue("$verdict", verdict.ToString());
        cmd.Parameters.AddWithValue("$note", note);
        cmd.Parameters.AddWithValue("$at", clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Builds the capped Daily Top-N escalation brief (excluding already-verdicted clusters) and computes
    /// per-collector Tricorder rejection rates.
    /// </summary>
    public DailyBriefView BuildDailyBrief(int maxItems = 5)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxItems);
        var mode = readOnly ? "replica-readonly" : "live";
        if (!File.Exists(dbPath))
        {
            return new DailyBriefView(mode, maxItems, 0, [], []);
        }

        using var connection = OpenForRead();
        if (!HasTables(connection))
        {
            return new DailyBriefView(mode, maxItems, 0, [], []);
        }

        var latestVerdicts = ReadLatestVerdicts(connection);
        var open = new List<BriefItem>();
        var collectorCounts = new Dictionary<string, (int Accepted, int Rejected)>(StringComparer.OrdinalIgnoreCase);

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT cluster_id, repo, git_ref, outcome, severity, weight, families, summary, payload, recorded_at FROM bot_clusters;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                var payload = reader.GetString(8);
                var cluster = DeserializeCluster(payload);
                if (latestVerdicts.TryGetValue(id, out var verdict))
                {
                    if (verdict is FeedbackVerdict.Accept or FeedbackVerdict.Reject && cluster is not null)
                    {
                        foreach (var collector in cluster.Claims.Select(static c => c.Collector).Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            var current = collectorCounts.GetValueOrDefault(collector);
                            collectorCounts[collector] = verdict == FeedbackVerdict.Accept
                                ? (current.Accepted + 1, current.Rejected)
                                : (current.Accepted, current.Rejected + 1);
                        }
                    }

                    continue;
                }

                var outcome = Enum.TryParse<ClusterOutcome>(reader.GetString(3), ignoreCase: true, out var parsedOutcome)
                    ? parsedOutcome
                    : ClusterOutcome.Consensus;
                var families = reader.GetString(6).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                open.Add(new BriefItem(
                    id,
                    reader.GetString(1),
                    reader.GetString(2),
                    outcome,
                    reader.GetString(4),
                    reader.GetInt32(5),
                    families,
                    reader.GetString(7),
                    cluster?.SettlingExperiments ?? [],
                    reader.GetString(9)));
            }
        }

        var ranked = open
            .OrderBy(static i => SeverityRank(i.Severity))
            .ThenByDescending(static i => i.Weight)
            .ThenByDescending(static i => i.RecordedAt, StringComparer.Ordinal)
            .ThenBy(static i => i.ClusterId, StringComparer.Ordinal)
            .ToArray();

        // Preserve all P0s even if they exceed maxItems; otherwise cap at maxItems.
        var p0Count = ranked.Count(static i => string.Equals(i.Severity, "P0", StringComparison.OrdinalIgnoreCase));
        var take = Math.Max(maxItems, p0Count);

        var health = collectorCounts
            .OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(static kv =>
            {
                var total = kv.Value.Accepted + kv.Value.Rejected;
                var rate = total == 0 ? 0.0 : (double)kv.Value.Rejected / total;
                return new CollectorHealth(kv.Key, kv.Value.Accepted, kv.Value.Rejected, rate, rate > TricorderNoiseThreshold);
            })
            .ToArray();

        return new DailyBriefView(mode, maxItems, ranked.Length, [.. ranked.Take(take)], health);
    }

    private void EnsureWritable()
    {
        if (readOnly)
        {
            throw new InvalidOperationException("Offline read-only replica refuses writes; reconnect to record changes.");
        }
    }

    private SqliteConnection OpenForRead()
    {
        if (!readOnly)
        {
            return RigDatabase.Open(dbPath);
        }

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 5,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static bool HasTables(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('bot_clusters', 'bot_feedback');";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 2;
    }

    private static Dictionary<string, FeedbackVerdict> ReadLatestVerdicts(SqliteConnection connection)
    {
        var map = new Dictionary<string, FeedbackVerdict>(StringComparer.Ordinal);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT cluster_id, verdict FROM bot_feedback ORDER BY id ASC;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (Enum.TryParse<FeedbackVerdict>(reader.GetString(1), ignoreCase: true, out var verdict))
            {
                map[reader.GetString(0)] = verdict;
            }
        }

        return map;
    }

    private static QuorumCluster? DeserializeCluster(string payload)
    {
        try
        {
            return JsonSerializer.Deserialize<QuorumCluster>(payload, JsonOutputOptions.SnakeCaseCompact);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int SeverityRank(string severity) => severity.ToUpperInvariant() switch
    {
        "P0" => 0,
        "P1" => 1,
        "P2" => 2,
        "P3" => 3,
        _ => 4,
    };
}
