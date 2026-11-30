using System.Globalization;

namespace Rig.Core.Memory;

/// <summary>What the gate says about one command.</summary>
public enum GateVerdict
{
    /// <summary>Not answered.</summary>
    None = 0,

    /// <summary>Not a build: run it.</summary>
    Pass = 1,

    /// <summary>A build, and it has a slot: run it.</summary>
    Granted = 2,

    /// <summary>A build with no slot yet: ask again shortly.</summary>
    Wait = 3,
}

/// <summary>One ask: a hook about to let an agent run <paramref name="Command"/>.</summary>
/// <param name="Ticket">The asker's own id, the same on every retry, which holds its place in the queue.</param>
/// <param name="Session">The agent session asking, for the reasons other askers see.</param>
/// <param name="Command">The shell command about to run.</param>
public sealed record GateRequest(string Ticket, string Session, string Command);

/// <summary>The gate's answer.</summary>
/// <param name="Verdict">Run, or wait.</param>
/// <param name="Reason">Why, in words an agent can act on; empty for a pass.</param>
/// <param name="Running">Builds seen running as processes.</param>
/// <param name="Starting">Slots granted within the grace period whose build may not show as a process yet.</param>
/// <param name="Slots">How many builds this machine runs at once.</param>
/// <param name="Queued">Askers waiting, this one included.</param>
public sealed record GateAnswer(GateVerdict Verdict, string Reason, int Running, int Starting, int Slots, int Queued);

/// <summary>
/// Holds back agents' builds and test runs so only <c>slots</c> run at once: one process, the web host, owns the queue,
/// so every agent session on the machine asks the same place.
/// </summary>
/// <remarks>
/// <para>Nothing is released explicitly. The hook that asks exits before its build starts, and a background or
/// crashed build never says it finished, so a slot is taken by a build process visible to <see cref="IMemoryProbe"/>,
/// or by a grant younger than the grace period, which covers the moment between the grant and the process appearing.
/// A grant ends early once a build process appears that was not running when it was granted, the oldest grant first,
/// so a build is not counted twice. Work a command does before its build that outlasts the grace period runs without
/// a slot. A restart of the host loses only those grants.</para>
/// <para>While memory pressure is critical nothing is granted, whatever the slots say.</para>
/// <para>Askers are served in the order they first asked. One that stops asking leaves the queue after
/// <see cref="StaleAfter"/>.</para>
/// </remarks>
public sealed class BuildGate
{
    /// <summary>How long an asker that stopped asking keeps its place.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(20);

    // A full process scan costs tens of milliseconds; askers retrying every few seconds share one.
    private static readonly TimeSpan SnapshotAge = TimeSpan.FromSeconds(2);

    private readonly BuildGateRules _rules;
    private readonly IMemoryProbe _probe;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly List<Grant> _grants = [];
    private readonly List<Waiter> _waiters = [];
    private readonly HashSet<int> _claimed = [];
    private (DateTimeOffset At, MemorySnapshot Snapshot)? _snapshot;

    /// <summary>A gate that lets <paramref name="slots"/> builds run at once.</summary>
    public BuildGate(BuildGateRules rules, int slots, IMemoryProbe probe, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentOutOfRangeException.ThrowIfLessThan(slots, 1);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(clock);
        _rules = rules;
        Slots = slots;
        _probe = probe;
        _clock = clock;
    }

    /// <summary>How many builds run at once.</summary>
    public int Slots { get; }

    /// <summary>Answers <paramref name="request"/>: pass anything that is not a build, grant a free slot in queue order, otherwise wait.</summary>
    public GateAnswer Ask(GateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_rules.IsHeavy(request.Command))
        {
            return new GateAnswer(GateVerdict.Pass, string.Empty, 0, 0, Slots, 0);
        }

        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            Prune(now);
            if (_grants.Any(grant => grant.Ticket == request.Ticket))
            {
                return Answer(GateVerdict.Granted, string.Empty);
            }

            var waiter = _waiters.FirstOrDefault(entry => entry.Ticket == request.Ticket);
            if (waiter is null)
            {
                _waiters.Add(new Waiter(request.Ticket, now, now));
            }
            else
            {
                _waiters[_waiters.IndexOf(waiter)] = waiter with { LastSeen = now };
            }

            var snapshot = Snapshot(now);
            var running = _rules.RunningBuilds(snapshot.Processes);
            Hand(running);
            var free = Slots - running.Count - _grants.Count;
            var place = _waiters.FindIndex(entry => entry.Ticket == request.Ticket);
            if (snapshot.System.Pressure == PressureLevel.Critical)
            {
                return Answer(GateVerdict.Wait, "memory pressure is critical, so no build starts until it eases", running);
            }

            if (place < free)
            {
                _waiters.RemoveAt(place);
                _grants.Add(new Grant(request.Ticket, request.Session, request.Command, now, running.Select(process => process.Pid).ToHashSet()));
                return Answer(GateVerdict.Granted, string.Empty, running);
            }

            return Answer(GateVerdict.Wait, Busy(running, place), running);
        }
    }

    /// <summary>The gate as it stands, without asking: what is running and who is waiting.</summary>
    public GateAnswer Status()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            Prune(now);
            var running = _rules.RunningBuilds(Snapshot(now).Processes);
            Hand(running);
            return Answer(GateVerdict.None, running.Count + _grants.Count >= Slots ? Busy(running, 0) : string.Empty, running);
        }
    }

    private GateAnswer Answer(GateVerdict verdict, string reason, IReadOnlyList<ProcessUsage>? running = null) =>
        new(verdict, reason, running?.Count ?? 0, _grants.Count, Slots, _waiters.Count);

    private string Busy(IReadOnlyList<ProcessUsage> running, int ahead)
    {
        var builds = running.Select(process => $"pid {process.Pid.ToString(CultureInfo.InvariantCulture)} ({Shorten(process.CommandLine)})")
            .Concat(_grants.Select(grant => $"just granted to session {grant.Session} ({Shorten(grant.Command)})"));
        var queue = ahead == 0 ? string.Empty : $"; {ahead.ToString(CultureInfo.InvariantCulture)} ahead in the queue";
        return $"all {Slots.ToString(CultureInfo.InvariantCulture)} build slot(s) on this machine are taken: {string.Join(", ", builds)}{queue}";
    }

    private static string Shorten(string text) => text.Length <= 80 ? text : $"{text[..77]}...";

    private TimeSpan Grace => TimeSpan.FromSeconds(_rules.GraceSeconds);

    private void Prune(DateTimeOffset now)
    {
        _ = _grants.RemoveAll(grant => now - grant.At >= Grace);
        _ = _waiters.RemoveAll(waiter => now - waiter.LastSeen >= StaleAfter);
    }

    // Each build that was not running when a grant was made ends the oldest such grant: the build now holds the slot.
    private void Hand(IReadOnlyList<ProcessUsage> running)
    {
        var pids = running.Select(process => process.Pid).ToHashSet();
        _claimed.IntersectWith(pids);
        var ended = pids.Except(_claimed).Order().Aggregate(
            new List<Grant>(),
            (taken, pid) => _grants.FirstOrDefault(grant => !grant.Running.Contains(pid) && !taken.Contains(grant)) is { } grant ? [.. taken, grant] : taken);
        _claimed.UnionWith(pids);
        _ = _grants.RemoveAll(ended.Contains);
    }

    private MemorySnapshot Snapshot(DateTimeOffset now)
    {
        if (_snapshot is { } cached && now - cached.At < SnapshotAge)
        {
            return cached.Snapshot;
        }

        var snapshot = _probe.Read();
        _snapshot = (now, snapshot);
        return snapshot;
    }

    private sealed record Grant(string Ticket, string Session, string Command, DateTimeOffset At, IReadOnlySet<int> Running);

    private sealed record Waiter(string Ticket, DateTimeOffset FirstSeen, DateTimeOffset LastSeen);
}
