using System.Text.Json;
using Rig.Core.Bots;
using Rig.Core.Processes;
using Rig.Core.Tests.Fakes;
using Rig.Core.Text;

namespace Rig.Core.Tests.Bots;

public sealed class MemoryStoreTests
{
    [Fact]
    public void ReadyItems_respects_cross_repo_blocks_and_blocked_by_edges_and_unblocks_when_closed()
    {
        var t0 = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
        var blocker = new MemoryItem("mem-0001", "rtkelly-labs/Diffra", "Add per-module LOC budget rule", "P1", MemoryStatus.Open, ["diffra"], [new MemoryEdge("blocks", "mem-0002")], CreatedAt: t0);
        var downstream = new MemoryItem("mem-0002", "rtkelly-labs/rig", "Wire Diffra LOC check in CI", "P0", MemoryStatus.Open, ["ci"], [], CreatedAt: t0.AddMinutes(1));
        var reverseBlocked = new MemoryItem("mem-0003", "Resultful/Resultful", "Adopt shared workflow", "P1", MemoryStatus.Open, [], [new MemoryEdge("blocked-by", "mem-0001")], CreatedAt: t0.AddMinutes(2));

        var initialReady = MemoryGraph.ReadyItems([blocker, downstream, reverseBlocked]);
        Assert.Single(initialReady);
        Assert.Equal("mem-0001", initialReady[0].Id);

        var afterClose = MemoryGraph.ReadyItems([blocker with { Status = MemoryStatus.Closed }, downstream, reverseBlocked]);
        Assert.Equal(2, afterClose.Count);
        Assert.Equal("mem-0002", afterClose[0].Id);
        Assert.Equal("mem-0003", afterClose[1].Id);
    }

    [Fact]
    public void Factory_doctor_rejects_multiple_enabled_memory_stores_in_same_trust_zone()
    {
        var bad = new FactoryManifest(
            1,
            "dev-linux",
            QuorumPolicy.Default,
            [
                new FactoryModuleSpec("mem-a", FactoryModuleRole.MemoryStore, TrustZone.PublicSdlc, ["br"]),
                new FactoryModuleSpec("mem-b", FactoryModuleRole.MemoryStore, TrustZone.PublicSdlc, ["bd"]),
            ]);

        var findings = FactoryDoctor.Inspect(bad);
        Assert.Contains(findings, static f => f.Rule == "memory-store-single-per-zone");
    }

    [Fact]
    public async Task ProcessMemoryStore_round_trips_query_upsert_claim_and_close_over_stdin_stdout()
    {
        var ct = TestContext.Current.CancellationToken;
        var proc = new FakeProc();
        var item = new MemoryItem("mem-deadbeef", "rtkelly-labs/Diffra", "Check LOC", "P1", MemoryStatus.Open, [], []);
        var manifest = new FactoryManifest(
            1,
            "dev-linux",
            QuorumPolicy.Default,
            [new FactoryModuleSpec("estate-memory", FactoryModuleRole.MemoryStore, TrustZone.PublicSdlc, ["mem-adapter"])]);
        var store = new ProcessSoftwareFactory(proc).CreateMemoryStore(manifest, TrustZone.PublicSdlc);
        Assert.NotNull(store);

        proc.Answer(new Ran(0, JsonSerializer.Serialize(item, JsonOutputOptions.SnakeCaseCompact), string.Empty), "mem-adapter");
        var created = await store.UpsertAsync(new MemoryWriteRequest("rtkelly-labs/Diffra", "Check LOC", "P1"), ct);
        Assert.Equal("mem-deadbeef", created.Id);

        proc.Answer(new Ran(0, JsonSerializer.Serialize(new[] { item }, JsonOutputOptions.SnakeCaseCompact), string.Empty), "mem-adapter");
        var ready = await store.QueryAsync(new MemoryQuery("rtkelly-labs/Diffra", ReadyOnly: true, Limit: 5), ct);
        Assert.Single(ready);

        proc.Answer(new Ran(0, """{"ok":true}""", string.Empty), "mem-adapter");
        Assert.True(await store.ClaimAsync("mem-deadbeef", "worker-1", ct));
        Assert.True(await store.CloseAsync("mem-deadbeef", "done", ct));

        var seenOps = proc.Requests
            .Select(static r =>
            {
                using var doc = JsonDocument.Parse(r.StdinText!);
                return doc.RootElement.GetProperty("op").GetString()!;
            })
            .ToArray();
        Assert.Equal(["upsert", "query", "claim", "close"], seenOps);
    }
}
