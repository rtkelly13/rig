using Rig.Core.Bots;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Bots;

/// <summary>Tests for <see cref="FactoryLeaseStore"/> conditional acquisition, caps, heartbeats, and TTL expiry.</summary>
public sealed class FactoryLeaseStoreTests : IDisposable
{
    private readonly TempDir _temp = new();

    private string DbPath => Path.Join(_temp.Path, "rig.db");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void TryAcquire_enforces_target_exclusivity_and_bot_repo_global_caps()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var store = new FactoryLeaseStore(DbPath, clock);

        var first = store.TryAcquire("shepherd", "rtkelly-labs/Diffra", "rtkelly-labs/Diffra@pr/1", "item-1", TimeSpan.FromMinutes(10), maxPerBot: 2, maxPerRepo: 2, maxGlobal: 3);
        Assert.True(first.Acquired);
        Assert.NotNull(first.Lease);

        // Same target refused.
        var dupTarget = store.TryAcquire("shepherd", "rtkelly-labs/Diffra", "rtkelly-labs/Diffra@pr/1", "item-2", TimeSpan.FromMinutes(10), maxPerBot: 2, maxPerRepo: 2, maxGlobal: 3);
        Assert.False(dupTarget.Acquired);
        Assert.Equal("target_leased", dupTarget.DenialReason);

        // Per-bot cap refused when maxPerBot=1.
        var botCap = store.TryAcquire("shepherd", "rtkelly-labs/rig", "rtkelly-labs/rig@pr/2", "item-3", TimeSpan.FromMinutes(10), maxPerBot: 1, maxPerRepo: 2, maxGlobal: 3);
        Assert.False(botCap.Acquired);
        Assert.Equal("bot_cap_exceeded", botCap.DenialReason);

        // Per-repo cap refused when maxPerRepo=1.
        var repoCap = store.TryAcquire("scout", "rtkelly-labs/Diffra", "rtkelly-labs/Diffra@pr/3", "item-4", TimeSpan.FromMinutes(10), maxPerBot: 2, maxPerRepo: 1, maxGlobal: 3);
        Assert.False(repoCap.Acquired);
        Assert.Equal("repo_cap_exceeded", repoCap.DenialReason);

        // Second lease succeeds for another bot/repo, hitting global cap of 2.
        var second = store.TryAcquire("scout", "rtkelly-labs/rig", "rtkelly-labs/rig@pr/4", "item-5", TimeSpan.FromMinutes(10), maxPerBot: 2, maxPerRepo: 2, maxGlobal: 2);
        Assert.True(second.Acquired);

        var globalCap = store.TryAcquire("brief", "rtkelly-labs/other", "rtkelly-labs/other@pr/5", "item-6", TimeSpan.FromMinutes(10), maxPerBot: 2, maxPerRepo: 2, maxGlobal: 2);
        Assert.False(globalCap.Acquired);
        Assert.Equal("global_cap_exceeded", globalCap.DenialReason);

        Assert.Equal(2, store.ListActive().Count);
    }

    [Fact]
    public void RenewHeartbeat_extends_expiry_and_fails_cleanly_after_release_or_expiry()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var store = new FactoryLeaseStore(DbPath, clock);

        var acquired = store.TryAcquire("shepherd", "rtkelly-labs/Diffra", "rtkelly-labs/Diffra@pr/10", "item-10", TimeSpan.FromMinutes(5));
        Assert.True(acquired.Acquired);
        var lease = acquired.Lease!;

        clock.Advance(TimeSpan.FromMinutes(3));
        var renewed = store.RenewHeartbeat(lease.LeaseId, TimeSpan.FromMinutes(5));
        Assert.NotNull(renewed);
        Assert.Equal(clock.GetUtcNow().AddMinutes(5), renewed.ExpiresAt);

        // Advance past renewed TTL -> auto-expired, renewal fails cleanly.
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Null(store.RenewHeartbeat(lease.LeaseId, TimeSpan.FromMinutes(5)));
        Assert.Empty(store.ListActive());

        // New worker can now acquire the same target cleanly.
        var reacquired = store.TryAcquire("shepherd", "rtkelly-labs/Diffra", "rtkelly-labs/Diffra@pr/10", "item-11", TimeSpan.FromMinutes(5));
        Assert.True(reacquired.Acquired);
        Assert.NotNull(store.FindActiveForWorkItem("item-11"));

        Assert.True(store.Release(reacquired.Lease!.LeaseId));
        Assert.False(store.Release(reacquired.Lease.LeaseId));
        Assert.Null(store.RenewHeartbeat(reacquired.Lease.LeaseId, TimeSpan.FromMinutes(5)));
        Assert.Null(store.FindActiveForWorkItem("item-11"));
    }

    [Fact]
    public void ReleaseExpired_releases_only_stale_leases()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var store = new FactoryLeaseStore(DbPath, clock);

        var shortLease = store.TryAcquire("shepherd", "rtkelly-labs/Diffra", "rtkelly-labs/Diffra@pr/1", "w1", TimeSpan.FromMinutes(2), maxPerBot: 2, maxPerRepo: 2, maxGlobal: 4);
        var longLease = store.TryAcquire("scout", "rtkelly-labs/rig", "rtkelly-labs/rig@pr/2", "w2", TimeSpan.FromMinutes(20), maxPerBot: 2, maxPerRepo: 2, maxGlobal: 4);
        Assert.True(shortLease.Acquired && longLease.Acquired);

        clock.Advance(TimeSpan.FromMinutes(5));
        var releasedCount = store.ReleaseExpired();

        Assert.Equal(1, releasedCount);
        var active = store.ListActive();
        Assert.Single(active);
        Assert.Equal(longLease.Lease!.LeaseId, active[0].LeaseId);
    }
}
