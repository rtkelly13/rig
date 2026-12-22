using Rig.Core.Factory;

namespace Rig.Core.Tests.Factory;

/// <summary>The work machine's paths: a shepherd fix, a parked task, and the gates the host must not cross.</summary>
public sealed class WorkMachineTests
{
    private static readonly BotProfile Shepherd = Profile("shepherd", TrustZone.PublicOss, TriggerKind.Shepherd, 2, false, EffectKind.ProduceChange, EffectKind.PushPrBranch, EffectKind.ApplyLabel, EffectKind.EmitFinding);

    private static readonly BotProfile DependencyShepherd = Shepherd with { DependencyShepherd = true, Collectors = 0 };

    private static readonly BotProfile TaskBot = Profile(
        "task",
        TrustZone.PublicOss,
        TriggerKind.Task,
        0,
        false,
        EffectKind.ProduceChange,
        EffectKind.OpenDraftPr,
        EffectKind.PushPrBranch,
        EffectKind.MarkReady,
        EffectKind.ResolveThread,
        EffectKind.EmitFinding);

    private static readonly BotProfile Refiner = Profile("architect", TrustZone.PublicOss, TriggerKind.Refinement, 0, false, EffectKind.OpenPolicyPr, EffectKind.EmitFinding);

    private static readonly BotProfile TriageBot = Profile(
        "triage",
        TrustZone.PublicOss,
        TriggerKind.Triage,
        0,
        false,
        EffectKind.ProduceChange,
        EffectKind.PushPrBranch,
        EffectKind.EmitFinding);

    private static readonly BotProfile Improver = Profile(
        "factory",
        TrustZone.PublicOss,
        TriggerKind.Improvement,
        0,
        false,
        EffectKind.ProduceChange,
        EffectKind.OpenDraftPr,
        EffectKind.PushPrBranch,
        EffectKind.MarkReady,
        EffectKind.EmitFinding);

    [Fact]
    public void Shepherd_pushes_one_diff_onto_the_leased_pull_request()
    {
        var run = Play(FactoryState.Begin("s", Shepherd), new Triggered("shepherd", "rig", TriggerKind.Shepherd, "1842"));
        Assert.Equal(WorkPhase.Queued, run.State.Item!.Phase);
        Assert.Equal(EffectKind.ReadWatermark, run.Effects[0].Kind);

        run = Play(run.State, new PrecheckPassed("head"));
        Assert.Equal(EffectKind.AcquireLease, run.Effects[0].Kind);

        run = Play(run.State, new LeaseGranted("lease-1"));
        Assert.Equal(WorkPhase.Held, run.State.Item!.Phase);
        Assert.True(run.State.Item.LeaseHeld);
        Assert.Equal([EffectKind.RunCollector, EffectKind.RunCollector], run.Effects.Select(effect => effect.Kind).ToArray());
        Assert.Equal("work/s:3:0", run.Effects[0].Key);
        Assert.Equal("work/s:3:1", run.Effects[1].Key);

        run = Play(run.State, new BarrierClosed(2, 0));
        Assert.Equal(EffectKind.Classify, run.Effects[0].Kind);

        run = Play(run.State, new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        Assert.Equal(WorkPhase.Changing, run.State.Item!.Phase);
        Assert.Equal(EffectKind.ProduceChange, run.Effects[0].Kind);

        run = Play(run.State, new ChangeProduced("diff-1"));
        Assert.Equal(WorkPhase.Checking, run.State.Item!.Phase);
        Assert.Equal(EffectKind.VerifyEvidence, run.Effects[0].Kind);

        run = Play(run.State, new EvidenceChecked(Passed: true, TestsIntact: true));
        Assert.Equal(EffectKind.PushPrBranch, run.Effects[0].Kind);
        Assert.Equal("diff-1", run.Effects[0].DiffHash);
        Assert.Equal("1842", run.Effects[0].Subject);

        run = Play(run.State, new Emitted(null, "1842"));
        Assert.Equal(WorkPhase.Waiting, run.State.Item!.Phase);
        Assert.False(run.State.Item.LeaseHeld);
        Assert.Equal([EffectKind.ReleaseLease], run.Effects.Select(effect => effect.Kind).ToArray());
    }

    [Fact]
    public void A_denied_lease_parks_the_item_and_a_freed_cap_continues_it()
    {
        var queued = Play(
            FactoryState.Begin("s", TaskBot),
            new LabelledReady("9", "dotnet test", "hash-1"),
            new Triggered("task", "9", TriggerKind.Task, null),
            new PrecheckPassed("head"));
        var denied = Play(queued.State, new LeaseDenied("drafts"));

        Assert.Equal(WorkPhase.Parked, denied.State.Item!.Phase);
        Assert.False(denied.State.Item.LeaseHeld);
        Assert.Empty(denied.Effects);

        var resumed = Play(denied.State, new CapacityFreed("drafts"));
        Assert.Equal(WorkPhase.Queued, resumed.State.Item!.Phase);
        Assert.Equal(EffectKind.AcquireLease, resumed.Effects[0].Kind);
    }

    [Fact]
    public void A_full_task_cap_parks_the_task_and_the_shepherd_still_runs()
    {
        var full = CapSnapshot.Open with { OpenTaskDrafts = 2 };
        var task = Play(
            FactoryState.Begin("s", TaskBot, caps: full),
            new LabelledReady("9", "dotnet test", "hash-1"),
            new Triggered("task", "9", TriggerKind.Task, null),
            new PrecheckPassed("head"));
        Assert.Equal(WorkPhase.Parked, task.State.Item!.Phase);
        Assert.False(task.State.Item.LeaseHeld);

        var ownerFull = CapSnapshot.Open with { OwnerOpenPullRequests = 20 };
        var shepherd = Play(
            FactoryState.Begin("s", Shepherd, caps: ownerFull),
            new Triggered("shepherd", "rig", TriggerKind.Shepherd, "1842"),
            new PrecheckPassed("head"));
        Assert.Equal(WorkPhase.Queued, shepherd.State.Item!.Phase);
        Assert.Equal(EffectKind.AcquireLease, shepherd.Effects[0].Kind);
    }

    [Fact]
    public void An_untrusted_cluster_and_a_claim_without_a_receipt_ask_instead_of_changing()
    {
        var untrusted = Judge(Shepherd, new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: true, MutedOrDuplicate: false));
        Assert.Equal(WorkPhase.Asking, untrusted.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.ProduceChange, untrusted.Effects.Select(effect => effect.Kind));

        var bare = Judge(Shepherd, new Resolved(JudgeCall.Change, Receipt: false, UntrustedOnly: false, MutedOrDuplicate: false));
        Assert.Equal(WorkPhase.Asking, bare.State.Item!.Phase);

        var round = Judge(Shepherd, new Resolved(JudgeCall.Discourse, Receipt: true, UntrustedOnly: true, MutedOrDuplicate: false));
        var voted = Play(round.State, new VotesReturned(JudgeCall.Change, Receipt: true, UntrustedOnly: false));
        Assert.Equal(WorkPhase.Asking, voted.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.ProduceChange, voted.Effects.Select(effect => effect.Kind));
    }

    [Fact]
    public void An_idea_is_surfaced_or_held_and_never_built()
    {
        var best = Judge(Shepherd, new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false, Idea: true));
        Assert.Equal(WorkPhase.Asking, best.State.Item!.Phase);
        Assert.True(best.State.Item.Idea);
        Assert.Equal(EffectKind.EmitFinding, best.Effects[0].Kind);
        Assert.False(best.Effects[0].HeldForLater);
        Assert.DoesNotContain(EffectKind.ProduceChange, best.Effects.Select(effect => effect.Kind));

        var voted = Play(
            Judge(Shepherd, new Resolved(JudgeCall.Discourse, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false, Idea: true)).State,
            new VotesReturned(JudgeCall.Change, Receipt: true, UntrustedOnly: false));
        Assert.Equal(WorkPhase.Asking, voted.State.Item!.Phase);
        Assert.True(voted.State.Item.Idea);
        Assert.DoesNotContain(EffectKind.ProduceChange, voted.Effects.Select(effect => effect.Kind));

        var held = Judge(Shepherd, new Resolved(JudgeCall.Hold, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false, Idea: true));
        Assert.Equal(WorkPhase.Closed, held.State.Item!.Phase);
        Assert.True(held.State.Item.Idea);
        Assert.True(held.Effects[0].HeldForLater);
        Assert.DoesNotContain(EffectKind.ProduceChange, held.Effects.Select(effect => effect.Kind));
        Assert.DoesNotContain(EffectKind.PublishBrief, held.Effects.Select(effect => effect.Kind));

        var unmarked = Judge(Shepherd, new Resolved(JudgeCall.Hold, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        Assert.Equal(WorkPhase.Closed, unmarked.State.Item!.Phase);
        Assert.True(unmarked.State.Item.Idea);
        Assert.True(unmarked.Effects[0].HeldForLater);
        Assert.DoesNotContain(EffectKind.ProduceChange, unmarked.Effects.Select(effect => effect.Kind));

        var later = Judge(Shepherd, new Resolved(JudgeCall.Keep, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false, Idea: true));
        Assert.Equal(WorkPhase.Closed, later.State.Item!.Phase);
        Assert.True(later.Effects[0].HeldForLater);
        Assert.DoesNotContain(EffectKind.ProduceChange, later.Effects.Select(effect => effect.Kind));

        var bare = Judge(Shepherd, new Resolved(JudgeCall.Ask, Receipt: false, UntrustedOnly: false, MutedOrDuplicate: false, Idea: true));
        Assert.Equal(WorkPhase.Closed, bare.State.Item!.Phase);
        Assert.True(bare.Effects[0].HeldForLater);

        var untrusted = Judge(Shepherd, new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: true, MutedOrDuplicate: false, Idea: true));
        Assert.Equal(WorkPhase.Closed, untrusted.State.Item!.Phase);
        Assert.True(untrusted.Effects[0].HeldForLater);
        Assert.DoesNotContain(EffectKind.ProduceChange, untrusted.Effects.Select(effect => effect.Kind));

        var dropped = Judge(Shepherd, new Resolved(JudgeCall.Drop, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: true, Idea: true));
        Assert.Equal(WorkPhase.Dropped, dropped.State.Item!.Phase);
        Assert.Equal([EffectKind.ReleaseLease], dropped.Effects.Select(effect => effect.Kind).ToArray());
    }

    [Fact]
    public void Discourse_runs_once()
    {
        var first = Judge(Shepherd, new Resolved(JudgeCall.Discourse, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        Assert.Equal(EffectKind.RequestVotes, first.Effects[0].Kind);
        Assert.True(first.State.Item!.DiscourseUsed);

        var repeated = Play(first.State, new Resolved(JudgeCall.Discourse, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        Assert.Equal(WorkPhase.Asking, repeated.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.RequestVotes, repeated.Effects.Select(effect => effect.Kind));

        var second = Play(first.State, new VotesReturned(JudgeCall.Discourse, Receipt: true, UntrustedOnly: false));
        Assert.Equal(WorkPhase.Asking, second.State.Item!.Phase);
        Assert.True(second.State.Item.DiscourseUsed);
        Assert.DoesNotContain(EffectKind.RequestVotes, second.Effects.Select(effect => effect.Kind));
    }

    [Fact]
    public void A_shepherd_asks_after_one_failed_fix_and_a_task_fails_after_two()
    {
        var shepherd = Produce(Shepherd, "1842");
        var asked = Play(shepherd.State, new EvidenceChecked(Passed: false, TestsIntact: true));
        Assert.Equal(WorkPhase.Asking, asked.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.ProduceChange, asked.Effects.Select(effect => effect.Kind));

        var task = Produce(TaskBot, null, labelled: true);
        var retry = Play(task.State, new EvidenceChecked(Passed: true, TestsIntact: false));
        Assert.Equal(WorkPhase.Changing, retry.State.Item!.Phase);
        Assert.Equal(EffectKind.ProduceChange, retry.Effects[0].Kind);

        var again = Play(retry.State, new ChangeProduced("diff-2"));
        var failed = Play(again.State, new EvidenceChecked(Passed: false, TestsIntact: true));
        Assert.Equal(WorkPhase.Failed, failed.State.Item!.Phase);
        Assert.Empty(Play(failed.State, new PrecheckPassed("again")).Effects);
    }

    [Fact]
    public void A_push_names_the_pull_request_and_never_a_default_branch()
    {
        var bad = Produce(Shepherd, "main");
        var pushed = Play(bad.State, new EvidenceChecked(Passed: true, TestsIntact: true));
        Assert.Equal(WorkPhase.Asking, pushed.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.PushPrBranch, pushed.Effects.Select(effect => effect.Kind));

        var draft = Produce(TaskBot, null, labelled: true);
        var opened = Play(draft.State, new EvidenceChecked(Passed: true, TestsIntact: true));
        Assert.Equal(EffectKind.OpenDraftPr, opened.Effects[0].Kind);
        Assert.False(string.IsNullOrEmpty(opened.Effects[0].DiffHash));
    }

    [Fact]
    public void The_stop_updating_label_is_cleared_when_the_lease_expires()
    {
        var held = Play(
            FactoryState.Begin("s", DependencyShepherd),
            new Triggered("shepherd", "rig", TriggerKind.Shepherd, "1842"),
            new PrecheckPassed("head"),
            new LeaseGranted("lease-1"));
        Assert.Equal(WorkPhase.Held, held.State.Item!.Phase);
        Assert.True(held.State.Item.StopUpdating);
        Assert.Contains(held.Effects, effect => effect.Kind == EffectKind.ApplyLabel && effect.LabelSet && effect.Subject == "1842");

        var judged = Play(held.State, new BarrierClosed(0, 0));
        Assert.Equal(WorkPhase.Judged, judged.State.Item!.Phase);
        Assert.True(judged.State.Item.StopUpdating);
        Assert.DoesNotContain(judged.Effects, effect => effect.Kind == EffectKind.ApplyLabel);

        var expired = Play(judged.State, new LeaseExpired("lease-1"));
        Assert.Equal(WorkPhase.Expired, expired.State.Item!.Phase);
        Assert.False(expired.State.Item.StopUpdating);
        Assert.Contains(expired.Effects, effect => effect.Kind == EffectKind.ApplyLabel && !effect.LabelSet);
        Assert.Empty(Play(expired.State, new LeaseExpired("lease-1")).Effects);
    }

    [Fact]
    public void The_age_clock_resets_only_on_a_human_event()
    {
        var asking = Judge(Shepherd, new Resolved(JudgeCall.Ask, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        var listed = Play(asking.State, new RunMissed("morning"));
        var closed = Play(listed.State, new AgedOut("finding-1"));
        Assert.Equal(WorkPhase.Closed, closed.State.Item!.Phase);

        var question = Judge(Shepherd, new Resolved(JudgeCall.Ask, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        var human = Play(question.State, new QueuedToLand("1842"));
        var still = Play(human.State, new AgedOut("finding-1"));
        Assert.Equal(WorkPhase.Asking, still.State.Item!.Phase);
    }

    [Fact]
    public void An_answer_returns_the_item_to_the_queue()
    {
        var asking = Judge(TaskBot, new Resolved(JudgeCall.Ask, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false), labelled: true);
        var answered = Play(asking.State, new Answer("split the issue"));
        Assert.Equal(WorkPhase.Queued, answered.State.Item!.Phase);
        Assert.False(answered.State.Item.LeaseHeld);
        Assert.Equal(EffectKind.ReadWatermark, answered.Effects[0].Kind);
    }

    [Fact]
    public void A_system_event_cannot_clear_stand_down_and_a_person_can()
    {
        var narrowed = FactoryState.Begin("s", Shepherd, new BotStanding(StandDown.Narrowed, CategoryMuted: true, FailedRefinements: 0));
        var scored = Play(narrowed, new CalibrationScored(1, 10));
        Assert.Equal(StandDown.Narrowed, scored.State.Standing.Flag);

        var reverted = Play(scored.State, new RevertAttributed("abc", "1842"));
        Assert.Equal(StandDown.Narrowed, reverted.State.Standing.Flag);

        var restored = Play(reverted.State, new PolicyMerged("def"));
        Assert.Equal(StandDown.Clear, restored.State.Standing.Flag);
        Assert.True(restored.State.Standing.CategoryMuted);

        var unmuted = Play(restored.State, new CategoryUnmuted("style"));
        Assert.False(unmuted.State.Standing.CategoryMuted);

        var quarantined = FactoryState.Begin("s", Shepherd, new BotStanding(StandDown.Quarantined, CategoryMuted: true, FailedRefinements: 2));
        var still = Play(quarantined, new CategoryUnmuted("style"));
        Assert.Equal(StandDown.Quarantined, still.State.Standing.Flag);
        Assert.False(still.State.Standing.CategoryMuted);

        Assert.False(WorkMachine.HostAccepts(new CategoryUnmuted("style"), ActorKind.Bot));
        Assert.False(WorkMachine.HostAccepts(new CategoryUnmuted("style"), ActorKind.System));
        Assert.True(WorkMachine.HostAccepts(new CategoryUnmuted("style"), ActorKind.Human));
        Assert.False(WorkMachine.HostAccepts(new LeaseGranted("lease-1"), ActorKind.Bot));
        Assert.True(WorkMachine.HostAccepts(new LeaseGranted("lease-1"), ActorKind.System));
    }

    [Fact]
    public void Two_refinements_with_no_winner_quarantine_and_a_second_this_week_is_dropped()
    {
        var once = Play(FactoryState.Begin("s", Refiner), new RefinementCompleted(Winner: false));
        Assert.Equal(StandDown.Clear, once.State.Standing.Flag);
        var twice = Play(once.State, new RefinementCompleted(Winner: false));
        Assert.Equal(StandDown.Quarantined, twice.State.Standing.Flag);

        var full = CapSnapshot.Open with { RefinementsThisWeek = 1 };
        var dropped = Play(FactoryState.Begin("s", Refiner, caps: full), new Triggered("architect", "rig", TriggerKind.Refinement, null));
        Assert.Equal(WorkPhase.Dropped, dropped.State.Item!.Phase);
    }

    [Fact]
    public void A_private_bot_never_asks_for_a_public_write()
    {
        var profile = Profile("brief", TrustZone.PrivateVault, TriggerKind.Schedule, 1, false, EffectKind.ProduceChange, EffectKind.OpenDraftPr, EffectKind.EmitFinding, EffectKind.PublishBrief);
        var judged = Judge(profile, new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        Assert.Equal(WorkPhase.Asking, judged.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.ProduceChange, judged.Effects.Select(effect => effect.Kind));
        Assert.DoesNotContain(EffectKind.OpenDraftPr, judged.Effects.Select(effect => effect.Kind));
    }

    [Fact]
    public void A_narrowed_bot_does_not_produce_a_change()
    {
        var start = FactoryState.Begin("s", Shepherd, new BotStanding(StandDown.Narrowed, CategoryMuted: false, FailedRefinements: 0));
        var judged = Play(
            start,
            new Triggered(Shepherd.Id, "target", TriggerKind.Shepherd, "1842"),
            new PrecheckPassed("head"),
            new LeaseGranted("lease-1"),
            new BarrierClosed(1, 0),
            new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        Assert.Equal(WorkPhase.Asking, judged.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.ProduceChange, judged.Effects.Select(effect => effect.Kind));
    }

    [Fact]
    public void Merging_the_landing_head_triggers_only_the_new_head()
    {
        var next = WorkMachine.NextHead("shepherd", ["10", "11", "12"], "10");
        Assert.Equal("11", next!.PullRequest);
        Assert.Equal(TriggerKind.Shepherd, next.Trigger);
        Assert.Equal(PullGate.LandingRebase, next.Gate);
        Assert.Null(WorkMachine.NextHead("shepherd", ["10"], "10"));
        Assert.Null(WorkMachine.NextHead("shepherd", ["11", "12"], "10"));
    }

    [Fact]
    public void A_refinement_opens_one_policy_pull_request_only_after_a_winner()
    {
        var clear = Play(FactoryState.Begin("s", Refiner), new Triggered("architect", "rig", TriggerKind.Refinement, null));
        Assert.Equal(WorkPhase.Dropped, clear.State.Item!.Phase);

        var narrowed = FactoryState.Begin("s", Refiner, new BotStanding(StandDown.Narrowed, CategoryMuted: false, FailedRefinements: 0));
        var judged = Play(
            narrowed,
            new Triggered("architect", "rig", TriggerKind.Refinement, null),
            new PrecheckPassed("head"),
            new LeaseGranted("lease-1"),
            new BarrierClosed(0, 0),
            new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        Assert.Equal(EffectKind.RunRefinement, judged.Effects[0].Kind);
        Assert.DoesNotContain(EffectKind.OpenPolicyPr, judged.Effects.Select(effect => effect.Kind));

        var won = Play(judged.State, new RefinementCompleted(Winner: true));
        Assert.Equal([EffectKind.OpenPolicyPr], won.Effects.Select(effect => effect.Kind).ToArray());
        Assert.Empty(Play(won.State, new EvidenceChecked(Passed: true, TestsIntact: true)).Effects);
    }

    [Fact]
    public void A_monthly_improvement_researches_then_opens_one_draft_inside_the_budget()
    {
        var held = Play(
            FactoryState.Begin("s", Improver),
            new Triggered("factory", "rig", TriggerKind.Improvement, null),
            new PrecheckPassed("head"),
            new LeaseGranted("lease-1"));
        Assert.Equal([EffectKind.RunResearch], held.Effects.Select(effect => effect.Kind).ToArray());

        var changing = Play(
            held.State,
            new BarrierClosed(1, 0),
            new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        Assert.Equal(EffectKind.ProduceChange, changing.Effects[0].Kind);

        var checking = Play(changing.State, new ChangeProduced("diff-1"));
        var opened = Play(checking.State, new EvidenceChecked(Passed: true, TestsIntact: true));
        Assert.Equal(EffectKind.OpenDraftPr, opened.Effects[0].Kind);

        var kept = Judge(Improver, new Resolved(JudgeCall.Keep, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        Assert.Equal(WorkPhase.Closed, kept.State.Item!.Phase);
        Assert.Equal(EffectKind.EmitFinding, kept.Effects[0].Kind);
        Assert.DoesNotContain(EffectKind.ProduceChange, kept.Effects.Select(effect => effect.Kind));
    }

    [Fact]
    public void An_improvement_that_adds_surface_or_a_second_this_month_does_not_write()
    {
        var changing = Judge(Improver, new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false));
        var surface = Play(changing.State, new ChangeProduced("diff-1", AddsSurface: true));
        Assert.Equal(WorkPhase.Asking, surface.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.OpenDraftPr, surface.Effects.Select(effect => effect.Kind));

        var immutable = Play(changing.State, new ChangeProduced("diff-1", TouchesImmutable: true));
        Assert.Equal(WorkPhase.Asking, immutable.State.Item!.Phase);

        var failed = Play(
            changing.State,
            new ChangeProduced("diff-1"),
            new EvidenceChecked(Passed: false, TestsIntact: true));
        Assert.Equal(WorkPhase.Asking, failed.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.ProduceChange, failed.Effects.Select(effect => effect.Kind));

        var full = CapSnapshot.Open with { ImprovementsThisMonth = 1 };
        var dropped = Play(FactoryState.Begin("s", Improver, caps: full), new Triggered("factory", "rig", TriggerKind.Improvement, null));
        Assert.Equal(WorkPhase.Dropped, dropped.State.Item!.Phase);

        var busy = CapSnapshot.Open with { OwnerOpenPullRequests = 20 };
        var parked = Play(
            FactoryState.Begin("s", Improver, caps: busy),
            new Triggered("factory", "rig", TriggerKind.Improvement, null),
            new PrecheckPassed("head"));
        Assert.Equal(WorkPhase.Parked, parked.State.Item!.Phase);
    }

    [Fact]
    public void A_task_without_a_human_label_asks_and_never_changes()
    {
        var started = Play(FactoryState.Begin("s", TaskBot), new Triggered("task", "9", TriggerKind.Task, null));
        Assert.Equal(WorkPhase.Asking, started.State.Item!.Phase);
        Assert.Empty(started.Effects);
        var answered = Play(started.State, new Answer("do it"));
        Assert.Equal(WorkPhase.Asking, answered.State.Item!.Phase);
    }

    [Fact]
    public void A_draft_is_reviewed_by_another_model_and_the_author_marks_it_ready()
    {
        var drafted = Play(OpenedDraft().State, new Emitted(null, "99"));
        Assert.Equal(EffectKind.RunReview, drafted.Effects[0].Kind);
        Assert.Equal(WorkPhase.Checking, drafted.State.Item!.Phase);
        Assert.True(drafted.State.Item.LeaseHeld);

        var ready = Play(drafted.State, new ReviewReturned(ReviewCall.Keep));
        Assert.Equal(EffectKind.MarkReady, ready.Effects[0].Kind);
        Assert.Equal("99", ready.Effects[0].Subject);
        Assert.Empty(Play(ready.State, new ReviewReturned(ReviewCall.Keep)).Effects);

        var waiting = Play(ready.State, new Emitted(null, "99"));
        Assert.Equal(WorkPhase.Waiting, waiting.State.Item!.Phase);
        Assert.Equal([EffectKind.ReleaseLease], waiting.Effects.Select(effect => effect.Kind).ToArray());

        var unnamed = Play(OpenedDraft().State, new Emitted(null, null), new ReviewReturned(ReviewCall.Keep));
        Assert.Equal(WorkPhase.Asking, unnamed.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.MarkReady, unnamed.Effects.Select(effect => effect.Kind));
    }

    [Fact]
    public void The_author_applies_one_review_fix_then_marks_the_draft_ready()
    {
        var drafted = Play(OpenedDraft().State, new Emitted(null, "99"));
        var fixing = Play(drafted.State, new ReviewReturned(ReviewCall.Fix));
        Assert.Equal(WorkPhase.Changing, fixing.State.Item!.Phase);
        Assert.Equal(EffectKind.ProduceChange, fixing.Effects[0].Kind);

        var failed = Play(fixing.State, new ChangeProduced("diff-2"), new EvidenceChecked(Passed: false, TestsIntact: true));
        Assert.Equal(WorkPhase.Asking, failed.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.MarkReady, failed.Effects.Select(effect => effect.Kind));

        var pushed = Play(fixing.State, new ChangeProduced("diff-2"), new EvidenceChecked(Passed: true, TestsIntact: true));
        Assert.Equal(EffectKind.PushPrBranch, pushed.Effects[0].Kind);
        Assert.Equal("99", pushed.Effects[0].Subject);

        var ready = Play(pushed.State, new Emitted(null, "99"));
        Assert.Equal(EffectKind.MarkReady, ready.Effects[0].Kind);

        var question = Play(drafted.State, new ReviewReturned(ReviewCall.Ask));
        Assert.Equal(WorkPhase.Asking, question.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.MarkReady, question.Effects.Select(effect => effect.Kind));
        Assert.False(question.State.Item.LeaseHeld);
    }

    [Fact]
    public void A_fix_evaluates_one_gate_and_a_draft_is_not_marked_ready_by_it()
    {
        Assert.Equal(WorkPhase.Skipped, Gate(PullGate.BehindNotHead).State.Item!.Phase);
        Assert.Empty(Gate(PullGate.BehindNotHead).Effects);
        Assert.Equal(WorkPhase.Skipped, Gate(PullGate.Draft).State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.MarkReady, Gate(PullGate.Draft).Effects.Select(effect => effect.Kind));
        Assert.Equal(WorkPhase.Skipped, Gate(PullGate.Closed).State.Item!.Phase);

        var conflict = Gate(PullGate.ConflictNotHead);
        Assert.Equal(WorkPhase.Asking, conflict.State.Item!.Phase);
        Assert.Equal([EffectKind.EmitFinding], conflict.Effects.Select(effect => effect.Kind).ToArray());

        var human = Gate(PullGate.HumanThread);
        Assert.Equal(WorkPhase.Asking, human.State.Item!.Phase);
        Assert.Empty(human.Effects);
        Assert.Equal(WorkPhase.Asking, Gate(PullGate.ChangesRequested).State.Item!.Phase);

        var failed = Play(Fix(PullGate.CheckFailed).State, new EvidenceChecked(Passed: false, TestsIntact: true));
        Assert.Equal(WorkPhase.Asking, failed.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.ProduceChange, failed.Effects.Select(effect => effect.Kind));

        var rebase = Play(
            FactoryState.Begin("s", Shepherd),
            new Triggered("shepherd", "rig", TriggerKind.Shepherd, "1842", PullGate.LandingRebase),
            new PrecheckPassed("head"),
            new LeaseGranted("lease-1"));
        Assert.Equal(WorkPhase.Changing, rebase.State.Item!.Phase);
        Assert.Equal([EffectKind.ProduceChange], rebase.Effects.Select(effect => effect.Kind).ToArray());

        var observed = Play(
            FactoryState.Begin("s", Shepherd),
            new Triggered("shepherd", "rig", TriggerKind.Shepherd, "1842"),
            new GateObserved(PullGate.CheckFailed, null));
        Assert.Equal(PullGate.CheckFailed, observed.State.Item!.Gate);
        Assert.Equal(EffectKind.ReadWatermark, observed.Effects[0].Kind);
    }

    [Fact]
    public void CodeRabbit_comments_are_fixed_once_and_the_thread_is_resolved()
    {
        var fixer = Profile(
            "shepherd",
            TrustZone.PublicOss,
            TriggerKind.Shepherd,
            0,
            false,
            EffectKind.ProduceChange,
            EffectKind.PushPrBranch,
            EffectKind.ResolveThread,
            EffectKind.EmitFinding);
        var pushed = Play(
            FactoryState.Begin("s", fixer),
            new Triggered("shepherd", "rig", TriggerKind.Shepherd, "1842", PullGate.CodeRabbit, "PRRT_1"),
            new PrecheckPassed("head"),
            new LeaseGranted("lease-1"),
            new ChangeProduced("diff-1"),
            new EvidenceChecked(Passed: true, TestsIntact: true));
        Assert.Equal(EffectKind.PushPrBranch, pushed.Effects[0].Kind);

        var resolved = Play(pushed.State, new Emitted(null, "1842"));
        Assert.Equal(EffectKind.ResolveThread, resolved.Effects[0].Kind);
        Assert.Equal("PRRT_1", resolved.Effects[0].Subject);

        var waiting = Play(resolved.State, new Emitted(null, "1842"));
        Assert.Equal(WorkPhase.Waiting, waiting.State.Item!.Phase);

        var author = Play(OpenedDraft().State, new Emitted(null, "99"), new ReviewReturned(ReviewCall.Keep), new Emitted(null, "99"));
        var woken = Play(author.State, new GateObserved(PullGate.CodeRabbit, "PRRT_2"));
        Assert.Equal(WorkPhase.Queued, woken.State.Item!.Phase);
        Assert.Equal(EffectKind.ReadWatermark, woken.Effects[0].Kind);

        var again = Play(woken.State, new PrecheckPassed("head"), new LeaseGranted("lease-1"));
        Assert.Equal(EffectKind.ProduceChange, again.Effects[0].Kind);
        var thread = Play(again.State, new ChangeProduced("diff-3"), new EvidenceChecked(Passed: true, TestsIntact: true), new Emitted(null, "99"));
        Assert.Equal(EffectKind.ResolveThread, thread.Effects[0].Kind);
        Assert.Equal("PRRT_2", thread.Effects[0].Subject);

        var asked = Play(author.State, new GateObserved(PullGate.HumanThread, null));
        Assert.Equal(WorkPhase.Asking, asked.State.Item!.Phase);
        Assert.Empty(asked.Effects);
        Assert.Empty(Play(author.State, new ReviewReturned(ReviewCall.Keep)).Effects);
    }

    [Fact]
    public void Triage_resolves_a_conflict_or_a_blocking_check_after_the_shepherd_stops()
    {
        var conflict = Play(
            FactoryState.Begin("s", TriageBot),
            new Triggered("triage", "rig", TriggerKind.Triage, "1842", PullGate.ConflictNotHead, Author: PullAuthor.Owner, PrimaryStopped: true),
            new PrecheckPassed("head"),
            new LeaseGranted("lease-1"));
        Assert.Equal(WorkPhase.Changing, conflict.State.Item!.Phase);
        Assert.Equal([EffectKind.ProduceChange], conflict.Effects.Select(effect => effect.Kind).ToArray());
        Assert.DoesNotContain(EffectKind.EmitFinding, conflict.Effects.Select(effect => effect.Kind));

        var pushed = Play(conflict.State, new ChangeProduced("diff-1"), new EvidenceChecked(Passed: true, TestsIntact: true));
        Assert.Equal(EffectKind.PushPrBranch, pushed.Effects[0].Kind);
        Assert.Equal("1842", pushed.Effects[0].Subject);

        var app = Play(
            FactoryState.Begin("s", TriageBot),
            new Triggered("triage", "rig", TriggerKind.Triage, "1842", PullGate.CheckFailed, Author: PullAuthor.FactoryApp, PrimaryStopped: true),
            new PrecheckPassed("head"),
            new LeaseGranted("lease-1"));
        Assert.Equal(EffectKind.ProduceChange, app.Effects[0].Kind);

        var asked = Play(app.State, new ChangeProduced("diff-1"), new EvidenceChecked(Passed: false, TestsIntact: true));
        Assert.Equal(WorkPhase.Asking, asked.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.ProduceChange, asked.Effects.Select(effect => effect.Kind));
        Assert.DoesNotContain(EffectKind.MarkReady, asked.Effects.Select(effect => effect.Kind));
    }

    [Fact]
    public void Triage_skips_any_other_author_and_any_pull_request_the_shepherd_has_not_finished()
    {
        Assert.Equal(WorkPhase.Skipped, Triage(PullGate.ConflictNotHead, PullAuthor.Other, stopped: true).State.Item!.Phase);
        Assert.Empty(Triage(PullGate.ConflictNotHead, PullAuthor.Other, stopped: true).Effects);
        Assert.Equal(WorkPhase.Skipped, Triage(PullGate.CheckFailed, null, stopped: true).State.Item!.Phase);
        Assert.Equal(WorkPhase.Skipped, Triage(PullGate.ConflictNotHead, PullAuthor.Owner, stopped: false).State.Item!.Phase);
        Assert.Equal(WorkPhase.Skipped, Triage(PullGate.HumanThread, PullAuthor.FactoryApp, stopped: true).State.Item!.Phase);
        Assert.Equal(WorkPhase.Skipped, Triage(PullGate.Draft, PullAuthor.Owner, stopped: true).State.Item!.Phase);
        Assert.Empty(Triage(PullGate.Draft, PullAuthor.Owner, stopped: true).Effects);
    }

    [Fact]
    public void A_draft_whose_bot_cannot_mark_ready_waits_without_a_review()
    {
        var quiet = Profile("factory", TrustZone.PublicOss, TriggerKind.Improvement, 0, false, EffectKind.ProduceChange, EffectKind.OpenDraftPr, EffectKind.EmitFinding);
        var produced = Produce(quiet, null);
        var opened = Play(produced.State, new EvidenceChecked(Passed: true, TestsIntact: true));
        var waiting = Play(opened.State, new Emitted(null, "99"));
        Assert.Equal(WorkPhase.Waiting, waiting.State.Item!.Phase);
        Assert.DoesNotContain(EffectKind.RunReview, waiting.Effects.Select(effect => effect.Kind));
        Assert.DoesNotContain(EffectKind.MarkReady, waiting.Effects.Select(effect => effect.Kind));
    }

    [Fact]
    public void Reconcile_does_not_start_an_item()
    {
        var started = Play(FactoryState.Begin("s", Shepherd), new Triggered("doctor", "rig", TriggerKind.Reconcile, null));
        Assert.Null(started.State.Item);
    }

    private static StepResult Judge(BotProfile profile, Resolved resolved, bool labelled = false)
    {
        var start = FactoryState.Begin("s", profile);
        if (labelled)
        {
            start = Play(start, new LabelledReady(profile.Id, "dotnet test", "hash-1")).State;
        }

        var pull = profile.Trigger == TriggerKind.Shepherd ? "1842" : null;
        return Play(start, new Triggered(profile.Id, "target", profile.Trigger, pull), new PrecheckPassed("head"), new LeaseGranted("lease-1"), new BarrierClosed(1, 0), resolved);
    }

    private static StepResult Produce(BotProfile profile, string? pullRequest, bool labelled = false)
    {
        var start = FactoryState.Begin("s", profile);
        if (labelled)
        {
            start = Play(start, new LabelledReady("9", "dotnet test", "hash-1")).State;
        }

        return Play(
            start,
            new Triggered(profile.Id, "target", profile.Trigger, pullRequest),
            new PrecheckPassed("head"),
            new LeaseGranted("lease-1"),
            new BarrierClosed(1, 0),
            new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false),
            new ChangeProduced("diff-1"));
    }

    private static StepResult OpenedDraft() =>
        Play(Produce(TaskBot, null, labelled: true).State, new EvidenceChecked(Passed: true, TestsIntact: true));

    private static StepResult Triage(PullGate gate, PullAuthor? author, bool stopped) =>
        Play(
            FactoryState.Begin("s", TriageBot),
            new Triggered("triage", "rig", TriggerKind.Triage, "1842", gate, Author: author, PrimaryStopped: stopped));

    private static StepResult Gate(PullGate gate) =>
        Play(FactoryState.Begin("s", Shepherd), new Triggered("shepherd", "rig", TriggerKind.Shepherd, "1842", gate));

    private static StepResult Fix(PullGate gate) =>
        Play(
            FactoryState.Begin("s", Shepherd),
            new Triggered("shepherd", "rig", TriggerKind.Shepherd, "1842", gate),
            new PrecheckPassed("head"),
            new LeaseGranted("lease-1"),
            new ChangeProduced("diff-1"));

    private static StepResult Play(FactoryState start, params WorkEvent[] events)
    {
        var result = new StepResult(start, []);
        foreach (var happened in events)
        {
            result = WorkMachine.Step(result.State, happened);
        }

        return result;
    }

    private static BotProfile Profile(string id, TrustZone zone, TriggerKind trigger, int collectors, bool dependency, params EffectKind[] writes) =>
        new(id, zone, trigger, collectors, dependency, new HashSet<EffectKind>(writes));
}
