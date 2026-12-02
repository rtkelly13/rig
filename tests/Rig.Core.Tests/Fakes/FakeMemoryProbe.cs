using Rig.Core.Memory;

namespace Rig.Core.Tests.Fakes;

/// <summary>An <see cref="IMemoryProbe"/> that answers with a snapshot built from the processes and figures given to it.</summary>
public sealed class FakeMemoryProbe : IMemoryProbe
{
    private const long Megabyte = 1024 * 1024;

    /// <summary>The machine-wide figures every reading reports.</summary>
    public SystemMemory System { get; set; } =
        new(8 * 1024 * Megabyte, 512 * Megabyte, 1024 * Megabyte, 0, 2048 * Megabyte, PressureLevel.Normal, "macOS 27.2.1 (26B131)");

    /// <summary>The processes every reading reports.</summary>
    public List<ProcessUsage> Processes { get; } = [];

    /// <summary>How many processes every reading reports as unreadable.</summary>
    public int Unreadable { get; set; }

    /// <summary>Whether the parent ids are real.</summary>
    public bool HasParents { get; set; } = true;

    /// <summary>The cumulative counters every reading reports; none by default.</summary>
    public MachineCounters? Counters { get; set; }

    /// <summary>
    /// Adds a process of <paramref name="megabytes"/> MB under <paramref name="parent"/> that has spent <paramref name="cpuSeconds"/>
    /// of CPU since it started at <paramref name="startedSeconds"/> on the awake clock.
    /// </summary>
    public FakeMemoryProbe Add(int pid, int parent, string path, long megabytes, string arguments = "", double cpuSeconds = 0, long startedSeconds = 0)
    {
        Processes.Add(new ProcessUsage(pid, parent, path, arguments, megabytes * Megabyte, (long)(cpuSeconds * 1e9), startedSeconds * 1_000_000_000L));
        return this;
    }

    /// <summary>Sets the CPU <paramref name="pid"/> has spent so far, as a later reading would see it.</summary>
    public FakeMemoryProbe Spend(int pid, double cpuSeconds)
    {
        var index = Processes.FindIndex(process => process.Pid == pid);
        Processes[index] = Processes[index] with { CpuNanoseconds = (long)(cpuSeconds * 1e9) };
        return this;
    }

    /// <inheritdoc/>
    public MemorySnapshot Read() => new(System, [.. Processes], Unreadable, HasParents, Counters);
}
