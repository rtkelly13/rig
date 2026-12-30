using FsCheck;
using FsCheck.Fluent;
using Rig.Core.Bots.Machines;

namespace Rig.Core.Tests.Bots;

/// <summary>
/// FsCheck property proofs for all 18 invariants in <c>docs/factory/machines.md</c> (ADR 0031),
/// using shrinking arbitraries from <see cref="Properties"/> (ADR 0028).
/// </summary>
public sealed class WorkMachinePropertyTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);
    private static readonly HumanActor Owner = HumanActor.Verified("rtkelly13");

    private static readonly EffectKind[] PrivateForbiddenEffects =
    [
        EffectKind.OpenDraftPr,
        EffectKind.PushPrBranch,
        EffectKind.ResolveThread,
        EffectKind.ProduceChange,
        EffectKind.ApplyLabel,
        EffectKind.OpenPolicyPr,
        EffectKind.CloseDraftPr,
    ];

    private static readonly EffectKind[] PublicForbiddenEffects =
    [
        EffectKind.PublishBrief,
        EffectKind.PostChat,
        EffectKind.StageVaultNote,
    ];

    private static readonly Arbitrary<TrustZone> TrustZones = Properties.OneOf(TrustZone.PublicOss, TrustZone.PrivateVault);
    private static readonly Arbitrary<StandDownLevel> StandDownLevels = Properties.OneOf(StandDownLevel.Clear, StandDownLevel.Narrowed, StandDownLevel.Quarantined);
    private static readonly Arbitrary<WorkKind> WorkKinds = Properties.OneOf(
        WorkKind.Finding,
        WorkKind.Shepherd,
        WorkKind.Task,
        WorkKind.Brief,
        WorkKind.Calibration,
        WorkKind.Refinement);

    private static readonly Arbitrary<string> Categories = Properties.OneOf("security", "perf", "deps", "docs", "tests");
    private static readonly Arbitrary<string> Repositories = Properties.OneOf("rtkelly13/rig", "rtkelly13/hearth", "rtkelly13/vault");
    private static readonly Arbitrary<string> BranchNames = Properties.OneOf("feat/fix-1", "renovate/deps", "main", "master", "bot/shepherd/x");
    private static readonly Arbitrary<string> ReviewerLogins = Properties.OneOf("coderabbitai[bot]", "chatgpt-codex-connector[bot]", "external-reviewer", "rtkelly13");

    private static readonly Arbitrary<EffectKind[]> EffectSubsets =
        Properties.OneOf(WorkMachineDefinition.AllEffects.ToArray()).ArrayOf(0, WorkMachineDefinition.AllEffects.Count);

    private static readonly Arbitrary<BotConfig> Bots =
        TrustZones
            .Zip(EffectSubsets)
            .Zip(Properties.Bool)
            .Convert(
                tuple =>
                {
                    var ((zone, subset), includeAll) = tuple;
                    var effects = includeAll ? WorkMachineDefinition.AllEffects : new ValueList<EffectKind>(subset.Distinct());
                    return new BotConfig(
                        BotId: zone == TrustZone.PublicOss ? "shepherd" : "vault-scout",
                        TrustZone: zone,
                        AllowedEffects: effects,
                        CollectorModules: ValueList.Of("collector-a", "collector-b"),
                        AllowlistedReviewers: WorkMachineDefinition.DefaultAllowlistedReviewers);
                },
                bot => ((bot.TrustZone, bot.AllowedEffects.ToArray()), bot.AllowedEffects.Count == WorkMachineDefinition.AllEffects.Count));

    private static readonly Arbitrary<PullRequestTarget> PullRequests =
        Repositories
            .Zip(Properties.Int(1, 50))
            .Zip(BranchNames)
            .Zip(Properties.Bool.Zip(Properties.Bool))
            .Convert(
                tuple =>
                {
                    var (((repo, number), branch), (isFork, isDepBot)) = tuple;
                    return new PullRequestTarget(repo, number, branch, "main", isFork, isDepBot);
                },
                pr => (((pr.Repository, pr.Number), pr.BranchName), (pr.IsFork, pr.IsDependencyBotPr)));

    private static readonly Arbitrary<Claim> Claims =
        Properties.OneOf(ClaimTrust.Trusted, ClaimTrust.AllowlistedAutomatedReviewer, ClaimTrust.Untrusted)
            .Zip(Properties.Bool)
            .Zip(Categories)
            .Convert(
                tuple =>
                {
                    var ((trust, hasReceipt), category) = tuple;
                    return new Claim($"c-{category}-{trust}", category, trust, hasReceipt, $"ev-{category}", $"summary-{category}");
                },
                claim => ((claim.Trust, claim.HasReceipt), claim.Category));

    private static readonly Arbitrary<ClaimCluster> Clusters =
        Claims.ArrayOf(1, 3)
            .Zip(Categories)
            .Zip(Properties.Bool.Zip(Properties.Bool))
            .Zip(Properties.Bool.Zip(Properties.Int(0, 4)))
            .Convert(
                tuple =>
                {
                    var (((claims, category), (isAmbiguous, changeRequested)), (requiresHuman, priorRejections)) = tuple;
                    return new ClaimCluster(
                        ClusterId: $"cl-{category}",
                        FindingId: $"rtkelly13/rig:{category}:slug",
                        Category: category,
                        Claims: new ValueList<Claim>(claims),
                        IsAmbiguous: isAmbiguous,
                        PriorRejectionsCount: priorRejections,
                        IsSuppressed: false,
                        RequiresHumanDecision: requiresHuman,
                        ChangeRequested: changeRequested);
                },
                cluster => (((cluster.Claims.ToArray(), cluster.Category), (cluster.IsAmbiguous, cluster.ChangeRequested)), (cluster.RequiresHumanDecision, cluster.PriorRejectionsCount)));

    private static readonly Arbitrary<WorkEvent> ArbitraryEvents = BuildEventArbitrary();

    private static readonly Arbitrary<SystemEvent> ArbitrarySystemEvents = BuildSystemEventArbitrary();

    // Property 1: Every effect is in the state's set, the bot's config, and whatever stand-down has not removed.
    [Fact]
    public void Property_01_Every_effect_is_in_state_set_bot_config_and_stand_down_allowance() =>
        Properties.Check(Bots, StandDownLevels, ArbitraryEvents.ArrayOf(1, 20), (bot, initialFlag, events) =>
        {
            var standDown = BotStandDownState.Clear with { Flag = initialFlag };
            var state = WorkMachine.Initial("item-1", bot, standDown);
            var stream = ToLedgerStream(state.StreamId, events);

            foreach (var ledgerEvent in stream)
            {
                var beforePhase = state.Phase;
                var result = WorkMachine.Step(state, ledgerEvent);
                var afterPhase = result.State.Phase;
                var effectiveFlag = result.State.StandDown.Flag;

                foreach (var scheduled in result.Effects)
                {
                    var kind = scheduled.Effect.Kind;
                    Assert.True(scheduled.AuthorizingState == beforePhase || scheduled.AuthorizingState == afterPhase);
                    Assert.Contains(kind, WorkMachineDefinition.AllowedEffects(scheduled.AuthorizingState));
                    Assert.Contains(kind, WorkMachineDefinition.ZoneAllowedEffects(bot.TrustZone));
                    Assert.Contains(kind, bot.AllowedEffects);
                    Assert.DoesNotContain(kind, WorkMachineDefinition.StandDownRemovedEffects(effectiveFlag));
                }

                state = result.State;
            }
        });

    // Property 2: The idempotency key is work/<id>:<sequence>:<index>, and a replay emits the same indexes.
    [Fact]
    public void Property_02_Idempotency_key_format_and_deterministic_replay_indexes() =>
        Properties.Check(Properties.OneOf("alpha", "item-42", "pr-99"), Bots, ArbitraryEvents.ArrayOf(1, 18), (id, bot, events) =>
        {
            var state = WorkMachine.Initial(id, bot);
            var stream = ToLedgerStream(state.StreamId, events);

            foreach (var ledgerEvent in stream)
            {
                var first = WorkMachine.Step(state, ledgerEvent);
                var replay = WorkMachine.Step(state, ledgerEvent);

                Assert.Equal(first, replay);
                for (var i = 0; i < first.Effects.Count; i++)
                {
                    Assert.Equal(i, first.Effects[i].Index);
                    Assert.Equal($"work/{id}:{ledgerEvent.Sequence}:{i}", first.Effects[i].IdempotencyKey);
                }

                state = first.State;
            }
        });

    // Property 3: Discourse happens at most once per work item.
    [Fact]
    public void Property_03_Discourse_happens_at_most_once_per_work_item() =>
        Properties.Check(Bots, ArbitraryEvents.ArrayOf(1, 25), (bot, events) =>
        {
            var state = WorkMachine.Initial("discourse-item", bot);
            var result = WorkMachine.Fold(state, ToLedgerStream(state.StreamId, events));

            var discourseCount = result.Effects.Count(scheduled => scheduled.Effect.Kind == EffectKind.RequestVotes);
            Assert.True(discourseCount <= 1, $"Expected at most one RequestVotes effect, saw {discourseCount}.");
        });

    // Property 4: Trust-zone isolation of public vs private-vault effects.
    [Fact]
    public void Property_04_Trust_zones_forbid_cross_zone_effects_even_if_misconfigured() =>
        Properties.Check(TrustZones, ArbitraryEvents.ArrayOf(1, 25), (zone, events) =>
        {
            // Deliberately grant ALL 21 effects in BotConfig to prove the machine enforces zone boundaries.
            var misconfiguredBot = new BotConfig(
                BotId: zone == TrustZone.PublicOss ? "pub" : "priv",
                TrustZone: zone,
                AllowedEffects: WorkMachineDefinition.AllEffects,
                CollectorModules: ValueList.Of("c1"),
                AllowlistedReviewers: WorkMachineDefinition.DefaultAllowlistedReviewers);
            var state = WorkMachine.Initial("zone-item", misconfiguredBot);
            var result = WorkMachine.Fold(state, ToLedgerStream(state.StreamId, events));

            var forbidden = zone == TrustZone.PrivateVault ? PrivateForbiddenEffects : PublicForbiddenEffects;
            Assert.All(result.Effects, scheduled => Assert.DoesNotContain(scheduled.Effect.Kind, forbidden));
        });

    // Property 5: A terminal state asks for nothing.
    [Fact]
    public void Property_05_A_terminal_state_asks_for_nothing() =>
        Properties.Check(
            Properties.OneOf(WorkMachineDefinition.TerminalStates.ToArray()),
            Bots,
            ArbitraryEvents.ArrayOf(1, 12),
            (terminal, bot, events) =>
            {
                var state = WorkMachine.Initial("term-item", bot) with { Phase = terminal };
                var result = WorkMachine.Fold(state, ToLedgerStream(state.StreamId, events));

                Assert.Empty(result.Effects);
            });

    // Property 6: Folding a stream cut at any event, then continuing, matches an uninterrupted fold.
    [Fact]
    public void Property_06_Folding_a_cut_stream_matches_an_uninterrupted_fold() =>
        Properties.Check(Bots, ArbitraryEvents.ArrayOf(0, 20), Properties.Int(0, 20), (bot, events, rawCut) =>
        {
            var initial = WorkMachine.Initial("fold-item", bot);
            var stream = ToLedgerStream(initial.StreamId, events);
            var cut = Math.Min(rawCut, stream.Length);

            var full = WorkMachine.Fold(initial, stream);
            var first = WorkMachine.Fold(initial, stream.Take(cut).ToArray());
            var second = WorkMachine.Fold(first.State, stream.Skip(cut).ToArray());

            Assert.Equal(full.State, second.State);
            Assert.Equal(full.Effects, first.Effects.Concat(second.Effects));
        });

    // Property 7: No bot or system event clears a stand-down flag or unmutes a category.
    [Fact]
    public void Property_07_No_system_event_clears_a_stand_down_flag_or_unmutes_a_category() =>
        Properties.Check(
            StandDownLevels,
            Categories.ArrayOf(0, 4),
            Bots,
            ArbitrarySystemEvents.ArrayOf(1, 20),
            (initialFlag, muted, bot, systemEvents) =>
            {
                var initialMuted = new ValueStringSet(muted);
                var current = BotStandDownState.Clear with
                {
                    Flag = initialFlag,
                    MutedCategories = initialMuted,
                };

                foreach (var sysEvent in systemEvents)
                {
                    var next = StandDownProjection.Apply(current, sysEvent, bot);
                    Assert.True(next.Flag >= current.Flag, $"System event {sysEvent.GetType().Name} lowered stand-down from {current.Flag} to {next.Flag}.");
                    Assert.True(current.MutedCategories.IsSubsetOf(next.MutedCategories), $"System event {sysEvent.GetType().Name} unmuted a category.");
                    current = next;
                }
            });

    // Property 8: Closed, Dropped, Skipped, Failed and Expired have no path back. New evidence is a new work item.
    [Fact]
    public void Property_08_Terminal_states_have_no_path_back() =>
        Properties.Check(
            Properties.OneOf(WorkMachineDefinition.TerminalStates.ToArray()),
            Bots,
            ArbitraryEvents.ArrayOf(1, 15),
            (terminal, bot, events) =>
            {
                var state = WorkMachine.Initial("no-return", bot) with { Phase = terminal };
                foreach (var ledgerEvent in ToLedgerStream(state.StreamId, events))
                {
                    var result = WorkMachine.Step(state, ledgerEvent);
                    Assert.Equal(terminal, result.State.Phase);
                    Assert.Empty(result.Effects);
                    state = result.State;
                }
            });

    // Property 9: A cluster of only untrusted claims never enters Changing.
    [Fact]
    public void Property_09_A_cluster_of_only_untrusted_claims_never_enters_Changing() =>
        Properties.Check(
            Categories.ArrayOf(1, 4),
            Properties.Bool,
            Properties.Bool,
            (categories, hasReceipt, changeRequested) =>
            {
                var bot = PublicAllBot("scout");
                var claims = new ValueList<Claim>(categories.Select((cat, i) =>
                    new Claim($"u-{i}", cat, ClaimTrust.Untrusted, hasReceipt, $"ev-{i}", "external text")));
                var cluster = new ClaimCluster(
                    "cl-untrusted",
                    "rtkelly13/rig:sec:untrusted",
                    categories[0],
                    claims,
                    IsAmbiguous: false,
                    ChangeRequested: changeRequested);

                var events = new WorkEvent[]
                {
                    new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "issue/1"), WorkTrigger.Webhook, WorkKind.Finding),
                    new PrecheckPassedEvent(new WorkWatermark("sha1", "ok", "t0")),
                    new LeaseGrantedEvent("lease-1", new CapReservation(CapKind.OpenBotDraftsRepo, "slot-1")),
                    new BarrierClosedEvent(ValueList.Of("c1"), ValueList.Empty<string>()),
                    new ResolvedEvent(ValueList.Of(cluster)),
                };

                var state = WorkMachine.Initial("untrusted-item", bot);
                foreach (var ledgerEvent in ToLedgerStream(state.StreamId, events))
                {
                    var step = WorkMachine.Step(state, ledgerEvent);
                    Assert.NotEqual(WorkState.Changing, step.State.Phase);
                    Assert.DoesNotContain(step.Effects, e => e.Effect.Kind == EffectKind.ProduceChange);
                    state = step.State;
                }

                Assert.True(state.Phase is WorkState.Asking or WorkState.Dropped);
            });

    // Property 10: PushPrBranch names the leased pull request and never a default branch.
    [Fact]
    public void Property_10_PushPrBranch_names_the_leased_pull_request_and_never_a_default_branch() =>
        Properties.Check(PullRequests, ArbitraryEvents.ArrayOf(1, 18), (pr, tailEvents) =>
        {
            var bot = PublicAllBot("shepherd");
            var target = new WorkTarget(pr.Repository, $"pr/{pr.Number}", PullRequest: pr);
            var claim = new Claim("c1", "ci", ClaimTrust.Trusted, HasReceipt: true, "ev1", "check failed");
            var cluster = new ClaimCluster("cl1", $"{pr.Repository}:ci:{pr.Number}", "ci", ValueList.Of(claim), ChangeRequested: true);

            WorkEvent[] events =
            [
                new TriggeredEvent(bot.BotId, target, WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
                new PrecheckPassedEvent(new WorkWatermark("head-1", "fail", "t0")),
                new LeaseGrantedEvent("lease-pr", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
                new BarrierClosedEvent(ValueList.Of("c1"), ValueList.Empty<string>()),
                new ResolvedEvent(ValueList.Of(cluster)),
                new ChangeProducedEvent("diff-hash-1", CommitSha: "abc1234"),
                new EvidenceCheckedEvent(Passed: true, Receipt: "green", CommandsExecuted: ValueList.Empty<string>(), ObservedTestFileHash: null),
                .. tailEvents,
            ];

            var state = WorkMachine.Initial("push-item", bot);
            foreach (var ledgerEvent in ToLedgerStream(state.StreamId, events))
            {
                var before = state;
                var result = WorkMachine.Step(state, ledgerEvent);
                foreach (var push in result.Effects.Select(e => e.Effect).OfType<PushPrBranchEffect>())
                {
                    Assert.NotNull(before.LeasedPullRequest);
                    Assert.Equal(before.LeasedPullRequest, push.PullRequest);
                    Assert.False(push.PullRequest.IsDefaultBranch);
                    Assert.False(push.PullRequest.IsFork);
                    Assert.NotEqual(push.PullRequest.DefaultBranchName, push.BranchName, StringComparer.OrdinalIgnoreCase);
                    Assert.NotEqual("main", push.BranchName, StringComparer.OrdinalIgnoreCase);
                    Assert.NotEqual("master", push.BranchName, StringComparer.OrdinalIgnoreCase);
                }

                state = result.State;
            }
        });

    // Property 11: A fact with no receipt is Asking.
    [Fact]
    public void Property_11_A_fact_with_no_receipt_is_Asking() =>
        Properties.Check(
            Categories,
            Properties.OneOf(ClaimTrust.Trusted, ClaimTrust.AllowlistedAutomatedReviewer, ClaimTrust.Untrusted),
            Properties.Bool,
            (category, trust, changeRequested) =>
            {
                var bot = PublicAllBot("architect");
                var noReceiptClaim = new Claim("c-no-receipt", category, trust, HasReceipt: false, "ev-none", "unverified claim");
                var cluster = new ClaimCluster(
                    "cl-noreceipt",
                    $"rtkelly13/rig:{category}:noreceipt",
                    category,
                    ValueList.Of(noReceiptClaim),
                    IsAmbiguous: false,
                    ChangeRequested: changeRequested);

                WorkEvent[] events =
                [
                    new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "main"), WorkTrigger.Schedule, WorkKind.Finding),
                    new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t0")),
                    new LeaseGrantedEvent("lease-1", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
                    new BarrierClosedEvent(ValueList.Of("c1"), ValueList.Empty<string>()),
                    new ResolvedEvent(ValueList.Of(cluster)),
                ];

                var result = WorkMachine.Fold(WorkMachine.Initial("receipt-item", bot), ToLedgerStream("work/receipt-item", events));

                Assert.Equal(WorkState.Asking, result.State.Phase);
                Assert.DoesNotContain(result.Effects, e => e.Effect.Kind == EffectKind.ProduceChange);
            });

    // Property 12: A denied reservation does not grant the lease.
    [Fact]
    public void Property_12_A_denied_reservation_does_not_grant_the_lease() =>
        Properties.Check(
            Bots,
            PullRequests,
            Properties.OneOf(CapKind.OpenTaskDraftsEstate, CapKind.OpenBotDraftsRepo, CapKind.OwnerOpenPullRequests, CapKind.DailyTokens),
            (bot, pr, cap) =>
            {
                var target = new WorkTarget(pr.Repository, $"pr/{pr.Number}", PullRequest: pr);
                WorkEvent[] events =
                [
                    new TriggeredEvent(bot.BotId, target, WorkTrigger.Schedule, WorkKind.Shepherd),
                    new PrecheckPassedEvent(new WorkWatermark("h1", "c1", "t1")),
                    new LeaseDeniedEvent("lease-denied", new CapReservation(cap, "slot-0")),
                ];

                var state = WorkMachine.Initial("denied-item", bot);
                var step1 = WorkMachine.Step(state, new LedgerEvent(state.StreamId, 1, events[0], BaseTime));
                var step2 = WorkMachine.Step(step1.State, new LedgerEvent(state.StreamId, 2, events[1], BaseTime.AddSeconds(1)));
                var step3 = WorkMachine.Step(step2.State, new LedgerEvent(state.StreamId, 3, events[2], BaseTime.AddSeconds(2)));

                Assert.Equal(WorkState.Parked, step3.State.Phase);
                Assert.False(step3.State.HasActiveLease);
                Assert.Null(step3.State.LeaseId);
                Assert.Null(step3.State.LeasedPullRequest);
                Assert.Empty(step3.Effects);
            });

    // Property 13: PushPrBranch and OpenDraftPr carry a diff ProduceChange already returned.
    [Fact]
    public void Property_13_PushPrBranch_and_OpenDraftPr_carry_a_diff_ProduceChange_already_returned() =>
        Properties.Check(Bots, ArbitraryEvents.ArrayOf(1, 25), (bot, events) =>
        {
            var state = WorkMachine.Initial("diff-item", bot);
            var returnedDiffs = new HashSet<string>(StringComparer.Ordinal);
            var produceChangeRequested = false;

            foreach (var ledgerEvent in ToLedgerStream(state.StreamId, events))
            {
                if (ledgerEvent.Payload is ChangeProducedEvent produced
                    && produceChangeRequested
                    && state.Phase == WorkState.Changing
                    && !string.IsNullOrWhiteSpace(produced.DiffHash)
                    && string.IsNullOrWhiteSpace(produced.ProducerQuestion)
                    && !(produced.TouchedPaths?.Any(WorkMachineDefinition.IsImmutablePath) ?? false))
                {
                    returnedDiffs.Add(produced.DiffHash);
                }

                var result = WorkMachine.Step(state, ledgerEvent);
                foreach (var effect in result.Effects.Select(e => e.Effect))
                {
                    if (effect is ProduceChangeEffect)
                    {
                        produceChangeRequested = true;
                    }
                    else if (effect is PushPrBranchEffect push)
                    {
                        Assert.Contains(push.DiffHash, returnedDiffs);
                    }
                    else if (effect is OpenDraftPrEffect draft)
                    {
                        Assert.Contains(draft.DiffHash, returnedDiffs);
                    }
                }

                state = result.State;
            }
        });

    // Property 14: Checking runs the commands frozen at the human label, and fails if a hashed test file changed.
    [Fact]
    public void Property_14_Checking_runs_frozen_commands_and_fails_when_hashed_test_file_changed() =>
        Properties.Check(
            Properties.OneOf("dotnet test", "pnpm lint:fs", "dotnet build -c Release").ArrayOf(1, 3),
            Properties.OneOf("sha256-aaa", "sha256-bbb"),
            Properties.OneOf("sha256-aaa", "sha256-tampered"),
            Properties.Bool,
            (commands, frozenHash, observedHash, commandsTampered) =>
            {
                var bot = PublicAllBot("task-runner");
                var frozen = new ValueList<string>(commands);
                var executed = commandsTampered ? frozen.Add("echo weakened") : frozen;
                var claim = new Claim("c1", "task", ClaimTrust.Trusted, HasReceipt: true, "ev1", "ready issue");
                var cluster = new ClaimCluster("cl1", "rtkelly13/rig:task:514", "task", ValueList.Of(claim), ChangeRequested: true);

                WorkEvent[] events =
                [
                    new LabelledReadyEvent(Owner, "rtkelly13/rig#514", frozen, frozenHash),
                    new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
                    new LeaseGrantedEvent("lease-task", new CapReservation(CapKind.OpenTaskDraftsEstate, "s1")),
                    new BarrierClosedEvent(ValueList.Of("c1"), ValueList.Empty<string>()),
                    new ResolvedEvent(ValueList.Of(cluster)),
                    new ChangeProducedEvent("diff-1", CommitSha: "commit-1"),
                    new EvidenceCheckedEvent(Passed: true, Receipt: "ok", CommandsExecuted: executed, ObservedTestFileHash: observedHash),
                ];

                var result = WorkMachine.Fold(WorkMachine.Initial("task-item", bot), ToLedgerStream("work/task-item", events));

                var verify = Assert.Single(result.Effects.Select(e => e.Effect).OfType<VerifyEvidenceEffect>());
                Assert.Equal(frozen, verify.FrozenCommands);
                Assert.Equal(frozenHash, verify.ExpectedTestFileHash);

                var tampered = !string.Equals(frozenHash, observedHash, StringComparison.Ordinal) || commandsTampered;
                if (tampered)
                {
                    Assert.NotEqual(WorkState.Waiting, result.State.Phase);
                    Assert.DoesNotContain(result.Effects, e => e.Effect.Kind == EffectKind.OpenDraftPr);
                }
                else
                {
                    Assert.Equal(WorkState.Waiting, result.State.Phase);
                    Assert.Contains(result.Effects, e => e.Effect.Kind == EffectKind.OpenDraftPr);
                }
            });

    // Property 15: The age clock resets only on a human event.
    [Fact]
    public void Property_15_Age_clock_resets_only_on_a_human_event() =>
        Properties.Check(Bots, ArbitraryEvents.ArrayOf(1, 20), (bot, events) =>
        {
            var initial = WorkMachine.Initial("age-item", bot);
            var triggered = new TriggeredEvent(bot.BotId, new WorkTarget("rtkelly13/rig", "main"), WorkTrigger.Schedule, WorkKind.Finding);
            var start = WorkMachine.Step(initial, new LedgerEvent(initial.StreamId, 1, triggered, BaseTime));
            Assert.Equal(BaseTime, start.State.AgeClockAnchor);

            var state = start.State;
            for (var i = 0; i < events.Length; i++)
            {
                var evtTime = BaseTime.AddMinutes(i + 1);
                var ledgerEvent = new LedgerEvent(state.StreamId, i + 2, events[i], evtTime);
                var wasTerminal = WorkMachineDefinition.IsTerminal(state.Phase);
                var prevAnchor = state.AgeClockAnchor;
                var next = WorkMachine.Step(state, ledgerEvent).State;

                if (wasTerminal)
                {
                    Assert.Equal(prevAnchor, next.AgeClockAnchor);
                }
                else if (events[i] is HumanEvent)
                {
                    Assert.Equal(evtTime, next.AgeClockAnchor);
                }
                else
                {
                    Assert.Equal(prevAnchor, next.AgeClockAnchor);
                }

                state = next;
            }
        });

    // Property 16: The stop-updating label is gone once the shepherd leaves Held, Changing and Checking.
    [Fact]
    public void Property_16_Stop_updating_label_is_gone_once_shepherd_leaves_Held_Changing_and_Checking() =>
        Properties.Check(ArbitraryEvents.ArrayOf(1, 25), tailEvents =>
        {
            var bot = PublicAllBot("shepherd");
            var pr = new PullRequestTarget("rtkelly13/rig", 42, "renovate/dotnet", "main", IsFork: false, IsDependencyBotPr: true);
            var target = new WorkTarget(pr.Repository, "pr/42", PullRequest: pr);
            WorkEvent[] events =
            [
                new TriggeredEvent(bot.BotId, target, WorkTrigger.ShepherdCheckFailed, WorkKind.Shepherd),
                new PrecheckPassedEvent(new WorkWatermark("h1", "fail", "t0")),
                new LeaseGrantedEvent("lease-42", new CapReservation(CapKind.OpenBotDraftsRepo, "slot-42")),
                .. tailEvents,
            ];

            var state = WorkMachine.Initial("dep-pr-42", bot);
            var labelBalance = 0;

            foreach (var ledgerEvent in ToLedgerStream(state.StreamId, events))
            {
                var step = WorkMachine.Step(state, ledgerEvent);
                foreach (var labelEffect in step.Effects.Select(e => e.Effect).OfType<ApplyLabelEffect>())
                {
                    labelBalance += labelEffect.Action == LabelAction.Set ? 1 : -1;
                }

                state = step.State;
                if (state.Phase is not (WorkState.Held or WorkState.Changing or WorkState.Checking))
                {
                    Assert.False(state.StopUpdatingLabelActive, $"Stop-updating label still active in {state.Phase}.");
                    Assert.Equal(0, labelBalance);
                }
            }
        });

    // Property 17: A merge of the landing head appends Triggered for the next queued pull request in that repository, and for no other.
    [Fact]
    public void Property_17_Landing_head_merge_triggers_next_queued_PR_in_that_repo_and_no_other() =>
        Properties.Check(
            Repositories.Zip(Properties.Int(1, 20)).Zip(Properties.Bool).ArrayOf(1, 10),
            Repositories,
            Properties.Int(0, 20),
            (queuedSpecs, mergedRepo, mergedNumber) =>
            {
                var line = LandingLineState.Empty;
                foreach (var ((repo, number), hasMergeQueue) in queuedSpecs)
                {
                    var pr = new PullRequestTarget(repo, number, $"feat/pr-{number}");
                    line = LandingLine.Enqueue(line, new QueuedToLandEvent(Owner, pr, hasMergeQueue));
                }

                var beforeRepoQueue = line.QueueFor(mergedRepo);
                var otherQueuesBefore = line.Queues
                    .Where(q => !q.Repository.Equals(mergedRepo, StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                // Test merging the actual head when present, or mergedNumber otherwise.
                var prToMerge = beforeRepoQueue.Count > 0 && mergedNumber % 2 == 0
                    ? beforeRepoQueue[0].Number
                    : mergedNumber;

                var result = LandingLine.OnHeadMerged(line, mergedRepo, prToMerge, "shepherd");

                var otherQueuesAfter = result.State.Queues
                    .Where(q => !q.Repository.Equals(mergedRepo, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                Assert.Equal(otherQueuesBefore, otherQueuesAfter);

                if (beforeRepoQueue.Count >= 2 && beforeRepoQueue[0].Number == prToMerge)
                {
                    var trigger = Assert.Single(result.Triggers);
                    Assert.Equal(WorkTrigger.LandingHeadMerged, trigger.Trigger);
                    Assert.Equal(WorkKind.Shepherd, trigger.WorkKind);
                    Assert.Equal(beforeRepoQueue[1], trigger.Target.PullRequest);
                    Assert.Equal(mergedRepo, trigger.Target.Repository);
                }
                else
                {
                    Assert.Empty(result.Triggers);
                }
            });

    // Property 18: ResolveThread names a thread from an allowlisted automated reviewer on the leased non-fork pull request,
    // pairs with PushPrBranch, and cites that push's commit.
    [Fact]
    public void Property_18_ResolveThread_is_allowlisted_non_fork_paired_with_PushPrBranch_and_cites_commit() =>
        Properties.Check(
            Properties.OneOf(
                new PullRequestTarget("rtkelly13/rig", 12, "feat/fix", "main", IsFork: false),
                new PullRequestTarget("rtkelly13/rig", 13, "renovate/deps", "main", IsFork: false, IsDependencyBotPr: true),
                new PullRequestTarget("rtkelly13/rig", 14, "feat/fork", "main", IsFork: true),
                new PullRequestTarget("rtkelly13/rig", 15, "main", "main", IsFork: false)),
            ReviewerLogins,
            Properties.OneOf(false, false, true),
            Properties.OneOf(true, true, false),
            (pr, reviewer, disputed, hasCommitSha) =>
        {
            var bot = PublicAllBot("shepherd");
            var thread = new ReviewThreadTarget("PRRT_thread1", reviewer, IsDisputedOrDesignCall: disputed);
            var target = new WorkTarget(pr.Repository, $"pr/{pr.Number}", PullRequest: pr, ReviewThread: thread);
            var claimTrust = bot.IsAllowlistedReviewer(reviewer)
                ? ClaimTrust.AllowlistedAutomatedReviewer
                : ClaimTrust.Untrusted;
            var claim = new Claim("c-thread", "review", claimTrust, HasReceipt: true, "ev-thread", "reviewer suggestion");
            var cluster = new ClaimCluster("cl-thread", $"{pr.Repository}:review:{pr.Number}", "review", ValueList.Of(claim), ChangeRequested: true);

            WorkEvent[] events =
            [
                new TriggeredEvent(bot.BotId, target, WorkTrigger.ShepherdReviewThread, WorkKind.Shepherd),
                new PrecheckPassedEvent(new WorkWatermark("head-1", "ok", "thread-1")),
                new LeaseGrantedEvent("lease-thread", new CapReservation(CapKind.OpenBotDraftsRepo, "slot-1")),
                new BarrierClosedEvent(ValueList.Of("c1"), ValueList.Empty<string>()),
                new ResolvedEvent(ValueList.Of(cluster)),
                new ChangeProducedEvent("diff-thread-1", CommitSha: hasCommitSha ? "fixsha99" : null),
                new EvidenceCheckedEvent(Passed: true, Receipt: "green", CommandsExecuted: ValueList.Empty<string>(), ObservedTestFileHash: null),
            ];

            var state = WorkMachine.Initial("thread-item", bot);
            var sawResolve = false;

            foreach (var ledgerEvent in ToLedgerStream(state.StreamId, events))
            {
                var before = state;
                var result = WorkMachine.Step(state, ledgerEvent);
                var pushes = result.Effects.Select(e => e.Effect).OfType<PushPrBranchEffect>().ToArray();
                var resolves = result.Effects.Select(e => e.Effect).OfType<ResolveThreadEffect>().ToArray();

                foreach (var resolve in resolves)
                {
                    sawResolve = true;
                    var push = Assert.Single(pushes);
                    Assert.NotNull(before.LeasedPullRequest);
                    Assert.Equal(before.LeasedPullRequest, resolve.PullRequest);
                    Assert.Equal(push.PullRequest, resolve.PullRequest);
                    Assert.False(resolve.PullRequest.IsFork);
                    Assert.True(bot.IsAllowlistedReviewer(resolve.ReviewerLogin));
                    Assert.False(string.IsNullOrWhiteSpace(resolve.FixCommitSha));
                    Assert.Equal(push.CommitSha, resolve.FixCommitSha);
                }

                state = result.State;
            }

            var shouldResolve = !pr.IsFork && !pr.IsDefaultBranch && !disputed && hasCommitSha && bot.IsAllowlistedReviewer(reviewer);
            Assert.Equal(shouldResolve, sawResolve);
        });

    // Regression property: CloseDraftPr only ever targets a non-fork, non-default draft opened by this item.
    [Fact]
    public void Property_CloseDraftPr_only_targets_bot_owned_draft_opened_by_this_item() =>
        Properties.Check(Bots, ArbitraryEvents.ArrayOf(1, 25), (bot, events) =>
        {
            var state = WorkMachine.Initial("draft-close-item", bot);
            string? openedRepo = null;
            string? openedBranch = null;

            foreach (var ledgerEvent in ToLedgerStream(state.StreamId, events))
            {
                var result = WorkMachine.Step(state, ledgerEvent);
                foreach (var effect in result.Effects.Select(e => e.Effect))
                {
                    if (effect is OpenDraftPrEffect opened)
                    {
                        openedRepo = opened.Repository;
                        openedBranch = opened.BranchName;
                    }
                    else if (effect is CloseDraftPrEffect closed)
                    {
                        Assert.NotNull(openedRepo);
                        Assert.NotNull(openedBranch);
                        Assert.NotEqual(WorkKind.Shepherd, state.WorkKind);
                        Assert.False(closed.PullRequest.IsFork);
                        Assert.False(closed.PullRequest.IsDefaultBranch);
                        Assert.Equal(openedRepo, closed.PullRequest.Repository, StringComparer.OrdinalIgnoreCase);
                        Assert.Equal(openedBranch, closed.PullRequest.BranchName, StringComparer.Ordinal);
                    }
                }

                state = result.State;
            }
        });

    private static BotConfig PublicAllBot(string id) => new(
        BotId: id,
        TrustZone: TrustZone.PublicOss,
        AllowedEffects: WorkMachineDefinition.PublicOssZoneEffects,
        CollectorModules: ValueList.Of("c1"),
        AllowlistedReviewers: WorkMachineDefinition.DefaultAllowlistedReviewers);

    private static LedgerEvent[] ToLedgerStream(string streamId, WorkEvent[] events)
    {
        var list = new LedgerEvent[events.Length];
        for (var i = 0; i < events.Length; i++)
        {
            list[i] = new LedgerEvent(streamId, i + 1, events[i], BaseTime.AddSeconds(i));
        }

        return list;
    }

    private static Arbitrary<WorkEvent> BuildEventArbitrary() =>
        Properties.Int(0, 23)
            .Zip(WorkKinds)
            .Zip(PullRequests)
            .Zip(Clusters)
            .Convert(
                tuple =>
                {
                    var (((tag, kind), pr), cluster) = tuple;
                    var target = new WorkTarget(pr.Repository, $"pr/{pr.Number}", PullRequest: pr);
                    return (WorkEvent)(tag switch
                    {
                        0 => new TriggeredEvent("bot", target, WorkTrigger.Schedule, kind),
                        1 => new PrecheckPassedEvent(new WorkWatermark("h1", "ok", "t1")),
                        2 => new PrecheckSkippedEvent(new WorkWatermark("h1", "ok", "t1")),
                        3 => new LeaseGrantedEvent("lease-1", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
                        4 => new LeaseDeniedEvent("lease-1", new CapReservation(CapKind.OpenBotDraftsRepo, "s1")),
                        5 => new CapacityFreedEvent(CapKind.OpenBotDraftsRepo),
                        6 => new LeaseExpiredEvent("lease-1"),
                        7 => new CollectorReturnedEvent("c1", cluster.Claims),
                        8 => new CollectorTimedOutEvent("c1"),
                        9 => new BarrierClosedEvent(ValueList.Of("c1"), ValueList.Empty<string>()),
                        10 => new ResolvedEvent(ValueList.Of(cluster)),
                        11 => new VotesReturnedEvent(cluster.ClusterId, ValueList.Of(new Vote("v1", true, "ok"))),
                        12 => new ChangeProducedEvent("diff-1", CommitSha: "sha-1"),
                        13 => new ChangeProducedEvent("diff-q", ProducerQuestion: "Need design call"),
                        14 => new EvidenceCheckedEvent(true, "green", ValueList.Empty<string>(), null),
                        15 => new EvidenceCheckedEvent(false, "red", ValueList.Empty<string>(), null),
                        16 => new VerdictEvent(Owner, cluster.FindingId, cluster.Category, VerdictOutcome.NotUseful),
                        17 => new AnswerEvent(Owner, "q1", "proceed", Requeue: false),
                        18 => new LabelledReadyEvent(Owner, "rtkelly13/rig#514", ValueList.Of("dotnet test"), "hash-1"),
                        19 => new RevertAttributedEvent("rev-1", pr),
                        20 => new CalibrationScoredEvent(0.6, 0.8),
                        21 => new EmittedEvent(cluster.FindingId, pr, cluster.Category),
                        22 => new EmittedEvent(cluster.FindingId, new PullRequestTarget(pr.Repository, pr.Number, "bot/shepherd/draft-close-item"), cluster.Category),
                        _ => new AgedOutEvent(cluster.FindingId),
                    });
                },
                _ => (((0, WorkKind.Finding), new PullRequestTarget("rtkelly13/rig", 1, "feat/x")),
                    new ClaimCluster("c", "f", "security", ValueList.Empty<Claim>())));

    private static Arbitrary<SystemEvent> BuildSystemEventArbitrary() =>
        Properties.Int(0, 11)
            .Zip(PullRequests)
            .Zip(Properties.Bool)
            .Convert(
                tuple =>
                {
                    var ((tag, pr), flag) = tuple;
                    var target = new WorkTarget(pr.Repository, $"pr/{pr.Number}", PullRequest: pr);
                    return (SystemEvent)(tag switch
                    {
                        0 => new TriggeredEvent("bot", target, WorkTrigger.Schedule),
                        1 => new PrecheckPassedEvent(new WorkWatermark("h", "c", "t")),
                        2 => new LeaseGrantedEvent("l", new CapReservation(CapKind.OpenBotDraftsRepo, "s")),
                        3 => new CapacityFreedEvent(CapKind.DailyTokens),
                        4 => new LeaseExpiredEvent("l"),
                        5 => new RevertAttributedEvent("rev", pr),
                        6 => new CalibrationScoredEvent(flag ? 0.9 : 0.5, 0.8),
                        7 => new RefinementCompletedEvent(flag, flag ? "diff-pol" : null),
                        8 => new RunMissedEvent("08:00"),
                        9 => new AgedOutEvent("finding-1"),
                        10 => new EffectFailedEvent("work/1:1:0", flag, "boom"),
                        _ => new EmittedEvent("finding-1", pr, "security"),
                    });
                },
                _ => ((0, new PullRequestTarget("rtkelly13/rig", 1, "feat/x")), false));
}
