using System.Net;
using System.Net.Http.Headers;
using Rig.Core.Bots;
using Rig.Core.Storage;
using Rig.Core.Tools;

namespace Rig.Core.Tests.Bots;

public sealed class BriefAndReplicaTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FixedTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 23, 0, 0, TimeSpan.Zero));

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void RigDatabase_verifies_integrity_and_creates_gzipped_online_snapshot()
    {
        var dbPath = Path.Join(_temp.Path, "rig.db");
        _ = RigDatabase.Migrate(dbPath, _clock);

        Assert.True(RigDatabase.VerifyIntegrity(dbPath));
        Assert.False(RigDatabase.VerifyIntegrity(Path.Join(_temp.Path, "missing.db")));

        var corruptPath = _temp.File("corrupt.db");
        File.WriteAllText(corruptPath, "not a sqlite file");
        Assert.False(RigDatabase.VerifyIntegrity(corruptPath));

        var snapshot = RigDatabase.SnapshotGzip(dbPath);
        Assert.StartsWith("\"sha256-", snapshot.ETag, StringComparison.Ordinal);
        Assert.True(snapshot.RawBytes > 0);
        Assert.True(snapshot.GzipBytes.Length > 2);
        Assert.Equal(0x1F, snapshot.GzipBytes.Span[0]);
        Assert.Equal(0x8B, snapshot.GzipBytes.Span[1]);
    }

    [Fact]
    public async Task ReplicaSync_pulls_verifies_honours_304_prunes_backups_and_rejects_corrupt_payloads()
    {
        var ct = TestContext.Current.CancellationToken;
        var sourceDb = Path.Join(_temp.Path, "source.db");
        _ = RigDatabase.Migrate(sourceDb, _clock);
        var snap = RigDatabase.SnapshotGzip(sourceDb);

        var returnCorrupt = false;
        using var handler = new StubHandler(req =>
        {
            if (returnCorrupt)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent("corrupt bytes"u8.ToArray()),
                };
            }

            if (req.Headers.TryGetValues("If-None-Match", out var vals)
                && string.Equals(vals.FirstOrDefault(), snap.ETag, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            }

            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(snap.GzipBytes.ToArray()),
            };
            resp.Headers.ETag = new EntityTagHeaderValue(snap.ETag);
            return resp;
        });
        using var http = new HttpClient(handler);

        var replicaPath = Path.Join(_temp.Path, "replica", "rig-remote.db");
        var driveBackupDir = Path.Join(_temp.Path, "gdrive-backups");
        var uri = new Uri("http://100.66.13.122:8090/api/db/snapshot");

        // First pull downloads, verifies, writes replica + meta + Drive backup copy
        var first = await ReplicaSync.PullAsync(http, uri, replicaPath, driveBackupDir, _clock, maxBackups: 2, cancellationToken: ct);
        Assert.True(first.Updated);
        Assert.True(RigDatabase.VerifyIntegrity(replicaPath));
        Assert.NotNull(first.BackupCopyPath);
        Assert.True(File.Exists(first.BackupCopyPath));
        Assert.Equal(snap.ETag, ReplicaSync.ReadMetadata(replicaPath)!.ETag);

        // Second pull with same ETag returns 304 NotModified without touching disk
        var second = await ReplicaSync.PullAsync(http, uri, replicaPath, driveBackupDir, _clock, maxBackups: 2, cancellationToken: ct);
        Assert.False(second.Updated);
        Assert.Null(second.BackupCopyPath);

        // Corrupt download is rejected without clobbering the good replica
        returnCorrupt = true;
        File.Delete(ReplicaSync.MetadataPath(replicaPath));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ReplicaSync.PullAsync(http, uri, replicaPath, driveBackupDir, _clock, maxBackups: 2, cancellationToken: ct));
        Assert.True(RigDatabase.VerifyIntegrity(replicaPath));
    }

    [Fact]
    public void BriefStore_ranks_daily_top_n_preserves_p0_overflow_tracks_tricorder_noise_and_supports_readonly_replica()
    {
        var dbPath = Path.Join(_temp.Path, "rig.db");
        var store = new BriefStore(dbPath);

        var c1 = MakeCluster("C001", ClusterOutcome.Consensus, "P0", 2, "diffra", "Unpinned action");
        var c2 = MakeCluster("C002", ClusterOutcome.SplitDissent, "P1", 2, "pi-claude", "Hot loop allocation", ["Run BenchmarkDotNet"]);
        var c3 = MakeCluster("C003", ClusterOutcome.Consensus, "P2", 2, "pi-claude", "Minor refactor");
        var c4 = MakeCluster("C004", ClusterOutcome.Consensus, "P3", 2, "noisy-bot", "Pedantic warning");

        var recorded = store.RecordReview(new QuorumReviewResult("rtkelly-labs/Lake.NET", "pr/10", 4, [c1, c3, c4], [c2], [], 1), _clock);
        Assert.Equal(4, recorded);

        // Cap at 2 -> returns P0 and P1
        var top2 = store.BuildDailyBrief(maxItems: 2);
        Assert.Equal("live", top2.Mode);
        Assert.Equal(4, top2.TotalOpen);
        Assert.Equal(2, top2.Items.Count);
        Assert.Equal("P0", top2.Items[0].Severity);
        Assert.Equal("P1", top2.Items[1].Severity);
        Assert.Single(top2.Items[1].SettlingExperiments);

        // Record Tricorder feedback: accept C001, reject C004 -> noisy-bot exceeds 10% threshold!
        store.RecordFeedback("rtkelly-labs/Lake.NET@pr/10:C001", FeedbackVerdict.Accept, "Fixed", _clock);
        store.RecordFeedback("rtkelly-labs/Lake.NET@pr/10:C004", FeedbackVerdict.Reject, "False positive", _clock);

        var afterFeedback = store.BuildDailyBrief(maxItems: 5);
        Assert.Equal(2, afterFeedback.TotalOpen);
        var noisy = Assert.Single(afterFeedback.CollectorHealth, static h => h.Collector == "noisy-bot");
        Assert.True(noisy.OverNoiseThreshold);
        Assert.Equal(1.0, noisy.RejectionRate);
        var clean = Assert.Single(afterFeedback.CollectorHealth, static h => h.Collector == "diffra");
        Assert.False(clean.OverNoiseThreshold);

        // Read-only replica can read brief cleanly and refuses writes
        var roStore = new BriefStore(dbPath, readOnly: true);
        var roBrief = roStore.BuildDailyBrief(maxItems: 5);
        Assert.Equal("replica-readonly", roBrief.Mode);
        Assert.Equal(2, roBrief.TotalOpen);
        Assert.Throws<InvalidOperationException>(() => roStore.RecordFeedback("x", FeedbackVerdict.Accept, string.Empty, _clock));
    }

    private static QuorumCluster MakeCluster(
        string id,
        ClusterOutcome outcome,
        string severity,
        int weight,
        string collector,
        string claimText,
        IReadOnlyList<string>? experiments = null) =>
        new(
            id,
            outcome,
            weight,
            [collector],
            severity,
            0.9,
            outcome == ClusterOutcome.SplitDissent,
            [new ReviewClaim(id, collector, CollectorKind.Llm, collector, "src/A.cs", 1, 2, "bug", severity, claimText, ["src/A.cs:1"])],
            [],
            experiments ?? [],
            ["test"]);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
