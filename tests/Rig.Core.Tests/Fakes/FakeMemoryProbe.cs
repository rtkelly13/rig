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

    /// <summary>Adds a process of <paramref name="megabytes"/> MB under <paramref name="parent"/>.</summary>
    public FakeMemoryProbe Add(int pid, int parent, string path, long megabytes, string arguments = "")
    {
        Processes.Add(new ProcessUsage(pid, parent, path, arguments, megabytes * Megabyte));
        return this;
    }

    /// <inheritdoc/>
    public MemorySnapshot Read() => new(System, [.. Processes], Unreadable, HasParents);
}
