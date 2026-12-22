using Rig.Cli.Factory;
using Rig.Core.Factory;
using Rig.Core.Flags;
using Rig.Core.Storage;
using Rig.Core.Tests;

namespace Rig.Cli.Tests.Factory;

/// <summary><c>rig factory plan</c>, <c>apply</c> and <c>daily</c>. Dry-run prints the clip and leaves it pending.</summary>
public sealed class FactoryDailyTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();
    private readonly TimeProvider _clock = new FixedClock(new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero));

    private string Db => Path.Join(_dir.Path, "rig.db");

    private string Observations => Path.Join(_dir.Path, "factory-observations.json");

    public void Dispose()
    {
        _out.Dispose();
        _error.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void A_missing_file_stores_an_empty_plan()
    {
        Assert.Equal(Observations, FactoryDaily.ObservationsPath(Db));
        Assert.Equal(0, FactoryDaily.Plan(Db, Observations, _out, _error));

        Assert.Equal("planned ideas=0 actions=0\n", _out.ToString());
        Assert.Empty(new FactoryPlans(Db).Read());
        Assert.Equal(string.Empty, _error.ToString());
    }

    [Fact]
    public void Dry_run_prints_one_action_and_leaves_the_plan_pending()
    {
        Write(Sample());
        Assert.Equal(0, FactoryDaily.Plan(Db, Observations, _out, _error));
        var idea = IdeaId();
        var recorded = RecordedId();
        var start = StartId();
        Assert.Equal($"idea {idea}\naction {recorded} recorded\naction {start} start\nplanned ideas=1 actions=2\n", _out.ToString());

        _out.GetStringBuilder().Clear();
        Assert.Equal(0, FactoryDaily.Apply(Db, 1, _out, _error, _clock));
        Assert.Equal($"clip actions=1 remainder=1\ndry-run\ndry-run {recorded} recorded\n", _out.ToString());
        Assert.All(new FactoryPlans(Db).Read(), row => Assert.False(row.Applied));
        Assert.Empty(new FactoryLedger(Db).Read("work/" + start));

        _out.GetStringBuilder().Clear();
        Assert.Equal(0, FactoryDaily.Apply(Db, 1, _out, _error, _clock));
        Assert.Contains($"dry-run {recorded} recorded", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_live_batch_applies_one_action_and_the_next_batch_takes_the_one_after_it()
    {
        Write(Sample());
        Assert.Equal(0, FactoryDaily.Plan(Db, Observations, _out, _error));
        new FlagStore(Db).Set(FeatureFlags.FactoryDryRun, false);

        _out.GetStringBuilder().Clear();
        Assert.Equal(0, FactoryDaily.Apply(Db, 1, _out, _error, _clock));
        Assert.Contains("observed", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains($"applied {RecordedId()}", _out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("dry-run", _out.ToString(), StringComparison.Ordinal);
        Assert.True(new FactoryPlans(Db).Read().Single(row => row.WorkId == RecordedId()).Applied);

        _out.GetStringBuilder().Clear();
        Assert.Equal(0, FactoryDaily.Apply(Db, 1, _out, _error, _clock));
        Assert.Contains("waiting ProduceChange ", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains($"applied {StartId()}", _out.ToString(), StringComparison.Ordinal);
        Assert.NotEmpty(new FactoryLedger(Db).Read("work/" + StartId()));
    }

    [Fact]
    public void A_refused_file_leaves_the_stored_plan_in_place()
    {
        Write(Sample());
        Assert.Equal(0, FactoryDaily.Plan(Db, Observations, _out, _error));
        File.WriteAllText(Observations, "{");

        _out.GetStringBuilder().Clear();
        Assert.Equal(1, FactoryDaily.Plan(Db, Observations, _out, _error));
        Assert.Equal("observations could not be read\n", _error.ToString());
        Assert.Equal(3, new FactoryPlans(Db).Read().Count);

        _error.GetStringBuilder().Clear();
        File.WriteAllText(Observations, """[{"bot":"shepherd","target":"rtkelly13/rig","watermark":"head","gate":"CheckFailed"}]""");
        Assert.Equal(1, FactoryDaily.Plan(Db, Observations, _out, _error));
        Assert.Equal("pull is required when a gate is set\n", _error.ToString());
        Assert.Equal(3, new FactoryPlans(Db).Read().Count);

        _error.GetStringBuilder().Clear();
        File.WriteAllText(Observations, "null");
        Assert.Equal(1, FactoryDaily.Plan(Db, Observations, _out, _error));
        Assert.Equal("observations could not be read\n", _error.ToString());
    }

    [Fact]
    public void A_damaged_plan_row_and_a_negative_clip_are_refused()
    {
        new FactoryPlans(Db).Replace([new FactoryPlanRow("abc", "nope", "shepherd", "rtkelly13/rig", "head", null, null, null, "start", false, 0)]);

        Assert.Equal(1, FactoryDaily.Apply(Db, 1, _out, _error, _clock));
        Assert.Equal("A stored plan row could not be read.\n", _error.ToString());

        _error.GetStringBuilder().Clear();
        new FactoryPlans(Db).Replace([new FactoryPlanRow("abc", "action", "shepherd", "rtkelly13/rig", "head", null, null, null, "nope", false, 0)]);
        Assert.Equal(1, FactoryDaily.Apply(Db, 1, _out, _error, _clock));
        Assert.Equal("A stored plan row could not be read.\n", _error.ToString());

        _error.GetStringBuilder().Clear();
        Assert.Equal(1, FactoryDaily.Apply(Db, -1, _out, _error, _clock));
        Assert.Equal("clip is zero or more\n", _error.ToString());
    }

    [Fact]
    public void Daily_skips_until_the_machine_is_the_factory()
    {
        var home = Path.Join(_dir.Path, "home");
        var config = Path.Join(_dir.Path, "missing.json");
        Assert.Equal(0, FactoryDaily.Daily(Db, home, config, Observations, 1, _out, _error, _clock));
        Assert.Equal("skipped role=unset\n", _out.ToString());
        Assert.False(File.Exists(Db));

        LocalMachine.SetRole(Db, MachineRole.Personal, _clock);
        _out.GetStringBuilder().Clear();
        Assert.Equal(0, FactoryDaily.Daily(Db, home, config, Observations, 1, _out, _error, _clock));
        Assert.Equal("skipped role=personal\n", _out.ToString());
        Assert.Empty(new FactoryPlans(Db).Read());

        LocalMachine.SetRole(Db, MachineRole.Factory, _clock);
        _out.GetStringBuilder().Clear();
        Assert.Equal(0, FactoryDaily.Daily(Db, home, config, Observations, 1, _out, _error, _clock));
        Assert.Equal("planned ideas=0 actions=0\nclip actions=0 remainder=0\ndry-run\n", _out.ToString());
    }

    private void Write(string json) => File.WriteAllText(Observations, json);

    private static string Sample() =>
        """
        [
          {"bot":"shepherd","target":"rtkelly13/rig","watermark":"idea-1","idea":true},
          {"bot":"shepherd","target":"rtkelly13/rig","watermark":"head-1 checks=pass"},
          {"bot":"shepherd","target":"rtkelly13/rig","watermark":"head-2 checks=fail","pull":"1842","gate":"CheckFailed","author":"owner"}
        ]
        """;

    private static string IdeaId() => DailyCheck.WorkId("shepherd", "rtkelly13/rig", null, "idea-1", null, "idea");

    private static string RecordedId() => DailyCheck.WorkId("shepherd", "rtkelly13/rig", null, "head-1 checks=pass", null, "Shepherd");

    private static string StartId() => DailyCheck.WorkId("shepherd", "rtkelly13/rig", "1842", "head-2 checks=fail", "CheckFailed", "Shepherd");

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
