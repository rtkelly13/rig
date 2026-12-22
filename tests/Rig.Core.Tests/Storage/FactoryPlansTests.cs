using Rig.Core.Storage;
using Rig.Core.Tests;

namespace Rig.Core.Tests.Storage;

/// <summary><see cref="FactoryPlans"/> against a temp rig.db. A new gather replaces the previous one.</summary>
public sealed class FactoryPlansTests : IDisposable
{
    private readonly TempDir _dir = new();

    private string Db => Path.Join(_dir.Path, "rig.db");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Replace_stores_gather_order_and_a_later_gather_drops_what_was_applied()
    {
        var first = Row("aaa", "idea", 0);
        var second = Row("bbb", "action", 1);
        new FactoryPlans(Db).Replace([first, second]);

        var plans = new FactoryPlans(Db);
        Assert.Equal(["aaa", "bbb"], plans.Read().Select(row => row.WorkId));
        Assert.Equal([0, 1], plans.Read().Select(row => row.Position));
        Assert.All(plans.Read(), row => Assert.False(row.Applied));
        Assert.Null(plans.Read()[0].Pull);

        plans.MarkApplied(["bbb", "missing"]);
        Assert.Equal([false, true], plans.Read().Select(row => row.Applied));

        plans.Replace([Row("ccc", "action", 0)]);
        var left = Assert.Single(plans.Read());
        Assert.Equal("ccc", left.WorkId);
        Assert.False(left.Applied);
    }

    [Fact]
    public void Marking_nothing_applied_does_not_create_the_database()
    {
        new FactoryPlans(Db).MarkApplied([]);

        Assert.False(File.Exists(Db));
    }

    private static FactoryPlanRow Row(string workId, string kind, int position) =>
        new(workId, kind, "shepherd", "rtkelly13/rig", "head-1", null, null, null, "recorded", false, position);
}
