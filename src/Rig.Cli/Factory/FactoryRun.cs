using System.Globalization;
using Rig.Core.Factory;
using Rig.Core.Storage;

namespace Rig.Cli.Factory;

/// <summary>One daily pull: the bot, the repository, the watermark, and the gate the pull named.</summary>
/// <param name="Bot">The bot id.</param>
/// <param name="Target">The repository.</param>
/// <param name="Trigger">shepherd or triage.</param>
/// <param name="Watermark">Head, required checks, review threads, conflict and auto-merge.</param>
/// <param name="Pull">The pull request, when a gate names one.</param>
/// <param name="Gate">The fix gate, when the pull named one.</param>
/// <param name="Author">owner, factory-app, or other.</param>
/// <param name="PrimaryStopped">True when the shepherd has already stopped on this head.</param>
internal sealed record FactoryRunRequest(string Bot, string Target, string Trigger, string Watermark, string? Pull, string? Gate, string? Author, bool PrimaryStopped);

/// <summary>
/// <c>rig factory run</c> and <c>rig factory brief</c>. A daily pull compares the watermark. An unchanged watermark
/// starts nothing. A moved watermark with no gate is recorded. A named gate is folded through <see cref="WorkMachine"/>,
/// and the host carries out the watermark check, the lease, and a finding. A harness effect is left waiting.
/// </summary>
internal static class FactoryRun
{
    /// <summary>Runs one daily pull against <paramref name="dbPath"/>.</summary>
    /// <param name="dbPath">This machine's rig.db.</param>
    /// <param name="request">The pull.</param>
    /// <param name="output">Where the phase and any waiting effect are written.</param>
    /// <param name="error">Where a refused pull is written.</param>
    /// <param name="clock">The clock that stamps the rows.</param>
    /// <returns>0 when the pull was recorded. 1 when the pull was refused.</returns>
    public static int Execute(string dbPath, FactoryRunRequest request, TextWriter output, TextWriter error, TimeProvider clock)
    {
        if (Parse(request, error) is not { } parsed)
        {
            return 1;
        }

        var at = clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
        var ledger = new FactoryLedger(dbPath);
        var previous = ledger.Watermark(parsed.Bot, parsed.Target);
        var workId = WorkId(parsed);
        if (ledger.Read(Stream(workId)).Count > 0)
        {
            Drive(ledger, parsed, workId, at, output);
            Chain(ledger, parsed, at, output);
            return 0;
        }

        switch (DailyCheck.Decide(previous, parsed.Watermark, parsed.Gate is not null))
        {
            case DailyObservation.Unchanged:
                output.WriteLine("skipped");
                return 0;
            case DailyObservation.Recorded:
                ledger.SaveWatermark(parsed.Bot, parsed.Target, parsed.Watermark, at);
                output.WriteLine("observed");
                return 0;
            default:
                Drive(ledger, parsed, workId, at, output);
                ledger.SaveWatermark(parsed.Bot, parsed.Target, parsed.Watermark, at);
                Chain(ledger, parsed, at, output);
                return 0;
        }
    }

    /// <summary>Writes at most five surfaced findings. A held idea is left out.</summary>
    /// <param name="dbPath">This machine's rig.db.</param>
    /// <param name="output">Where the work-item ids are written.</param>
    /// <returns>0.</returns>
    public static int Brief(string dbPath, TextWriter output)
    {
        foreach (var workId in new FactoryLedger(dbPath).Surfaced(5))
        {
            output.WriteLine(workId);
        }

        return 0;
    }

    private static Parsed? Parse(FactoryRunRequest request, TextWriter error)
    {
        if (request.Trigger is not ("shepherd" or "triage"))
        {
            error.WriteLine("trigger is shepherd or triage");
            return null;
        }

        PullGate? gate = null;
        if (request.Gate is not null)
        {
            if (!Enum.TryParse(request.Gate, ignoreCase: false, out PullGate parsed) || !Enum.IsDefined(parsed))
            {
                error.WriteLine("gate is BehindNotHead, CheckFailed, ConflictNotHead, HumanThread, CodeRabbit, LandingRebase, Draft, ChangesRequested, or Closed");
                return null;
            }

            gate = parsed;
        }

        if (gate is not null && string.IsNullOrEmpty(request.Pull))
        {
            error.WriteLine("pull is required when a gate is set");
            return null;
        }

        PullAuthor? author = request.Author switch
        {
            null => null,
            "owner" => PullAuthor.Owner,
            "factory-app" => PullAuthor.FactoryApp,
            "other" => PullAuthor.Other,
            _ => null,
        };
        if (request.Author is not null && author is null)
        {
            error.WriteLine("author is owner, factory-app, or other");
            return null;
        }

        var trigger = request.Trigger == "triage" ? TriggerKind.Triage : TriggerKind.Shepherd;
        return new Parsed(request.Bot, request.Target, trigger, request.Watermark, request.Pull, gate, author, request.PrimaryStopped);
    }

    private static void Drive(FactoryLedger ledger, Parsed request, string workId, string at, TextWriter output)
    {
        var stream = Stream(workId);
        var state = FactoryState.Begin(workId, Profile(request));
        StepResult? last = null;
        foreach (var row in ledger.Read(stream))
        {
            last = WorkMachine.Step(state, WorkEvents.Read(row.Payload));
            state = last.State;
        }

        last ??= Append(ledger, state, stream, TriggerFor(request), at);
        while (true)
        {
            var effect = last.Effects.FirstOrDefault(candidate => !ledger.IsCarried(candidate.Key));
            if (effect is null)
            {
                break;
            }

            var outcome = Carry(ledger, request, workId, effect, at, output);
            if (!outcome.Local)
            {
                output.WriteLine($"waiting {effect.Kind} {effect.Key}");
                break;
            }

            if (outcome.FollowUp is { } happened)
            {
                last = Append(ledger, last.State, stream, happened, at);
            }

            ledger.MarkCarried(effect.Key, stream, at);
        }

        output.WriteLine($"work/{workId} phase={last.State.Item?.Phase}");
    }

    private static void Chain(FactoryLedger ledger, Parsed request, string at, TextWriter output)
    {
        if (request.Trigger != TriggerKind.Shepherd || request.Gate != PullGate.ConflictNotHead || request.Author is not (PullAuthor.Owner or PullAuthor.FactoryApp))
        {
            return;
        }

        var triage = request with { Trigger = TriggerKind.Triage, PrimaryStopped = true };
        Drive(ledger, triage, WorkId(triage), at, output);
    }

    /// <summary>A local effect is carried out. A harness effect is left waiting. <see cref="Outcome.FollowUp"/> is the event the local effect appends.</summary>
    private readonly record struct Outcome(bool Local, WorkEvent? FollowUp);

    private static Outcome Carry(FactoryLedger ledger, Parsed request, string workId, WorkEffect effect, string at, TextWriter output)
    {
        switch (effect.Kind)
        {
            case EffectKind.ReadWatermark:
                return new Outcome(true, new PrecheckPassed(request.Watermark));
            case EffectKind.AcquireLease:
                var leaseId = "lease-" + workId;
                WorkEvent granted = ledger.TryAcquire(workId, leaseId) ? new LeaseGranted(leaseId) : new LeaseDenied("lease");
                return new Outcome(true, granted);
            case EffectKind.ReleaseLease:
                ledger.Release(workId);
                return new Outcome(true, null);
            case EffectKind.EmitFinding:
                ledger.RecordFinding(effect.Key, workId, effect.HeldForLater, at);
                output.WriteLine(effect.HeldForLater ? $"finding {workId} held" : $"finding {workId} surfaced");
                return new Outcome(true, new Emitted(workId, request.Pull));
            default:
                return new Outcome(false, null);
        }
    }

    private static StepResult Append(FactoryLedger ledger, FactoryState state, string stream, WorkEvent happened, string at)
    {
        var sequence = state.Sequence + 1;
        _ = ledger.Append(new FactoryEventRow(stream, sequence, happened.GetType().Name, happened.Actor.ToString(), WorkEvents.Write(happened), $"{stream}:{sequence}", at));
        return WorkMachine.Step(state, happened);
    }

    private static string WorkId(Parsed request) =>
        DailyCheck.WorkId(request.Bot, request.Target, request.Pull, request.Watermark, request.Gate?.ToString(), request.Trigger.ToString());

    private static Triggered TriggerFor(Parsed request) =>
        new(request.Bot, request.Target, request.Trigger, request.Pull, request.Gate, null, request.Author, request.PrimaryStopped);

    private static BotProfile Profile(Parsed request)
    {
        HashSet<EffectKind> writes = request.Trigger == TriggerKind.Triage
            ? [EffectKind.ProduceChange, EffectKind.PushPrBranch, EffectKind.EmitFinding]
            : [EffectKind.ProduceChange, EffectKind.PushPrBranch, EffectKind.ApplyLabel, EffectKind.EmitFinding];
        var collectors = request.Trigger == TriggerKind.Triage ? 0 : 2;
        return new BotProfile(request.Bot, TrustZone.PublicOss, request.Trigger, collectors, false, writes);
    }

    private static string Stream(string workId) => "work/" + workId;

    private sealed record Parsed(string Bot, string Target, TriggerKind Trigger, string Watermark, string? Pull, PullGate? Gate, PullAuthor? Author, bool PrimaryStopped);
}
