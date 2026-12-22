using FsCheck;
using Rig.Core.Factory;

namespace Rig.Core.Tests.Factory;

/// <summary>
/// The machine's invariants over event sequences: a cut fold matches the whole fold, a replay returns the same
/// effect keys, a terminal state asks for nothing, and a push carries a real diff onto a leased pull request.
/// </summary>
public sealed class WorkMachinePropertyTests
{
    private static readonly BotProfile Shepherd = new(
        "shepherd",
        TrustZone.PublicOss,
        TriggerKind.Shepherd,
        1,
        true,
        new HashSet<EffectKind> { EffectKind.ProduceChange, EffectKind.PushPrBranch, EffectKind.ApplyLabel, EffectKind.EmitFinding });

    private static readonly WorkEvent[] Alphabet =
    [
        new Triggered("shepherd", "rig", TriggerKind.Shepherd, "1842"),
        new PrecheckPassed("head"),
        new PrecheckSkipped("head"),
        new LeaseGranted("lease-1"),
        new LeaseDenied("drafts"),
        new CapacityFreed("drafts"),
        new LeaseExpired("lease-1"),
        new BarrierClosed(1, 0),
        new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false),
        new Resolved(JudgeCall.Change, Receipt: false, UntrustedOnly: false, MutedOrDuplicate: false),
        new Resolved(JudgeCall.Change, Receipt: true, UntrustedOnly: true, MutedOrDuplicate: false),
        new Resolved(JudgeCall.Discourse, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: false),
        new Resolved(JudgeCall.Drop, Receipt: true, UntrustedOnly: false, MutedOrDuplicate: true),
        new VotesReturned(JudgeCall.Change, Receipt: true, UntrustedOnly: false),
        new ChangeProduced("diff-1"),
        new ChangeProduced(null),
        new EvidenceChecked(Passed: true, TestsIntact: true),
        new EvidenceChecked(Passed: false, TestsIntact: true),
        new EvidenceChecked(Passed: true, TestsIntact: false),
        new Emitted(null, "1842"),
        new Verdict("finding-1", Useful: true),
        new Answer("continue"),
        new AgedOut("finding-1"),
        new QueuedToLand("1842"),
        new RevertAttributed("abc", "1842"),
        new CalibrationScored(1, 10),
        new RefinementCompleted(Winner: false),
        new RefinementCompleted(Winner: true),
        new PolicyMerged("def"),
        new CategoryUnmuted("style"),
        new QuarantineLifted("reviewed"),
        new RunMissed("morning"),
        new EffectFailed("work/s:1:0", Fatal: true),
    ];

    private static readonly Arbitrary<int[]> Sequences = Properties.Int(0, Alphabet.Length - 1).ArrayOf(0, 10);

    [Fact]
    public void A_cut_fold_matches_the_whole_fold_and_a_replay_returns_the_same_keys() =>
        Properties.Check(Sequences, Properties.Int(0, 10), (indexes, cut) =>
        {
            var events = indexes.Select(index => Alphabet[index]).ToArray();
            var start = FactoryState.Begin("s", Shepherd);
            var whole = Effects(start, events);
            var again = Effects(start, events);
            Assert.Equal(whole.Select(effect => effect.Key), again.Select(effect => effect.Key));

            var at = events.Length == 0 ? 0 : cut % events.Length;
            var left = WorkMachine.Fold(start, events.Take(at).ToArray());
            var joined = WorkMachine.Fold(left, events.Skip(at).ToArray());
            Assert.Equal(WorkMachine.Fold(start, events), joined);
        });

    [Fact]
    public void Effects_stay_inside_the_zone_and_a_terminal_state_asks_for_nothing() =>
        Sequences.Check(indexes =>
        {
            var state = FactoryState.Begin("s", Shepherd);
            foreach (var index in indexes)
            {
                var before = state.Item?.Phase;
                var standing = state.Standing.Flag;
                var result = WorkMachine.Step(state, Alphabet[index]);
                if (before is { } phase && EffectSets.Terminal(phase))
                {
                    Assert.Empty(result.Effects);
                }

                foreach (var effect in result.Effects)
                {
                    Assert.True(Shepherd.Allows(effect.Kind));
                    Assert.False(EffectSets.Removed(standing, effect.Kind));
                    if (effect.Kind == EffectKind.PushPrBranch)
                    {
                        Assert.False(string.IsNullOrEmpty(effect.DiffHash));
                        Assert.Equal("1842", effect.Subject);
                    }
                }

                if (result.State.Item is { Phase: var phaseNow } && EffectSets.Terminal(phaseNow) && before == phaseNow)
                {
                    Assert.Empty(result.Effects);
                }

                state = result.State;
            }
        });

    private static List<WorkEffect> Effects(FactoryState start, IReadOnlyList<WorkEvent> events)
    {
        var found = new List<WorkEffect>();
        var state = start;
        foreach (var happened in events)
        {
            var result = WorkMachine.Step(state, happened);
            found.AddRange(result.Effects);
            state = result.State;
        }

        return found;
    }
}
