using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Rig.Core.Bots;
using Rig.Core.Storage;
using Rig.Core.Tools;

namespace Rig.Web.Tests;

public sealed class BriefAndSnapshotRoutesTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "rig-web-brief-tests", Guid.NewGuid().ToString("N"));

    public BriefAndSnapshotRoutesTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Snapshot_endpoint_serves_gzip_etag_304_and_brief_endpoints_round_trip_feedback()
    {
        var ct = TestContext.Current.CancellationToken;
        var dbPath = Path.Join(_tempDir, "rig.db");
        var clock = TimeProvider.System;
        var store = new BriefStore(dbPath);
        _ = store.RecordReview(
            new QuorumReviewResult(
                "rtkelly-labs/Diffra",
                "pr/99",
                1,
                [
                    new QuorumCluster(
                        "C001",
                        ClusterOutcome.Consensus,
                        2,
                        ["deterministic"],
                        "P0",
                        0.99,
                        false,
                        [new ReviewClaim("D1", "diffra", CollectorKind.Deterministic, "deterministic", "ci.yml", 1, 1, "security", "P0", "Unpinned action", ["ci.yml:1"])],
                        [],
                        [],
                        ["deterministic"]),
                ],
                [],
                [],
                0),
            clock);

        var settings = new WebHostSettings(
            Host: "127.0.0.1",
            Port: 0,
            IsPreview: false,
            TemplatesDir: _tempDir,
            AssetsRoot: _tempDir,
            DbPath: dbPath,
            RegistryFile: Path.Join(_tempDir, "managed-projects.json"),
            WorkingDirectory: _tempDir,
            EstateRoot: _tempDir,
            DecisionsFeed: Path.Join(_tempDir, "decisions.json"),
            QueuePath: Path.Join(_tempDir, "queue.md"),
            TracesDir: _tempDir);

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(static k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddRoutingCore();
        await using var app = builder.Build();
        app.UseRouting();
        HostRoutes.Map(app, settings, static () => 0);
        BriefRoutes.Map(app, settings, clock);
        await app.StartAsync(ct);

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var http = new HttpClient { BaseAddress = new Uri(address) };

        // 1. Pull snapshot via ReplicaSync end-to-end against live HTTP route
        var replicaPath = Path.Join(_tempDir, "replica", "remote.db");
        var pull1 = await ReplicaSync.PullAsync(http, new Uri(new Uri(address), "/api/db/snapshot"), replicaPath, null, clock, cancellationToken: ct);
        Assert.True(pull1.Updated);
        Assert.True(RigDatabase.VerifyIntegrity(replicaPath));

        var pull2 = await ReplicaSync.PullAsync(http, new Uri(new Uri(address), "/api/db/snapshot"), replicaPath, null, clock, cancellationToken: ct);
        Assert.False(pull2.Updated);

        // 2. GET /api/ops/brief returns the recorded P0 cluster
        var briefJson = await http.GetStringAsync(new Uri("/api/ops/brief?max=5", UriKind.Relative), ct);
        using (var briefDoc = JsonDocument.Parse(briefJson))
        {
            Assert.Equal(1, briefDoc.RootElement.GetProperty("total_open").GetInt32());
        }

        // 3. POST /api/ops/brief/feedback records Accept and clears it from open brief
        using var payload = new ByteArrayContent(Encoding.UTF8.GetBytes("""{"cluster_id":"rtkelly-labs/Diffra@pr/99:C001","verdict":"accept","note":"fixed"}"""));
        payload.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/ops/brief/feedback")
        {
            Content = payload,
        };
        req.Headers.Add("Origin", address);
        using var resp = await http.SendAsync(req, ct);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        var afterJson = await http.GetStringAsync(new Uri("/api/ops/brief", UriKind.Relative), ct);
        using (var afterDoc = JsonDocument.Parse(afterJson))
        {
            Assert.Equal(0, afterDoc.RootElement.GetProperty("total_open").GetInt32());
            Assert.Equal(1, afterDoc.RootElement.GetProperty("collector_health").GetArrayLength());
        }
    }
}
