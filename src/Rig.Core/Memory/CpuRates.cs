namespace Rig.Core.Memory;

/// <summary>The kernel's cumulative CPU ticks across every core, as <c>host_statistics(HOST_CPU_LOAD_INFO)</c> counts them.</summary>
/// <param name="User">Ticks spent in user code.</param>
/// <param name="System">Ticks spent in the kernel, <c>kernel_task</c>'s compression and swap work included.</param>
/// <param name="Idle">Ticks spent idle.</param>
/// <param name="Nice">Ticks spent in user code at a lowered priority.</param>
public sealed record CpuTicks(long User, long System, long Idle, long Nice);

/// <summary>The kernel's cumulative paging counters since boot, in pages (<c>host_statistics64(HOST_VM_INFO64)</c>).</summary>
/// <param name="SwapIns">Pages read back from swap.</param>
/// <param name="SwapOuts">Pages written out to swap.</param>
/// <param name="Compressions">Pages the compressor took in.</param>
/// <param name="Decompressions">Pages the compressor gave back.</param>
public sealed record PagingCounters(long SwapIns, long SwapOuts, long Compressions, long Decompressions);

/// <summary>Everything one reading counts cumulatively, which a later reading diffs against.</summary>
/// <param name="AwakeNanoseconds">
/// A clock that stops while the machine sleeps (macOS <c>mach_absolute_time</c>), so an interval is the time the machine was
/// awake to spend CPU in; it restarts at boot.
/// </param>
/// <param name="Ticks">The machine's CPU ticks; null where the platform has none.</param>
/// <param name="Paging">The machine's paging counters; null where the platform has none.</param>
public sealed record MachineCounters(long AwakeNanoseconds, CpuTicks? Ticks, PagingCounters? Paging);

/// <summary>A process's identity across readings: its pid and when it started, so a reused pid is a new process.</summary>
/// <param name="Pid">The process id.</param>
/// <param name="StartedNanoseconds">When it started, on the awake clock.</param>
public readonly record struct ProcessKey(int Pid, long StartedNanoseconds);

/// <summary>What a reading leaves for the next one to diff against: its counters and each process's CPU time so far.</summary>
/// <param name="At">When it was read, on the wall clock.</param>
/// <param name="Counters">The machine's counters.</param>
/// <param name="Processes">Each process's CPU time so far, in nanoseconds.</param>
public sealed record CpuBaseline(DateTimeOffset At, MachineCounters Counters, IReadOnlyDictionary<ProcessKey, long> Processes);

/// <summary>The machine's CPU over the interval since the previous reading, each figure a share of every core, 0 to 1.</summary>
/// <param name="IntervalNanoseconds">How long the machine was awake between the two readings.</param>
/// <param name="User">The share spent in user code, nice included.</param>
/// <param name="System">The share spent in the kernel.</param>
/// <param name="Cores">How many logical cores the shares divide.</param>
public sealed record CpuUsage(long IntervalNanoseconds, double User, double System, int Cores)
{
    /// <summary>The share spent busy: user and system together.</summary>
    public double Busy => User + System;
}

/// <summary>
/// CPU rates from two readings of cumulative counters: nothing sleeps and re-reads, so a sample costs one reading. A process is
/// diffed against its own previous reading, never a family's sum, because a family's sum drops whenever one of its processes
/// exits.
/// </summary>
public static class CpuRates
{
    /// <summary>The longest interval a rate is worth averaging over; beyond it (a job that has not run for hours) there is no rate.</summary>
    public static readonly TimeSpan MaxInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// The shortest interval a swap-out rate is taken over: a manual run seconds after a sample would turn one short burst
    /// into a huge per-minute figure.
    /// </summary>
    public static readonly TimeSpan MinSwapInterval = TimeSpan.FromMinutes(1);

    private const long TickWrap = 1L << 32; // the kernel's tick counters are 32-bit

    /// <summary>
    /// The awake interval from <paramref name="previous"/> to <paramref name="now"/>; null when there is no previous reading, the
    /// clock went backwards (a reboot) or the gap is past <see cref="MaxInterval"/>.
    /// </summary>
    public static long? Interval(MachineCounters? now, CpuBaseline? previous) => Between(now, previous?.Counters);

    /// <summary>The awake interval between two readings, on the same terms as the baseline overload.</summary>
    public static long? Between(MachineCounters? now, MachineCounters? before)
    {
        if (now is null || before is null)
        {
            return null;
        }

        var interval = now.AwakeNanoseconds - before.AwakeNanoseconds;
        return interval > 0 && interval <= MaxInterval.Ticks * 100 ? interval : null;
    }

    /// <summary>
    /// What the machine wrote to swap per awake minute, in MB, over each interval between consecutive
    /// <paramref name="readings"/> (oldest first), so one fewer than the readings; null for an interval without paging
    /// counters on both ends, without an interval (a reboot, a gap past <see cref="MaxInterval"/>) or with one shorter than
    /// <see cref="MinSwapInterval"/>.
    /// </summary>
    /// <param name="readings">Readings oldest first; null for one taken without counters.</param>
    /// <param name="pageBytes">The size of a page the counters count, 16 KiB on Apple silicon.</param>
    public static IReadOnlyList<double?> SwapOutMbPerMinute(IReadOnlyList<MachineCounters?> readings, long pageBytes)
    {
        ArgumentNullException.ThrowIfNull(readings);
        return
        [
            .. readings.Zip(readings.Skip(1), (before, now) =>
                now?.Paging is { } paging && before?.Paging is { } earlier && Between(now, before) is { } interval && interval >= MinSwapInterval.Ticks * 100 && paging.SwapOuts >= earlier.SwapOuts
                    ? (paging.SwapOuts - earlier.SwapOuts) * (double)pageBytes / (1 << 20) / (interval / 60e9)
                    : (double?)null),
        ];
    }

    /// <summary>
    /// The CPU time <paramref name="process"/> spent since <paramref name="previous"/>: the difference from its own previous
    /// reading, all of it when it started since, and nothing when it was there before but went unread.
    /// </summary>
    public static long Spent(ProcessUsage process, CpuBaseline previous)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.Processes.TryGetValue(new ProcessKey(process.Pid, process.StartedNanoseconds), out var before))
        {
            return Math.Max(0, process.CpuNanoseconds - before);
        }

        return process.StartedNanoseconds > previous.Counters.AwakeNanoseconds ? process.CpuNanoseconds : 0;
    }

    /// <summary>The machine's CPU between the two readings; null without an interval or ticks on both.</summary>
    public static CpuUsage? Machine(MachineCounters? now, CpuBaseline? previous, int cores)
    {
        if (now?.Ticks is not { } ticks || previous?.Counters.Ticks is not { } before || Interval(now, previous) is not { } interval)
        {
            return null;
        }

        var user = Ticked(ticks.User, before.User) + Ticked(ticks.Nice, before.Nice);
        var system = Ticked(ticks.System, before.System);
        var total = user + system + Ticked(ticks.Idle, before.Idle);
        return total == 0 ? null : new CpuUsage(interval, user / (double)total, system / (double)total, cores);
    }

    /// <summary>What <paramref name="snapshot"/> leaves for the next reading; null when it has no counters.</summary>
    public static CpuBaseline? Baseline(MemorySnapshot snapshot, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.Counters is null
            ? null
            : new CpuBaseline(
                at,
                snapshot.Counters,
                snapshot.Processes
                    .GroupBy(process => new ProcessKey(process.Pid, process.StartedNanoseconds))
                    .ToDictionary(group => group.Key, group => group.First().CpuNanoseconds));
    }

    // A 32-bit counter that wrapped since the previous reading.
    private static long Ticked(long now, long before) => now >= before ? now - before : now + TickWrap - before;
}
