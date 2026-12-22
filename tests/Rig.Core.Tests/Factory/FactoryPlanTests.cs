using Rig.Core.Factory;

namespace Rig.Core.Tests.Factory;

/// <summary>Gather classifies. The clip bounds the batch. An idea is never an action.</summary>
public sealed class FactoryPlanTests
{
    [Fact]
    public void Gather_keeps_ideas_apart_from_actions_and_omits_an_unchanged_watermark()
    {
        PlanSource[] sources =
        [
            new("shepherd", "rtkelly13/rig", "idea-1", null, null, null, true),
            new("shepherd", "rtkelly13/rig", "idea-1", null, null, null, true),
            new("shepherd", "rtkelly13/rig", "head-1 checks=pass", null, null, null, false),
            new("shepherd", "rtkelly13/rig", "head-2 checks=fail", "1842", "CheckFailed", "owner", false),
            new("shepherd", "other/repo", "same", null, null, null, false),
            new("shepherd", "rtkelly13/rig", "held", null, "CheckFailed", null, true),
        ];

        var plan = FactoryPlan.Gather(sources, (bot, target) => bot == "shepherd" && target == "other/repo" ? "same" : null);

        var idea = DailyCheck.WorkId("shepherd", "rtkelly13/rig", null, "idea-1", null, "idea");
        var recorded = DailyCheck.WorkId("shepherd", "rtkelly13/rig", null, "head-1 checks=pass", null, "Shepherd");
        var start = DailyCheck.WorkId("shepherd", "rtkelly13/rig", "1842", "head-2 checks=fail", "CheckFailed", "Shepherd");
        var held = DailyCheck.WorkId("shepherd", "rtkelly13/rig", null, "held", "CheckFailed", "idea");
        Assert.Equal([idea, held], plan.Ideas.Select(item => item.WorkId));
        Assert.Equal([recorded, start], plan.Actions.Select(item => item.WorkId));
        Assert.Equal(DailyObservation.Recorded, plan.Actions[0].Observation);
        Assert.Equal(DailyObservation.Start, plan.Actions[1].Observation);
        Assert.Equal(PlanKind.Idea, plan.Ideas[1].Kind);
        Assert.DoesNotContain(plan.Items, item => item.Target == "other/repo");
    }

    [Fact]
    public void The_clip_takes_the_first_actions_and_leaves_the_rest()
    {
        var plan = FactoryPlan.Gather(
            [
                new("shepherd", "rtkelly13/rig", "idea-1", null, null, null, true),
                new("shepherd", "a/one", "head-1", "1", "CheckFailed", "owner", false),
                new("shepherd", "b/two", "head-2", "2", "ConflictNotHead", "factory-app", false),
            ],
            (_, _) => null);

        var none = FactoryPlan.Clip(plan, 0);
        Assert.Empty(none.Evaluate);
        Assert.Equal(2, none.Remainder.Count);

        var one = FactoryPlan.Clip(plan, FactoryPlan.DefaultClip);
        Assert.Equal(plan.Actions[0].WorkId, Assert.Single(one.Evaluate).WorkId);
        Assert.Equal(plan.Actions[1].WorkId, Assert.Single(one.Remainder).WorkId);
        Assert.DoesNotContain(one.Evaluate, item => item.Kind == PlanKind.Idea);

        var all = FactoryPlan.Clip(plan, 5);
        Assert.Equal(2, all.Evaluate.Count);
        Assert.Empty(all.Remainder);
    }

    [Fact]
    public void A_refused_row_names_the_reason_and_a_negative_clip_is_refused()
    {
        var missing = new PlanSource("", "rtkelly13/rig", "head", null, null, null, false);
        Assert.Equal("observation needs a bot, a target and a watermark", FactoryPlan.Refuse(missing));
        Assert.Equal("author is owner, factory-app, or other", FactoryPlan.Refuse(new("shepherd", "rtkelly13/rig", "head", null, null, "person", false)));
        Assert.Equal("pull is required when a gate is set", FactoryPlan.Refuse(new("shepherd", "rtkelly13/rig", "head", null, "CheckFailed", "owner", false)));
        Assert.Null(FactoryPlan.Refuse(new("shepherd", "rtkelly13/rig", "head", null, "CheckFailed", null, true)));
        Assert.Contains("gate is", FactoryPlan.Refuse(new("shepherd", "rtkelly13/rig", "head", "1", "nope", "owner", false)), StringComparison.Ordinal);
        Assert.True(FactoryPlan.KnownGate("CheckFailed"));
        Assert.False(FactoryPlan.KnownGate("checkfailed"));

        var error = Assert.Throws<ArgumentException>(() => FactoryPlan.Gather([missing], (_, _) => null));
        Assert.Equal("observation needs a bot, a target and a watermark", error.Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => FactoryPlan.Clip(new WorkPlan([]), -1));
        Assert.Throws<ArgumentNullException>(() => FactoryPlan.Gather(null!, (_, _) => null));
        Assert.Throws<ArgumentNullException>(() => FactoryPlan.Clip(null!, 1));
    }
}
