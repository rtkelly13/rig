using Rig.Core.Bots.Machines;

namespace Rig.Core.Tests.Bots;

/// <summary>
/// Example and specification tests for <see cref="WorkMachine"/>, <see cref="WorkMachineDefinition"/>,
/// <see cref="WorkMachineDiagram"/>, <see cref="StandDownProjection"/>, and <see cref="LandingLine"/>.
/// </summary>
public sealed class WorkMachineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);
    private static readonly HumanActor Owner = HumanActor.Verified("rtkelly13");

    private static BotConfig PublicBot(string id = "shepherd") => new(
        BotId: id,
        TrustZone: TrustZone.PublicOss,
        AllowedEffects: WorkMachineDefinition.PublicOssZoneEffects,
        CollectorModules: ValueList.Of("collector-a"),
        AllowlistedReviewers: WorkMachineDefinition.DefaultAllowlistedReviewers);

    private static BotConfig PrivateBot(string id = "brief") => new(
        BotId: id,
        TrustZone: TrustZone.PrivateVault,
        AllowedEffects: WorkMachineDefinition.PrivateVaultZoneEffects,
        CollectorModules: ValueList.Of("vault-collector"),
        AllowlistedReviewers: ValueStringSet.Empty);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Join(dir.FullName, "rig.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir.FullName;
    }

    [Fact]
    public void Docs_factory_machines_md_matches_the_generated_Mermaid_diagram()
    {
        var path = Path.Join(RepoRoot(), "docs", "factory", "machines.md");
        var markdown = File.ReadAllText(path);

        var check = WorkMachineDiagram.CheckDocument(markdown);

        Assert.True(check.IsMatch, check.Message);
    }

    [Fact]
    public void Diagram_check_reports_missing_markers_and_line_diffs()
    {
        var missingStart = WorkMachineDiagram.CheckDocument("# no markers");
        Assert.False(missingStart.IsMatch);
        Assert.Contains("Missing start marker", missingStart.Message, StringComparison.Ordinal);

        var missingEnd = WorkMachineDiagram.CheckDocument(WorkMachineDiagram.StartMarker + "\n```mermaid\n");
        Assert.False(missingEnd.IsMatch);
        Assert.Contains("Missing end marker", missingEnd.Message, StringComparison.Ordinal);

        var drifted = $"{WorkMachineDiagram.StartMarker}\n```mermaid\nstateDiagram-v2\n    [*] --> Queued : Wrong\n```\n{WorkMachineDiagram.EndMarker}";
        var diff = WorkMachineDiagram.CheckDocument(drifted);
        Assert.False(diff.IsMatch);
        Assert.Contains("-     [*] --> Queued : Wrong", diff.Message, StringComparison.Ordinal);
        Assert.Contains("+     [*] --> Queued : Triggered", diff.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Closed_effect_set_matches_documented_21_effects_and_excludes_forbidden_actions()
    {
        var enumValues = Enum.GetValues<EffectKind>();
        Assert.Equal(21, enumValues.Length);
        Assert.Equal(enumValues.Length, WorkMachineDefinition.AllEffects.Count);

        var names = enumValues.Select(e => e.ToString()).ToArray();
        Assert.DoesNotContain(names, n => n.Contains("Merge", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, n => n.Contains("Approve", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, n => n.Contains("MarkReady", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, n => n.Contains("Comment", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, n => n.Contains("WritePolicy", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, n => n.Contains("EditPolicy", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Human_actor_rejects_bot_and_system_identities_and_all_seven_human_events_require_one()
    {
        Assert.Equal("rtkelly13", HumanActor.Verified(" rtkelly13 ").Login);
        Assert.Throws<ArgumentException>(() => HumanActor.Verified(""));
        Assert.Throws<ArgumentException>(() => HumanActor.Verified("system"));
        Assert.Throws<ArgumentException>(() => HumanActor.Verified("bot"));
        Assert.Throws<ArgumentException>(() => HumanActor.Verified("coderabbitai[bot]"));
        Assert.Throws<ArgumentException>(() => HumanActor.Verified("bot/shepherd"));
        Assert.Throws<ArgumentException>(() => HumanActor.Verified("rig-bot-1"));

        var pr = new PullRequestTarget("rtkelly13/rig", 1, "feat/x");
        HumanEvent[] allSeven =
        [
            new VerdictEvent(Owner, "f1", "sec", VerdictOutcome.Useful),
            new AnswerEvent(Owner, "q1", "yes", "A"),
            new LabelledReadyEvent(Owner, "rtkelly13/rig#514", ValueList.Of("dotnet test"), "hash"),
            new QueuedToLandEvent(Owner, pr),
            new PolicyMergedEvent(Owner, "abc123"),
            new CategoryUnmutedEvent(Owner, "sec"),
            new QuarantineLiftedEvent(Owner, "reviewed"),
        ];

        Assert.All(allSeven, humanEvent =>
        {
            Assert.Equal(EventActor.Human, humanEvent.Actor);
            Assert.Equal(Owner, humanEvent.HumanActor);
        });
    }

    [Theory]
    [InlineData("docs/factory/machines.md", true)]
    [InlineData("./docs/factory/events-and-effects.md", true)]
    [InlineData("docs\\factory\\loops.md", true)]
    [InlineData("docs/factory", true)]
    [InlineData("docs/adr/0031-software-factory-state-machines.md", true)]
    [InlineData("src/Rig.Core/Bots/Machines/WorkMachine.cs", true)]
    [InlineData("config/factory/held-out-packets/p01.json", true)]
    [InlineData("src/Rig.Core/Flags/FlagStore.cs", false)]
    public void Immutable_paths_protect_docs_factory_and_machine_definitions(string path, bool expected)
    {
        Assert.Equal(expected, WorkMachineDefinition.IsImmutablePath(path));
    }

    [Fact]
    public void Change_touching_immutable_path_is_rejected_to_Asking_and_never_pushed()
    {
        var bot = PublicBot();
        var pr = new PullRequestTarget("rtkelly13/rig", 514, "feat/edit");
        var claim = new Claim("c1", "sec", ClaimTrust.Trusted, true, "ev1", "fix");
        var cluster = new ClaimCluster("cl1", "rtkelly13/rig:sec:1", "sec", ValueList.Of(claim), ChangeRequested: true);

        var result = Fold(WorkMachine.Initial("imm-1", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "pr/514", pr), WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "fail", "t1")),
            new LeaseGrantedEvent("l1", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-bad", "sha-bad", ValueList.Of("src/Rig.Core/Bots/Machines/WorkMachine.cs")));

        Assert.Equal(WorkState.Asking, result.State.Phase);
        Assert.DoesNotContain(result.Effects, e => e.Effect.Kind is EffectKind.VerifyEvidence or EffectKind.PushPrBranch or EffectKind.OpenDraftPr);
    }

    [Fact]
    public void Full_public_task_flow_handles_retry_exhaustion_and_passing_draft_open()
    {
        var bot = PublicBot("task-bot");
        var claim = new Claim("c1", "task", ClaimTrust.Trusted, true, "ev1", "ready");
        var cluster = new ClaimCluster("cl1", "rtkelly13/rig:task:1", "task", ValueList.Of(claim), ChangeRequested: true);
        var cmds = ValueList.Of("dotnet test");

        // 2 failed verify rounds -> Failed
        var failed = Fold(WorkMachine.Initial("task-fail", bot),
            new LabelledReadyEvent(Owner, "rtkelly13/rig#1", cmds, "h-ok"),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l1", new CapReservation(CapKind.OpenTaskDraftsEstate, "s1")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-1", "sha-1"),
            new EvidenceCheckedEvent(false, "err-1", cmds, "h-ok"),
            new ChangeProducedEvent("diff-2", "sha-2"),
            new EvidenceCheckedEvent(false, "err-2", cmds, "h-ok"));

        Assert.Equal(WorkState.Failed, failed.State.Phase);
        Assert.Equal(2, failed.State.VerifyAttempts);
        Assert.Equal(2, failed.Effects.Count(e => e.Effect.Kind == EffectKind.ProduceChange));

        // 1st fail retries -> 2nd passes -> Waiting -> Emitted(draftPr) -> AgedOut -> CloseDraftPr + Closed
        var draftPr = new PullRequestTarget("rtkelly13/rig", 202, "bot/task-bot/task-pass");
        var passed = Fold(WorkMachine.Initial("task-pass", bot),
            new LabelledReadyEvent(Owner, "rtkelly13/rig#2", cmds, "h-ok"),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l2", new CapReservation(CapKind.OpenTaskDraftsEstate, "s2")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-1", "sha-1"),
            new EvidenceCheckedEvent(false, "err-1", cmds, "h-ok"),
            new ChangeProducedEvent("diff-2", "sha-2"),
            new EvidenceCheckedEvent(true, "ok", cmds, "h-ok"),
            new EmittedEvent("rtkelly13/rig:task:2", PullRequest: draftPr, Category: "task"),
            new AgedOutEvent("rtkelly13/rig:task:2"));

        Assert.Equal(WorkState.Closed, passed.State.Phase);
        var draft = Assert.Single(passed.Effects.Select(e => e.Effect).OfType<OpenDraftPrEffect>());
        Assert.Equal("diff-2", draft.DiffHash);
        Assert.Equal("bot/task-bot/task-pass", draft.BranchName);
        var closedDraft = Assert.Single(passed.Effects.Select(e => e.Effect).OfType<CloseDraftPrEffect>());
        Assert.Equal(draftPr, closedDraft.PullRequest);
    }

    [Fact]
    public void Task_without_machine_runnable_commands_goes_straight_to_Asking()
    {
        var bot = PublicBot("task-bot");
        var result = Fold(WorkMachine.Initial("task-empty", bot),
            new LabelledReadyEvent(Owner, "rtkelly13/rig#3", ValueList.Empty<string>(), "h0"));

        Assert.Equal(WorkState.Asking, result.State.Phase);
        Assert.Empty(result.Effects);
    }

    [Fact]
    public void Private_vault_brief_and_finding_emit_private_effects_only()
    {
        var bot = PrivateBot();
        var claim = new Claim("c1", "ops", ClaimTrust.Trusted, true, "ev1", "top item");
        var cluster = new ClaimCluster("cl1", "rtkelly13/rig:ops:1", "ops", ValueList.Of(claim), RequiresHumanDecision: true);

        var brief = Fold(WorkMachine.Initial("brief-1", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/vault", "brief"), WorkTrigger.Brief, WorkKind.Brief),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l1", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
            new CollectorReturnedEvent("vault-collector", ValueList.Of(claim)),
            new CollectorTimedOutEvent("slow-collector"),
            new BarrierClosedEvent(ValueList.Of("vault-collector"), ValueList.Of("slow-collector")),
            new ResolvedEvent(ValueList.Of(cluster)),
            new VerdictEvent(Owner, "rtkelly13/rig:ops:1", "ops", VerdictOutcome.Useful));

        Assert.Equal(WorkState.Closed, brief.State.Phase);
        Assert.Contains(brief.Effects, e => e.Effect.Kind == EffectKind.PublishBrief);
        Assert.Contains(brief.Effects, e => e.Effect.Kind == EffectKind.PostChat);
        Assert.Contains(brief.Effects, e => e.Effect.Kind == EffectKind.RenewLease);

        var finding = Fold(WorkMachine.Initial("vault-1", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/vault", "note"), WorkTrigger.Schedule, WorkKind.Finding),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l2", new CapReservation(CapKind.OpenBotDraftsRepo, "s2")),
            new BarrierClosedEvent(ValueList.Of("vault-collector"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)));

        Assert.Equal(WorkState.Asking, finding.State.Phase);
        Assert.Contains(finding.Effects, e => e.Effect.Kind == EffectKind.StageVaultNote);
    }

    [Fact]
    public void Refinement_opens_policy_PR_for_public_bot_local_report_for_private_and_drops_when_weekly_cap_used()
    {
        var claim = new Claim("c1", "policy", ClaimTrust.Trusted, true, "ev1", "narrowed");
        var cluster = new ClaimCluster("cl1", "rtkelly13/rig:policy:1", "policy", ValueList.Of(claim), ChangeRequested: true);

        // Weekly cap exceeded -> Dropped
        var capped = Fold(WorkMachine.Initial("ref-cap", PublicBot(), weeklyRefinementCapExceeded: true),
            new TriggeredEvent("shepherd", new WorkTarget("rtkelly13/rig", "policy"), WorkTrigger.Refinement, WorkKind.Refinement));
        Assert.Equal(WorkState.Dropped, capped.State.Phase);

        // Public winner -> OpenPolicyPr -> Waiting -> PolicyMerged -> Closed & Clear
        var pubRefBot = PublicBot("refiner") with
        {
            AllowedEffects = new ValueList<EffectKind>(WorkMachineDefinition.PublicOssZoneEffects.Where(e => e != EffectKind.ProduceChange)),
        };
        var pubWin = Fold(WorkMachine.Initial("ref-pub", pubRefBot, BotStandDownState.Clear with { Flag = StandDownLevel.Narrowed }),
            new TriggeredEvent("refiner", new WorkTarget("rtkelly13/rig", "policy"), WorkTrigger.Refinement, WorkKind.Refinement),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l1", new CapReservation(CapKind.WeeklyRefinements, "s1")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new RefinementCompletedEvent(Winner: true, CandidatePolicyDiffHash: "pol-diff-1"),
            new EvidenceCheckedEvent(true, "packets-ok", ValueList.Empty<string>(), null),
            new PolicyMergedEvent(Owner, "pol-commit-1"));

        Assert.Equal(WorkState.Closed, pubWin.State.Phase);
        Assert.Equal(StandDownLevel.Clear, pubWin.State.StandDown.Flag);
        var policyPr = Assert.Single(pubWin.Effects.Select(e => e.Effect).OfType<OpenPolicyPrEffect>());
        Assert.Equal("pol-diff-1", policyPr.CandidatePolicyDiffHash);

        // Private winner -> local report Asking, never OpenPolicyPr
        var privWin = Fold(WorkMachine.Initial("ref-priv", PrivateBot(), BotStandDownState.Clear with { Flag = StandDownLevel.Narrowed }),
            new TriggeredEvent("brief", new WorkTarget("rtkelly13/vault", "policy"), WorkTrigger.Refinement, WorkKind.Refinement),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l2", new CapReservation(CapKind.WeeklyRefinements, "s2")),
            new BarrierClosedEvent(ValueList.Of("vault-collector"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new RefinementCompletedEvent(Winner: true, CandidatePolicyDiffHash: "pol-diff-2"),
            new EvidenceCheckedEvent(true, "packets-ok", ValueList.Empty<string>(), null));

        Assert.Equal(WorkState.Asking, privWin.State.Phase);
        Assert.DoesNotContain(privWin.Effects, e => e.Effect.Kind == EffectKind.OpenPolicyPr);
    }

    [Fact]
    public void Stand_down_thresholds_muting_quarantine_and_human_recovery_work_as_specified()
    {
        var bot = PublicBot("scout") with
        {
            MinVerdictsForNarrowing = 20,
            NotUsefulThreshold = 0.10,
            MinCategoryVerdictsForMuting = 4,
            CategoryMuteThreshold = 0.50,
        };

        // 18 Useful + 2 NotUseful = 20 verdicts, 10% NotUseful -> Narrowed
        var events = new List<WorkEvent>();
        for (var i = 0; i < 18; i++)
        {
            events.Add(new VerdictEvent(Owner, $"f-{i}", "perf", VerdictOutcome.Useful));
        }

        events.Add(new VerdictEvent(Owner, "f-18", "noisy", VerdictOutcome.NotUseful));
        events.Add(new VerdictEvent(Owner, "f-19", "noisy", VerdictOutcome.NotUseful));

        var narrowed = StandDownProjection.Fold(BotStandDownState.Clear, events, bot);
        Assert.Equal(StandDownLevel.Narrowed, narrowed.Flag);
        Assert.DoesNotContain("noisy", narrowed.MutedCategories);

        // Two more verdicts in "noisy" (4 total, 2 not useful = 50%) -> category muted
        var muted = StandDownProjection.Fold(narrowed,
        [
            new VerdictEvent(Owner, "f-20", "noisy", VerdictOutcome.Useful),
            new VerdictEvent(Owner, "f-21", "noisy", VerdictOutcome.Useful),
        ], bot);
        Assert.Contains("noisy", muted.MutedCategories);

        // Two failed refinements -> Quarantined
        var quarantined = StandDownProjection.Fold(muted,
        [
            new RefinementCompletedEvent(Winner: false),
            new RefinementCompletedEvent(Winner: false),
        ], bot);
        Assert.Equal(StandDownLevel.Quarantined, quarantined.Flag);

        // PolicyMerged alone does not lift Quarantined; QuarantineLifted and CategoryUnmuted do.
        var stillQuarantined = StandDownProjection.Apply(quarantined, new PolicyMergedEvent(Owner, "sha"), bot);
        Assert.Equal(StandDownLevel.Quarantined, stillQuarantined.Flag);

        var recovered = StandDownProjection.Fold(stillQuarantined,
        [
            new QuarantineLiftedEvent(Owner, "fixed root cause"),
            new CategoryUnmutedEvent(Owner, "noisy"),
        ], bot);
        Assert.Equal(StandDownLevel.Clear, recovered.Flag);
        Assert.DoesNotContain("noisy", recovered.MutedCategories);
    }

    [Fact]
    public void Discourse_calibration_parked_requeue_close_draft_and_failure_branches_behave_cleanly()
    {
        var bot = PublicBot();
        var claim = new Claim("c1", "sec", ClaimTrust.Trusted, true, "ev1", "ambiguous");
        var ambiguous = new ClaimCluster("cl1", "rtkelly13/rig:sec:amb", "sec", ValueList.Of(claim), IsAmbiguous: true, ChangeRequested: false);

        // Ambiguous -> RequestVotes -> all reject -> Dropped
        var rejected = Fold(WorkMachine.Initial("disc-rej", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "main"), WorkTrigger.Schedule),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l1", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(ambiguous)),
            new VotesReturnedEvent("cl1", ValueList.Of(new Vote("v1", false, "no"))));
        Assert.Equal(WorkState.Dropped, rejected.State.Phase);
        Assert.Single(rejected.Effects, e => e.Effect.Kind == EffectKind.RequestVotes);

        // Ambiguous -> RequestVotes -> accept -> Asking -> Answer(Requeue) -> Queued -> PrecheckSkipped -> Skipped
        var requeued = Fold(WorkMachine.Initial("disc-req", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "main"), WorkTrigger.Schedule),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseDeniedEvent("l0", new CapReservation(CapKind.OpenBotDraftsRepo, "s0")),
            new CapacityFreedEvent(CapKind.OpenBotDraftsRepo),
            new LeaseGrantedEvent("l1", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(ambiguous)),
            new VotesReturnedEvent("cl1", ValueList.Of(new Vote("v1", true, "yes"))),
            new AnswerEvent(Owner, "q1", "retry with hint", Requeue: true),
            new PrecheckSkippedEvent(new WorkWatermark("h1", "ok", "t1")));
        Assert.Equal(WorkState.Skipped, requeued.State.Phase);

        // Calibration -> RunCalibration -> CalibrationScored below baseline -> Closed + ReleaseLease + Narrowed
        var cal = Fold(WorkMachine.Initial("cal-1", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "cal"), WorkTrigger.Calibration, WorkKind.Calibration),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l1", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
            new CalibrationScoredEvent(Score: 0.70, Baseline: 0.85));
        Assert.Equal(WorkState.Closed, cal.State.Phase);
        Assert.False(cal.State.HasActiveLease);
        Assert.Equal(StandDownLevel.Narrowed, cal.State.StandDown.Flag);
        Assert.Contains(cal.Effects, e => e.Effect.Kind == EffectKind.RunCalibration);
        var calRelease = Assert.Single(cal.Effects.Select(e => e.Effect).OfType<ReleaseLeaseEffect>());
        Assert.Equal("l1", calRelease.LeaseId);

        // Checking AgedOut on shepherd releases lease without closing the leased PR
        var pr = new PullRequestTarget("rtkelly13/rig", 99, "feat/owner-pr");
        var changeCluster = new ClaimCluster("cl2", "rtkelly13/rig:ci:99", "ci", ValueList.Of(claim), ChangeRequested: true);
        var agedInChecking = Fold(WorkMachine.Initial("age-chk", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "pr/99", pr), WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "fail", "t1")),
            new LeaseGrantedEvent("l99", new CapReservation(CapKind.OpenBotDraftsRepo, "s99")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(changeCluster)),
            new EffectFailedEvent("work/age-chk:5:0", Fatal: false, "transient"),
            new ChangeProducedEvent("diff-99", "sha-99"),
            new AgedOutEvent("rtkelly13/rig:ci:99"));
        Assert.Equal(WorkState.Closed, agedInChecking.State.Phase);
        Assert.False(agedInChecking.State.HasActiveLease);
        Assert.DoesNotContain(agedInChecking.Effects, e => e.Effect.Kind == EffectKind.CloseDraftPr);
        Assert.Contains(agedInChecking.Effects, e => e.Effect is ReleaseLeaseEffect { LeaseId: "l99" });

        // Producer asks & fatal EffectFailed in Changing
        var fatalChanging = Fold(WorkMachine.Initial("fat-chg", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "pr/99", pr), WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "fail", "t1")),
            new LeaseGrantedEvent("l99", new CapReservation(CapKind.OpenBotDraftsRepo, "s99")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(changeCluster)),
            new EffectFailedEvent("work/fat-chg:5:0", Fatal: true, "sandbox crashed"));
        Assert.Equal(WorkState.Asking, fatalChanging.State.Phase);

        // Shepherd check failure goes to Asking (not Failed)
        var shepherdFail = Fold(WorkMachine.Initial("shep-fail", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "pr/99", pr), WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "fail", "t1")),
            new LeaseGrantedEvent("l99", new CapReservation(CapKind.OpenBotDraftsRepo, "s99")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(changeCluster)),
            new ChangeProducedEvent("diff-99", "sha-99"),
            new EvidenceCheckedEvent(false, "still red", ValueList.Empty<string>(), null));
        Assert.Equal(WorkState.Asking, shepherdFail.State.Phase);
    }

    [Fact]
    public void Effective_allowed_effects_and_value_collections_behave_consistently()
    {
        var bot = PublicBot();
        var effectiveClear = WorkMachineDefinition.EffectiveAllowedEffects(WorkState.Checking, bot, StandDownLevel.Clear);
        var effectiveNarrowed = WorkMachineDefinition.EffectiveAllowedEffects(WorkState.Checking, bot, StandDownLevel.Narrowed);

        Assert.Contains(EffectKind.PushPrBranch, effectiveClear);
        Assert.DoesNotContain(EffectKind.PushPrBranch, effectiveNarrowed);
        Assert.DoesNotContain(EffectKind.ResolveThread, effectiveNarrowed);
        Assert.Contains(EffectKind.VerifyEvidence, effectiveNarrowed);

        // Unknown enum values fail closed.
        Assert.Empty(WorkMachineDefinition.AllowedEffects((WorkState)999));
        Assert.Empty(WorkMachineDefinition.ZoneAllowedEffects((TrustZone)999));
        Assert.Equal(
            WorkMachineDefinition.StandDownRemovedEffects(StandDownLevel.Quarantined),
            WorkMachineDefinition.StandDownRemovedEffects((StandDownLevel)999));

        // Diagram diff when actual has more lines than expected.
        var extraLines = $"{WorkMachineDiagram.StartMarker}\n{WorkMachineDiagram.Render()}\nextra-line\n{WorkMachineDiagram.EndMarker}";
        var extraDiff = WorkMachineDiagram.CheckDocument(extraLines);
        Assert.False(extraDiff.IsMatch);
        Assert.Contains("- extra-line", extraDiff.Message, StringComparison.Ordinal);

        // Empty cluster metadata & SystemEvent.Actor.
        var emptyCluster = new ClaimCluster("cl-empty", "f-empty", "misc", ValueList.Empty<Claim>());
        Assert.True(emptyCluster.IsUntrustedOnly);
        Assert.Equal("cl-empty", emptyCluster.EvidenceHash);
        SystemEvent sysEvt = new RunMissedEvent("08:00");
        Assert.Equal(EventActor.System, sysEvt.Actor);

        var listA = ValueList.Of("a", "b");
        var listB = ValueList.Of("a", "b");
        var listC = ValueList.Of("a", "c");
        var listShort = ValueList.Of("a");
        Assert.True(listA.Equals(listA));
        Assert.Equal(listA, listB);
        Assert.True(listA.Equals((object)listB));
        Assert.Equal(listA.GetHashCode(), listB.GetHashCode());
        Assert.NotEqual(listA, listC);
        Assert.NotEqual(listA, listShort);
        Assert.False(listA.Equals((object?)null));
        Assert.Equal(["a", "b"], ((System.Collections.IEnumerable)listA).Cast<string>().ToArray());

        var setEmpty = ValueStringSet.Of();
        Assert.Empty(setEmpty);
        var setA = ValueStringSet.Of("b", "a", "a");
        var setB = ValueStringSet.Of("a", "b");
        var setSame = setB.Add("a");
        var setC = setB.Remove("a");
        var setUnchanged = setC.Remove("missing");
        var setDiff = ValueStringSet.Of("a", "c");
        Assert.True(setA.Equals(setA));
        Assert.Equal(setA, setB);
        Assert.Equal(setB, setSame);
        Assert.Equal(setC, setUnchanged);
        Assert.True(setA.Equals((object)setB));
        Assert.Equal(setA.GetHashCode(), setB.GetHashCode());
        Assert.NotEqual(setA, setC);
        Assert.NotEqual(setA, setDiff);
        Assert.False(setA.Equals((object?)null));
        Assert.Equal(["a", "b"], ((System.Collections.IEnumerable)setA).Cast<string>().ToArray());
    }

    [Fact]
    public void Shepherd_resolves_allowlisted_thread_with_push_commit_and_blocks_narrowed_draft_and_unfrozen_task()
    {
        var bot = PublicBot();
        var pr = new PullRequestTarget("rtkelly13/rig", 77, "feat/fix-77", "main", IsFork: false, IsDependencyBotPr: true);
        var thread = new ReviewThreadTarget("PRRT_77", "coderabbitai[bot]", IsDisputedOrDesignCall: false);
        var claim = new Claim("c1", "review", ClaimTrust.AllowlistedAutomatedReviewer, true, "ev1", "fix null check");
        var cluster = new ClaimCluster("cl1", "rtkelly13/rig:review:77", "review", ValueList.Of(claim), ChangeRequested: true);

        // Positive shepherd + allowlisted reviewer thread -> PushPrBranch + ResolveThread citing push SHA + label cleared
        var resolved = Fold(WorkMachine.Initial("shep-77", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget(pr.Repository, "pr/77", pr, ReviewThread: thread), WorkTrigger.ShepherdReviewThread, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l77", new CapReservation(CapKind.OpenBotDraftsRepo, "s77")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-77", CommitSha: "commit-77"),
            new EvidenceCheckedEvent(true, "green", ValueList.Empty<string>(), null),
            new VerdictEvent(Owner, "rtkelly13/rig:review:77", "review", VerdictOutcome.Useful));

        Assert.Equal(WorkState.Closed, resolved.State.Phase);
        var push = Assert.Single(resolved.Effects.Select(e => e.Effect).OfType<PushPrBranchEffect>());
        var resolve = Assert.Single(resolved.Effects.Select(e => e.Effect).OfType<ResolveThreadEffect>());
        Assert.Equal(pr, resolve.PullRequest);
        Assert.Equal("PRRT_77", resolve.ThreadId);
        Assert.Equal("coderabbitai[bot]", resolve.ReviewerLogin);
        Assert.Equal(push.CommitSha, resolve.FixCommitSha);
        Assert.Equal(2, resolved.Effects.Count(e => e.Effect is ApplyLabelEffect { Action: LabelAction.Set }));
        Assert.Equal(2, resolved.Effects.Count(e => e.Effect is ApplyLabelEffect { Action: LabelAction.Clear }));

        // Task triggered without human LabelledReady cannot enter Changing -> Asking
        var unfrozenTask = Fold(WorkMachine.Initial("unfrozen", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "issue/10"), WorkTrigger.TaskLabelled, WorkKind.Task),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l10", new CapReservation(CapKind.OpenTaskDraftsEstate, "s10")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new AnswerEvent(Owner, "q10", "done", Requeue: false));
        Assert.Equal(WorkState.Closed, unfrozenTask.State.Phase);
        Assert.DoesNotContain(unfrozenTask.Effects, e => e.Effect.Kind == EffectKind.ProduceChange);

        // Refinement with no winner -> Asking; narrowed mid-Checking draft -> Asking (blocked)
        var refNoWinner = Fold(WorkMachine.Initial("ref-none", bot, BotStandDownState.Clear with { Flag = StandDownLevel.Narrowed }),
            new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "policy"), WorkTrigger.Refinement, WorkKind.Refinement),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("lr", new CapReservation(CapKind.WeeklyRefinements, "sr")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new RefinementCompletedEvent(Winner: false),
            new AgedOutEvent("ref-none"));
        Assert.Equal(WorkState.Closed, refNoWinner.State.Phase);
        Assert.Equal(1, refNoWinner.State.StandDown.ConsecutiveFailedRefinements);

        // Producer asks a question in Changing, and draft blocked when narrowed mid-Checking
        var producerAsked = Fold(WorkMachine.Initial("---", bot),
            new LabelledReadyEvent(Owner, "rtkelly13/rig#11", ValueList.Of("dotnet test"), "th1"),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l11", new CapReservation(CapKind.OpenTaskDraftsEstate, "s11")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("d11", ProducerQuestion: "Which API shape?"));
        Assert.Equal(WorkState.Asking, producerAsked.State.Phase);

        var narrowedMidCheck = Fold(WorkMachine.Initial("---", bot),
            new LabelledReadyEvent(Owner, "rtkelly13/rig#12", ValueList.Of("dotnet test"), "th2"),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l12", new CapReservation(CapKind.OpenTaskDraftsEstate, "s12")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-12", "sha-12"),
            new RevertAttributedEvent("rev-12", pr),
            new EvidenceCheckedEvent(true, "green", ValueList.Of("dotnet test"), "th2"));
        Assert.Equal(WorkState.Asking, narrowedMidCheck.State.Phase);
        Assert.DoesNotContain(narrowedMidCheck.Effects, e => e.Effect.Kind == EffectKind.OpenDraftPr);

        // Lease expiry in Changing and Checking clears the stop-updating label and transitions to Expired.
        var expiredChanging = Fold(WorkMachine.Initial("exp-chg", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget(pr.Repository, "pr/77", pr), WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "fail", "t1")),
            new LeaseGrantedEvent("lc", new CapReservation(CapKind.OpenBotDraftsRepo, "sc")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new LeaseExpiredEvent("lc"));
        Assert.Equal(WorkState.Expired, expiredChanging.State.Phase);
        Assert.False(expiredChanging.State.StopUpdatingLabelActive);

        var expiredChecking = Fold(WorkMachine.Initial("exp-chk", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget(pr.Repository, "pr/77", pr), WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "fail", "t1")),
            new LeaseGrantedEvent("lk", new CapReservation(CapKind.OpenBotDraftsRepo, "sk")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-exp", "sha-exp"),
            new LeaseExpiredEvent("lk"));
        Assert.Equal(WorkState.Expired, expiredChecking.State.Phase);
        Assert.False(expiredChecking.State.StopUpdatingLabelActive);
    }

    [Fact]
    public void Shepherd_aged_out_in_Checking_or_Waiting_never_closes_owner_or_dependency_PR()
    {
        var bot = PublicBot();
        var claim = new Claim("c1", "ci", ClaimTrust.Trusted, true, "ev1", "fix ci");
        var cluster = new ClaimCluster("cl1", "rtkelly13/rig:ci:546", "ci", ValueList.Of(claim), ChangeRequested: true);

        // Owner's non-draft PR aging out in Checking releases lease without closing PR
        var ownerPr = new PullRequestTarget("rtkelly13/rig", 546, "rtkelly13/owner-feature");
        var ownerCheckingAged = Fold(WorkMachine.Initial("shep-own-chk", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget(ownerPr.Repository, "pr/546", ownerPr), WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "fail", "t1")),
            new LeaseGrantedEvent("l-own-1", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-1", "sha-1"),
            new AgedOutEvent("rtkelly13/rig:ci:546"));
        Assert.Equal(WorkState.Closed, ownerCheckingAged.State.Phase);
        Assert.False(ownerCheckingAged.State.HasActiveLease);
        Assert.DoesNotContain(ownerCheckingAged.Effects, e => e.Effect.Kind == EffectKind.CloseDraftPr);
        Assert.Contains(ownerCheckingAged.Effects, e => e.Effect is ReleaseLeaseEffect { LeaseId: "l-own-1" });

        // Dependency-bot PR aging out in Checking clears stop-updating label and releases lease, never closing PR
        var depPr = new PullRequestTarget("rtkelly13/rig", 547, "renovate/dotnet", IsDependencyBotPr: true);
        var depCheckingAged = Fold(WorkMachine.Initial("shep-dep-chk", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget(depPr.Repository, "pr/547", depPr), WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "fail", "t1")),
            new LeaseGrantedEvent("l-dep-1", new CapReservation(CapKind.OpenBotDraftsRepo, "s2")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-2", "sha-2"),
            new AgedOutEvent("rtkelly13/rig:ci:547"));
        Assert.Equal(WorkState.Closed, depCheckingAged.State.Phase);
        Assert.False(depCheckingAged.State.StopUpdatingLabelActive);
        Assert.DoesNotContain(depCheckingAged.Effects, e => e.Effect.Kind == EffectKind.CloseDraftPr);
        Assert.Equal(2, depCheckingAged.Effects.Count(e => e.Effect is ApplyLabelEffect { Action: LabelAction.Clear }));

        // Shepherd push -> Waiting -> Emitted(ownerPr) -> AgedOut never closes ownerPr
        var shepherdWaitingAged = Fold(WorkMachine.Initial("shep-own-wait", bot),
            new TriggeredEvent(bot.BotId, new WorkTarget(ownerPr.Repository, "pr/546", ownerPr), WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
            new PrecheckPassedEvent(new WorkWatermark("h1", "fail", "t1")),
            new LeaseGrantedEvent("l-own-2", new CapReservation(CapKind.OpenBotDraftsRepo, "s3")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-3", "sha-3"),
            new EvidenceCheckedEvent(true, "green", ValueList.Empty<string>(), null),
            new EmittedEvent("rtkelly13/rig:ci:546", PullRequest: ownerPr, Category: "ci"),
            new AgedOutEvent("rtkelly13/rig:ci:546"));
        Assert.Equal(WorkState.Closed, shepherdWaitingAged.State.Phase);
        Assert.Null(shepherdWaitingAged.State.OpenedDraftBranch);
        Assert.Null(shepherdWaitingAged.State.OwnedDraftPullRequest);
        Assert.DoesNotContain(shepherdWaitingAged.Effects, e => e.Effect.Kind == EffectKind.CloseDraftPr);
    }

    [Fact]
    public void Waiting_expiry_closes_recorded_bot_draft_ignores_foreign_PRs_and_skips_close_on_human_action()
    {
        var bot = PublicBot("task-bot");
        var claim = new Claim("c1", "task", ClaimTrust.Trusted, true, "ev1", "ready");
        var cluster = new ClaimCluster("cl1", "rtkelly13/rig:task:20", "task", ValueList.Of(claim), ChangeRequested: true);
        var cmds = ValueList.Of("dotnet test");

        // Emitted records the bot's own draft PR; a second Emitted without PR preserves it; AgedOut emits CloseDraftPr even if narrowed
        var ownedDraft = new PullRequestTarget("rtkelly13/rig", 301, "bot/task-bot/task-draft-20");
        var agedOut = Fold(WorkMachine.Initial("task-draft-20", bot),
            new LabelledReadyEvent(Owner, "rtkelly13/rig#20", cmds, "h-20"),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l-20", new CapReservation(CapKind.OpenTaskDraftsEstate, "s-20")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-20", "sha-20"),
            new EvidenceCheckedEvent(true, "ok", cmds, "h-20"),
            new EmittedEvent("rtkelly13/rig:task:20", PullRequest: ownedDraft, Category: "task"),
            new EmittedEvent("rtkelly13/rig:task:20", PullRequest: null, Category: "task"),
            new RevertAttributedEvent("rev-20", ownedDraft),
            new AgedOutEvent("rtkelly13/rig:task:20"));

        Assert.Equal(WorkState.Closed, agedOut.State.Phase);
        Assert.Equal(StandDownLevel.Narrowed, agedOut.State.StandDown.Flag);
        Assert.Null(agedOut.State.OwnedDraftPullRequest);
        Assert.False(agedOut.State.Finding?.Open);
        var closeScheduled = Assert.Single(agedOut.Effects, e => e.Effect.Kind == EffectKind.CloseDraftPr);
        Assert.Equal(WorkState.Waiting, closeScheduled.AuthorizingState);
        var closeEffect = Assert.IsType<CloseDraftPrEffect>(closeScheduled.Effect);
        Assert.Equal(ownedDraft, closeEffect.PullRequest);

        // Emitted naming a mismatched branch, fork, or other repo is rejected and never closed
        var foreignPr = new PullRequestTarget("rtkelly13/rig", 302, "rtkelly13/other-branch");
        var foreignEmitted = Fold(WorkMachine.Initial("task-foreign-21", bot),
            new LabelledReadyEvent(Owner, "rtkelly13/rig#21", cmds, "h-21"),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l-21", new CapReservation(CapKind.OpenTaskDraftsEstate, "s-21")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-21", "sha-21"),
            new EvidenceCheckedEvent(true, "ok", cmds, "h-21"),
            new EmittedEvent("rtkelly13/rig:task:21", PullRequest: foreignPr, Category: "task"),
            new AgedOutEvent("rtkelly13/rig:task:21"));

        Assert.Equal(WorkState.Closed, foreignEmitted.State.Phase);
        Assert.DoesNotContain(foreignEmitted.Effects, e => e.Effect.Kind == EffectKind.CloseDraftPr);

        // Human QueuedToLand closes the item without closing the draft PR
        var ownedDraft22 = new PullRequestTarget("rtkelly13/rig", 303, "bot/task-bot/task-land-22");
        var queuedByHuman = Fold(WorkMachine.Initial("task-land-22", bot),
            new LabelledReadyEvent(Owner, "rtkelly13/rig#22", cmds, "h-22"),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l-22", new CapReservation(CapKind.OpenTaskDraftsEstate, "s-22")),
            new BarrierClosedEvent(ValueList.Of("collector-a"), ValueList.Empty<string>()),
            new ResolvedEvent(ValueList.Of(cluster)),
            new ChangeProducedEvent("diff-22", "sha-22"),
            new EvidenceCheckedEvent(true, "ok", cmds, "h-22"),
            new EmittedEvent("rtkelly13/rig:task:22", PullRequest: ownedDraft22, Category: "task"),
            new QueuedToLandEvent(Owner, ownedDraft22));

        Assert.Equal(WorkState.Closed, queuedByHuman.State.Phase);
        Assert.Null(queuedByHuman.State.OwnedDraftPullRequest);
        Assert.DoesNotContain(queuedByHuman.Effects, e => e.Effect.Kind == EffectKind.CloseDraftPr);
    }

    [Fact]
    public void Calibration_completes_to_Closed_and_releases_lease_for_passing_failing_and_private_runs()
    {
        var publicBot = PublicBot("scout");
        var passing = Fold(WorkMachine.Initial("cal-pass", publicBot),
            new TriggeredEvent(publicBot.BotId, new WorkTarget("rtkelly13/rig", "cal"), WorkTrigger.Calibration, WorkKind.Calibration),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l-cal-pass", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
            new CalibrationScoredEvent(Score: 0.92, Baseline: 0.85));

        Assert.Equal(WorkState.Closed, passing.State.Phase);
        Assert.False(passing.State.HasActiveLease);
        Assert.Equal(StandDownLevel.Clear, passing.State.StandDown.Flag);
        Assert.NotNull(passing.State.Finding);
        Assert.Equal("calibration-passed", passing.State.Finding.Action);
        Assert.False(passing.State.Finding.Open);
        var passRelease = Assert.Single(passing.Effects, e => e.Effect.Kind == EffectKind.ReleaseLease);
        Assert.Equal(WorkState.Held, passRelease.AuthorizingState);
        Assert.Equal("l-cal-pass", Assert.IsType<ReleaseLeaseEffect>(passRelease.Effect).LeaseId);

        var belowBaseline = Fold(WorkMachine.Initial("cal-drop", publicBot),
            new TriggeredEvent(publicBot.BotId, new WorkTarget("rtkelly13/rig", "cal"), WorkTrigger.Calibration, WorkKind.Calibration),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l-cal-drop", new CapReservation(CapKind.OpenBotDraftsRepo, "s2")),
            new CalibrationScoredEvent(Score: 0.70, Baseline: 0.85));

        Assert.Equal(WorkState.Closed, belowBaseline.State.Phase);
        Assert.False(belowBaseline.State.HasActiveLease);
        Assert.Equal(StandDownLevel.Narrowed, belowBaseline.State.StandDown.Flag);
        Assert.NotNull(belowBaseline.State.Finding);
        Assert.Equal("calibration-below-baseline", belowBaseline.State.Finding.Action);
        Assert.False(belowBaseline.State.Finding.Open);
        Assert.Single(belowBaseline.Effects, e => e.Effect is ReleaseLeaseEffect { LeaseId: "l-cal-drop" });

        var privateBot = PrivateBot("vault-cal");
        var privateCal = Fold(WorkMachine.Initial("cal-priv", privateBot),
            new TriggeredEvent(privateBot.BotId, new WorkTarget("rtkelly13/vault", "cal"), WorkTrigger.Calibration, WorkKind.Calibration),
            new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
            new LeaseGrantedEvent("l-cal-priv", new CapReservation(CapKind.OpenBotDraftsRepo, "s3")),
            new CalibrationScoredEvent(Score: 0.88, Baseline: 0.80));

        Assert.Equal(WorkState.Closed, privateCal.State.Phase);
        Assert.False(privateCal.State.HasActiveLease);
        Assert.Single(privateCal.Effects, e => e.Effect is ReleaseLeaseEffect { LeaseId: "l-cal-priv" });
    }

    private static StepResult Fold(WorkMachineState initial, params WorkEvent[] events)
    {
        var stream = new LedgerEvent[events.Length];
        for (var i = 0; i < events.Length; i++)
        {
            stream[i] = new LedgerEvent(initial.StreamId, i + 1, events[i], T0.AddSeconds(i));
        }

        return WorkMachine.Fold(initial, stream);
    }
}
